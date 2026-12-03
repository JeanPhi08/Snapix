using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Windows.Forms;
using Snapix.Native;

namespace Snapix.Capture
{
    public static class ScreenCapture
    {
        /// <summary>Bounds of all monitors, in physical pixels.</summary>
        public static Rectangle VirtualScreen => SystemInformation.VirtualScreen;

        public static Bitmap CaptureRectangle(Rectangle r)
        {
            var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }

        public static Bitmap CaptureVirtualScreen() => CaptureRectangle(VirtualScreen);

        public static Rectangle CursorMonitorBounds()
        {
            NativeMethods.GetCursorPos(out var pt);
            return Screen.FromPoint(new Point(pt.X, pt.Y)).Bounds;
        }

        /// <summary>
        /// Visible top-level windows in z-order (top first), in physical screen coordinates,
        /// followed by the monitors so that hovering the desktop selects a whole screen.
        /// </summary>
        public static List<Rectangle> GetWindowRectangles()
        {
            var result = new List<Rectangle>();
            uint ownPid = (uint)Environment.ProcessId;
            var sb = new StringBuilder(256);

            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return true;
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == ownPid) return true;

                if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                long ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                if ((ex & NativeMethods.WS_EX_TRANSPARENT) != 0) return true;

                sb.Clear();
                NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
                var cls = sb.ToString();
                if (cls is "Progman" or "WorkerW") return true;

                NativeMethods.RECT r;
                if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out r, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.RECT>()) != 0)
                    NativeMethods.GetWindowRect(hwnd, out r);
                if (r.Width < 8 || r.Height < 8) return true;

                result.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);

            foreach (var s in Screen.AllScreens) result.Add(s.Bounds);
            return result;
        }
    }
}
