using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal sealed class EndpointFilters : TableLayoutPanel
{
    private const string StationPrompt = "站名或空白";
    private readonly TextBox keyword = new TextBox { AccessibleName = "车次关键字筛选" };
    private readonly ComboBox origin = new ComboBox { AccessibleName = "始发站筛选" };
    private readonly ComboBox destination = new ComboBox { AccessibleName = "终到站筛选" };
    private readonly Button reset = new Button { Text = "清除筛选", FlatStyle = FlatStyle.Flat };
    private readonly Label[] labels = new Label[3];
    private readonly FilterFieldFrame[] frames = new FilterFieldFrame[3];
    private readonly ToolTip hint = new ToolTip();
    private bool updating, fitting;

    internal event EventHandler SelectionChanged;
    internal event EventHandler ReturnToResults;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr showOnFocus, string value);

    internal EndpointFilters()
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        ColumnCount = 7;
        RowCount = 2;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var titles = new[] { "车次", "始发站", "终到站" };
        Control[] editors = { keyword, origin, destination };
        for (int i = 0; i < editors.Length; i++)
        {
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 1));
            labels[i] = new Label { Text = titles[i], AutoSize = true, Anchor = AnchorStyles.Left };
            frames[i] = new FilterFieldFrame(editors[i]) { TabIndex = i,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom };
            Controls.Add(labels[i], i * 2, 0);
            Controls.Add(frames[i], i * 2 + 1, 0);
        }
        TimetableStyle.Watch(this, delegate { foreach (var label in labels) label.ForeColor = TimetableStyle.Muted; });
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        TimetableStyle.Button(reset, false);
        reset.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        reset.Margin = Padding.Empty;
        reset.TabIndex = 3;
        Controls.Add(reset, 6, 0);
        foreach (var box in new[] { origin, destination })
        {
            box.DropDownStyle = ComboBoxStyle.DropDown;
            box.AccessibleDescription = "输入部分站名，末尾加 * 可按开头筛选。下拉选择可精确匹配。输入“空白”或选择“（空白）”可查缺少站名的车次。";
            hint.SetToolTip(box, box.AccessibleDescription);
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1703, IntPtr.Zero, StationPrompt);
            box.TextChanged += (s, e) => OnSelectionChanged();
            box.DropDown += (s, e) => {
                if (box.Items.Count > 0) box.DropDownWidth = Math.Max(box.Width,
                    box.Items.Cast<string>().Max(item => TextRenderer.MeasureText(item, box.Font).Width)
                    + SystemInformation.VerticalScrollBarWidth + 8);
            };
        }
        const string help = "输入 K1 可筛选含 K1 的车次，输入 K* 可筛选以 K 开头的车次。";
        keyword.AccessibleDescription = help;
        hint.SetToolTip(keyword, help);
        keyword.HandleCreated += (s, e) => SendMessage(keyword.Handle, 0x1501, IntPtr.Zero, "如 K1、K*");
        keyword.TextChanged += (s, e) => OnSelectionChanged();
        reset.Click += (s, e) => {
            updating = true;
            try { keyword.Clear(); ResetStation(origin); ResetStation(destination); }
            finally { updating = false; }
            OnSelectionChanged();
        };
        FontChanged += (s, e) => FitFields();
        ClientSizeChanged += (s, e) => FitFields();
        HandleCreated += (s, e) => FitFields();
        FitFields();
        Clear();
    }

    private void FitFields()
    {
        if (fitting) return;
        fitting = true;
        SuspendLayout();
        try
        {
            int gap = Math.Max(6, Font.Height / 2);
            Size buttonText = TextRenderer.MeasureText(reset.Text, reset.Font);
            int height = Math.Max(Math.Max(origin.PreferredHeight, keyword.PreferredHeight), buttonText.Height + 8);
            reset.Size = new Size(buttonText.Width + 2 * gap, height);
            int minEditor = TextRenderer.MeasureText(StationPrompt, Font).Width + SystemInformation.VerticalScrollBarWidth + gap;
            int inlineWidth = reset.Width + labels.Sum(label => label.PreferredWidth) + 3 * (minEditor + 2 * gap);
            // Narrow windows keep all three editors on the same baseline by moving just their labels above.
            bool stackedLabels = ClientSize.Width < inlineWidth;
            int editorRow = stackedLabels ? 1 : 0;
            for (int i = 0; i < frames.Length; i++)
            {
                int col = i * 2;
                ColumnStyles[col].SizeType = stackedLabels ? SizeType.Absolute : SizeType.AutoSize;
                if (stackedLabels) ColumnStyles[col].Width = 0;
                SetCellPosition(frames[i], new TableLayoutPanelCellPosition(col + 1, editorRow));
                SetCellPosition(labels[i], new TableLayoutPanelCellPosition(stackedLabels ? col + 1 : col, 0));
                labels[i].Margin = new Padding(0, 0, stackedLabels ? 0 : gap / 2, stackedLabels ? 2 : 0);
                frames[i].Margin = new Padding(0, 0, gap, 0);
                frames[i].Height = height;
                frames[i].PerformLayout();
            }
            SetRow(reset, editorRow);
            MinimumSize = new Size(0, height + (stackedLabels ? labels.Max(label => label.PreferredHeight) + 2 : 0));
        }
        finally { ResumeLayout(); fitting = false; }
    }

    internal void FocusKeyword()
    {
        Visible = true;
        keyword.Focus();
        keyword.SelectAll();
    }

    internal bool IsFiltering
    {
        get { return keyword.Text.Trim().Length != 0 || StationTerm(origin) != null || StationTerm(destination) != null; }
    }

    private void OnSelectionChanged()
    {
        if (updating) return;
        reset.Enabled = IsFiltering;
        if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
    }

    internal void Clear() { SetOptions(new List<RailRow>()); }

    internal void SetOptions(List<RailRow> rows, bool keepKeyword = false)
    {
        updating = true;
        try
        {
            if (!keepKeyword) keyword.Clear();
            Fill(origin, rows.Select(row => row.Origin));
            Fill(destination, rows.Select(row => row.Destination));
            origin.Enabled = destination.Enabled = rows.Count != 0;
            reset.Enabled = IsFiltering;
            Visible = rows.Count != 0;
        }
        finally { updating = false; }
    }

    private static void Fill(ComboBox box, IEnumerable<string> values)
    {
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            box.Items.Add("全部");
            box.Items.Add("（空白）");
            box.Items.AddRange(values.Where(value => !string.IsNullOrEmpty(value))
                .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.CurrentCulture).ToArray());
            ResetStation(box);
        }
        finally { box.EndUpdate(); }
    }

    private static void ResetStation(ComboBox box)
    {
        // Text typed into an editable combo may already have SelectedIndex == -1.
        box.SelectedIndex = -1;
        box.Text = "";
    }

    private static string StationTerm(ComboBox box)
    {
        string term = box.Text.Trim().Normalize(NormalizationForm.FormKC);
        if (term.Length == 0 || term == "全部") return null;
        if (term == "空白" || term == "(空白)" || term.All(c => c == '—' || c == '-')) return "";
        return term;
    }

    private static Func<string, bool> TextMatcher(string term)
    {
        if (term.EndsWith("*", StringComparison.Ordinal))
        {
            string prefix = term.Substring(0, term.Length - 1);
            return value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        return value => value.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static Func<string, bool> StationMatcher(ComboBox box)
    {
        string term = StationTerm(box);
        if (term == null) return value => true;
        if (term.Length == 0) return String.IsNullOrEmpty;
        // A list selection names one station. Typing the same name can also
        // find related stations, e.g. 上海, 上海南 and 上海虹桥.
        if (box.SelectedIndex >= 0 && box.Text == (string)box.SelectedItem)
            return value => value == term;
        var matches = TextMatcher(term);
        return value => !String.IsNullOrEmpty(value) && matches(value);
    }

    internal List<RailRow> Apply(List<RailRow> rows)
    {
        if (!IsFiltering) return rows;
        var train = TextMatcher(keyword.Text.Trim().Normalize(NormalizationForm.FormKC));
        var from = StationMatcher(origin);
        var to = StationMatcher(destination);
        return rows.Where(row => (train(row.Train ?? "") || (row.Train ?? "").Split('/').Any(train)) && from(row.Origin) && to(row.Destination)).ToList();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData == Keys.Enter || keyData == Keys.Escape) && (origin.DroppedDown || destination.DroppedDown))
        {
            (origin.DroppedDown ? origin : destination).DroppedDown = false;
            return true;
        }
        if ((keyData == Keys.Enter && (keyword.Focused || origin.ContainsFocus || destination.ContainsFocus)) ||
            (keyData == Keys.Escape && ContainsFocus))
        {
            if (ReturnToResults != null) ReturnToResults(this, EventArgs.Empty);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hint.Dispose();
        base.Dispose(disposing);
    }
}
