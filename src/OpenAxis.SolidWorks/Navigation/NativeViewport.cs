using System;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>
    /// Reads the pixel size of a SOLIDWORKS model-view window. Needed to convert the view's
    /// <c>Scale2</c> (screen pixels per model unit) into an OpenAxis <c>ortho_extent</c>
    /// (model units spanning the viewport height).
    /// </summary>
    internal static class NativeViewport
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

        /// <summary>Returns the viewport client height in pixels, or a sane default if unavailable.</summary>
        public static int HeightPx(IModelView view, int fallback = 900)
        {
            try
            {
                IntPtr hwnd = GetHwnd(view);
                if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out RECT r))
                {
                    int h = r.Bottom - r.Top;
                    if (h > 0) return h;
                }
            }
            catch { }
            return fallback;
        }

        public static double? Aspect(IModelView view)
        {
            try {
                var hwnd = GetHwnd(view);
                if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out RECT r) &&
                    r.Right > r.Left && r.Bottom > r.Top)
                    return (double)(r.Right-r.Left)/(r.Bottom-r.Top);
            } catch { }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

        public static bool TryScreenPoint(IModelView view,double x,double y,out System.Drawing.Point result)
        {
            result=System.Drawing.Point.Empty;
            var hwnd=GetHwnd(view);
            if(hwnd==IntPtr.Zero||!IsWindowVisible(hwnd)||GetAncestor(hwnd,2)!=GetForegroundWindow()) return false;
            if(!GetClientRect(hwnd,out RECT r)||double.IsNaN(x)||double.IsNaN(y)||
                x<16||y<16||x>r.Right-16||y>r.Bottom-16) return false;
            var p=new POINT{X=(int)Math.Round(x),Y=(int)Math.Round(y)};
            if(!ClientToScreen(hwnd,ref p)) return false;
            result=new System.Drawing.Point(p.X,p.Y);
            return true;
        }

        private static IntPtr GetHwnd(IModelView view)
        {
            // 64-bit builds expose GetViewHWndx64 (long handle); older/32-bit use GetViewHWnd (int).
            try
            {
                long h64 = view.GetViewHWndx64();
                if (h64 != 0) return new IntPtr(h64);
            }
            catch { }
            try
            {
                int h32 = view.GetViewHWnd();
                if (h32 != 0) return new IntPtr(h32);
            }
            catch { }
            return IntPtr.Zero;
        }
    }
}
