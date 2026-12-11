using System;
using SolidWorks.Interop.sldworks;

namespace OpenAxis.SolidWorks.Navigation
{
    // Use SOLIDWORKS' complete model-to-screen transform to measure projection.
    // Scale2 is a relative scale factor, not necessarily pixels/metre.
    internal sealed class SwCameraController
    {
        private readonly IMathUtility _math;
        private readonly Action<string> _log;
        private IModelView _view;
        private Vec3 _anchor, _target;
        private double _height, _width, _initialScale, _initialExtent;
        private double[] _lastWrittenOri;
        private int _conv;
        private bool _firstFrame;
        private string _lastMode;
        private Vec3 _previousEye;
        private double[] _previousServerVr;
        private double _previousExtent, _lastNativeScale;
        private Vec3? _serverPivot;
        private readonly ZoomIntentFilter _zoomIntent = new ZoomIntentFilter();
        private long _lastOrbitTick, _lastDrawingZoomTick;
        private bool _orbitSegment, _lastDrawingPanOnly;
        private Vec3? _orbitScreenPoint;
        private bool _fastProjection, _panCalibrated;
        private Vec3 _panX, _panY;
        private double _panStep, _panPpm;
        public double[] Anchor => _anchor.ToArray();
        public bool LastFrameOrbit { get; private set; }
        public SwCameraController(IMathUtility math, Action<string> log = null) { _math=math; _log=log; }
        public struct Pose { public double[] T,R; public double OrthoExtent; }
        private static bool Finite(double x) => !double.IsNaN(x)&&!double.IsInfinity(x);
        private static double Norm2(double x,double y) => Math.Sqrt(x*x+y*y);
        public double[] ViewTarget => _target.ToArray();

