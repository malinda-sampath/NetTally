using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NetTally
{
    /// <summary>Draws the tray icon at runtime (down arrow + up arrow), so the repo needs no binary assets.</summary>
    internal static class AppIcon
    {
        public static Icon Create()
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (GraphicsPath background = RoundedRect(new RectangleF(1, 1, 30, 30), 7))
                using (Brush fill = new SolidBrush(Color.FromArgb(28, 36, 48)))
                {
                    g.FillPath(fill, background);
                }

                using (Brush down = new SolidBrush(Color.FromArgb(56, 189, 248)))
                {
                    g.FillRectangle(down, 8, 5, 5, 13);
                    g.FillPolygon(down, new[] { new PointF(4, 16), new PointF(17, 16), new PointF(10.5f, 26) });
                }
                using (Brush up = new SolidBrush(Color.FromArgb(251, 191, 36)))
                {
                    g.FillRectangle(up, 19, 14, 5, 13);
                    g.FillPolygon(up, new[] { new PointF(15, 16), new PointF(28, 16), new PointF(21.5f, 6) });
                }

                IntPtr handle = bitmap.GetHicon();
                try
                {
                    // Clone so the icon owns its own copy and the GDI handle can be released.
                    using (Icon temp = Icon.FromHandle(handle)) return (Icon)temp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
    }
}
