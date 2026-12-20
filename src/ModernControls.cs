using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KvmClip
{
    public enum ModernButtonVariant
    {
        Primary = 0,
        Secondary = 1,
        Subtle = 2,
        Danger = 3,
        Success = 4
    }

    public sealed class CardPanel : Panel
    {
        public int CornerRadius { get; set; }
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }
        public bool ShowBorder { get; set; }

        public CardPanel()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint, true);
            CornerRadius = 10;
            FillColor = Theme.CardBg;
            BorderColor = Theme.Border;
            ShowBorder = true;
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            if (rect.Width <= 1 || rect.Height <= 1) return;

            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(FillColor))
            {
                e.Graphics.FillPath(fill, path);
                if (ShowBorder)
                {
                    using (Pen pen = new Pen(BorderColor, 1f))
                        e.Graphics.DrawPath(pen, path);
                }
            }
        }
    }

    public sealed class ModernButton : Control
    {
        private ModernButtonVariant _variant = ModernButtonVariant.Secondary;
        private bool _hover;
        private bool _pressed;

        public ModernButtonVariant Variant
        {
            get { return _variant; }
            set { _variant = value; Invalidate(); }
        }

        public int CornerRadius { get; set; }

        public ModernButton()
        {
            CornerRadius = 7;
            Cursor = Cursors.Hand;
            Font = Theme.FontBodyBold;
            Size = new Size(108, 34);
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint |
                ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg;
            Color fg;
            Color border;

            if (!Enabled)
            {
                bg = Theme.SubtleBg;
                fg = Theme.TextMuted;
                border = Theme.Border;
            }
            else if (_variant == ModernButtonVariant.Primary)
            {
                bg = _pressed ? Theme.AccentPressed : (_hover ? Theme.AccentHover : Theme.Accent);
                fg = Color.White;
                border = bg;
            }
            else if (_variant == ModernButtonVariant.Success)
            {
                bg = _pressed ? Color.FromArgb(4, 120, 87) : (_hover ? Theme.SuccessDark : Theme.Success);
                fg = Color.White;
                border = bg;
            }
            else if (_variant == ModernButtonVariant.Danger)
            {
                bg = _pressed ? Color.FromArgb(254, 226, 226) : (_hover ? Theme.DangerSoft : Color.White);
                fg = Theme.Danger;
                border = Theme.DangerBorder;
            }
            else if (_variant == ModernButtonVariant.Subtle)
            {
                bg = _pressed ? Theme.AccentBorder : (_hover ? Theme.AccentSoft : Color.Transparent);
                fg = Theme.Accent;
                border = Color.Transparent;
            }
            else
            {
                bg = _pressed ? Theme.SubtleBg : (_hover ? Color.FromArgb(241, 245, 249) : Color.White);
                fg = Theme.TextPrimary;
                border = _hover ? Theme.BorderStrong : Theme.Border;
            }

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(bg))
            {
                g.FillPath(fill, path);
                if (border != Color.Transparent)
                {
                    using (Pen pen = new Pen(border, 1f))
                        g.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(
                g,
                Text ?? "",
                Font,
                new Rectangle(4, 0, Width - 8, Height),
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public sealed class ToggleSwitch : Control
    {
        private bool _checked;
        private bool _hover;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public ToggleSwitch()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint, true);
            Size = new Size(40, 22);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (Enabled)
                Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float h = Math.Min(Height - 2f, 20f);
            float w = Math.Min(Width - 2f, h * 1.9f);
            float x = 1f;
            float y = (Height - h) / 2f;
            RectangleF track = new RectangleF(x, y, w, h);

            Color trackColor;
            if (!Enabled)
                trackColor = Theme.Border;
            else if (_checked)
                trackColor = _hover ? Theme.AccentHover : Theme.Accent;
            else
                trackColor = _hover ? Color.FromArgb(148, 163, 184) : Color.FromArgb(203, 213, 225);

            using (GraphicsPath path = Theme.CreateRoundedRect(track, h / 2f))
            using (SolidBrush br = new SolidBrush(trackColor))
            {
                g.FillPath(br, path);
            }

            float thumbD = h - 4f;
            float thumbX = _checked ? (track.Right - thumbD - 2f) : (track.X + 2f);
            float thumbY = track.Y + 2f;
            using (SolidBrush thumb = new SolidBrush(Color.White))
            {
                g.FillEllipse(thumb, thumbX, thumbY, thumbD, thumbD);
            }
        }
    }

    public sealed class StatusPill : Control
    {
        private Color _dotColor = Theme.Offline;
        private Color _bgColor = Theme.SubtleBg;
        private Color _borderColor = Theme.Border;
        private Color _fgColor = Theme.TextSecondary;

        public StatusPill()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint, true);
            Font = Theme.FontSmall;
            Size = new Size(128, 24);
            BackColor = Color.Transparent;
        }

        public void SetState(string text, Color dotColor, Color bgColor, Color borderColor, Color textColor)
        {
            Text = text;
            _dotColor = dotColor;
            _bgColor = bgColor;
            _borderColor = borderColor;
            _fgColor = textColor;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, rect.Height / 2f))
            using (SolidBrush fill = new SolidBrush(_bgColor))
            using (Pen pen = new Pen(_borderColor, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            float dotD = 7f;
            float dotX = 10f;
            float dotY = (Height - dotD) / 2f;
            using (SolidBrush dot = new SolidBrush(_dotColor))
            {
                g.FillEllipse(dot, dotX, dotY, dotD, dotD);
            }

            TextRenderer.DrawText(
                g,
                Text ?? "",
                Font,
                new Rectangle(21, 0, Width - 28, Height),
                _fgColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public sealed class SidebarNavButton : Control
    {
        private bool _selected;
        private bool _hover;
        public string IconKind { get; set; }

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public SidebarNavButton()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint, true);
            Size = new Size(166, 38);
            Font = Theme.FontBody;
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
            IconKind = "home";
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (_selected || _hover)
            {
                Color bg = _selected ? Theme.AccentSoft : Theme.SubtleBg;
                RectangleF rect = new RectangleF(1f, 2f, Width - 2f, Height - 4f);
                using (GraphicsPath path = Theme.CreateRoundedRect(rect, 8))
                using (SolidBrush fill = new SolidBrush(bg))
                {
                    g.FillPath(fill, path);
                }
            }

            if (_selected)
            {
                RectangleF bar = new RectangleF(2f, 9f, 3.5f, Height - 18f);
                using (GraphicsPath bp = Theme.CreateRoundedRect(bar, 2f))
                using (SolidBrush bb = new SolidBrush(Theme.Accent))
                {
                    g.FillPath(bb, bp);
                }
            }

            Color iconCol = _selected ? Theme.Accent : Theme.TextMuted;
            Color textCol = _selected ? Theme.Accent : Theme.TextSecondary;
            Font font = _selected ? Theme.FontBodyBold : Theme.FontBody;

            DrawVectorNavIcon(g, IconKind, new RectangleF(16f, (Height - 16f) / 2f, 16f, 16f), iconCol);

            TextRenderer.DrawText(
                g,
                Text ?? "",
                font,
                new Rectangle(42, 0, Width - 48, Height),
                textCol,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void DrawVectorNavIcon(Graphics g, string kind, RectangleF r, Color color)
        {
            using (Pen pen = new Pen(color, 1.6f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                float x = r.X;
                float y = r.Y;
                float w = r.Width;
                float h = r.Height;

                if (kind == "home")
                {
                    g.DrawLines(pen, new PointF[] {
                        new PointF(x + 1.5f, y + h * 0.48f),
                        new PointF(x + w * 0.5f, y + 1.5f),
                        new PointF(x + w - 1.5f, y + h * 0.48f)
                    });
                    g.DrawLines(pen, new PointF[] {
                        new PointF(x + 3.5f, y + h * 0.45f),
                        new PointF(x + 3.5f, y + h - 2f),
                        new PointF(x + w - 3.5f, y + h - 2f),
                        new PointF(x + w - 3.5f, y + h * 0.45f)
                    });
                }
                else if (kind == "settings")
                {
                    // Clean 3-slider settings icon
                    float[] ys = new float[] { y + 3.5f, y + h * 0.5f, y + h - 3.5f };
                    float[] ks = new float[] { x + 5.5f, x + 11f, x + 7f };
                    for (int i = 0; i < 3; i++)
                    {
                        g.DrawLine(pen, x + 1.5f, ys[i], x + w - 1.5f, ys[i]);
                        using (SolidBrush bg = new SolidBrush(Color.White))
                            g.FillEllipse(bg, ks[i] - 2.3f, ys[i] - 2.3f, 4.6f, 4.6f);
                        g.DrawEllipse(pen, ks[i] - 2.3f, ys[i] - 2.3f, 4.6f, 4.6f);
                    }
                }
                else if (kind == "kvm")
                {
                    // Two monitors / swap icon
                    g.DrawRectangle(pen, x + 1.5f, y + 2f, 8.5f, 6.5f);
                    g.DrawRectangle(pen, x + 6f, y + 7.5f, 8.5f, 6.5f);
                }
                else if (kind == "history")
                {
                    // Clock icon
                    g.DrawEllipse(pen, x + 1.5f, y + 1.5f, w - 3f, h - 3f);
                    g.DrawLine(pen, x + w * 0.5f, y + 4.5f, x + w * 0.5f, y + h * 0.52f);
                    g.DrawLine(pen, x + w * 0.5f, y + h * 0.52f, x + w * 0.72f, y + h * 0.64f);
                }
                else
                {
                    // Shield / diagnostics check icon
                    PointF[] shield = new PointF[] {
                        new PointF(x + w * 0.5f, y + 1.5f),
                        new PointF(x + w - 2f, y + 4f),
                        new PointF(x + w - 2.5f, y + h * 0.58f),
                        new PointF(x + w * 0.5f, y + h - 1.5f),
                        new PointF(x + 2.5f, y + h * 0.58f),
                        new PointF(x + 2f, y + 4f)
                    };
                    g.DrawPolygon(pen, shield);
                    g.DrawLines(pen, new PointF[] {
                        new PointF(x + 5.2f, y + 8.2f),
                        new PointF(x + 7.4f, y + 10.4f),
                        new PointF(x + 11.2f, y + 6.0f)
                    });
                }
            }
        }
    }

    public sealed class ModeSelectCard : Control
    {
        private bool _selected;
        private bool _hover;
        public string TitleText { get; set; }
        public string DescText { get; set; }
        public SyncMode ModeValue { get; set; }

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public ModeSelectCard()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint, true);
            Size = new Size(165, 86);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = _selected ? Theme.AccentSoft : (_hover ? Theme.SubtleBg : Color.White);
            Color border = _selected ? Theme.Accent : (_hover ? Theme.BorderStrong : Theme.Border);
            float borderW = _selected ? 1.6f : 1f;

            RectangleF rect = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, 9))
            using (SolidBrush fill = new SolidBrush(bg))
            using (Pen pen = new Pen(border, borderW))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            // Radio circle
            RectangleF radio = new RectangleF(12, 13, 14, 14);
            using (Pen rpen = new Pen(_selected ? Theme.Accent : Theme.BorderStrong, 1.5f))
                g.DrawEllipse(rpen, radio);
            if (_selected)
            {
                using (SolidBrush rdot = new SolidBrush(Theme.Accent))
                    g.FillEllipse(rdot, 15.5f, 16.5f, 7f, 7f);
            }

            TextRenderer.DrawText(
                g,
                TitleText ?? "",
                Theme.FontBodyBold,
                new Rectangle(32, 9, Width - 42, 22),
                _selected ? Theme.Accent : Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(
                g,
                DescText ?? "",
                Theme.FontSmall,
                new Rectangle(12, 34, Width - 22, Height - 42),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    public sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
    {
        public ModernMenuRenderer() : base(new ModernColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.TextPrimary : Theme.TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Theme.Border, 1f))
            {
                e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
            }
        }

        private sealed class ModernColorTable : ProfessionalColorTable
        {
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemBorder { get { return Theme.AccentBorder; } }
            public override Color MenuItemSelected { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.AccentSoft; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.AccentSoft; } }
            public override Color ToolStripDropDownBackground { get { return Color.White; } }
            public override Color ImageMarginGradientBegin { get { return Color.White; } }
            public override Color ImageMarginGradientMiddle { get { return Color.White; } }
            public override Color ImageMarginGradientEnd { get { return Color.White; } }
            public override Color CheckBackground { get { return Theme.AccentSoft; } }
            public override Color CheckSelectedBackground { get { return Theme.AccentBorder; } }
            public override Color CheckPressedBackground { get { return Theme.AccentBorder; } }
        }
    }
}
