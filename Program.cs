using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("RailTimetable · 列车时刻表查询（公开数据版）")]
[assembly: System.Reflection.AssemblyProduct("RailTimetable")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Chengxin Gong (WQgcx)")]
[assembly: System.Reflection.AssemblyFileVersion("2026.12.31.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("2026.12.31")]

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var home = new TimetableForm();
        Application.Run(home);
    }
}

internal static class TimetableCsv
{
    internal static readonly string[] Titles = { "序号", "车次", "车站", "到达", "出发", "始发站", "终到站" };

    internal const string RailCredit = "RailGo https://railgo.dev";
    internal const string FeedCredit = "wensimehrp / chinese-railway-gtfs（整理）";
    internal static string Source(RailRow row)
    { return row.IsRailGo ? RailCredit : FeedCredit + " · CC BY 4.0"; }

    internal static string[] Values(int index, RailRow row)
    {
        string train = row.InferredRenumbering ? row.Train + "（推定变号）" : row.Train;
        return new[] { index.ToString(CultureInfo.InvariantCulture), train, row.Station, row.Arrival,
            row.Departure, row.Origin, row.Destination };
    }

    private static string Quote(string value)
    {
        string text = value ?? "";
        string trimmed = text.TrimStart();
        if (trimmed.Length > 0 && "=+@-".IndexOf(trimmed[0]) >= 0 &&
            trimmed != "--" && trimmed != "----")
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    internal static void Save(string path, List<RailRow> rows)
    {
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination), Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
            {
                writer.WriteLine(string.Join(",", Array.ConvertAll(Titles, Quote)) + ",数据来源");
                for (int i = 0; i < rows.Count; i++)
                    writer.WriteLine(string.Join(",", Array.ConvertAll(Values(i + 1, rows[i]), Quote)) + "," +
                        Quote(Source(rows[i]) + (rows[i].IsRailGo ? "" :
                            " https://github.com/wensimehrp/chinese-railway-gtfs https://creativecommons.org/licenses/by/4.0/")));
            }
            if (File.Exists(destination))
                File.Replace(temporary, destination, null);
            else
                File.Move(temporary, destination);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

internal enum TimetableView { Station, FullRoute, PartialRoute }

internal static class TimetableGridLayout
{
    // When minimized, Width is the iconic window width and ClientSize is zero.
    // Setting a form's MinimumSize then also overwrites its normal restore bounds.
    internal static bool Collapsed(Form window)
    {
        return window.WindowState == FormWindowState.Minimized ||
            window.ClientSize.Width <= 0 || window.ClientSize.Height <= 0;
    }

    internal static void ReserveRows(Form window, TableLayoutPanel root, Control table,
        DataGridView grid, int count)
    {
        int baseHeight = window.MinimumSize.Height;
        bool pending = false;
        root.Layout += (s, e) => {
            if (pending || !window.IsHandleCreated || window.Disposing || Collapsed(window)) return;
            pending = true;
            // Wait for both search bars to finish wrapping and measure the actual
            // header/footer heights at the current DPI, excluding the flexible row.
            window.BeginInvoke((Action)(() => {
                pending = false;
                if (window.IsDisposed || window.Disposing || !window.IsHandleCreated ||
                    window.WindowState != FormWindowState.Normal || Collapsed(window)) return;
                int other = window.Height - window.ClientSize.Height + root.Padding.Vertical + table.Margin.Vertical;
                int row = root.GetRow(table);
                var heights = root.GetRowHeights();
                for (int i = 0; i < heights.Length; ++i)
                    if (i != row) other += heights[i];
                int visible = grid.ColumnHeadersHeight + count * grid.RowTemplate.Height +
                    SystemInformation.HorizontalScrollBarHeight + 4;
                int minimum = Math.Min(Screen.FromControl(window).WorkingArea.Height, Math.Max(baseHeight, other + visible));
                if (window.MinimumSize.Height != minimum)
                    window.MinimumSize = new Size(window.MinimumSize.Width, minimum);
            }));
        };
    }

    internal static void Apply(DataGridView table, TimetableView view)
    {
        table.SuspendLayout();
        try
        {
            table.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            table.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            Font headerFont = table.ColumnHeadersDefaultCellStyle.Font ?? table.Font;
            table.ColumnHeadersHeight = Math.Max(35, Math.Max(headerFont.Height, table.Font.Height) + 12);
            int height = table.Font.Height;
            string time = view == TimetableView.FullRoute ? "23:59 (+1天)" : "23:59";
            string train = view == TimetableView.PartialRoute ? "G99999（推定变号）" : "G9999/G9999 ✓";
            string endpoint = new string('站', 8);
            string[] samples = { "9999", train, "呼和浩特东", time, time, endpoint, endpoint };
            foreach (DataGridViewColumn column in table.Columns)
            {
                Font cellFont = column.InheritedStyle.Font ?? table.Font;
                if (table.Font.SizeInPoints > cellFont.SizeInPoints) cellFont = table.Font;
                Font titleFont = column.HeaderCell.InheritedStyle.Font ?? headerFont;
                if (table.Font.SizeInPoints > titleFont.SizeInPoints) titleFont = table.Font;
                height = Math.Max(height, cellFont.Height);
                int width = TextRenderer.MeasureText(column.HeaderText, titleFont).Width
                    + column.HeaderCell.InheritedStyle.Padding.Horizontal;
                width = Math.Max(width, TextRenderer.MeasureText(samples[column.Index], cellFont).Width
                    + column.InheritedStyle.Padding.Horizontal);
                // Give endpoints room even on displays where eight glyphs occupy little space.
                column.MinimumWidth = column.Index >= 5 ? Math.Max(168, width + 10) : width + 10;
                if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.None)
                    column.Width = column.MinimumWidth;
            }
            int rowHeight = Math.Max(31, height + 10);
            table.RowTemplate.Height = rowHeight;
            foreach (DataGridViewRow row in table.Rows)
                if (row.Height != rowHeight) row.Height = rowHeight;
        }
        finally { table.ResumeLayout(); }
    }
}

internal sealed class SearchTextBox : TextBox
{
    internal Button SearchButton { get; set; }
    private bool composing;
    internal StationSuggestions Suggestions { get; set; }
    internal bool IsComposing { get { return composing; } }

    protected override void WndProc(ref Message msg)
    {
        const int WmImeStartComposition = 0x010D, WmImeEndComposition = 0x010E, WmKillFocus = 0x0008;
        if (msg.Msg == WmImeStartComposition) composing = true;
        if (msg.Msg == WmImeEndComposition || msg.Msg == WmKillFocus) composing = false;
        base.WndProc(ref msg);
        if (Suggestions != null)
        {
            if (msg.Msg == WmImeStartComposition) Suggestions.Hide();
            if (msg.Msg == WmImeEndComposition) Suggestions.RefreshItems();
        }
    }

    public override bool PreProcessMessage(ref Message msg)
    {
        const int WmKeyDown = 0x0100;
        if (msg.Msg != WmKeyDown || ModifierKeys != Keys.None || SearchButton == null)
            return base.PreProcessMessage(ref msg);
        var key = (Keys)msg.WParam.ToInt32();
        if (composing && (key == Keys.Enter || key == Keys.Up || key == Keys.Down || key == Keys.Escape))
            return false; // Let the input method handle its own candidate window.
        if (Suggestions != null && Suggestions.HandleKey(key)) return true;
        if (key != Keys.Enter) return base.PreProcessMessage(ref msg);
        if (Enabled && SearchButton.Enabled) SearchButton.PerformClick();
        return true;
    }
}

internal sealed class FilterFieldFrame : Panel
{
    private readonly Control editor;
    private readonly Panel viewport = new Panel { TabStop = false };
    private readonly bool alignWithDate;
    private bool asciiEntry;

    internal FilterFieldFrame(Control editor, bool alignWithDate = false)
    {
        this.editor = editor;
        this.alignWithDate = alignWithDate;
        TabStop = false;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        viewport.Controls.Add(editor);
        Controls.Add(viewport);
        if (alignWithDate && editor is TextBox)
        {
            asciiEntry = editor.Text.All(ch => ch <= 127);
            editor.TextChanged += (s, e) => {
                bool ascii = editor.Text.All(ch => ch <= 127);
                if (ascii != asciiEntry) { asciiEntry = ascii; PerformLayout(); }
            };
        }
        editor.EnabledChanged += (s, e) => UpdateColors();
        MouseDown += (s, e) => editor.Focus();
        var combo = editor as ComboBox;
        if (combo != null) TimetableStyle.NativeCombo(combo);
        TimetableStyle.Watch(this, UpdateColors);
    }

    private void UpdateColors()
    {
        // Windows draws the date text and its drop-down with system colors.
        bool nativeDate = editor is DateTimePicker;
        BackColor = nativeDate ? (editor.Enabled ? SystemColors.Window : SystemColors.Control)
            : (editor.Enabled ? TimetableStyle.Paper : TimetableStyle.Panel);
        viewport.BackColor = BackColor;
        editor.BackColor = BackColor;
        editor.ForeColor = nativeDate ? SystemColors.WindowText : TimetableStyle.Ink;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (editor == null || viewport.Parent == null) return;
        // The clipped child retains its native editing, list or calendar behavior.
        // Only the shared parent paints a visible border.
        const int crop = 2;
        bool textBox = editor is TextBox;
        if (textBox) editor.Height = Height;
        int top = (Height - editor.Height) / 2 + (textBox ? 1 : 0);
        // Keep a one-pixel optical offset against the date digits. Latin codes
        // already get that offset from the native edit inset above.
        if (alignWithDate && !asciiEntry) top += 1 - Math.Min(2, editor.Font.Height / 14);
        int innerTop = Math.Max(1, top + crop);
        int innerBottom = Math.Min(Height - 1, top + editor.Height - crop);
        viewport.SetBounds(1, innerTop, Math.Max(0, Width - 2), Math.Max(0, innerBottom - innerTop));
        editor.SetBounds(-crop, top - innerTop, viewport.Width + 2 * crop, editor.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color border = editor.Enabled ? TimetableStyle.Outline : (SystemInformation.HighContrast ? SystemColors.GrayText : TimetableStyle.Rule);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle, border, ButtonBorderStyle.Solid);
    }
}

internal sealed class TimetableForm : Form
{
    private readonly ComboBox mode = new ComboBox { AutoSize = true };
    private readonly SearchTextBox keyword = new SearchTextBox();
    private readonly DateTimePicker date = new DateTimePicker();
    private readonly Button submit = new Button();
    private readonly Button export = new Button();
    private readonly Label keywordTitle = new Label();
    private readonly Label dateTitle = new Label();
    private readonly Label subtitle = new Label();
    private readonly LinkLabel update = new LinkLabel { Text="更新时刻表", AutoSize=true,
        Anchor=AnchorStyles.Right, Margin=new Padding(0,0,18,0) };
    private string feedVersion="加载中";
    private string Sources
    {
        get { return "GTFS " + feedVersion + " · wensimehrp / CC BY 4.0   |   " + TimetableCsv.RailCredit; }
    }

    private void UseFeed(GtfsData feed)
    {
        StationCatalog.FeedEntries=feed.ExtraStations();
        feedVersion=feed.Version;
        if (sourceResults.Count==0 && !running) subtitle.Text=Sources;
    }
    private readonly Label resultTitle = new Label();
    private readonly LinkLabel reachabilityLink = new LinkLabel { Name = "reachabilityLink",
        Text = "可达图", AccessibleName = "绘制本站直达可达图", AutoSize = true, Visible = false,
        Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
    private readonly LinkLabel mergeReachabilityLink = new LinkLabel { Name = "mergeReachabilityLink",
        Text = "多站合并", AccessibleName = "选择多个车站绘制合并可达图", AutoSize = true, Visible = false,
        Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
    private readonly Label total = new Label();
    private readonly Label empty = new Label();
    private readonly StationGrid grid = new StationGrid();
    private readonly EndpointFilters endpointFilters = new EndpointFilters();
    private List<RailRow> sourceResults = new List<RailRow>();
    private List<RailRow> results = new List<RailRow>();
    private string exportName = "";
    private string boardStation = "";
    private TrainMapTrip trainResult;
    private bool running, queryFailed;
    private CancellationTokenSource activeQuery;

    internal TimetableForm()
    {
        TimetableStyle.WindowChrome(this);
        Text = "列车时刻表查询 · 公开数据版";
        Font = new Font("Microsoft YaHei UI", 10f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(990, 700);
        MinimumSize = new Size(800, 490);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 6, ColumnCount = 1, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var title = new Label { Text = "列车时刻表 · 公开数据版",
            Font = new Font(Font.FontFamily, 20, FontStyle.Bold), AutoSize = true,
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(18, 8, 18, 8),
            MinimumSize = new Size(0, 62), TextAlign = ContentAlignment.MiddleLeft };
        root.Controls.Add(title, 0, 0);

        var filters = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, Padding = new Padding(18, 9, 18, 10), ColumnCount = 5, RowCount = 3 };
        filters.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filters.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filters.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var fieldColumns = new[] { new ColumnStyle(SizeType.Absolute), new ColumnStyle(SizeType.Absolute),
            new ColumnStyle(SizeType.Absolute) };
        foreach (var column in fieldColumns) filters.ColumnStyles.Add(column);
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // Absorb the zero to two pixels left after dividing the field area equally.
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(filters, 0, 1);
        filters.Controls.Add(FilterLabel(new Label(), "查询方式"), 0, 0);
        filters.Controls.Add(FilterLabel(keywordTitle, ""), 1, 0);
        filters.Controls.Add(FilterLabel(dateTitle, "查询日期"), 2, 0);
        mode.DropDownStyle = ComboBoxStyle.DropDownList;
        mode.Items.AddRange(new[] { "按车站", "按车次", "本次已看（按站）" });
        mode.AccessibleName = "查询方式";
        date.Format = DateTimePickerFormat.Custom;
        date.CustomFormat = "yyyy-MM-dd";
        PublicPeriod.Bind(date);
        date.AccessibleName = "查询日期";
        ConfigureButton(submit, "查询", true);
        ConfigureButton(export, "导出 CSV", false);
        keyword.AutoSize = false;
        var frames = new[] { new FilterFieldFrame(mode, alignWithDate: true),
            new FilterFieldFrame(keyword, alignWithDate: true), new FilterFieldFrame(date) };
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i].Anchor = AnchorStyles.Left | AnchorStyles.Right;
            frames[i].Margin = new Padding(0, 4, 10, 0);
            frames[i].TabIndex = i;
            filters.Controls.Add(frames[i], i, 1);
        }
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right, WrapContents = false, Margin = new Padding(0, 4, 0, 0), TabIndex = 3 };
        submit.Margin = new Padding(0, 0, 10, 0);
        export.Margin = Padding.Empty;
        actions.Controls.Add(submit);
        actions.Controls.Add(export);
        filters.Controls.Add(actions, 3, 1);

        bool fittingFields = false, remeasurePending = false;
        Action fitFields = () => {
            if (fittingFields || TimetableGridLayout.Collapsed(this)) return;
            fittingFields = true;
            mode.Height = mode.PreferredHeight;
            int height = Math.Max(mode.Height, date.PreferredHeight);
            int buttons = actions.GetPreferredSize(Size.Empty).Width;
            int minColumn = frames[0].Margin.Horizontal + Math.Max(
                TextRenderer.MeasureText("车站名称或电报码", keywordTitle.Font).Width + 8,
                TextRenderer.MeasureText("8888-88-88", date.Font).Width + SystemInformation.VerticalScrollBarWidth + 12);
            int chrome = Width - ClientSize.Width;
            int requiredWidth = 3 * minColumn + filters.Padding.Horizontal + chrome;
            int minWidth = Math.Min(Screen.FromControl(this).WorkingArea.Width, Math.Max(800, requiredWidth));
            if (WindowState == FormWindowState.Normal && MinimumSize.Width != minWidth)
                MinimumSize = new Size(minWidth, MinimumSize.Height);
            int available = filters.ClientSize.Width - filters.Padding.Horizontal;
            bool wrap = available < minColumn * 3 + buttons;
            int columnWidth = Math.Max(1, (available - (wrap ? 0 : buttons)) / 3);
            filters.SuspendLayout();
            try
            {
                if (filters.GetRow(actions) != (wrap ? 2 : 1))
                {
                    filters.SetCellPosition(actions, new TableLayoutPanelCellPosition(wrap ? 0 : 3, wrap ? 2 : 1));
                    filters.SetColumnSpan(actions, wrap ? 3 : 1);
                }
                for (int i = 0; i < frames.Length; i++)
                {
                    if (fieldColumns[i].Width != columnWidth) fieldColumns[i].Width = columnWidth;
                    frames[i].Height = height;
                    frames[i].PerformLayout();
                }
            }
            finally
            {
                filters.ResumeLayout();
                fittingFields = false;
            }
            // The outer table may already be arranging this bar during a resize.
            // Remeasure the action row after its new cell and column widths settle.
            if (IsHandleCreated && !remeasurePending && !Disposing && !IsDisposed)
            {
                remeasurePending = true;
                BeginInvoke((Action)(() => {
                    if (!Disposing && !IsDisposed && !TimetableGridLayout.Collapsed(this))
                        root.PerformLayout(filters, "PreferredSize");
                    remeasurePending = false;
                }));
            }
        };
        filters.ClientSizeChanged += (s, e) => fitFields();
        mode.FontChanged += (s, e) => fitFields();
        export.SizeChanged += (s, e) => fitFields();
        submit.SizeChanged += (s, e) => fitFields();
        Shown += (s, e) => fitFields();
        fitFields();
        submit.Click += async (s, e) => {
            if (activeQuery == null) await Query();
            else activeQuery.Cancel();
        };
        FormClosed += (s, e) => { if (activeQuery != null) activeQuery.Cancel(); };
        keyword.SearchButton = submit;
        export.Click += (s, e) => Export();
        AcceptButton = submit;

        var resultBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(18, 6, 18, 6), MinimumSize = new Size(0, 49) };
        resultBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        resultBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        resultBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        resultBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        resultBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        resultTitle.AutoSize = true;
        resultTitle.Margin = Padding.Empty;
        resultTitle.TextAlign = ContentAlignment.MiddleLeft;
        resultTitle.Dock = DockStyle.Fill;
        resultTitle.Font = new Font(Font.FontFamily, 12, FontStyle.Bold);
        total.Dock = DockStyle.Fill;
        total.AutoSize = true;
        total.Margin = new Padding(8, 0, 0, 0);
        total.TextAlign = ContentAlignment.MiddleRight;
        resultBar.Controls.Add(resultTitle, 0, 0);
        resultBar.Controls.Add(total, 1, 0);
        resultBar.Controls.Add(reachabilityLink, 2, 0);
        resultBar.Controls.Add(mergeReachabilityLink, 3, 0);
        TimetableStyle.Link(reachabilityLink);
        TimetableStyle.Link(mergeReachabilityLink);
        reachabilityLink.LinkClicked += (s, e) => {
            if (!ByStation && !running && trainResult!=null)
                RouteWindow.DrawPath(this,trainResult,false,new RailRow[0],trainResult.Day);
            if (ByStation && !running && sourceResults.Count > 0)
                ReachabilityWindow.Open(this, boardStation, date.Value.Date, sourceResults);
        };
        mergeReachabilityLink.LinkClicked += (s, e) => {
            if (!ByStation && !running && trainResult!=null)
                RouteWindow.DrawPath(this,trainResult,true,new RailRow[0],trainResult.Day);
            if (!ByStation || running || boardStation.Length == 0) return;
            using (var selection = new MergeStationsDialog(this, boardStation, date.Value.Date))
                if (selection.ShowDialog(this) == DialogResult.OK)
                    ReachabilityWindow.OpenMerged(this, selection.Stations, date.Value.Date, boardStation, sourceResults);
        };
        root.Controls.Add(resultBar, 0, 2);
        endpointFilters.Margin = new Padding(18, 0, 18, 6);
        endpointFilters.SelectionChanged += (s, e) => {
            if (sourceResults.Count > 0) ShowResults();
        };
        endpointFilters.ReturnToResults += (s, e) => {
            if (sourceResults.Count == 0)
            {
                if (!endpointFilters.IsFiltering) endpointFilters.Visible = false;
                keyword.Focus();
                return;
            }
            grid.Focus();
            if (grid.CurrentRow != null) grid.CurrentRow.Selected = true;
        };
        root.Controls.Add(endpointFilters, 0, 3);

        var table = new Panel { Dock = DockStyle.Fill, Margin = new Padding(18, 0, 18, 0) };
        root.Controls.Add(table, 0, 4);
        ConfigureGrid();
        table.Controls.Add(grid);
        empty.Dock = DockStyle.Fill;
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.Paint += (s,e) => ControlPaint.DrawBorder(e.Graphics, empty.ClientRectangle, TimetableStyle.Rule, ButtonBorderStyle.Solid);
        empty.Padding = new Padding(15);
        table.Controls.Add(empty);
        empty.BringToFront();

        subtitle.Dock = DockStyle.Fill;
        subtitle.AutoSize = true;
        subtitle.Padding = new Padding(0, 5, 0, 5);
        subtitle.MinimumSize = new Size(0, 38);
        subtitle.Margin = new Padding(18, 0, 18, 0);
        subtitle.TextAlign = ContentAlignment.MiddleLeft;
        subtitle.Font = new Font(Font.FontFamily, 9);
        subtitle.Text = Sources;
        var footer = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 4,
            RowCount = 1, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(subtitle, 0, 0);
        footer.Controls.Add(new ThemeMenu { Anchor = AnchorStyles.Right, Font = subtitle.Font,
            AutoSize = true, Margin = new Padding(0, 0, 18, 0) }, 1, 0);
        var instructions = new LinkLabel { Text = "使用说明", AutoSize = true,
            Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 18, 0), Font = subtitle.Font };
        TimetableStyle.Link(instructions);
        instructions.LinkClicked += (s, e) => MessageBox.Show(this,
            "可查北京时间今天起 15 天（含今天）。按车站查当日停靠，按车次查始发日。计划时刻可能变动，出行请以铁路公告为准。\r\n\r\n"+
            "查站、单站和多站绘图使用本地时刻表。点车次或按车次查询时，按需向 RailGo 查询这一趟，若未取得可确认的全程表则显示本地记录。此前已始发的跨日列车只读本地。复车次可输入其中一个号码。\r\n\r\n"+
            "✓ 表示本次已查看。已看的全程表会用于下次绘图。选“本次已看（按站）”可离线重开已查站表或汇总已看车次。关闭程序后清除查询记录。\r\n\r\n"+
            "用“更新时刻表”下载或导入 output_gtfs.zip。更新完成后重置本次查询，已打开的地图保留原结果。本版不自动更新，不批量请求车次。\r\n\r\n如同号列车有不同走向，请按始终点和停站选车。地图出现“核对票价”时可手动选择已核实的成人公布票价，程序不会联网查价。\r\n\r\n"+
            TimetableCsv.RailCredit + "  ·  https://api.railgo.dev/\r\n" +
            TimetableCsv.FeedCredit + "  ·  CC BY 4.0\r\nhttps://github.com/wensimehrp/chinese-railway-gtfs\r\n"+
            "https://creativecommons.org/licenses/by/4.0/",
            "公开数据版 · 使用说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
        update.Font=subtitle.Font;
        TimetableStyle.Link(update);
        update.LinkClicked += (s,e) => {
            var menu=new ContextMenuStrip { Font=Font, ShowImageMargin=false };
            menu.Items.Add("从 GitHub 下载最新时刻表",null,async (sender,ev) => await UpdateFeed(false));
            menu.Items.Add("从本机导入 output_gtfs.zip…",null,async (sender,ev) => await UpdateFeed(true));
            menu.Closed += (sender,ev) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)menu.Dispose); };
            menu.Show(update,new Point(0,0),ToolStripDropDownDirection.AboveRight);
        };
        footer.Controls.Add(update, 2, 0);
        footer.Controls.Add(instructions, 3, 0);
        Shown += async (s,e) => {
            try {
                var feed=await Task.Run(()=>GtfsStore.Current);
                if (!IsDisposed && !Disposing && feed==GtfsStore.Current) UseFeed(feed);
            } catch (Exception) {
                if (!IsDisposed && !Disposing) subtitle.Text="本地时刻表加载失败，请更新时刻表。";
            }
        };
        root.Controls.Add(footer, 0, 5);
        TimetableGridLayout.ReserveRows(this, root, table, grid, 3);
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            title.ForeColor = TimetableStyle.HeaderText;
            title.BackColor = TimetableStyle.Header;
            filters.BackColor = footer.BackColor = TimetableStyle.Panel;
            subtitle.ForeColor = total.ForeColor = TimetableStyle.Muted;
            empty.BackColor = TimetableStyle.Stripe;
            empty.ForeColor = queryFailed ? TimetableStyle.Error : TimetableStyle.Muted;
        });
        mode.SelectedIndexChanged += (s, e) => SwitchMode();
        keyword.TextChanged += (s, e) => ResetResults();
        keyword.Suggestions = new StationSuggestions(this, keyword, frames[1], () => ByStation);
        date.ValueChanged += (s, e) => ResetResults();
        mode.SelectedIndex = 0;
        var refresh = new System.Windows.Forms.Timer { Interval=1000 };
        int revision=PublicSession.Revision;
        refresh.Tick += (s,e) => {
            if (running) return;
            if (date.MinDate.Date!=PublicPeriod.Today) PublicPeriod.SetRange(date);
            if (revision==PublicSession.Revision) return;
            revision=PublicSession.Revision;
            if (ByStation && sourceResults.Count>0) MarkViewed();
        };
        FormClosed += (s,e) => refresh.Dispose();
        refresh.Start();
    }

    private async Task UpdateFeed(bool import)
    {
        if (running) return;
        string path=null;
        if (import) {
            using (var pick=new OpenFileDialog { Filter="GTFS 时刻表 (*.zip)|*.zip", FileName="output_gtfs.zip" }) {
                if (pick.ShowDialog(this)!=DialogResult.OK) return;
                path=pick.FileName;
            }
        }
        if (PublicSession.Revision>0 && MessageBox.Show(this,"更新成功后会清空本次查询记录。已打开的地图会保留原结果。是否继续？",
            "更新时刻表",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK) return;
        var source=new CancellationTokenSource();
        activeQuery=source;
        running=true;
        update.Enabled=mode.Enabled=date.Enabled=keyword.Enabled=false;
        submit.Text="停止";
        string before=subtitle.Text;
        subtitle.Text=path==null ? "正在从 GitHub 下载并校验公开时刻表…" : "正在校验时刻表…";
        try {
            var next=await GtfsStore.UpdateAsync(path,source.Token);
            if (IsDisposed || Disposing) return;
            PublicSession.Reset();
            UseFeed(next);
            ResetResults();
            empty.Text="时刻表已更新至 "+feedVersion+"。请选择日期查询。";
        } catch (OperationCanceledException) {
            if (!IsDisposed && !Disposing) subtitle.Text=before;
        } catch (Exception ex) {
            if (!IsDisposed && !Disposing) {
                subtitle.Text=before;
                MessageBox.Show(this,ex.Message,"更新未完成，已保留原时刻表",MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        } finally {
            source.Dispose();
            activeQuery=null;
            running=false;
            if (!IsDisposed && !Disposing) {
                update.Enabled=mode.Enabled=date.Enabled=keyword.Enabled=submit.Enabled=true;
                submit.Text="查询";
            }
        }
    }

    private Label FilterLabel(Label label, string text)
    {
        label.Text = text;
        TimetableStyle.Watch(label, () => label.ForeColor = TimetableStyle.Muted);
        label.Margin = Padding.Empty;
        label.AutoSize = true;
        return label;
    }

    internal static void ConfigureButton(Button button, string text, bool primary)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.Padding = new Padding(8, 5, 8, 5);
        // Reserve the busy label's width so the row stays still during a query.
        Action fitButton = () => {
            Size label = TextRenderer.MeasureText(text, button.Font);
            int width = primary ? Math.Max(label.Width, TextRenderer.MeasureText("查询中", button.Font).Width) : label.Width;
            button.MinimumSize = new Size(Math.Max(primary ? 90 : 114, width + button.Padding.Horizontal + 12),
                Math.Max(40, label.Height + button.Padding.Vertical + 10));
        };
        button.FontChanged += (s, e) => fitButton();
        fitButton();
        TimetableStyle.Button(button, primary);
        button.Cursor = Cursors.Hand;
    }

    private void ConfigureGrid()
    {
        ConfigureGrid(grid, () => ByStation ? TimetableView.Station : TimetableView.FullRoute);
        grid.CellContentClick += (s, e) => {
            if (e.ColumnIndex == 1) OpenRoute(e.RowIndex);
        };
        grid.OpenCurrentRoute = OpenRoute;
        grid.AccessibleName = "列车时刻表查询结果";
    }

    internal static void ConfigureGrid(DataGridView grid, Func<TimetableView> currentView)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.MultiSelect = true;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        TimetableStyle.Grid(grid);
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersHeight = 35;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.RowTemplate.Height = 31;
        grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText;
        // Only the four middle columns share spare space when the window is resized.
        int[] weights = { 0, 100, 120, 80, 80, 0, 0 };
        for (int i = 0; i < TimetableCsv.Titles.Length; i++)
        {
            var column = new DataGridViewTextBoxColumn { HeaderText = TimetableCsv.Titles[i],
                SortMode = DataGridViewColumnSortMode.NotSortable };
            if (weights[i] == 0) column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            else column.FillWeight = weights[i];
            grid.Columns.Add(column);
        }
        TimetableStyle.Watch(grid, delegate {
            grid.Columns[1].DefaultCellStyle.ForeColor = SystemInformation.HighContrast ? TimetableStyle.Ink : TimetableStyle.Accent;
            foreach (DataGridViewRow row in grid.Rows)
            {
                var link = row.Cells[1] as DataGridViewLinkCell;
                if (link != null) SetTrainLinkColors(link);
            }
        });
        grid.CellFormatting += (sender, e) =>
        {
            if (e.RowIndex >= 0 && string.IsNullOrEmpty(Convert.ToString(e.Value)))
            {
                e.Value = "—";
                e.CellStyle.ForeColor = TimetableStyle.Muted;
                e.FormattingApplied = true;
            }
        };
        TimetableGridLayout.Apply(grid, currentView());
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.FontChanged += (s, e) => TimetableGridLayout.Apply(grid, currentView());
    }

    private bool OpenRoute(int index)
    {
        if (!ByStation || running || index < 0 || index >= results.Count) return false;
        RouteWindow.Open(this, results[index], date.Value.Date, sourceResults);
        return true;
    }

    private static void SetTrainLinkColors(DataGridViewLinkCell link)
    {
        link.LinkColor = TimetableStyle.LinkInk;
        link.ActiveLinkColor = TimetableStyle.Ink;
    }

    private sealed class StationGrid : DataGridView
    {
        public Func<int, bool> OpenCurrentRoute { get; set; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter && CurrentCell != null && OpenCurrentRoute != null &&
                OpenCurrentRoute(CurrentCell.RowIndex)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F) && ByStation && !running)
        {
            endpointFilters.FocusKeyword();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool LocalOnly { get { return mode.SelectedIndex == 2; } }
    private bool ByStation { get { return mode.SelectedIndex != 1; } }

    private void SwitchMode()
    {
        keywordTitle.Text = ByStation ? "车站名称或电报码" : "车次号";
        dateTitle.Text = ByStation ? "查询日期" : "始发日期";
        date.AccessibleName = dateTitle.Text;
        keyword.AccessibleName = keywordTitle.Text;
        keyword.Suggestions.Fill(ByStation ? "北京南" : "G1");
        ResetResults();
        TimetableGridLayout.Apply(grid, ByStation ? TimetableView.Station : TimetableView.FullRoute);
    }

    private void ResetResults(bool keepKeyword = false)
    {
        reachabilityLink.Visible = false;
        mergeReachabilityLink.Visible = false;
        boardStation = "";
        trainResult=null;
        if (keepKeyword) endpointFilters.Visible = false;
        else endpointFilters.Clear();
        sourceResults.Clear();
        results.Clear();
        grid.Rows.Clear();
        export.Enabled = false;
        resultTitle.Text = ByStation ? "车站时刻表" : "列车停站表";
        total.Text = "";
        queryFailed = false;
        empty.ForeColor = TimetableStyle.Muted;
        empty.Text = LocalOnly ? "输入站名与日期，离线重开站表或汇总本次已看的车次。" :
            ByStation ? "输入站名或电报码，查询今天起 15 天内的本地时刻表。" : "输入车次号和始发日期，优先使用 RailGo，查不到时显示本地时刻。";
        subtitle.Text = Sources;
        empty.Visible = true;
    }

    private async Task Query()
    {
        if (running) return;
        bool station = ByStation;
        string input = keyword.Text.Trim();
        DateTime day = date.Value.Date;
        bool keepKeyword = station && sourceResults.Count == 0 && endpointFilters.Visible;
        ResetResults(keepKeyword);
        running = true;
        var source = new CancellationTokenSource();
        activeQuery = source;
        foreach (Control control in new Control[] { mode, keyword, date, update }) control.Enabled = false;
        submit.Text = "停止";
        bool partial=false;
        empty.Text = LocalOnly ? "正在汇总本次已查看的记录…" : station ? "正在查询本地时刻表…" : "正在向 RailGo 查询本趟车…";
        try
        {
            string name = input.ToUpperInvariant();
            if (input.Length == 0)
                throw new ArgumentException(station ? "请输入车站名称或三位电报码。" : "请输入车次号，例如 G1。");
            if (station)
            {
                PublicPeriod.Require(day);
                var feed=await Task.Run(()=>GtfsStore.Current,source.Token);
                name=feed.Resolve(input);
                sourceResults = LocalOnly ? PublicSession.Reopen(name,day,out partial) :
                    await TrainLookup.BoardAsync(name, day, source.Token);
            }
            else
                sourceResults = await TrainLookup.QueryForUserAsync(this,name, day, source.Token);
            source.Token.ThrowIfCancellationRequested();
            if (IsDisposed || Disposing) return;
            string dayText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            resultTitle.Text = name + "   /   " + dayText;
            exportName = String.Join("-",name.Split(Path.GetInvalidFileNameChars())) + "_" + dayText + (partial ? "_已看车次" : "") + ".csv";
            subtitle.Text = partial ? "仅已看车次  ·  " + Sources : station ? Sources :
                sourceResults[0].IsRailGo ? "全程时刻表  ·  " + TimetableCsv.RailCredit :
                "本地时刻表 " + feedVersion + "  ·  " + TimetableCsv.Source(sourceResults[0]);
            if (station)
            {
                boardStation = StationCatalog.PublishedName(sourceResults.Count > 0 ? sourceResults[0].Station : name);
                reachabilityLink.Text="可达图";
                reachabilityLink.AccessibleName="绘制本站直达可达图";
                mergeReachabilityLink.Text="多站合并";
                mergeReachabilityLink.AccessibleName="选择多个车站绘制合并可达图";
                reachabilityLink.Visible = sourceResults.Count > 0;
                mergeReachabilityLink.Visible = true;
                endpointFilters.SetOptions(sourceResults, keepKeyword);
            }
            else if(TrainMapTrip.CanDraw(sourceResults))
            {
                trainResult=new TrainMapTrip(name,day,sourceResults,true);
                reachabilityLink.Text="路径图";
                reachabilityLink.AccessibleName="绘制列车路径图";
                mergeReachabilityLink.Text="合并绘图";
                mergeReachabilityLink.AccessibleName="合并两趟车的路径";
                reachabilityLink.Visible=mergeReachabilityLink.Visible=true;
            }
            ShowResults();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && !Disposing) empty.Text = "查询已停止。";
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            queryFailed = true;
            empty.ForeColor = TimetableStyle.Error;
            empty.Text = "查询未完成\r\n\r\n" + ex.Message;
        }
        finally
        {
            running = false;
            activeQuery = null;
            source.Dispose();
            if (!IsDisposed && !Disposing)
            {
                foreach (Control control in new Control[] { submit, mode, keyword, date, update }) control.Enabled = true;
                submit.Text = "查询";
            }
        }
    }

    private void ShowResults()
    {
        bool station = ByStation;
        results = station ? endpointFilters.Apply(sourceResults) : sourceResults;
        total.Text = station && endpointFilters.IsFiltering
            ? "显示 " + results.Count + " / " + sourceResults.Count + " 条记录"
            : "共 " + results.Count + (station ? " 条记录" : " 站");
        grid.Rows.Clear();
        export.Enabled = results.Count > 0;
        empty.Visible = results.Count == 0;
        if (results.Count == 0)
            empty.Text = sourceResults.Count > 0 ? "没有符合筛选条件的车次。" : "本地没有该日停站记录，请更新时刻表或更换查询条件。";
        else
        {
            var displayed = new DataGridViewRow[results.Count];
            for (int i = 0; i < results.Count; i++)
            {
                displayed[i] = (DataGridViewRow)grid.RowTemplate.Clone();
                displayed[i].CreateCells(grid, TimetableCsv.Values(i + 1, results[i]));
                if (station)
                {
                    var link = new DataGridViewLinkCell {
                        Value = results[i].Train,
                        TrackVisitedState = false, LinkBehavior = LinkBehavior.AlwaysUnderline,
                        ToolTipText = "查看 " + results[i].Train + " 全程时刻表"
                    };
                    SetTrainLinkColors(link);
                    displayed[i].Cells[1] = link;
                }
            }
            grid.Rows.AddRange(displayed);
            if (station) MarkViewed();
            grid.ClearSelection();
        }
    }

    private void MarkViewed()
    {
        for (int i=0;i<results.Count && i<grid.Rows.Count;i++) {
            var link=grid.Rows[i].Cells[1] as DataGridViewLinkCell;
            if (link==null) continue;
            bool viewed=PublicSession.Route(results[i],date.Value.Date)!=null;
            link.Value=results[i].Train+(viewed?" ✓":"");
            link.ToolTipText=viewed?"本次已查看，点击重开全程表":"点击查看 "+results[i].Train+" 的全程表";
        }
    }

    private void Export()
    {
        if (!PublicPeriod.Contains(date.Value)) { ResetResults();return; }
        SaveResults(this, results, exportName);
    }

    internal static void SaveResults(Form owner, List<RailRow> results, string exportName)
    {
        if (results.Count == 0) return;
        using (var dialog = new SaveFileDialog { Filter = "CSV 表格 (*.csv)|*.csv", FileName = exportName,
            DefaultExt = "csv", AddExtension = true, OverwritePrompt = true })
        {
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            try
            {
                TimetableCsv.Save(dialog.FileName, results);
                MessageBox.Show(owner, "已保存 " + results.Count + " 条记录。\r\n" + dialog.FileName,
                    "导出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "未能写入文件。\r\n" + ex.Message, "导出失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
