using System;
using System.Diagnostics;

namespace OpenAxis.SolidWorks.Navigation
{
    // Pan is unattenuated. Short-lived memory of roll magnitude protects direction
    // reversals: when the pan vector crosses zero, a transient twist cannot win.
    // The memory is scalar speed, not a directional average, so diagonal changes
    // never average/cancel the actual XY movement.
    internal sealed class ZoomIntentFilter
    {
        internal enum Intent { Pan, Zoom, None }
        private long _last;
        private bool _zoom;
        private double _twistTime, _releaseTime, _rollTime, _recentPan;
        private int _twistSign;
        public void Reset() {
            _last=Stopwatch.GetTimestamp(); _zoom=false;
            _twistTime=_releaseTime=_rollTime=_recentPan=0; _twistSign=0;
        }
        public Intent Choose(double logZoom,double panFraction,Settings s)
        {
            long now=Stopwatch.GetTimestamp();
            double elapsed=(now-_last)/(double)Stopwatch.Frequency;
            if(elapsed*1000>s.InputIdleResetMs) Reset();
            _last=now;
            return Step(logZoom,panFraction,Math.Max(0.005,Math.Min(0.1,elapsed)),s);
        }
        internal Intent Step(double logZoom,double panFraction,double dt,Settings s)
        {
            double z=Math.Abs(logZoom)/dt, p=Math.Abs(panFraction)/dt;
            double entry=0.16*s.ZoomDeadzone, release=0.035*s.ZoomDeadzone;
            // Decay recent roll magnitude over a configurable short interval.
            // Never use this value to scale or smooth the applied pan delta.
            _recentPan=s.PanMemoryMs<=0?p:Math.Max(p,_recentPan*Math.Exp(-1000*dt/s.PanMemoryMs));
            if(_zoom) {
                bool rollTakeover=p>=0.045 && p>=s.PanDominance*z && z<entry;
                _rollTime=rollTakeover?_rollTime+dt:0;
                _releaseTime=z<release?_releaseTime+dt:0;
                if((rollTakeover && _rollTime*1000>=s.PanTakeoverMs) ||
                   (z<release && _releaseTime*1000>=s.ZoomReleaseMs)) {
                    _zoom=false; _releaseTime=_twistTime=_rollTime=0; _twistSign=0;
                } else return z>=release && !rollTakeover?Intent.Zoom:Intent.None;
            }
            int sign=Math.Sign(logZoom);
            // Require twist to beat both present and recent roll magnitude, not
            // merely the one low-magnitude sample when the user reverses direction.
            if(z>=entry && z>=s.ZoomDominance*_recentPan) {
                if(sign!=_twistSign) { _twistTime=0; _twistSign=sign; }
                _twistTime+=dt;
                if(_twistTime*1000>=s.ZoomEngageMs) {
                    _zoom=true; _releaseTime=_rollTime=0; return Intent.Zoom;
                }
                return Intent.None;
            }
            _twistTime=0; _twistSign=0;
            return Intent.Pan;
        }
    }
}
