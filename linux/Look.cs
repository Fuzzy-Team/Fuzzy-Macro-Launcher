using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace FuzzyMacroLauncher
{
    // The macro's own dark theme and its Poppins type, the same as the other launchers.
    static class Look
    {
        public static readonly Color BackgroundColor = Color.FromRgb(0x12, 0x12, 0x12), SurfaceColor = Color.FromRgb(0x1E, 0x1E, 0x1E);
        public static readonly Color HoneyColor = Color.FromRgb(0xAB, 0x80, 0x62);
        public static readonly IBrush Background = Brush(0x12, 0x12, 0x12), Surface = Brush(0x1E, 0x1E, 0x1E), SurfaceHover = Brush(0x2C, 0x2C, 0x2C);
        public static readonly IBrush Border = Brush(0x33, 0x33, 0x33), Text = Brush(0xE0, 0xE0, 0xE0), Dim = Brush(0xA0, 0xA0, 0xA0);
        public static readonly IBrush Honey = Brush(0xAB, 0x80, 0x62), HoneyHover = Brush(0xCD, 0x99, 0x75);
        public static readonly IBrush Danger = Brush(0xF0, 0x47, 0x47), DangerHover = Brush(0xF2, 0x5D, 0x5D);
        // The macro's state dot: green while it runs, grey while it doesn't.
        public static readonly IBrush Live = Brush(0x4C, 0xAF, 0x7A), Idle = Brush(0x66, 0x66, 0x66);
        // Honey at 15% over the sidebar, for the selected instance.
        public static readonly IBrush Selected = Brush(51, 45, 40), SelectedHover = Brush(69, 57, 49);
        // The font files are in the program, since most systems don't have Poppins.
        public static readonly FontFamily Poppins = new FontFamily("avares://fuzzy-macro-launcher/fonts#Poppins");

        static IBrush Brush(byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable();
        }

        public static void Apply(Application app)
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var fluent = new FluentTheme();
            fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = HoneyColor, RegionColor = BackgroundColor };
            app.Styles.Add(fluent);
            // Boxes have the buttons' fill and border, and a honey border while they have the focus.
            foreach (var box in new[] { "TextControl", "ComboBox", "TimePickerButton" })
            {
                foreach (var state in new[] { "", "PointerOver", "Pressed" })
                {
                    app.Resources[box + "Background" + state] = state == "" ? Surface : SurfaceHover;
                    app.Resources[box + "BorderBrush" + state] = Border;
                }
            }
            app.Resources["TextControlBackgroundFocused"] = Surface;
            app.Resources["TextControlBorderBrushFocused"] = app.Resources["ComboBoxBackgroundBorderBrushFocused"] = Honey;
            app.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
            app.Resources["CheckBoxCheckBackgroundStrokeUnchecked"] = app.Resources["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = Idle;
            foreach (var state in new[] { "Unchecked", "UncheckedPointerOver", "UncheckedPressed", "Checked", "CheckedPointerOver", "CheckedPressed" }) app.Resources["CheckBoxForeground" + state] = Text;
            foreach (var state in new[] { "", "PointerOver", "Focused" }) app.Resources["TextControlForeground" + state] = Text;
            app.Resources["ControlCornerRadius"] = new CornerRadius(8);
            app.Resources["OverlayCornerRadius"] = new CornerRadius(8);
            var row = new Style(x => x.OfType<ListBoxItem>());
            row.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(14, 7)));
            row.Setters.Add(new Setter(ListBoxItem.MarginProperty, new Thickness(0, 1)));
            row.Setters.Add(new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(8)));
            app.Styles.Add(row);
            var check = new Style(x => x.OfType<CheckBox>());
            check.Setters.Add(new Setter(CheckBox.CornerRadiusProperty, new CornerRadius(4)));
            app.Styles.Add(check);
            foreach (var state in new[] { ":selected", ":pointerover" })
            {
                var name = state;
                app.Styles.Add(Fill(x => x.OfType<ListBoxItem>().Class(name), state == ":selected" ? Selected : SurfaceHover));
            }
            app.Styles.Add(Fill(x => x.OfType<ListBoxItem>().Class(":selected").Class(":pointerover"), Selected));
            // While another page shows, its button in the sidebar has the tint instead.
            app.Styles.Add(Fill(x => x.OfType<ListBox>().Class("away").Descendant().OfType<ListBoxItem>().Class(":selected"), Brushes.Transparent));
        }

        static Style Fill(Func<Selector, Selector> item, IBrush brush)
        {
            var style = new Style(x => item(x).Template().OfType<ContentPresenter>());
            style.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, brush));
            return style;
        }

        // Sizes are the Windows launcher's points as pixels.
        public static TextBlock Label(string text, double size = 13, FontWeight weight = FontWeight.Normal, IBrush color = null)
        {
            return new TextBlock { Text = text, FontSize = size, FontWeight = weight, Foreground = color ?? Text, VerticalAlignment = VerticalAlignment.Center };
        }

        public static TextBlock Paragraph(string text, IBrush color = null, double size = 13)
        {
            var label = Label(text, size, FontWeight.Normal, color);
            label.TextWrapping = TextWrapping.Wrap;
            return label;
        }

        public static void Tip(Control control, string text)
        {
            ToolTip.SetTip(control, text);
            Avalonia.Automation.AutomationProperties.SetName(control, text);
        }

        public static MenuItem Item(string text, Action action, bool enabled = true)
        {
            // A menu reads _ as a shortcut key's mark.
            var item = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = enabled };
            if (action != null) item.Click += (s, e) => action();
            return item;
        }
    }

    // Line icons on a 24 by 24 grid.
    static class Icons
    {
        public const string Plus = "M12,5 V19 M5,12 H19";
        public const string Person = "M12,4 A4,4 0 1 0 12,12 A4,4 0 1 0 12,4 M4,20 C4,16.5 7.5,15 12,15 C16.5,15 20,16.5 20,20";
        public const string Settings = "M4,7 H13 M17,7 H20 M15,5 A2,2 0 1 0 15,9 A2,2 0 1 0 15,5 M4,17 H7 M11,17 H20 M9,15 A2,2 0 1 0 9,19 A2,2 0 1 0 9,15";
        public const string Globe = "M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 M3,12 H21 M12,3 C7,8 7,16 12,21 C17,16 17,8 12,3";
        public const string More = "M5,11.5 V12.5 M12,11.5 V12.5 M19,11.5 V12.5";
        public const string Copy = "M9,9 H20 V20 H9 Z M5,15 H4 V4 H15 V5";
        public const string Save = "M12,4 V15 M7,10 L12,15 L17,10 M4,20 H20";
        public const string Package = "M4,8 L12,4 L20,8 V16 L12,20 L4,16 Z M4,8 L12,12 L20,8 M12,12 V20";
        public const string Trash = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,20 H17 L18,7 M10,11 V16 M14,11 V16";
        public const string Check = "M5,12.5 L10,17.5 L19,7";
        public const string Both = "M7,17 V5 M3,9 L7,5 L11,9 M17,7 V19 M13,15 L17,19 L21,15";
        public const string Up = "M12,20 V5 M6,11 L12,5 L18,11";
        public const string Down = "M12,4 V19 M6,13 L12,19 L18,13";

        public static Path Draw(string icon, double size)
        {
            var path = new Path { StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
            Set(path, icon, size);
            return path;
        }

        public static void Set(Path path, string icon, double size)
        {
            // Drawn at its place on the grid, so every icon keeps the same scale.
            path.Data = Geometry.Parse(icon);
            path.Data.Transform = new ScaleTransform(size / 24, size / 24);
            path.Width = path.Height = size;
            path.StrokeThickness = icon == Icons.More ? 2.4 : 1.6;
        }
    }

    enum ButtonKind { Quiet, Primary, Danger, Nav }

    // Every button in the window. Nav is a sidebar row with its icon and text on the left, tinted honey while selected.
    class FlatButton : Button
    {
        readonly ButtonKind kind;
        readonly Path icon;
        readonly TextBlock label;
        bool stop, selected;

        protected override Type StyleKeyOverride { get { return typeof(FlatButton); } }

        public FlatButton(string text, ButtonKind kind, string glyph = null)
        {
            this.kind = kind;
            Cursor = new Cursor(StandardCursorType.Hand);
            label = Look.Label(text, kind == ButtonKind.Primary ? 14 : 13, kind == ButtonKind.Primary ? FontWeight.SemiBold : FontWeight.Medium);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            var content = new DockPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = kind == ButtonKind.Nav ? HorizontalAlignment.Left : HorizontalAlignment.Center };
            if (glyph != null)
            {
                icon = Icons.Draw(glyph, 17);
                icon.VerticalAlignment = VerticalAlignment.Center;
                if (kind == ButtonKind.Nav) icon.Margin = new Thickness(0, 0, 11, 0);
                DockPanel.SetDock(icon, Dock.Left);
                content.Children.Add(icon);
            }
            if (!string.IsNullOrEmpty(text)) content.Children.Add(label);
            Content = content;
            Padding = new Thickness(kind == ButtonKind.Nav ? 11 : glyph != null ? 0 : 16, 0);
            Height = kind == ButtonKind.Nav || kind == ButtonKind.Primary ? 36 : 30;
            Template = new FuncControlTemplate<FlatButton>((button, scope) => new Border
            {
                CornerRadius = new CornerRadius(kind == ButtonKind.Primary ? 10 : 8),
                BorderThickness = new Thickness(1),
                [!Avalonia.Controls.Border.BackgroundProperty] = button[!BackgroundProperty],
                [!Avalonia.Controls.Border.BorderBrushProperty] = button[!BorderBrushProperty],
                [!Avalonia.Controls.Border.PaddingProperty] = button[!PaddingProperty],
                Child = new ContentPresenter { [!ContentPresenter.ContentProperty] = button[!ContentProperty] },
            });
            FocusAdorner = null;
            Paint();
        }

        public string Label { get { return label.Text; } set { label.Text = value; } }

        public double LabelSize { set { label.FontSize = value; } }

        public string Glyph { set { Icons.Set(icon, value, 17); } }

        // Red, for the Launch button while the macro runs.
        public bool Stop { set { stop = value; Paint(); } }

        // For a Nav button, while its page shows.
        public bool Selected { set { selected = value; Paint(); } }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (label != null && (change.Property == IsPointerOverProperty || change.Property == IsPressedProperty || change.Property == IsEffectivelyEnabledProperty
                || change.Property == IsFocusedProperty)) Paint();
        }

        void Paint()
        {
            bool lit = IsPointerOver && IsEffectivelyEnabled;
            IBrush fill, ink = Look.Text, border = Look.Border;
            if (kind == ButtonKind.Primary)
            {
                fill = border = stop ? (lit ? Look.DangerHover : Look.Danger) : lit ? Look.HoneyHover : Look.Honey;
                ink = stop ? Look.Text : Look.Background;
            }
            else if (kind == ButtonKind.Nav)
            {
                fill = border = selected ? Look.Selected : lit ? Look.SurfaceHover : Brushes.Transparent;
                if (selected) ink = Look.Honey;
            }
            else
            {
                fill = lit ? Look.SurfaceHover : Look.Surface;
                if (kind == ButtonKind.Danger) ink = Look.Danger;
            }
            if (IsFocused && IsKeyboardFocusWithin && Classes.Contains(":focus-visible")) border = Look.Text;
            Background = fill;
            BorderBrush = border;
            label.Foreground = ink;
            if (icon != null) icon.Stroke = ink;
            Opacity = !IsEffectivelyEnabled ? 0.4 : IsPressed ? 0.8 : 1;
        }
    }

    // A thin bar in honey. Marquee shows a segment sliding across.
    class HoneyBar : Control
    {
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        double value, offset;
        bool marquee;

        public HoneyBar()
        {
            Height = 6;
            timer.Tick += (s, e) =>
            {
                offset = (offset + 0.012) % 1.3;
                InvalidateVisual();
            };
        }

        // Up to 1.
        public double Value { set { this.value = Math.Max(0, Math.Min(1, value)); InvalidateVisual(); } }

        public bool Marquee
        {
            set
            {
                marquee = value;
                timer.IsEnabled = value;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            var track = new Rect(Bounds.Size);
            context.DrawRectangle(Look.SurfaceHover, null, track, 3, 3);
            var fill = new Rect(marquee ? (offset - 0.3) * track.Width : 0, 0, track.Width * (marquee ? 0.3 : value), track.Height).Intersect(track);
            if (fill.Width >= 2) context.DrawRectangle(Look.Honey, null, fill, 3, 3);
        }
    }
}