        // SOLIDWORKS documents Transform as model -> pixel coordinates, Y down.
        private Vec3 NativeProject(Vec3 p)
        {
            var pt=(IMathPoint)_math.CreatePoint(p.ToArray());
            var projected=(IMathPoint)pt.MultiplyTransform(_view.Transform);
            return Vec3.FromArray((double[])projected.ArrayData);
        }
        // MathTransform stores row-vector rotation, then translation, then scale.
        // Validate this shortcut against native MultiplyTransform at gesture start.
        private static Vec3 ProjectArray(double[] a, Vec3 p) => new Vec3(
            a[12]*(p.X*a[0]+p.Y*a[3]+p.Z*a[6])+a[9],
            a[12]*(p.X*a[1]+p.Y*a[4]+p.Z*a[7])+a[10],
            a[12]*(p.X*a[2]+p.Y*a[5]+p.Z*a[8])+a[11]);
        private double[] ScreenTransform() => (double[])_view.Transform.ArrayData;
        private Vec3 Project(Vec3 p) => _fastProjection ? ProjectArray(ScreenTransform(),p) : NativeProject(p);
        private void ValidateProjection()
        {
            _fastProjection=false;
            try {
                double[] a=ScreenTransform();
                foreach(var p in new[]{_anchor,_anchor+new Vec3(1,0,0),_anchor+new Vec3(0,1,0),_anchor+new Vec3(0,0,1)}) {
                    double error=(ProjectArray(a,p)-NativeProject(p)).Length;
                    if(!Finite(error)||error>1e-5) return;
                }
                _fastProjection=true;
            } catch { }
        }
        private void Measure(out double[] vr,out double pxPerMeter)
        {
            // Derive two screen Jacobian rows using finite differences in world space.
            Vec3 right, up;
            if(_fastProjection) {
                var a=ScreenTransform();
                right=new Vec3(a[0],a[3],a[6])*a[12];
                up=new Vec3(-a[1],-a[4],-a[7])*a[12];
            } else {
                Vec3 o=Project(_anchor);
                Vec3 x=Project(_anchor+new Vec3(1,0,0))-o;
                Vec3 y=Project(_anchor+new Vec3(0,1,0))-o;
                Vec3 z=Project(_anchor+new Vec3(0,0,1))-o;
                right=new Vec3(x.X,y.X,z.X);
                up=new Vec3(-x.Y,-y.Y,-z.Y);
            }
            pxPerMeter=up.Length;
            if(!Finite(pxPerMeter)||pxPerMeter<1e-8||!Finite(right.Length)||right.Length<1e-8)
                throw new InvalidOperationException("Invalid model-to-screen scale.");
            if(Math.Abs(right.Length/pxPerMeter-1)>0.05)
                throw new InvalidOperationException("Nonuniform or unsupported viewport projection.");
            right=right.Normalized(); up=(up-right*up.Dot(right)).Normalized();
            var back=right.Cross(up).Normalized();
            vr=new[]{right.X,right.Y,right.Z,up.X,up.Y,up.Z,back.X,back.Y,back.Z};
        }
        private static double Difference(double[] a,double[] b)
        {
            double e=0; for(int i=0;i<9;i++) e+=Math.Abs(a[i]-b[i]); return e;
        }
        private int DetectConvention(double[] ori,double[] expected)
        {
            int best=ViewConvention.Read(); double error=Difference(ViewConvention.ViewRot(ori,best),expected);
            for(int i=0;i<8;i++) {
                double d=Difference(ViewConvention.ViewRot(ori,i),expected);
                if(d+1e-6<error) { best=i; error=d; }
            }
            if(error>0.1) throw new InvalidOperationException("Could not match Orientation3 to the actual screen transform; error="+error);
            return best;
        }
        public Pose BeginGesture(IModelView view,double[] pivot,double standoff)
        {
            _view=view;
            _anchor=Vec3.FromArray(pivot??new double[]{0,0,0});
            _height=NativeViewport.HeightPx(view);
            var aspect=NativeViewport.Aspect(view);
            if(!aspect.HasValue) throw new InvalidOperationException("Viewport dimensions unavailable.");
            _width=_height*aspect.Value;
            _initialScale=view.Scale2;
            if(!Finite(_initialScale)||_initialScale<=0) throw new InvalidOperationException("Invalid Scale2.");
            _panCalibrated=false;
            _serverPivot=null;
            _zoomIntent.Reset();
            _orbitSegment=false; _lastOrbitTick=0; _lastDrawingZoomTick=0; _lastDrawingPanOnly=false; _orbitScreenPoint=null;
            ValidateProjection();
            Measure(out var vr,out double ppm);
            _lastWrittenOri=ReadOrientation();
            _conv=DetectConvention(_lastWrittenOri,vr);
            _initialExtent=_height/ppm;
            Vec3 p=Project(_anchor);
            Vec3 right=new Vec3(vr[0],vr[1],vr[2]), up=new Vec3(vr[3],vr[4],vr[5]), back=new Vec3(vr[6],vr[7],vr[8]);
            // Center of the viewport on the plane passing through the model anchor.
            _target=_anchor+right*((_width/2-p.X)/ppm)+up*((p.Y-_height/2)/ppm);
            double distance=Math.Max(Math.Max(standoff,_initialExtent),1e-6);
            Vec3 eye=_target+back*distance;
            _previousEye=eye;
            _previousServerVr=vr;
            _previousExtent=_initialExtent;
            _lastNativeScale=_initialScale;
            _firstFrame=true;
            _lastMode=null;
            _log?.Invoke($"Camera capture: fast_projection={_fastProjection}, convention={_conv}, scale2={_initialScale:G6}, px/m={ppm:G6}, extent={_initialExtent:G6}, anchor=({_anchor.X:G5},{_anchor.Y:G5},{_anchor.Z:G5})");
            return new Pose{T=eye.ToArray(),R=Rot.ToRotationVector(Rot.Transpose(vr)).ToArray(),OrthoExtent=_initialExtent};
        }

