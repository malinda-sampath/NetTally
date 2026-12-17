using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NetTally
{
    /// <summary>
    /// A scrolling live speed meter: the last minute of total download (blue) and upload (amber)
    /// speed, auto-scaled, with the current rates shown as text. Fed one sample per second by the
    /// Live view; it keeps no timer of its own.
    /// </summary>
    internal sealed class SpeedGraph : Panel
    {
        private const int Capacity = 60; // seconds of history

        private readonly long[] _down = new long[Capacity];
        private readonly long[] _up = new long[Capacity];
        private readonly float _scale;
        private int _count;
        private int _head; // next write position; samples are at (_head-_count .. _head-1) mod Capacity

        public SpeedGraph(float scale)
        {
            _scale = scale;
            DoubleBuffered = true;
            BackColor = Theme.Header;
        }

        public void Clear()
        {
            _count = 0;
            _head = 0;
            Invalidate();
        }

        public void AddSample(long down, long up)
        {
            _down[_head] = down;
            _up[_head] = up;
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
            Invalidate();
        }

        private int S(int px) { return (int)Math.Round(px * _scale); }

        // i in [0.._count-1], 0 = oldest sample.
        private int IndexOf(int i)
        {
            int start = (_head - _count + Capacity) % Capacity;
            return (start + i) % Capacity;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            Rectangle area = ClientRectangle;
            int pad = S(10);
            int headerH = S(24);
            Rectangle plot = Rectangle.FromLTRB(area.Left + pad, area.Top + headerH, area.Right - pad, area.Bottom - pad);
            if (plot.Width <= 4 || plot.Height <= 4) return;

            long scaleMax = 1;
            for (int i = 0; i < _count; i++)
            {
                int idx = IndexOf(i);
                if (_down[idx] > scaleMax) scaleMax = _down[idx];
                if (_up[idx] > scaleMax) scaleMax = _up[idx];
            }
            scaleMax = (long)(scaleMax * 1.15) + 1; // headroom so the peak is not flush with the top

            using (Pen grid = new Pen(Theme.Grid))
            {
                g.DrawLine(grid, plot.Left, plot.Top, plot.Right, plot.Top);
                g.DrawLine(grid, plot.Left, plot.Top + plot.Height / 2, plot.Right, plot.Top + plot.Height / 2);
                g.DrawLine(grid, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            }

            if (_count >= 2)
            {
                PointF[] down = BuildPoints(_down, plot, scaleMax);
                PointF[] up = BuildPoints(_up, plot, scaleMax);

                using (GraphicsPath area2 = AreaPath(down, plot))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(70, Theme.Bar)))
                    g.FillPath(fill, area2);
                using (Pen p = new Pen(Theme.Bar, 1.6f * _scale)) g.DrawLines(p, down);
                using (Pen p = new Pen(Theme.Amber, 1.6f * _scale)) g.DrawLines(p, up);
            }

            long curDown = _count > 0 ? _down[IndexOf(_count - 1)] : 0;
            long curUp = _count > 0 ? _up[IndexOf(_count - 1)] : 0;
            Rectangle labelRow = new Rectangle(plot.Left, area.Top + S(4), plot.Width, S(18));
            const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

            string downLabel = "↓ " + Format.Rate(curDown);
            TextRenderer.DrawText(g, downLabel, Font, labelRow, Theme.DownText, left);
            Size downSize = TextRenderer.MeasureText(downLabel, Font);
            Rectangle upRect = new Rectangle(labelRow.X + downSize.Width + S(16), labelRow.Y, plot.Width, labelRow.Height);
            TextRenderer.DrawText(g, "↑ " + Format.Rate(curUp), Font, upRect, Theme.UpText, left);

            TextRenderer.DrawText(g, "peak " + Format.Rate(scaleMax), Font, labelRow, Theme.TextDim, right);
        }

        private PointF[] BuildPoints(long[] data, Rectangle plot, long scaleMax)
        {
            PointF[] points = new PointF[_count];
            float stepX = (float)plot.Width / (Capacity - 1);
            for (int i = 0; i < _count; i++)
            {
                int idx = IndexOf(i);
                float x = plot.Right - (_count - 1 - i) * stepX; // newest flush to the right edge
                float frac = scaleMax > 0 ? (float)data[idx] / scaleMax : 0;
                if (frac > 1f) frac = 1f;
                points[i] = new PointF(x, plot.Bottom - frac * plot.Height);
            }
            return points;
        }

        private static GraphicsPath AreaPath(PointF[] line, Rectangle plot)
        {
            GraphicsPath path = new GraphicsPath();
            path.AddLines(line);
            path.AddLine(line[line.Length - 1].X, plot.Bottom, line[0].X, plot.Bottom);
            path.CloseFigure();
            return path;
        }
    }
}
