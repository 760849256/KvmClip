using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace KvmClip
{
    public static class Theme
    {
        // Surfaces
        public static readonly Color WindowBg = Color.FromArgb(244, 246, 250);
        public static readonly Color CardBg = Color.White;
        public static readonly Color SidebarBg = Color.White;
        public static readonly Color SubtleBg = Color.FromArgb(248, 250, 252);
        public static readonly Color InputBg = Color.FromArgb(248, 250, 252);

        // Borders
        public static readonly Color Border = Color.FromArgb(226, 232, 240);
        public static readonly Color BorderStrong = Color.FromArgb(203, 213, 225);

        // Brand / Accent (Modern Cobalt Blue)
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
        public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
        public static readonly Color AccentBorder = Color.FromArgb(191, 219, 254);

        // Semantic Status
        public static readonly Color Success = Color.FromArgb(16, 185, 129);
        public static readonly Color SuccessDark = Color.FromArgb(5, 150, 105);
        public static readonly Color SuccessSoft = Color.FromArgb(236, 253, 245);
        public static readonly Color SuccessBorder = Color.FromArgb(167, 243, 208);

        public static readonly Color Warning = Color.FromArgb(245, 158, 11);
        public static readonly Color WarningDark = Color.FromArgb(180, 83, 9);
        public static readonly Color WarningSoft = Color.FromArgb(255, 251, 235);
        public static readonly Color WarningBorder = Color.FromArgb(253, 230, 138);

        public static readonly Color Danger = Color.FromArgb(239, 68, 68);
        public static readonly Color DangerSoft = Color.FromArgb(254, 242, 242);
        public static readonly Color DangerBorder = Color.FromArgb(254, 202, 202);

        public static readonly Color Info = Color.FromArgb(6, 182, 212);
        public static readonly Color Offline = Color.FromArgb(148, 163, 184);

        // Typography Colors
        public static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
        public static readonly Color TextSecondary = Color.FromArgb(71, 85, 105);
        public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

        // Fonts
        public static readonly Font FontTitle = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        public static readonly Font FontHeading = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
        public static readonly Font FontSubheading = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font FontBody = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
        public static readonly Font FontBodyBold = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font FontSmall = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Regular);
        public static readonly Font FontPin = new Font("Consolas", 13f, FontStyle.Bold);
        public static readonly Font FontMono = new Font("Consolas", 8.8f, FontStyle.Regular);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Max(0.5f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f));
            float d = r * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawAppLogo(Graphics g, Rectangle bounds, bool showStatusDot, Color statusDotColor)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pad = Math.Max(1f, bounds.Width * 0.06f);
            RectangleF rect = new RectangleF(bounds.X + pad, bounds.Y + pad, bounds.Width - pad * 2, bounds.Height - pad * 2);
            float radius = rect.Width * 0.25f;

            using (GraphicsPath path = CreateRoundedRect(rect, radius))
            using (LinearGradientBrush bg = new LinearGradientBrush(
                rect,
                Color.FromArgb(59, 130, 246),
                Color.FromArgb(29, 78, 216),
                LinearGradientMode.ForwardDiagonal))
            {
                g.FillPath(bg, path);
            }

            float w = rect.Width;
            float h = rect.Height;
            float stroke = Math.Max(1.6f, w * 0.085f);
            float ax1 = rect.X + w * 0.24f;
            float ax2 = rect.X + w * 0.76f;
            float ay1 = rect.Y + h * 0.37f;
            float ay2 = rect.Y + h * 0.63f;
            float head = w * 0.14f;

            using (Pen pen = new Pen(Color.White, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                // Top right-pointing arrow
                g.DrawLine(pen, ax1, ay1, ax2, ay1);
                g.DrawLine(pen, ax2 - head, ay1 - head, ax2, ay1);
                g.DrawLine(pen, ax2 - head, ay1 + head, ax2, ay1);

                // Bottom left-pointing arrow
                g.DrawLine(pen, ax2, ay2, ax1, ay2);
                g.DrawLine(pen, ax1 + head, ay2 - head, ax1, ay2);
                g.DrawLine(pen, ax1 + head, ay2 + head, ax1, ay2);
            }

            if (showStatusDot)
            {
                float dotD = bounds.Width * 0.30f;
                float ringD = dotD + Math.Max(2f, bounds.Width * 0.10f);
                float cx = bounds.Right - ringD * 0.42f - 1f;
                float cy = bounds.Bottom - ringD * 0.42f - 1f;
                using (SolidBrush ring = new SolidBrush(Color.White))
                    g.FillEllipse(ring, cx - ringD / 2f, cy - ringD / 2f, ringD, ringD);
                using (SolidBrush dot = new SolidBrush(statusDotColor))
                    g.FillEllipse(dot, cx - dotD / 2f, cy - dotD / 2f, dotD, dotD);
            }
        }

        public static Icon CreateBadgeIcon(Color dotColor, bool showDot)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawAppLogo(g, new Rectangle(0, 0, 32, 32), showDot, dotColor);
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