        // Apply the incremental change between server snapshots to the current native
        // view. This preserves manual scroll-wheel zoom, even during a ball gesture.
        public void UpdateServerPivot(double[] point) { _serverPivot=Vec3.FromArray(point); }
        public bool ApplyServerPose(double[] t,double[] r,double? orthoExtent,bool drawing,
            double rotationGain,double panGain,double zoomGain,Settings settings,
            bool drawingPanOnly,Func<double,double,bool> moveSelection=null,Func<double[]> refreshOrbit=null,Func<double[]> drawingZoomAnchor=null)
        {
            if(_view==null||t==null||r==null||!orthoExtent.HasValue) return false;
            double extent=orthoExtent.Value;
            if(!Finite(extent)||extent<=0) throw new InvalidOperationException("Invalid zoom extent.");
            double[] serverVr=Rot.Transpose(Rot.FromRotationVector(Vec3.FromArray(r)));
            Vec3 eye=Vec3.FromArray(t);
            var rotationDelta=Rot.ToRotationVector(Rot.Mul(serverVr,Rot.Transpose(_previousServerVr)));
            double angle=rotationDelta.Length;
            bool orbit=!drawing && angle>1e-6;
            LastFrameOrbit=orbit;
            double zoomLog=Math.Log(_previousExtent)-Math.Log(extent);
            bool rawZoom=Math.Abs(zoomLog)>1e-6;
            Vec3 delta=Rot.Mul(serverVr,eye-_previousEye);
            // Remove the server's pivot-zoom translation from the pan component.
            // A pure orthographic pivot zoom leaves the pivot's normalized screen
            // coordinates unchanged. Remaining translation is genuine pan input.
            if(rawZoom && !orbit) {
                Vec3 toward=Rot.Mul(serverVr,(_serverPivot??_target)-_previousEye);
                delta=delta-toward*(1.0-extent/_previousExtent);
            }
            // Normalize the SERVER translation to viewport fractions before mapping
            // to the NATIVE view. Rejected twist still changes server extent, so using
            // raw metres would progressively slow or accelerate pan in a long gesture.
            double panU=delta.X/extent, panV=delta.Y/extent;
            double panDistance=Norm2(panU,panV);
            if(orbit || drawingPanOnly!=_lastDrawingPanOnly) _zoomIntent.Reset();
            _lastDrawingPanOnly=drawingPanOnly;
            var intent=orbit?ZoomIntentFilter.Intent.None:drawingPanOnly?ZoomIntentFilter.Intent.Pan:
                _zoomIntent.Choose(zoomLog,panDistance,settings);
            bool pan=intent==ZoomIntentFilter.Intent.Pan && panDistance>1e-9;
            bool zoom=intent==ZoomIntentFilter.Intent.Zoom && rawZoom;
            if(drawing && (pan||drawingPanOnly)) _lastDrawingZoomTick=0;
            // Host gestures can last minutes, containing many separate orbit/pan
            // segments. Auto-focus at the first actual orbit after a pause or pan.
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(orbit) {
                bool newSegment=!_orbitSegment || (now-_lastOrbitTick)*1000.0/System.Diagnostics.Stopwatch.Frequency>settings.OrbitRefocusMs;
                _lastOrbitTick=now; _orbitSegment=true;
                if(newSegment) _orbitScreenPoint=null;
                if(newSegment && refreshOrbit!=null) {
                    var point=refreshOrbit();
                    if(point!=null && point.Length==3 && Array.TrueForAll(point,Finite)) {
                        _anchor=Vec3.FromArray(point);
                        _orbitScreenPoint=Project(_anchor);
                        _log?.Invoke($"Auto orbit pivot: ({_anchor.X:G6},{_anchor.Y:G6},{_anchor.Z:G6})");
                    }
                }
                _lastOrbitTick=System.Diagnostics.Stopwatch.GetTimestamp();
            } else if((pan && panDistance>0.0001)||zoom) _orbitSegment=false;
            _previousEye=eye; _previousServerVr=serverVr; _previousExtent=extent;
            double oldScale=_view.Scale2;
            if(!Finite(oldScale)||oldScale<=0) throw new InvalidOperationException("Invalid native zoom.");
            if(Math.Abs(Math.Log(oldScale/_lastNativeScale))>0.001) {
                _log?.Invoke("Native wheel/external zoom preserved: scale="+oldScale.ToString("G6"));
                _lastNativeScale=oldScale;
                _panCalibrated=false;
                _orbitScreenPoint=null;
            }
            // A selected drawing object owns the entire frame, not just its pan component.
            if(drawingPanOnly && moveSelection!=null && (panDistance>1e-9||rawZoom)) {
                // Use the live sheet scale; selection drag is independent of the
                // server's virtual zoom and does not go through the intent latch.
                Measure(out var sheetVr,out double sheetPpm);
                double nativeExtent=_height/sheetPpm;
                if(moveSelection(-panU*nativeExtent,-panV*nativeExtent)) {
                    if(_lastMode!="drawing selection") { _log?.Invoke("Camera mode: drawing selection"); _lastMode="drawing selection"; }
                    return pan;
                }
            }
            if(!orbit&&!zoom&&!pan) return false; // no COM writes or redraw on idle poses
            string mode=orbit?"orbit":zoom&&pan?"pan+zoom":zoom?"zoom":"pan";
            if(mode!=_lastMode) { _log?.Invoke("Camera mode: "+mode); _lastMode=mode; }
            Measure(out var liveVr,out double livePpm);
            if(drawing && zoom) {
                bool newZoom=_lastDrawingZoomTick==0 ||
                    (now-_lastDrawingZoomTick)*1000.0/System.Diagnostics.Stopwatch.Frequency>settings.DrawingZoomRefocusMs;
                if(newZoom) {
                    var selected=drawingZoomAnchor?.Invoke();
                    if(selected!=null && selected.Length==3 && Array.TrueForAll(selected,Finite)) {
                        _anchor=Vec3.FromArray(selected);
                        _log?.Invoke("Drawing zoom anchor: selection");
                    } else {
                        // Invert the live model-to-screen projection at the viewport
                        // center, NOT the sheet origin in the lower-left corner.
                        Vec3 oldPoint=Project(_anchor);
                        Vec3 right=new Vec3(liveVr[0],liveVr[1],liveVr[2]);
                        Vec3 up=new Vec3(liveVr[3],liveVr[4],liveVr[5]);
                        double height=NativeViewport.HeightPx(_view);
                        double width=height*(NativeViewport.Aspect(_view)??(_width/_height));
                        _anchor=_anchor+right*((width/2-oldPoint.X)/livePpm)+up*((oldPoint.Y-height/2)/livePpm);
                        _log?.Invoke("Drawing zoom anchor: viewport center");
                    }
                }
                _lastDrawingZoomTick=now;
            } else if(drawing) _lastDrawingZoomTick=0;
            Vec3 initialPoint=Project(_anchor);
            var oldOri=ReadOrientation(); var oldTranslation=ReadTranslation();
            // Bound individual input spikes, including coalesced packets on heavy assemblies.
            // Use relative changes, so rejecting a spike never causes a catch-up snap.
            double maxAngle=0.10; // about 5.7 degrees in one rendered frame
            if(orbit) rotationDelta=rotationDelta*Math.Min(rotationGain,maxAngle/angle);
            var vr=orbit?Rot.Mul(Rot.FromRotationVector(rotationDelta),liveVr):liveVr;
            double zoomFactor=zoom?Math.Exp(Math.Max(-0.07,Math.Min(0.07,zoomLog*zoomGain))):1.0;
            double newScale=oldScale*zoomFactor;
            if(!Finite(newScale)||newScale<=1e-12||newScale>1e12) throw new InvalidOperationException("Unsafe native zoom.");
            double panX=pan?-panU*_height*panGain:0,panY=pan?panV*_height*panGain:0;
            double len=Norm2(panX,panY),limit=0.15*Math.Max(_width,_height);
            if(len>limit) { panX*=limit/len; panY*=limit/len; }
            var desiredAnchor=orbit && refreshOrbit!=null && _orbitScreenPoint.HasValue?_orbitScreenPoint.Value:initialPoint;
            double desiredX=desiredAnchor.X+panX,desiredY=desiredAnchor.Y+panY;
            if(!Finite(desiredX)||!Finite(desiredY)) throw new InvalidOperationException("Invalid camera projection.");
            bool restoreGraphics=false;
            try {
                // Do not display the temporary unanchored orientation or calibration samples.
                restoreGraphics=_view.EnableGraphicsUpdate;
                if(restoreGraphics) _view.EnableGraphicsUpdate=false;
                if(orbit) WriteOrientation(ViewConvention.OriFromView(vr,_conv));
                if(zoom) _view.Scale2=newScale;
                Measure(out var actualVr,out double actualPpm);
                if(orbit && Difference(actualVr,vr)>0.1) {
                    _conv=DetectConvention(ReadOrientation(),actualVr);
                    WriteOrientation(ViewConvention.OriFromView(vr,_conv));
                    Measure(out actualVr,out actualPpm);
                    if(Difference(actualVr,vr)>0.1) throw new InvalidOperationException("Orientation convention mismatch.");
                }
                Vec3 current=Project(_anchor);
                double dx=desiredX-current.X,dy=desiredY-current.Y;
                if(!Finite(dx)||!Finite(dy)) throw new InvalidOperationException("Nonfinite native displacement.");
                if(Norm2(dx,dy)>0.15) PanTo(desiredX,desiredY,actualPpm,_height/actualPpm);
                _lastWrittenOri=ReadOrientation();
                _lastNativeScale=_view.Scale2;
                if(_firstFrame) {
                    _firstFrame=false;
                    var final=Project(_anchor);
                    _log?.Invoke($"First pose: mode={mode}, delta_deg={angle*180/Math.PI:G5}, zoom_ratio={zoomFactor:G5}, correction_px=({dx:G5},{dy:G5}), residual_px=({desiredX-final.X:G5},{desiredY-final.Y:G5})");
                }
                return true;
            } catch {
                _panCalibrated=false;
                _log?.Invoke($"Pose details: mode={mode}, delta_deg={angle*180/Math.PI:G5}, zoom_log={zoomLog:G5}, anchor_px=({initialPoint.X:G6},{initialPoint.Y:G6}), desired_px=({desiredX:G6},{desiredY:G6})");
                try { WriteOrientation(oldOri); _view.Scale2=oldScale; WriteTranslation(oldTranslation); } catch { }
                throw;
            } finally {
                if(restoreGraphics) _view.EnableGraphicsUpdate=true;
            }
        }

