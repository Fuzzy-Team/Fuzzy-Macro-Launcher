using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    // The macro's own dark theme and its Poppins type, so both feel like one product.
    static class Theme
    {
        public static readonly Color Background = Color.FromArgb(0x12, 0x12, 0x12);
        public static readonly Color Surface = Color.FromArgb(0x1E, 0x1E, 0x1E);
        public static readonly Color SurfaceHover = Color.FromArgb(0x2C, 0x2C, 0x2C);
        public static readonly Color Border = Color.FromArgb(0x33, 0x33, 0x33);
        public static readonly Color Text = Color.FromArgb(0xE0, 0xE0, 0xE0);
        public static readonly Color Dim = Color.FromArgb(0xA0, 0xA0, 0xA0);
        public static readonly Color Honey = Color.FromArgb(0xAB, 0x80, 0x62);
        public static readonly Color HoneyHover = Color.FromArgb(0xCD, 0x99, 0x75);
        public static readonly Color Danger = Color.FromArgb(0xF0, 0x47, 0x47);
        // The macro's state dot: green while it runs, grey while it doesn't.
        public static readonly Color Live = Color.FromArgb(0x4C, 0xAF, 0x7A);
        public static readonly Color Idle = Color.FromArgb(0x66, 0x66, 0x66);
        // Honey at 15% over the sidebar, for the selected instance.
        public static readonly Color Selected = Color.FromArgb(51, 45, 40);

        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(IntPtr fonts, uint size, IntPtr reserved, ref uint count);

        static readonly PrivateFontCollection collection = new PrivateFontCollection();
        static readonly Dictionary<string, FontFamily> families = new Dictionary<string, FontFamily>();

        // The font files are embedded, since a user's PC doesn't have Poppins.
        static Theme()
        {
            foreach (var file in new[] { "Poppins-Regular.ttf", "Poppins-Medium.ttf", "Poppins-SemiBold.ttf", "Poppins-Bold.ttf" })
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
                {
                    if (stream == null) continue;
                    var bytes = new byte[stream.Length];
                    stream.Read(bytes, 0, bytes.Length);
                    // The collection reads the memory for as long as the app runs.
                    var memory = Marshal.AllocCoTaskMem(bytes.Length);
                    Marshal.Copy(bytes, 0, memory, bytes.Length);
                    collection.AddMemoryFont(memory, bytes.Length);
                    // Labels, text boxes and combo boxes draw with GDI, which only sees the font once it is added here too.
                    uint added = 0;
                    AddFontMemResourceEx(memory, (uint)bytes.Length, IntPtr.Zero, ref added);
                }
            }
            foreach (var family in collection.Families) families[family.Name] = family;
        }

        // weight is Regular, Medium, SemiBold or Bold. Segoe UI stands in if the fonts didn't load.
        public static Font Type(string weight, float size)
        {
            FontFamily family;
            var name = weight == "Medium" ? "Poppins Medium" : weight == "SemiBold" ? "Poppins SemiBold" : "Poppins";
            if (families.TryGetValue(name, out family))
            {
                return new Font(family, size, weight == "Bold" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            }
            return new Font("Segoe UI", size, weight == "Regular" ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Point);
        }

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Mix(Color from, Color to, double amount)
        {
            return Color.FromArgb((int)(from.R + (to.R - from.R) * amount), (int)(from.G + (to.G - from.G) * amount),
                (int)(from.B + (to.B - from.B) * amount));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        // A dark title bar, on the Windows 10 and 11 builds that have one.
        public static void DarkTitleBar(Form form)
        {
            try
            {
                int on = 1;
                DwmSetWindowAttribute(form.Handle, 20, ref on, 4);
                DwmSetWindowAttribute(form.Handle, 19, ref on, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        // A right-click menu in the same colours.
        public static ContextMenuStrip Menu()
        {
            return new ContextMenuStrip { Font = Type("Regular", 9.5f), Renderer = new MenuRenderer(), ShowImageMargin = false, BackColor = Surface, ForeColor = Text };
        }

        // The dialogs the launcher builds use the same colours.
        public static void Dress(Control control)
        {
            control.ForeColor = Text;
            var form = control as Form;
            if (form != null)
            {
                form.BackColor = Background;
                DarkTitleBar(form);
            }
            else if (control is TextBox)
            {
                control.BackColor = Surface;
                ((TextBox)control).BorderStyle = BorderStyle.FixedSingle;
            }
            else if (control is ComboBox) control.BackColor = Surface;
            var combo = control as ComboBox;
            if (combo != null)
            {
                combo.FlatStyle = FlatStyle.Flat;
                // Windows paints a focused combo box in its blue highlight unless the items are drawn here.
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                combo.DrawItem += DrawComboItem;
            }
            foreach (Control child in control.Controls) Dress(child);
        }

        static void DrawComboItem(object sender, DrawItemEventArgs e)
        {
            var combo = (ComboBox)sender;
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var brush = new SolidBrush(hot ? Selected : Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index < 0) return;
            TextRenderer.DrawText(e.Graphics, combo.Items[e.Index].ToString(), combo.Font, e.Bounds, hot ? Honey : Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Theme.Selected; } }
        public override Color MenuItemSelected { get { return Theme.Selected; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Selected; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Selected; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Surface; } }
    }

    class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.Idle : e.Item.Selected ? Theme.Honey : Theme.Text;
            base.OnRenderItemText(e);
        }

        // A honey tick for the chosen item, since the default one is dark on the dark menu.
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Honey, 1.6f))
            {
                e.Graphics.DrawLines(pen, new[]
                {
                    new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
                    new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.75f),
                    new PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.3f),
                });
            }
        }
    }

    enum ButtonKind { Quiet, Primary, Danger, Nav }

    // Every button in the window, drawn here so it matches the macro's. Nav is a sidebar row with its glyph and
    // text on the left, tinted honey while selected.
    class FlatButton : Button
    {
        readonly ButtonKind kind;
        bool hover, pressed, stop, selected;

        public FlatButton(string text, ButtonKind kind)
        {
            this.kind = kind;
            Text = text;
            Cursor = Cursors.Hand;
            Font = Theme.Type(kind == ButtonKind.Primary ? "SemiBold" : "Medium", kind == ButtonKind.Primary ? 13 : 10);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        // Red, for the Launch button while the macro runs.
        public bool Stop { get { return stop; } set { stop = value; Invalidate(); } }

        // For a Nav button, while its page shows.
        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }

        static readonly Font IconFont = new Font("Segoe MDL2 Assets", 11f, GraphicsUnit.Point);
        string glyph;

        // An icon from Segoe MDL2 Assets, which Windows 10 and 11 have, in place of the text. Give it a tooltip. A Nav
        // button shows it beside its text.
        public string Glyph { get { return glyph; } set { glyph = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var parent = Parent != null ? Parent.BackColor : Theme.Background;
            Color fill, ink, border = Theme.Border;
            bool lit = hover && Enabled;
            if (kind == ButtonKind.Primary)
            {
                fill = stop ? (lit ? Theme.Mix(Theme.Danger, Color.White, 0.12) : Theme.Danger) : (lit ? Theme.HoneyHover : Theme.Honey);
                ink = stop ? Theme.Text : Theme.Background;
            }
            else if (kind == ButtonKind.Nav)
            {
                fill = selected ? Theme.Selected : lit ? Theme.SurfaceHover : parent;
                ink = selected ? Theme.Honey : Theme.Text;
                border = fill;
            }
            else
            {
                fill = lit ? Theme.SurfaceHover : Theme.Surface;
                ink = kind == ButtonKind.Danger ? Theme.Danger : Theme.Text;
            }
            if (pressed && Enabled) fill = Theme.Mix(fill, Color.Black, 0.2);
            if (!Enabled)
            {
                fill = Theme.Mix(fill, parent, 0.6);
                ink = Theme.Mix(ink, parent, 0.6);
                border = Theme.Mix(border, parent, 0.6);
            }
            var g = e.Graphics;
            g.Clear(parent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(bounds, kind == ButtonKind.Primary ? 10 : 8))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (kind != ButtonKind.Primary) using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            using (var brush = new SolidBrush(ink))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                if (kind == ButtonKind.Nav)
                {
                    g.DrawString(glyph ?? "", IconFont, brush, new RectangleF(4, 0, 32, Height), format);
                    format.Alignment = StringAlignment.Near;
                    g.DrawString(Text, Font, brush, new RectangleF(40, 0, Width - 44, Height), format);
                }
                else g.DrawString(glyph ?? Text, glyph != null ? IconFont : Font, brush, new RectangleF(4, 0, Width - 8, Height), format);
            }
        }
    }

    // A thin bar in honey. Marquee shows a segment sliding across.
    class HoneyBar : Control
    {
        readonly Timer timer = new Timer { Interval = 16 };
        int value;
        bool marquee;
        double offset;

        public HoneyBar()
        {
            Height = 6;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            timer.Tick += (s, e) => { offset = (offset + 0.012) % 1.3; Invalidate(); };
        }

        public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }

        public bool Marquee
        {
            get { return marquee; }
            set
            {
                marquee = value;
                timer.Enabled = value && Visible;
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            timer.Enabled = marquee && Visible;
            base.OnVisibleChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(track, 3)) using (var brush = new SolidBrush(Theme.SurfaceHover)) g.FillPath(brush, path);
            int width = marquee ? (int)(Width * 0.3) : (int)(Width * value / 100.0);
            int left = marquee ? (int)((offset - 0.3) * Width) : 0;
            var fill = Rectangle.Intersect(new Rectangle(left, 0, width, Height - 1), track);
            if (fill.Width < 2) return;
            using (var path = Theme.Rounded(fill, 3)) using (var brush = new SolidBrush(Theme.Honey)) g.FillPath(brush, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    // A small round dot in one colour.
    class StateDot : Control
    {
        Color color = Theme.Idle;

        public StateDot()
        {
            Size = new Size(10, 10);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public Color Color { get { return color; } set { color = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(color)) g.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
        }
    }

    // The instance list: a soft honey tint and honey text on the selected one.
    class InstanceList : ListBox
    {
        public InstanceList()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
        }
    }
}
