using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace OpenAxis.SolidWorks.Navigation
{
    // Transparent, click-through, non-activating screen overlay. No model geometry,
    // selection, document state, or OpenGL context is modified to display the X.
    internal sealed class FocusMarker : IDisposable
    {
        private readonly IMathUtility _math;
        private readonly Action<string> _log;
        private readonly Settings _settings;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _idle=new Stopwatch();
        private bool _orbitMarker;
        
        private MarkerForm _form;
        private IModelView _view;
        private double[] _point;
        private bool _disposed;
        public FocusMarker(IMathUtility math,Action<string> log,Settings settings)
        {
            _math=math; _log=log; _settings=settings;
            _timer=new System.Windows.Forms.Timer{Interval=100};
            _timer.Tick+=(s,e)=> {
                if(_idle.ElapsedMilliseconds>=(_orbitMarker?Math.Max(_settings.OrbitMarkerMs,_settings.OrbitRefocusMs):_settings.ManualMarkerMs)) Hide();
            };
        }
        public void ShowFor(IModelView view,double[] point,bool duringOrbit=false)
        {
            if(_disposed) return;
            Hide();
            _view=view; _point=(double[])point.Clone();
            _orbitMarker=duringOrbit; _idle.Restart();
            Refresh();
            if(_view!=null) _timer.Start();
        }
        // No projection, repositioning or painting during rotation; the camera
        // preserves the marker's screen coordinates. Keep only the timeout alive.
        public void KeepOrbitAlive()
        {
            if(_orbitMarker && _view!=null && !_disposed) _idle.Restart();
        }
        private void Refresh()
        {
            if(_disposed||_view==null) { Hide(); return; }
            try {
                var world=(IMathPoint)_math.CreatePoint(_point);
                var screen=(IMathPoint)world.MultiplyTransform(_view.Transform);
                var p=(double[])screen.ArrayData;
                if(!NativeViewport.TryScreenPoint(_view,p[0],p[1],out Point center)) {
                    _form?.Hide(); return;
                }
                if(_form==null) _form=new MarkerForm();
                _form.Location=new Point(center.X-_form.Width/2,center.Y-_form.Height/2);
                if(!_form.Visible) _form.Show();
            } catch(Exception ex) { _log?.Invoke("Focus marker: "+ex.Message); Hide(); }
        }
        public void Hide()
        {
            if(_disposed) return;
            _timer.Stop(); _idle.Stop(); _orbitMarker=false; _view=null; _point=null; _form?.Hide();
        }
        public void Dispose()
        {
            if(_disposed) return;
            Hide(); _disposed=true; _timer.Dispose(); _form?.Dispose();
        }
        private sealed class MarkerForm : Form
        {
            public MarkerForm()
            {
                FormBorderStyle=FormBorderStyle.None;
                StartPosition=FormStartPosition.Manual;
                ShowInTaskbar=false;
                TopMost=true;
                AutoScaleMode=AutoScaleMode.None;
                BackColor=Color.Magenta;
                TransparencyKey=Color.Magenta;
                ClientSize=new Size(32,32);
                DoubleBuffered=true;
            }
            protected override bool ShowWithoutActivation=>true;
            protected override CreateParams CreateParams {
                get { var cp=base.CreateParams; cp.ExStyle|=0x08000000|0x20|0x80; return cp; }
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using(var outline=new Pen(Color.Black,6))
                using(var mark=new Pen(Color.Yellow,3)) {
                    foreach(var pen in new[]{outline,mark}) {
                        e.Graphics.DrawLine(pen,6,6,26,26);
                        e.Graphics.DrawLine(pen,6,26,26,6);
                    }
                }
            }
        }
    }
}
