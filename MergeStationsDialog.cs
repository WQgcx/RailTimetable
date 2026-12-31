using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class MergeStationsDialog : Form
{
    private readonly SearchTextBox input = new SearchTextBox { Name = "mergeInput", AccessibleName = "筛选本地时刻表中的车站" };
    private readonly CheckedListBox available = new CheckedListBox { Name = "mergeStations", AccessibleName = "公开时刻表中的车站",
        CheckOnClick = true,
        Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle };
    private readonly List<string> selected = new List<string>();
    private readonly string[] stations;
    private bool filtering;
    private readonly Label feedback = new Label { Name = "mergeFeedback", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button draw = new Button { Name = "mergeDraw" };

    internal string[] Stations { get { return selected.ToArray(); } }

    internal MergeStationsDialog(Form owner, string initialStation, DateTime day)
    {
        initialStation = StationCatalog.PublishedName(initialStation);
        stations = PublicSession.BoardNames(day.Date).Select(StationCatalog.PublishedName)
            .Distinct(StringComparer.Ordinal).OrderByDescending(name => name == initialStation).ToArray();
        if (stations.Contains(initialStation)) selected.Add(initialStation);
        Text = "多站合并可达图 · 公开数据版";
        Font = owner.Font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(486, 370);
        MinimumSize = new Size(420, 345);
        TimetableStyle.WindowChrome(this);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14),
            Margin = Padding.Empty, ColumnCount = 2, RowCount = 5 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < root.RowCount; i++)
            root.RowStyles.Add(i == 3 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var title = new Label { Text = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) +
            "   本地收录 " + stations.Length + " 站，至少勾选两站。",
            AutoSize = true, Margin = new Padding(0, 0, 0, 5) };
        root.Controls.Add(title, 0, 0);
        root.SetColumnSpan(title, 2);
        var clear = new Button { Name = "mergeClearFilter", Margin = new Padding(0, 0, 0, 3) };
        TimetableForm.ConfigureButton(clear, "清除筛选", false);
        input.Margin = new Padding(0, 0, 8, 3);
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        TimetableStyle.Input(input);
        clear.Click += (s, e) => { input.Clear(); input.Focus(); };
        var caption = new Label { Text = "按站名、拼音或电报码筛选", AutoSize = true,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 2) };
        root.Controls.Add(caption, 0, 1);
        root.SetColumnSpan(caption, 2);
        root.Controls.Add(input, 0, 2);
        root.Controls.Add(clear, 1, 2);
        available.Margin = Padding.Empty;
        TimetableStyle.Input(available);
        available.ItemCheck += (s, e) => {
            if (filtering) return;
            string name = (string)available.Items[e.Index];
            if (e.NewValue == CheckState.Checked) selected.Add(name);
            else selected.Remove(name);
            SyncActions();
        };
        root.Controls.Add(available, 0, 3);
        root.SetColumnSpan(available, 2);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            Margin = Padding.Empty, ColumnCount = 1, RowCount = 2 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        feedback.Margin = new Padding(0, 4, 0, 4);
        feedback.MinimumSize = new Size(0, Font.Height + 2);
        bottom.Controls.Add(feedback, 0, 0);
        var actions = new FlowLayoutPanel { Anchor = AnchorStyles.Right, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        var cancel = new Button { DialogResult = DialogResult.Cancel };
        TimetableForm.ConfigureButton(cancel, "取消", false);
        TimetableForm.ConfigureButton(draw, "绘制合并图", true);
        cancel.Margin = new Padding(0, 0, 8, 0);
        draw.Margin = Padding.Empty;
        draw.Enabled = false;
        draw.Click += (s, e) => DialogResult = DialogResult.OK;
        actions.Controls.Add(cancel);
        actions.Controls.Add(draw);
        bottom.Controls.Add(actions, 0, 1);
        root.Controls.Add(bottom, 0, 4);
        root.SetColumnSpan(bottom, 2);
        CancelButton = cancel;
        AcceptButton = draw;
        input.TextChanged += (s, e) => FilterStations();
        FilterStations();
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            feedback.ForeColor = TimetableStyle.Muted;
        });
        Shown += (s, e) => input.Focus();
    }

    private void FilterStations()
    {
        string query = input.Text.Trim();
        var matches = new HashSet<string>(StationCatalog.Suggest(query).Select(s => s.Name), StringComparer.Ordinal);
        filtering = true;
        available.BeginUpdate();
        try
        {
            available.Items.Clear();
            foreach (string name in stations)
                if (name.Contains(query) || matches.Contains(name))
                    available.Items.Add(name, selected.Contains(name));
        }
        finally { available.EndUpdate(); filtering = false; }
        SyncActions();
    }

    private void SyncActions()
    {
        draw.Enabled = selected.Count >= 2;
        string selection = selected.Count == 0 ? "未选择车站" :
            String.Join("、", selected.Take(3)) + (selected.Count > 3 ? "等 " + selected.Count + " 站" : "");
        feedback.Text = selection + "。 " + (stations.Length < 2 || available.Items.Count == 0
            ? "请换个关键词查找其他车站。"
            : "使用本地时刻表绘图。");
    }
}
