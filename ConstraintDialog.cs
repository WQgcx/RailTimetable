using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class ConstraintDialog : Form, IMessageFilter
{
    private readonly DataGridView grid = new DataGridView();
    private readonly Label notice = new Label { AutoSize = true, Dock = DockStyle.Fill };
    private readonly RailRow train;
    private readonly string origin, destination;
    private readonly SmartRailGraph graph;
    private readonly ListBox stationList = new ListBox { Visible = false, TabStop = false,
        IntegralHeight = false, AccessibleName = "必经区间车站候选" };
    private sealed class StationCell : DataGridViewTextBoxCell
    {
        public override Type EditType { get { return typeof(StationEditor); } }
    }
    private sealed class StationEditor : DataGridViewTextBoxEditingControl
    {
        internal bool IsComposing { get; private set; }
        internal event EventHandler CompositionChanged;
        public StationEditor() {}

        protected override void WndProc(ref Message msg)
        {
            const int ImeStart = 0x10d, ImeEnd = 0x10e, KillFocus = 8;
            if (msg.Msg == ImeStart) IsComposing = true;
            base.WndProc(ref msg);
            if (msg.Msg == ImeEnd || msg.Msg == KillFocus) IsComposing = false;
            if ((msg.Msg == ImeStart || msg.Msg == ImeEnd) && CompositionChanged != null)
                CompositionChanged(this, EventArgs.Empty);
        }
    }
    private readonly StationCatalog.Entry[] stations;
    private DataGridViewCell picking;
    private StationEditor editor;
    private bool filling;
    internal RouteConstraint[] Result { get; private set; }

    internal ConstraintDialog(RailRow train, string origin, string destination, RouteConstraint[] prior, Font font)
    {
        this.train = train;
        this.origin = origin;
        this.destination = destination;
        graph = SettlementDataStore.Default.GraphFor(null);
        stations = graph.NodeCodes.Select(StationCatalog.GraphEntry).ToArray();
        Text = train.Train + " · 必经区间";
        TimetableStyle.WindowChrome(this);
        Font = font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(530, 330);
        ClientSize = new Size(710, 380);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var directions = new Label { Text = "按运行方向填写区间。在起站或到站输入部分站名，如“景德”，即可选择匹配的图上车站。",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        root.Controls.Add(directions, 0, 0);
        TimetableStyle.Grid(grid);
        grid.Dock = DockStyle.Fill;
        grid.Margin = Padding.Empty;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        grid.RowTemplate.MinimumHeight = TextRenderer.MeasureText("站", Font).Height + 10;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.MultiSelect = false;
        grid.AccessibleName = "按运行方向排列的必经区间";
        foreach (var header in new[] { "起站", "经由线路", "到站" }) {
            var column = new DataGridViewTextBoxColumn { HeaderText = header, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (header != "经由线路") column.CellTemplate = new StationCell();
            grid.Columns.Add(column);
        }
        var delete = new DataGridViewButtonColumn { HeaderText = "", Text = "删除", UseColumnTextForButtonValue = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells };
        grid.Columns.Add(delete);
        grid.CurrentCellChanged += (s,e) => HideStations();
        grid.Scroll += (s,e) => HideStations();
        grid.ColumnWidthChanged += (s,e) => HideStations();
        grid.CellEndEdit += (s,e) => { if (!stationList.ContainsFocus) HideStations(); };
        grid.EditingControlShowing += SuggestNames;
        grid.CellContentClick += (s, e) => {
            if (e.RowIndex >= 0 && e.ColumnIndex == delete.Index) grid.Rows.RemoveAt(e.RowIndex);
        };
        if (prior != null)
            foreach (var section in prior) grid.Rows.Add(Display(section.From), section.Line, Display(section.To));
        if (grid.Rows.Count == 0) grid.Rows.Add();
        root.Controls.Add(grid, 0, 1);
        notice.AccessibleName = "区间填写提示";
        root.Controls.Add(notice, 0, 2);
        var actions = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3,
            Margin = new Padding(0, 8, 0, 0) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var add = new Button { Text = "添加区间", AutoSize = true, Anchor = AnchorStyles.Left };
        var save = new Button { Text = "应用", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        TimetableStyle.Button(add, false);
        TimetableStyle.Button(save, true);
        TimetableStyle.Button(cancel, false);
        add.Click += (s, e) => {
            int i = grid.Rows.Add();
            grid.CurrentCell = grid.Rows[i].Cells[0];
            grid.Focus();
        };
        save.Click += (s,e) => SaveConstraints();
        actions.Controls.Add(add, 0, 0);
        actions.Controls.Add(save, 1, 0);
        actions.Controls.Add(cancel, 2, 0);
        CancelButton = cancel;
        root.Controls.Add(actions, 0, 3);
        Controls.Add(stationList);
        TimetableStyle.Input(stationList);
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            directions.ForeColor = TimetableStyle.Muted;
            notice.ForeColor = TimetableStyle.Error;
            delete.FlatStyle = TimetableStyle.Current == TimetableTheme.Night && !SystemInformation.HighContrast
                ? FlatStyle.Flat : FlatStyle.Standard;
            if (grid.EditingControl != null) {
                grid.EditingControl.BackColor = TimetableStyle.Paper;
                grid.EditingControl.ForeColor = TimetableStyle.Ink;
            }
        });
        stationList.MouseDown += (s,e) => {
            int index = stationList.IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Left && index >= 0) PickStation(index);
        };
        Resize += (s,e) => HideStations();
        Deactivate += (s,e) => HideStations();
        Shown += (s,e) => Application.AddMessageFilter(this);
        Disposed += (s,e) => Application.RemoveMessageFilter(this);
    }

    private static bool StationColumn(int index) { return index == 0 || index == 2; }

    private string Display(string code)
    {
        if (code.StartsWith("@", StringComparison.Ordinal))
        {
            string node = code.Substring(1);
            return graph.Positions.ContainsKey(node) ? code :
                StationCatalog.GraphLabel(graph.Positions.ContainsKey(code) ? graph.NodeName(code) : node);
        }
        string station = StationCatalog.NameFor(code);
        return graph.Positions.ContainsKey("@" + station) ? code : station;
    }

    private void SuggestNames(object sender, DataGridViewEditingControlShowingEventArgs e)
    {
        if (editor != null) {
            editor.TextChanged -= StationTextChanged;
            editor.CompositionChanged -= StationTextChanged;
        }
        var edit = e.Control as TextBox;
        editor = e.Control as StationEditor;
        if (edit == null) return;
        e.CellStyle.BackColor = TimetableStyle.Paper;
        e.CellStyle.ForeColor = TimetableStyle.Ink;
        edit.AutoCompleteMode = AutoCompleteMode.None;
        edit.Multiline = false;
        if (editor != null) {
            edit.AutoCompleteSource = AutoCompleteSource.None;
            editor.TextChanged += StationTextChanged;
            editor.CompositionChanged += StationTextChanged;
            return;
        }
        string station = Convert.ToString(grid.CurrentRow.Cells[0].Value).Trim();
        string code = graph.FindNode(station);
        IEnumerable<string> names = graph.Names;
        if (code != null && graph.Positions.ContainsKey(code))
            names = graph.Positions[code].Select(pos => graph.Names[pos.Line]);
        string from = code!=null && graph.Positions.ContainsKey(code) ? graph.NodeName(code) : null;
        string end = graph.FindNode(Convert.ToString(grid.CurrentRow.Cells[2].Value).Trim());
        string to = end!=null && graph.Positions.ContainsKey(end) ? graph.NodeName(end) : null;
        names=names.Where(line=>!ParallelSection.TrainForbids(train.Train,line,from,to) &&
                TrunkRules.Conflict(TrunkRules.For(train),line,from,to)==null);
        var hints = new AutoCompleteStringCollection();
        hints.AddRange(names.Distinct().OrderBy(line => line).ToArray());
        edit.AutoCompleteCustomSource = hints;
        edit.AutoCompleteSource = AutoCompleteSource.CustomSource;
        edit.AutoCompleteMode = AutoCompleteMode.Suggest;
    }

    private void StationTextChanged(object sender, EventArgs e)
    {
        if (filling || editor == null || !editor.Focused || grid.CurrentCell == null) return;
        if (editor.IsComposing || string.IsNullOrWhiteSpace(editor.Text)) { HideStations(); return; }
        if (picking == null && editor.Text == Convert.ToString(grid.CurrentCell.Value)) return;
        ShowStations();
    }

    private void ShowStations()
    {
        var cell = grid.CurrentCell;
        if (cell == null || !StationColumn(cell.ColumnIndex) || grid.EditingControl != editor || editor == null) return;
        string line = Convert.ToString(cell.OwningRow.Cells[1].Value).Trim();
        IEnumerable<StationCatalog.Entry> options = stations;
        if (line.Length > 0 && graph.Names.Contains(line))
            options = options.Where(st => graph.Positions[st.Code].Any(p => graph.Names[p.Line] == line) &&
                !ParallelSection.TrainForbids(train.Train,line,graph.NodeName(st.Code),null));
        var items = StationCatalog.MatchEntries(options, editor.Text);
        if (items.Length == 0) { HideStations(); return; }
        picking = cell;
        stationList.BeginUpdate();
        try {
            stationList.Items.Clear();
            stationList.Items.AddRange(items);
            stationList.SelectedIndex = -1;
            stationList.TopIndex = 0;
        } finally { stationList.EndUpdate(); }
        var bounds = RectangleToClient(grid.RectangleToScreen(grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true)));
        int height = Math.Min(8, items.Length) * stationList.GetItemRectangle(0).Height + 4;
        bool above = ClientSize.Height - bounds.Bottom < height && bounds.Top > ClientSize.Height - bounds.Bottom;
        height = Math.Min(height, above ? bounds.Top : ClientSize.Height - bounds.Bottom);
        if (height <= 0) { HideStations(); return; }
        int width = Math.Min(ClientSize.Width, Math.Max(bounds.Width, TextRenderer.MeasureText(
            items.OrderByDescending(st => st.ToString().Length).First().ToString(), Font).Width + SystemInformation.VerticalScrollBarWidth + 12));
        stationList.SetBounds(Math.Min(bounds.Left, ClientSize.Width - width), above ? bounds.Top - height : bounds.Bottom, width, height);
        stationList.Show();
        stationList.BringToFront();
    }

    private void HideStations()
    {
        picking = null;
        stationList.Hide();
    }

    private void PickStation(int index)
    {
        var cell = picking;
        if (cell == null || cell != grid.CurrentCell || index < 0 || index >= stationList.Items.Count) return;
        string value = Display(((StationCatalog.Entry)stationList.Items[index]).Code);
        filling = true;
        try {
            HideStations();
            grid.Focus();
            grid.BeginEdit(false);
            var text = grid.EditingControl as TextBox;
            if (text != null) { text.Text = value; text.SelectionStart = value.Length; }
            grid.NotifyCurrentCellDirty(true);
            grid.EndEdit();
        } finally { filling = false; }
    }

    public bool PreFilterMessage(ref Message msg)
    {
        if (!Visible || grid.CurrentCell == null || !StationColumn(grid.CurrentCell.ColumnIndex)) return false;
        if (picking != null && (msg.Msg == 0x201 || msg.Msg == 0x204 || msg.Msg == 0xa1)
            && msg.HWnd != stationList.Handle && msg.HWnd != grid.Handle && (editor == null || msg.HWnd != editor.Handle))
            HideStations();
        if (!grid.ContainsFocus && !stationList.ContainsFocus) return false;
        if (editor == null || editor.IsComposing || msg.Msg != 0x100 || Control.ModifierKeys != Keys.None) return false;
        Keys key = (Keys)msg.WParam.ToInt32();
        if (picking == null && (key == Keys.Down || key == Keys.Up) && !string.IsNullOrWhiteSpace(editor.Text)) ShowStations();
        if (picking == null) return false;
        if (key == Keys.Down || key == Keys.Up) {
            stationList.SelectedIndex = key == Keys.Down ? Math.Min(stationList.SelectedIndex + 1, stationList.Items.Count - 1)
                : Math.Max(0, stationList.SelectedIndex - 1);
            return true;
        }
        if (key == Keys.Enter && stationList.SelectedIndex >= 0) { PickStation(stationList.SelectedIndex); return true; }
        if (key == Keys.Escape) { HideStations(); editor.Focus(); return true; }
        if (key == Keys.Enter || key == Keys.Tab) HideStations();
        return false;
    }

    private void SaveConstraints()
    {
        grid.EndEdit();
        var constraints = new List<RouteConstraint>();
        try
        {
            foreach (DataGridViewRow row in grid.Rows)
            {
                var values = row.Cells.Cast<DataGridViewCell>().Take(3).Select(c => Convert.ToString(c.Value).Trim()).ToArray();
                if (values.All(string.IsNullOrEmpty)) continue;
                int missing = Array.FindIndex(values, string.IsNullOrEmpty);
                if (missing >= 0)
                {
                    grid.CurrentCell = row.Cells[missing];
                    throw new ArgumentException("第 " + (row.Index + 1) + " 条区间缺少" + grid.Columns[missing].HeaderText + "。");
                }
                constraints.Add(new RouteConstraint { From = values[0], Line = values[1], To = values[2] });
            }
            Result = constraints.Count == 0 ? new RouteConstraint[0] :
                SmartSearch.CreateWithConstraints(train, origin, destination, constraints.ToArray()).State.Constraints;
            DialogResult = DialogResult.OK;
        }
        catch (ArgumentException ex) { notice.Text = ex.Message; }
        catch (InvalidDataException ex) { notice.Text = ex.Message; }
        catch (IOException ex) { notice.Text = ex.Message; }
    }
}
