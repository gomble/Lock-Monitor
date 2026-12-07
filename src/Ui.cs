using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace LockMonitor
{
    internal static class Colors
    {
        public static readonly Color Locked = Color.FromArgb(214, 54, 54);
        public static readonly Color Unlocked = Color.FromArgb(32, 156, 86);
        public static readonly Color Idle = Color.FromArgb(128, 128, 128);
        public static readonly Color Info = Color.FromArgb(0, 120, 215);
    }

    /// <summary>Tray-Symbole werden zur Laufzeit gezeichnet (Monitor mit Vorhängeschloss).</summary>
    internal static class TrayIcons
    {
        public static Icon Create(int size, Color fill, bool closed)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    float s = size / 16f;

                    using (var fillBrush = new SolidBrush(fill))
                    {
                        // Bildschirm
                        using (var path = RoundedRect(new RectangleF(0.5f * s, 0.8f * s, 15f * s, 10.6f * s), 1.6f * s))
                            g.FillPath(fillBrush, path);
                        // Fuß
                        g.FillRectangle(fillBrush, 6.6f * s, 11.2f * s, 2.8f * s, 2.4f * s);
                        g.FillRectangle(fillBrush, 4f * s, 13.4f * s, 8f * s, 1.9f * s);
                    }

                    // Vorhängeschloss
                    using (var white = new SolidBrush(Color.White))
                    using (var pen = new Pen(Color.White, 1.35f * s))
                    {
                        float bodyTop = 5.9f * s;
                        g.FillRectangle(white, 4.9f * s, bodyTop, 6.2f * s, 4.3f * s);

                        float arcTop = closed ? 2.5f * s : 1.3f * s;
                        float arcW = 3.6f * s;
                        float left = 6.2f * s, right = left + arcW;
                        g.DrawArc(pen, left, arcTop, arcW, arcW, 180, 180);
                        float legTop = arcTop + arcW / 2f;
                        g.DrawLine(pen, right, legTop, right, bodyTop + 0.3f * s);
                        g.DrawLine(pen, left, legTop, left, closed ? bodyTop + 0.3f * s : legTop + 1.0f * s);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        public static void Destroy(Icon icon)
        {
            if (icon == null) return;
            IntPtr h = icon.Handle;
            icon.Dispose();
            Native.DestroyIcon(h);
        }

        public static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>Große Monitor-Nummer als Einblendung – klick-durchlässig, stiehlt keinen Fokus.</summary>
    internal sealed class OverlayForm : Form
    {
        private readonly string _title;
        private readonly string _subtitle;
        private readonly Color _accent;
        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly int _pad;
        private readonly int _bar;
        private readonly int _gap;
        private readonly Size _titleSize;
        private readonly Timer _timer = new Timer();

        private OverlayForm(string title, string subtitle, Color accent, float scale)
        {
            _title = title;
            _subtitle = subtitle ?? "";
            _accent = accent;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(32, 32, 32);
            ForeColor = Color.White;
            Opacity = 0.94;
            DoubleBuffered = true;

            _titleFont = new Font("Segoe UI Semibold", 110f * scale, GraphicsUnit.Pixel);
            _subFont = new Font("Segoe UI", 18f * scale, GraphicsUnit.Pixel);
            _pad = (int)Math.Round(28 * scale);
            _bar = (int)Math.Round(6 * scale);
            _gap = (int)Math.Round(2 * scale);

            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            _titleSize = TextRenderer.MeasureText(_title, _titleFont, Size.Empty, flags);
            var subSize = _subtitle.Length > 0 ? TextRenderer.MeasureText(_subtitle, _subFont, Size.Empty, flags) : Size.Empty;

            int width = _bar + _pad * 2 + Math.Max(_titleSize.Width, subSize.Width);
            int height = _pad * 2 + _titleSize.Height + (subSize.Height > 0 ? _gap + subSize.Height : 0);
            Size = new Size(width, height);

            _timer.Tick += (s, e) => Close();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = Native.DWMWCP_ROUND; // Windows 11: abgerundete Ecken
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch (Exception)
            {
                // ältere Windows-Versionen
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var accent = new SolidBrush(_accent))
                g.FillRectangle(accent, 0, 0, _bar, Height);

            int x = _bar + _pad;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, _title, _titleFont, new Point(x, _pad), Color.White, flags);
            if (_subtitle.Length > 0)
                TextRenderer.DrawText(g, _subtitle, _subFont, new Point(x, _pad + _titleSize.Height + _gap),
                    Color.FromArgb(200, 200, 200), flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _titleFont.Dispose();
                _subFont.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>Große Nummer auf jedem Monitor (wie „Identifizieren“ in den Windows-Anzeigeeinstellungen).</summary>
        public static void ShowIdentify(MonitorDesc m, bool locked)
        {
            string sub = m.Describe() + (locked ? " · gesperrt" : "");
            var f = new OverlayForm(m.Number.ToString(), sub, locked ? Colors.Locked : Colors.Info, m.Dpi / 96f);
            var area = m.Bounds;
            f.Location = new Point(area.Left + (area.Width - f.Width) / 2, area.Top + (area.Height - f.Height) / 2);
            f._timer.Interval = 3000;
            f._timer.Start();
            f.Show();
        }
    }
}
