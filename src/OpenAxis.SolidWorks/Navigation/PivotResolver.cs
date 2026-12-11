using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>
    /// Chooses the orbit pivot at gesture start: an explicit locked pivot if set (BEHAVIOR §6.4),
    /// otherwise the configured pivot — the part's center of mass, the viewport center, or the
    /// world origin.
    /// </summary>
    internal sealed class PivotResolver
    {
        private readonly ISldWorks _sw;
        private IModelDoc2 _centerDoc;
        private double[] _modelCenter;
        public void InvalidateCenter() { _centerDoc=null; _modelCenter=null; }

        public PivotResolver(ISldWorks sw) { _sw = sw; }

        public struct Result
        {
            public double[] Point;      // world coords
            public double Diagonal;     // model bounding-box diagonal (used as the eye standoff)
        }

        public Result Resolve(IModelDoc2 model, IModelView view, Settings settings, double[] lockedPivot)
        {
            var box = ModelBox(model);
            double diag = box != null ? BoxDiagonal(box) : 1.0;
            double[] modelCenter = box != null ? BoxCenter(box) : new double[] { 0, 0, 0 };

            double[] pivot = lockedPivot ?? Pivot(settings, model, view, modelCenter, diag);
            if(!ValidPoint(pivot)) pivot=modelCenter;
            return new Result { Point = pivot ?? modelCenter, Diagonal = diag };
        }

        private double[] Pivot(Settings settings, IModelDoc2 model, IModelView view, double[] modelCenter, double diagonal)
        {
            switch (settings.Fallback)
            {
                case PivotFallback.WorldOrigin:
                    return new double[] { 0, 0, 0 };
                case PivotFallback.ViewTarget:
                    // The world point at the exact center of the viewport — middle-mouse style; keeps
                    // the screen center fixed regardless of pan/zoom.
                    try {
                        // Use the very same surface-picking logic as BTN4, but only
                        // nearby rays too, ignoring user selections. Empty space uses
                        // the exact screen center at the model center's depth.
                        var hit=FocusPoint(model,view,settings,false,false);
                        if(ValidPoint(hit)) return hit;
                        var controller=new SwCameraController((IMathUtility)_sw.GetMathUtility());
                        controller.BeginGesture(view, modelCenter, diagonal);
                        return controller.ViewTarget;
                    } catch { return modelCenter; }
                case PivotFallback.ModelCenter:
                default:
                    // Center of mass tracks the actual material, so it stays inside the part and
                    // orbits it in place. The bounding-box center can land in empty space (L-shapes,
                    // stray geometry). Fall back to it only if mass properties are unavailable.
                    if(!Equals(_centerDoc,model)||_modelCenter==null) {
                        var center=CenterOfMass(model);
                        _modelCenter=ValidPoint(center)?center:modelCenter;
                        _centerDoc=model;
                    }
                    return _modelCenter;
            }
        }

        private static double[] CenterOfMass(IModelDoc2 model)
        {
            try
            {
                int status = 0;
                // Returns [0..2] = center of mass in the model coordinate frame (same frame as the
                // view transform), then volume/area/mass/inertia.
                var mp = model.GetMassProperties2(ref status) as double[];
                if (mp != null && mp.Length >= 3 && !(mp[0] == 0 && mp[1] == 0 && mp[2] == 0))
                    return new[] { mp[0], mp[1], mp[2] };
            }
            catch { }
            return null;
        }

        /// <summary>
        /// The world-space point projecting to the exact center of the viewport. From the ortho
        /// mapping <c>p_screen = T + s·(vr·p)</c> with the screen origin at the viewport center,
        /// screen center is <c>p_screen = 0</c>, so <c>vr·p = -T/s</c> and <c>p = vrᵀ·(-T/s)</c>,
        /// where <c>vr</c> is the model→view rotation under the active Orientation3 convention.
        /// </summary>
        internal static double[] ViewCenter(IModelView view)
        {
            try
            {
                double[] ori = (double[])view.Orientation3.ArrayData;
                double s = view.Scale2;
                if (s <= 1e-9) return null;
                double[] T = (double[])view.Translation3.ArrayData;

                double[] vr = ViewConvention.ViewRot(ori, ViewConvention.Read());
                double[] vt = Rot.Transpose(vr);
                double vx = -T[0] / s, vy = -T[1] / s, vz = -T[2] / s;
                return new[]
                {
                    vt[0] * vx + vt[1] * vy + vt[2] * vz,
                    vt[3] * vx + vt[4] * vy + vt[5] * vz,
                    vt[6] * vx + vt[7] * vy + vt[8] * vz,
                };
            }
            catch { return null; }
        }

        // A selected face wins; otherwise cast a central ray and small concentric
        // rings, front to back. Preserve the user's selection list during picking.
        public double[] FocusPoint(IModelDoc2 model,IModelView view,Settings settings,bool preferSelected=true,bool centerOnly=false)
        {
            if(model==null||view==null||model.GetType()==(int)swDocumentTypes_e.swDocDRAWING) return null;
            var sel=(ISelectionMgr)model.SelectionManager;
            if(sel==null) return null;
            if(preferSelected && sel.GetSelectedObjectCount2(-1)==1 &&
                sel.GetSelectedObjectType3(1,-1)==(int)swSelectType_e.swSelFACES) {
                var selected=sel.GetSelectionPoint2(1,-1) as double[];
                if(ValidPoint(selected)) return selected;
            }
            var b=ModelBox(model);
            if(b==null||b.Length<6) return null;
            var center=BoxCenter(b);
            double diag=BoxDiagonal(b);
            var controller=new SwCameraController((IMathUtility)_sw.GetMathUtility());
            var pose=controller.BeginGesture(view,center,diag);
            var cam=Rot.FromRotationVector(Vec3.FromArray(pose.R));
            var right=Rot.Column(cam,0); var up=Rot.Column(cam,1); var back=Rot.Column(cam,2);
            var target=Vec3.FromArray(controller.ViewTarget);
            // Put ray origin in front of every point in the model's bounding box.
            double depth=(Vec3.FromArray(center)-target).Dot(back)+diag+pose.OrthoExtent;
            Vec3 start=target+back*depth, dir=back*(-1);
            sel.SuspendSelectionList();
            try {
                foreach(double ring in centerOnly?new[]{0.0}:new[]{0.0,0.035,0.08,0.16,0.27}) {
                    int samples=ring==0?1:8;
                    double[] best=null;
                    double bestDepth=double.PositiveInfinity;
                    for(int i=0;i<samples;i++) {
                        double a=2*Math.PI*i/samples;
                        Vec3 ray=start+right*(ring*pose.OrthoExtent*Math.Cos(a))+up*(ring*pose.OrthoExtent*Math.Sin(a));
                        if(!model.Extension.SelectByRay(ray.X,ray.Y,ray.Z,dir.X,dir.Y,dir.Z,0.0,(int)swSelectType_e.swSelFACES,false,0,0)) continue;
                        var point=sel.GetSelectionPoint2(1,-1) as double[];
                        if(!ValidPoint(point)) continue;
                        Vec3 rel=Vec3.FromArray(point)-ray;
                        // Reject a bogus selection point outside the model or away from the ray.
                        double off=Math.Sqrt(Math.Pow(rel.Dot(right),2)+Math.Pow(rel.Dot(up),2));
                        if(off>0.015*pose.OrthoExtent) continue;
                        double eps=Math.Max(diag*0.01,1e-6);
                        if(point[0]<b[0]-eps||point[1]<b[1]-eps||point[2]<b[2]-eps||
                           point[0]>b[3]+eps||point[1]>b[4]+eps||point[2]>b[5]+eps) continue;
                        double hitDepth=rel.Dot(dir);
                        if(hitDepth>=0 && hitDepth<bestDepth) { bestDepth=hitDepth; best=point; }
                    }
                    if(best!=null) return best;
                }
            } finally { sel.ResumeSelectionList2(false); }
            return null;
        }
        private static bool ValidPoint(double[] p) => p!=null && p.Length>=3 &&
            Array.TrueForAll(p,x=>!double.IsNaN(x)&&!double.IsInfinity(x));

        // ---- Bounding boxes ------------------------------------------------

        internal double[] ModelBox(IModelDoc2 model)
        {
            try
            {
                double[] box;
                // Box lives on the doc-type interface (there is no IModelDocExtension.GetBox).
                switch ((swDocumentTypes_e)model.GetType())
                {
                    case swDocumentTypes_e.swDocPART:
                        box=((IPartDoc)model).GetPartBox(true) as double[]; break;
                    case swDocumentTypes_e.swDocASSEMBLY:
                        box=((IAssemblyDoc)model).GetBox(0) as double[]; break;
                    default:
                        return null;
                }
                return box!=null && box.Length>=6 && Array.TrueForAll(box,x=>!double.IsNaN(x)&&!double.IsInfinity(x)) &&
                    box[0]<=box[3] && box[1]<=box[4] && box[2]<=box[5] ? box : null;
            }
            catch { return null; }
        }

        private static double[] BoxCenter(double[] b) =>
            new[] { (b[0] + b[3]) / 2, (b[1] + b[4]) / 2, (b[2] + b[5]) / 2 };

        private static double BoxDiagonal(double[] b)
        {
            double dx = b[3] - b[0], dy = b[4] - b[1], dz = b[5] - b[2];
            double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            return d > 1e-9 ? d : 1.0;
        }
    }
}
