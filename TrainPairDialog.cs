using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class TrainPairDialog : Form
{
    private sealed class Choice
    {
        internal TrainMapTrip Open;
        internal RailRow Visit;
        internal bool Reverse;
        internal string Code { get { return Open != null ? Open.Train : Visit.Train; } }
        internal bool Matches(string query)
        {
            return Code.IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0 ||
                (Open != null && Open.Rows.Any(row => row.Train.IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0));
        }

        public override string ToString()
        {
            string prefix = Reverse ? "反向  " : "";
            if (Open != null)
            {
                var aliases = Open.Rows.SelectMany(call=>call.Train.Split('/')).Except(Code.Split('/')).ToArray();
                return prefix + Open.Description + (aliases.Length == 0 ? "" : "   ·   另用 " + String.Join("/",aliases)) + "   ·   已查看";
            }
            var r = Visit;
            string clock = !String.IsNullOrEmpty(r.Departure) ? r.Departure + " 开" :
                !String.IsNullOrEmpty(r.Arrival) ? r.Arrival + " 到" : "";
            return prefix + r.Train + "  " + (r.Origin.Length == 0 ? "—" : r.Origin) + " → " +
                (r.Destination.Length == 0 ? "—" : r.Destination) + "   ·   " + r.Station + " " + clock + "   ·   待查看";
        }
    }

    private readonly TrainMapTrip first;
    private readonly DateTime boardDay;
    private readonly List<Choice> choices = new List<Choice>();
    private readonly SearchTextBox code = new SearchTextBox { Name = "pairCode", AccessibleName = "另一趟车的车次号", AutoSize = false };
    private readonly DateTimePicker date = new DateTimePicker { Name = "pairDate", Format = DateTimePickerFormat.Custom,
        CustomFormat = "yyyy-MM-dd" };
    private readonly Label dateLabel = new Label { AutoSize = true, Margin = new Padding(0,0,0,4) };
    private readonly Label hint = new Label { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0,8,0,8) };
    private readonly ListBox list = new ListBox { Name = "pairChoices", AccessibleName = "候选车次",
        IntegralHeight = false, HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Top, Margin = Padding.Empty };
    private readonly Label empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Padding = new Padding(12), Visible = false };
    private readonly Button draw = new Button { Name = "pairDraw", Margin = Padding.Empty };
    private readonly LinkLabel clear = new LinkLabel { Text = "重新输入", AutoSize = true, Anchor = AnchorStyles.Left };
    private TrainMapTrip result;
    private DateTime directDay;
    private bool syncing, error;
    private CancellationTokenSource request;

    internal static TrainMapTrip Pick(Form owner, TrainMapTrip first, IList<TrainMapTrip> openTrips,
        IList<RailRow> board, DateTime boardDay)
    {
        using (var dialog = new TrainPairDialog(owner, first, openTrips, board, boardDay))
            return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.result : null;
    }

    private TrainPairDialog(Form owner, TrainMapTrip first, IList<TrainMapTrip> openTrips,
        IList<RailRow> board, DateTime boardDay)
    {
        this.first = first;
        this.boardDay = boardDay.Date;
        PublicPeriod.Bind(date);
        directDay = PublicPeriod.Contains(first.Day) ? first.Day : first.QueryDay;
        LoadChoices(openTrips, board);
        Text = "合并两趟车的路径 · 公开数据版";
        Font = owner.Font;
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        ClientSize = new Size(600,384);
        MinimumSize = new Size(480,350);
        TimetableStyle.WindowChrome(this);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 6 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        for (int i = 0; i < root.RowCount; i++)
            root.RowStyles.Add(i == 3 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var current = new Label { Text = "已选    " + first.Description, Dock = DockStyle.Fill, AutoSize = true,
            Padding = new Padding(10,9,10,9), Margin = new Padding(0,0,0,12) };
        root.Controls.Add(current,0,0);
        root.SetColumnSpan(current,2);
        var caption = new Label { Text = "另一趟车的车次号", AutoSize = true, Margin = new Padding(0,0,0,4) };
        root.Controls.Add(caption,0,1);
        root.Controls.Add(dateLabel,1,1);
        var field = new FilterFieldFrame(code,true) { Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0,0,12,10) };
        var calendar = new FilterFieldFrame(date) { Dock = DockStyle.Fill, Margin = new Padding(0,0,0,10) };
        root.Controls.Add(field,0,2);
        root.Controls.Add(calendar,1,2);
        Action sizeFields = delegate {
            root.ColumnStyles[1].Width = TextRenderer.MeasureText("8888-88-88",date.Font).Width +
                SystemInformation.VerticalScrollBarWidth + 32;
            field.Height = calendar.Height = Math.Max(code.PreferredHeight,date.PreferredHeight);
            // Reserve room for wrapped descriptions and at least four choices with larger fonts.
            var screen = Screen.FromControl(owner).WorkingArea;
            MinimumSize = new Size(Math.Min(screen.Width,Math.Max(480,Width-ClientSize.Width + Font.Height*20 + 70)),
                Math.Min(screen.Height,Math.Max(350,Height-ClientSize.Height + Font.Height*12 + 118)));
        };
        sizeFields();
        Shown += (s,e) => { sizeFields(); FitRows(); code.Focus(); };
        TimetableStyle.Input(list);
        var candidates = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        candidates.Controls.AddRange(new Control[]{empty,list});
        candidates.Resize += (s,e) => FitRows();
        list.ClientSizeChanged += (s,e) => FitRows();
        root.Controls.Add(candidates,0,3);
        root.SetColumnSpan(candidates,2);
        root.Controls.Add(hint,0,4);
        root.SetColumnSpan(hint,2);
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        var cancel = new Button { DialogResult = DialogResult.Cancel, Margin = new Padding(0,0,8,0) };
        TimetableForm.ConfigureButton(cancel,"取消",false);
        TimetableForm.ConfigureButton(draw,"合并绘图",true);
        TimetableStyle.Link(clear);
        clear.Margin = new Padding(0,0,18,0);
        actions.Controls.AddRange(new Control[]{draw,cancel,clear});
        root.Controls.Add(actions,0,5);
        root.SetColumnSpan(actions,2);
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            current.BackColor = TimetableStyle.Panel;
            empty.BackColor = TimetableStyle.Stripe;
            empty.ForeColor = TimetableStyle.Muted;
            hint.ForeColor = error ? TimetableStyle.Error : TimetableStyle.Muted;
        });
        CancelButton = cancel;
        AcceptButton = code.SearchButton = draw;
        code.TextChanged += (s,e) => { if (!syncing) Filter(); };
        date.ValueChanged += (s,e) => { if (!syncing) { directDay = date.Value.Date; Filter(); } };
        list.SelectedIndexChanged += (s,e) => { if (!syncing) SelectChoice(); };
        list.MouseDoubleClick += (s,e) => {
            if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) draw.PerformClick();
        };
        clear.LinkClicked += (s,e) => { code.Clear(); code.Focus(); };
        draw.Click += async (s,e) => await Confirm();
        FormClosed += (s,e) => { if (request != null) request.Cancel(); };
        Filter();
    }

    private void LoadChoices(IList<TrainMapTrip> openTrips, IList<RailRow> board)
    {
        var viewed = PublicSession.ViewedRoutes()
            .Where(rows => TrainMapTrip.CanDraw(rows) && rows[0].OriginDate.HasValue)
            .Select(rows => new TrainMapTrip(rows[0].Train, rows[0].OriginDate.Value, rows, true));
        foreach (var trip in (openTrips ?? new TrainMapTrip[0]).Concat(viewed)
            .Where(t => PublicPeriod.Contains(t.Day)).OrderByDescending(t => t.Complete))
        {
            if (first.SameService(trip) || choices.Any(c => trip.SameService(c.Open))) continue;
            choices.Add(new Choice { Open = trip, Reverse = Reverse(trip.Rows.First().Station,trip.Rows.Last().Station) });
        }
        var complete = choices.Select(c => c.Open).Concat(new[]{first}).Where(t => t.Complete).ToArray();
        if (!PublicPeriod.Contains(boardDay)) return;
        foreach (var visit in board ?? new RailRow[0])
        {
            if (complete.Any(t => TrainLookup.FindMapVisitOrRevision(visit,t.Rows,boardDay) >= 0)) continue;
            choices.Add(new Choice { Visit = visit, Reverse = Reverse(visit.Origin,visit.Destination) });
        }
    }

    private bool Reverse(string origin, string destination)
    {
        return StationCatalog.PublishedName(origin) == first.Rows.Last().Station &&
            StationCatalog.PublishedName(destination) == first.Rows.First().Station;
    }

    private string Train { get { return code.Text.Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant(); } }

    private TrainMapTrip ViewedTrip(Choice item)
    {
        if (item != null) return item.Open;
        string train = Train;
        var matches = choices.Select(c => c.Open).Concat(new[] { first })
            .Where(t => t != null && t.Complete && t.Day == directDay &&
                (t.Train == train || t.Rows.Any(r => r.Train == train || r.Train.Split('/').Contains(train)))).Take(2).ToArray();
        // A single previously opened result is not sufficient evidence when
        // the same number has two schedules in the published daily feed.
        return matches.Length == 1 && PublicPeriod.Contains(directDay) &&
            !GtfsStore.Current.AmbiguousNumber(train,directDay) ? matches[0] : null;
    }

    private void Filter()
    {
        string query = Train;
        syncing = true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            list.Items.AddRange(choices.Where(c => c.Matches(query))
                .OrderByDescending(c => c.Code == query).ThenByDescending(c => c.Reverse)
                .ThenByDescending(c => c.Open != null).Cast<object>().ToArray());
            list.SelectedIndex = -1;
        }
        finally { list.EndUpdate(); syncing = false; }
        empty.Text = choices.Count == 0 ? "暂无可选车次，可在上方输入车次号。" : "列表中没有匹配车次，仍可按始发日期查询。";
        empty.Visible = list.Items.Count == 0;
        list.Visible = list.Items.Count != 0;
        FitRows();
        SelectChoice();
    }

    // The horizontal scrollbar can appear as the filter changes, even without a resize.
    private void FitRows()
    {
        if (list.Parent == null || !list.Visible) return;
        int available = list.Parent.ClientSize.Height;
        int border = list.Height - list.ClientSize.Height;
        if (available > border) list.Height = available - (available - border) % list.ItemHeight;
    }

    private void SelectChoice()
    {
        var item = list.SelectedItem as Choice;
        syncing = true;
        try
        {
            if (item != null) { code.Text = item.Code; code.SelectAll(); }
            date.Value = item == null ? directDay : item.Open == null ? boardDay : item.Open.Day;
            dateLabel.Text = date.AccessibleName = item == null ? "始发日期" :
                item.Open == null ? "站表日期" : item.Open.Complete ? "始发日期" : "查询日期";
            date.Enabled = item == null;
        }
        finally { syncing = false; }
        draw.Enabled = clear.Enabled = Train.Length > 0;
        bool viewed = ViewedTrip(item) != null;
        draw.Text = viewed || Train.Length == 0 ? "合并绘图" : "查看并合并";
        Message(viewed ? "使用本次已查看的时刻表，无需联网。" : Train.Length == 0 ?
            "选择另一趟车，或输入完整车次号和始发日期。已查看的时刻表可直接合并。" :
            "点击“查看并合并”只查询这一趟车的全程表。");
    }

    private void Message(string text, bool failure = false)
    {
        error = failure;
        hint.ForeColor = error ? TimetableStyle.Error : TimetableStyle.Muted;
        hint.Text = text;
    }

    private async Task Confirm()
    {
        if (request != null) return;
        var item = list.SelectedItem as Choice;
        string train = Train;
        request = new CancellationTokenSource();
        var token = request.Token;
        code.Enabled = date.Enabled = list.Enabled = clear.Enabled = draw.Enabled = false;
        try
        {
            PublicPeriod.Require(first.QueryDay);
            TrainMapTrip trip = ViewedTrip(item);
            if (trip == null)
            {
                DateTime day = item == null ? directDay : boardDay;
                PublicPeriod.Require(day);
                Message("正在查看 " + train + " 的全程时刻表…");
                var stops = item == null ? await TrainLookup.QueryForUserAsync(this,train,day,token) :
                    await TrainLookup.FromStationAsync(item.Visit,boardDay,token);
                token.ThrowIfCancellationRequested();
                if (!TrainMapTrip.CanDraw(stops))
                {
                    Message("未取得可绘制的全程表。可先在详情里查出至少两个停站，再从列表选择。",true);
                    return;
                }
                trip = new TrainMapTrip(train,day,stops,true);
            }
            PublicPeriod.Require(trip.QueryDay);
            if (first.SameService(trip))
            {
                Message("这趟车已选，请选择另一趟车。",true);
                return;
            }
            result = trip;
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) { if (!token.IsCancellationRequested) Message("查询已停止，可重新查询。",true); }
        catch (Exception ex) { if (!token.IsCancellationRequested) Message(ex.Message,true); }
        finally
        {
            request.Dispose();
            request = null;
            if (!IsDisposed && !Disposing && !token.IsCancellationRequested)
            {
                code.Enabled = list.Enabled = clear.Enabled = draw.Enabled = true;
                date.Enabled = item == null;
            }
        }
    }
}
