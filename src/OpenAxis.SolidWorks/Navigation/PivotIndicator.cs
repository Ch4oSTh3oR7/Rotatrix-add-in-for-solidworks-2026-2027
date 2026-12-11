using System;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>
    /// Draws the orbit-pivot indicator (BEHAVIOR §8): a camera-facing green disc of roughly
    /// constant apparent size with a black outline, solid in front of geometry and faint where
    /// occluded. It renders inside SOLIDWORKS' OpenGL context during the model view's buffer-swap
    /// notification — at which point the model view/projection matrices are already set to the
    /// document coordinate frame, so we can emit vertices at the pivot's world coordinates.
    ///
    /// Immediate-mode GL via opengl32 P/Invoke keeps this dependency-free. If any GL call throws
    /// (e.g. no legacy context on a given build), the indicator disables itself and navigation is
    /// otherwise unaffected.
    /// </summary>
    internal sealed class PivotIndicator
    {
        private ModelView _mv;                 // strong ref so the COM event sink isn't collected
        private IModelView _view;
        private IModelDoc2 _model;
        private double[] _pivot;
        private bool _visible;
        private bool _glDisabled;

        private const double ApparentRadiusPx = 8.0;
        private const int Segments = 28;

        public void Show(IModelView view, IModelDoc2 model, double[] pivot)
        {
            _pivot = pivot;
            _view = view;
            _model = model;
            if (_mv == null && view is ModelView mv)
            {
                _mv = mv;
                try { _mv.BufferSwapNotify += OnBufferSwap; } catch { _mv = null; }
            }
            _visible = true;
            Redraw();
        }

        public void UpdatePivot(double[] pivot)
        {
            _pivot = pivot;
            if (_visible) Redraw();
        }

        public void Hide()
        {
            _visible = false;
            if (_mv != null)
            {
                try { _mv.BufferSwapNotify -= OnBufferSwap; } catch { }
                _mv = null;
            }
            Redraw();
            _view = null;
            _model = null;
        }

        private void Redraw()
        {
            try { _model?.GraphicsRedraw2(); } catch { }
        }

        private int OnBufferSwap()
        {
            if (!_visible || _glDisabled || _pivot == null || _view == null) return 0;
            try { Draw(); }
            catch { _glDisabled = true; }
            return 0;
        }

        private void Draw()
        {
            // Camera basis = rows of the model→view rotation (world-space screen axes). Must use the
            // same Orientation3 convention as the orbit apply, or the disc faces the wrong way and
            // renders as a huge tilted plane instead of a small camera-facing dot.
            double[] ori = (double[])_view.Orientation3.ArrayData;
            double s = _view.Scale2;
            if (s <= 1e-9) return;

            double[] vr = ViewConvention.ViewRot(ori, ViewConvention.Read());
            Vec3 right = new Vec3(vr[0], vr[1], vr[2]).Normalized();
            Vec3 up = new Vec3(vr[3], vr[4], vr[5]).Normalized();
            Vec3 c = Vec3.FromArray(_pivot);

            double r = ApparentRadiusPx / s;       // world radius for ~constant apparent size
            double rInner = r * 0.60;              // outline annulus ~40% of radius

            glPushAttrib(GL_ALL_ATTRIB_BITS);
            try
            {
                glDisable(GL_LIGHTING);
                glDisable(GL_TEXTURE_2D);
                glEnable(GL_BLEND);
                glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);

                // Behind geometry: faint show-through (depth test on, but reversed pass drawn first
                // with low opacity and depth test disabled so it always shows dimly).
                glDisable(GL_DEPTH_TEST);
                DrawDisc(c, right, up, r, rInner, 0.20);

                // In front: solid where visible.
                glEnable(GL_DEPTH_TEST);
                DrawDisc(c, right, up, r, rInner, 1.00);
            }
            finally
            {
                glPopAttrib();
            }
        }

        private void DrawDisc(Vec3 c, Vec3 right, Vec3 up, double r, double rInner, double alpha)
        {
            // Black outline ring.
            glColor4d(0, 0, 0, alpha);
            Ring(c, right, up, r);

            // Green filled disc.
            glColor4d(0, 1, 0, alpha);
            glBegin(GL_TRIANGLE_FAN);
            glVertex3d(c.X, c.Y, c.Z);
            for (int i = 0; i <= Segments; i++)
            {
                double a = 2 * Math.PI * i / Segments;
                Vec3 p = c + right * (rInner * Math.Cos(a)) + up * (rInner * Math.Sin(a));
                glVertex3d(p.X, p.Y, p.Z);
            }
            glEnd();
        }

        private void Ring(Vec3 c, Vec3 right, Vec3 up, double r)
        {
            glBegin(GL_TRIANGLE_STRIP);
            double inner = r * 0.78;
            for (int i = 0; i <= Segments; i++)
            {
                double a = 2 * Math.PI * i / Segments;
                double ca = Math.Cos(a), sa = Math.Sin(a);
                Vec3 o = c + right * (r * ca) + up * (r * sa);
                Vec3 n = c + right * (inner * ca) + up * (inner * sa);
                glVertex3d(o.X, o.Y, o.Z);
                glVertex3d(n.X, n.Y, n.Z);
            }
            glEnd();
        }

        // ---- opengl32 immediate mode --------------------------------------

        private const uint GL_TRIANGLE_FAN = 0x0006;
        private const uint GL_TRIANGLE_STRIP = 0x0005;
        private const uint GL_LIGHTING = 0x0B50;
        private const uint GL_TEXTURE_2D = 0x0DE1;
        private const uint GL_DEPTH_TEST = 0x0B71;
        private const uint GL_BLEND = 0x0BE2;
        private const uint GL_SRC_ALPHA = 0x0302;
        private const uint GL_ONE_MINUS_SRC_ALPHA = 0x0303;
        private const uint GL_ALL_ATTRIB_BITS = 0x000FFFFF;

        [DllImport("opengl32.dll")] private static extern void glBegin(uint mode);
        [DllImport("opengl32.dll")] private static extern void glEnd();
        [DllImport("opengl32.dll")] private static extern void glVertex3d(double x, double y, double z);
        [DllImport("opengl32.dll")] private static extern void glColor4d(double r, double g, double b, double a);
        [DllImport("opengl32.dll")] private static extern void glEnable(uint cap);
        [DllImport("opengl32.dll")] private static extern void glDisable(uint cap);
        [DllImport("opengl32.dll")] private static extern void glBlendFunc(uint sfactor, uint dfactor);
        [DllImport("opengl32.dll")] private static extern void glPushAttrib(uint mask);
        [DllImport("opengl32.dll")] private static extern void glPopAttrib();
    }
}
