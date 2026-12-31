using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal enum TimetableTheme { Jade, Sand, Night }

internal static class TimetableStyle
{
    private sealed class Palette
    {
        internal Color Ink, Muted, Header, HeaderText, Accent, AccentText, Paper, Panel, Rule, Stripe;
        internal Color Selected, Matched, Error, GridHeader, GridHeaderText, Outline, Hover, Pressed;
    }

    private static Color Rgb(int rgb) { return Color.FromArgb(unchecked((int)0xff000000) | rgb); }

    private static readonly Palette Jade = new Palette {
        Ink = Rgb(0x203640), Muted = Rgb(0x4c636c), Header = Rgb(0x183d4a), HeaderText = Color.White,
        Accent = Rgb(0x0d6864), AccentText = Color.White, Paper = Color.White, Panel = Rgb(0xf0f6f6),
        Rule = Rgb(0xd9e5e5), Stripe = Rgb(0xf8fbfa), Selected = Rgb(0xc6e6e1), Matched = Rgb(0xe0f2eb),
        Error = Rgb(0x913a26), GridHeader = Rgb(0xdfeceb), GridHeaderText = Rgb(0x183d4a),
        Outline = Rgb(0x809394), Hover = Rgb(0x0a5755), Pressed = Rgb(0x084849)
    };

    private static readonly Palette Sand = new Palette {
        Ink = Rgb(0x3c322b), Muted = Rgb(0x6e5f50), Header = Rgb(0x57432e), HeaderText = Rgb(0xfff9ef),
        Accent = Rgb(0x825027), AccentText = Color.White, Paper = Rgb(0xfffdf8), Panel = Rgb(0xf7f1e7),
        Rule = Rgb(0xe6dfd1), Stripe = Rgb(0xfbf7ef), Selected = Rgb(0xf0dab6), Matched = Rgb(0xf6e8cd),
        Error = Rgb(0x982e2b), GridHeader = Rgb(0xede2ce), GridHeaderText = Rgb(0x4d3926),
        Outline = Rgb(0x95816a), Hover = Rgb(0x704320), Pressed = Rgb(0x593418)
    };

    private static readonly Palette Night = new Palette {
        Ink = Rgb(0xe4eeed), Muted = Rgb(0xb2c3c6), Header = Rgb(0x102126), HeaderText = Rgb(0xf2f9f8),
        Accent = Rgb(0x89d7c8), AccentText = Rgb(0x102b28), Paper = Rgb(0x17252c), Panel = Rgb(0x202f37),
        Rule = Rgb(0x35474f), Stripe = Rgb(0x1c2c34), Selected = Rgb(0x304b50), Matched = Rgb(0x28413e),
        Error = Rgb(0xffb29f), GridHeader = Rgb(0x293d43), GridHeaderText = Rgb(0xe0eeeb),
        Outline = Rgb(0x70858b), Hover = Rgb(0xa6e3d6), Pressed = Rgb(0x6fc8b7)
    };

    internal static TimetableTheme Current { get; private set; }
    private static Palette colors;
    private static event Action Changed;

    static TimetableStyle()
    {
        Current = ThemePreferences.Load();
        colors = PaletteFor(Current);
    }

    private static Palette PaletteFor(TimetableTheme theme)
    {
        switch (theme)
        {
            case TimetableTheme.Sand: return Sand;
            case TimetableTheme.Night: return Night;
            default: return Jade;
        }
    }

    internal static void SetTheme(TimetableTheme theme)
    {
        if (Current != theme)
        {
            Current = theme;
            colors = PaletteFor(theme);
            if (Changed != null) Changed();
        }
        ThemePreferences.Save(theme);
    }

    internal static void Watch(Control owner, Action apply)
    {
        apply();
        Changed += apply;
        owner.Disposed += (s, e) => Changed -= apply;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string application, string classes);

    private static void WatchHandle(Control control, Action<IntPtr> apply)
    {
        Action refresh = delegate { if (control.IsHandleCreated) apply(control.Handle); };
        control.HandleCreated += (s, e) => refresh();
        Watch(control, refresh);
    }

    // Keep the entire multi-size icon available for the title bar and taskbar.
    private static readonly Lazy<Icon> WindowIcon =
        new Lazy<Icon>(() => new Icon(typeof(TimetableStyle), "CR.ico"));

    internal static void WindowChrome(Form form)
    {
        form.Icon = WindowIcon.Value;
        WatchHandle(form, handle => {
            const int useImmersiveDarkMode = 20;
            int dark = Current == TimetableTheme.Night && !SystemInformation.HighContrast ? 1 : 0;
            // Older Windows releases ignore the optional caption color attribute.
            DwmSetWindowAttribute(handle, useImmersiveDarkMode, ref dark, sizeof(int));
        });
    }