        // Calibrate the view-relative pan Jacobian once, not every rendered frame.
        // Its live residual is always checked, and a stale calibration is retried once.
        private void CalibratePan(double ppm,double extent)
        {
            Vec3 basePoint=Project(_anchor);
            var baseTranslation=ReadTranslation();
            double step=Math.Max(1e-10,Math.Min(0.001,extent/500));
            Vec3 x,y;
            try {
                _view.TranslateBy(step,0);
                x=Project(_anchor)-basePoint;
                WriteTranslation(baseTranslation);
                _view.TranslateBy(0,step);
                y=Project(_anchor)-basePoint;
            } finally { WriteTranslation(baseTranslation); }
            double det=x.X*y.Y-x.Y*y.X;
            if(!Finite(det)||Math.Abs(det)<1e-10) throw new InvalidOperationException("Could not calibrate native pan.");
            _panX=x; _panY=y; _panStep=step; _panPpm=ppm; _panCalibrated=true;
        }
        private void PanTo(double desiredX,double desiredY,double ppm,double extent)
        {
            for(int attempt=0;attempt<2;attempt++) {
                if(!_panCalibrated) CalibratePan(ppm,extent);
                var baseTranslation=ReadTranslation();
                // Initial estimate scales the cached Jacobian by measured projection.
                double ratio=ppm/_panPpm;
                Vec3 x=_panX*ratio, y=_panY*ratio;
                double det=x.X*y.Y-x.Y*y.X;
                if(!Finite(det)||Math.Abs(det)<1e-10) throw new InvalidOperationException("Invalid pan calibration.");
                for(int i=0;i<2;i++) {
                    Vec3 p=Project(_anchor);
                    double dx=desiredX-p.X,dy=desiredY-p.Y;
                    double before=Norm2(dx,dy);
                    if(before<0.15) return;
                    double tx=_panStep*(dx*y.Y-dy*y.X)/det,ty=_panStep*(dy*x.X-dx*x.Y)/det;
                    if(!Finite(tx)||!Finite(ty)||Norm2(tx,ty)>Math.Max(1,extent*100)) break;
                    _view.TranslateBy(tx,ty);
                    Vec3 q=Project(_anchor);
                    double after=Norm2(desiredX-q.X,desiredY-q.Y);
                    if(after<0.15) return;
                    if(after>before+0.1) break;
                }
                Vec3 end=Project(_anchor);
                if(Norm2(desiredX-end.X,desiredY-end.Y)<=2) return;
                WriteTranslation(baseTranslation); _panCalibrated=false;
            }
            throw new InvalidOperationException("Pan residual exceeded two pixels after recalibration.");
        }
        public bool ViewChangedExternally()
        {
            if(_view==null||_lastWrittenOri==null) return false;
            return Difference(ReadOrientation(),_lastWrittenOri)>1e-2;
        }
        private double[] ReadOrientation() {
            var data=(double[])_view.Orientation3.ArrayData; var r=new double[9]; Array.Copy(data,r,9); return r;
        }
        private double[] ReadTranslation() {
            var data=(double[])_view.Translation3.ArrayData; return new[]{data[0],data[1],data[2]};
        }
        private void WriteOrientation(double[] r) {
            var data=new double[16]; Array.Copy(Rot.Orthonormalize(r),data,9); data[12]=1.0;
            _view.Orientation3=(MathTransform)_math.CreateTransform(data);
        }
        private void WriteTranslation(double[] t) {
            _view.Translation3=(MathVector)_math.CreateVector(t);
        }
    }
}