    internal static void NativeCombo(ComboBox combo)
    {
        WatchHandle(combo, handle => {
            string style = Current == TimetableTheme.Night && !SystemInformation.HighContrast ? "DarkMode_CFD" : null;
            SetWindowTheme(handle, style, null);
        });
    }

    private static Color Shade(Color named, Color system) { return SystemInformation.HighContrast ? system : named; }
    internal static Color Ink { get { return Shade(colors.Ink, SystemColors.WindowText); } }
    internal static Color Muted { get { return Shade(colors.Muted, SystemColors.WindowText); } }
    internal static Color Header { get { return Shade(colors.Header, SystemColors.WindowText); } }
    internal static Color HeaderText { get { return Shade(colors.HeaderText, SystemColors.Window); } }
    internal static Color Accent { get { return Shade(colors.Accent, SystemColors.Highlight); } }
    internal static Color AccentText { get { return Shade(colors.AccentText, SystemColors.HighlightText); } }
    internal static Color Paper { get { return Shade(colors.Paper, SystemColors.Window); } }
    internal static Color Panel { get { return Shade(colors.Panel, SystemColors.Control); } }
    internal static Color Rule { get { return Shade(colors.Rule, SystemColors.ControlDark); } }
    internal static Color Stripe { get { return Shade(colors.Stripe, SystemColors.Window); } }
    internal static Color Selected { get { return Shade(colors.Selected, SystemColors.Highlight); } }
    internal static Color Matched { get { return Shade(colors.Matched, SystemColors.Window); } }
    internal static Color Error { get { return Shade(colors.Error, SystemColors.WindowText); } }
    internal static Color Outline { get { return Shade(colors.Outline, SystemColors.WindowText); } }
    internal static Color LinkInk { get { return Shade(colors.Accent, SystemColors.HotTrack); } }

    internal static void Button(Button button, bool primary)
    {
        Action apply = delegate {
            if (SystemInformation.HighContrast) { button.FlatStyle = FlatStyle.System; return; }
            bool subdued = Current == TimetableTheme.Night && !button.Enabled;
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = subdued ? Panel : (primary ? Accent : Paper);
            button.ForeColor = primary ? AccentText : Ink;
            button.FlatAppearance.BorderColor = subdued ? Rule : (primary ? Accent : Outline);
            button.FlatAppearance.MouseOverBackColor = primary ? colors.Hover : Panel;
            button.FlatAppearance.MouseDownBackColor = primary ? colors.Pressed : Selected;
        };
        Watch(button, apply);
        button.EnabledChanged += (s, e) => apply();
        button.Paint += (s, e) => {
            if (button.Enabled || Current != TimetableTheme.Night || SystemInformation.HighContrast) return;
            // The default flat button derives disabled text from its dark background.
            Rectangle inside = Rectangle.Inflate(button.ClientRectangle, -button.FlatAppearance.BorderSize,
                -button.FlatAppearance.BorderSize);
            using (var fill = new SolidBrush(button.BackColor)) e.Graphics.FillRectangle(fill, inside);
            TextRenderer.DrawText(e.Graphics, button.Text, button.Font, inside, Rgb(0x99acb0),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };
    }

    internal static void Link(LinkLabel link)
    {
        Watch(link, delegate {
            link.LinkColor = LinkInk;
            link.ActiveLinkColor = Ink;
            link.VisitedLinkColor = link.LinkColor;
        });
    }

    internal static void Input(Control control)
    {
        Watch(control, delegate {
            control.BackColor = Paper;
            control.ForeColor = Ink;
        });
    }

    internal static void Grid(DataGridView grid)
    {
        grid.EnableHeadersVisualStyles = false;
        Watch(grid, delegate {
            grid.BackgroundColor = Paper;
            grid.GridColor = Rule;
            var header = grid.ColumnHeadersDefaultCellStyle;
            header.BackColor = Shade(colors.GridHeader, SystemColors.Control);
            header.ForeColor = Shade(colors.GridHeaderText, SystemColors.ControlText);
            header.SelectionBackColor = header.BackColor;
            header.SelectionForeColor = header.ForeColor;
            grid.DefaultCellStyle.BackColor = Paper;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Selected;
            grid.DefaultCellStyle.SelectionForeColor = Shade(colors.Ink, SystemColors.HighlightText);
            grid.AlternatingRowsDefaultCellStyle.BackColor = Stripe;
        });
    }
}
