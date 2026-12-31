using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class RouteWindow : Form
{
    private readonly RailRow selected;
    private readonly DateTime stationDate;
    private readonly RailRow[] stationBoard;
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly DataGridView grid = new DataGridView();
    private readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    private readonly LinkLabel retry = new LinkLabel { AutoSize = true, Anchor = AnchorStyles.Right,
        Visible = false, Text = "重新查询" };
    private readonly Button export = new Button();
    private readonly Button pathMap = new Button { Name = "trainPathMap" };
    private readonly Button pairMap = new Button { Name = "pairPathMap" };
    private readonly List<RailRow> rows = new List<RailRow>();
    private int matchedIndex = -1;
    private bool loading;

    private bool ClosedAlready { get { return IsDisposed || Disposing || lifetime.IsCancellationRequested; } }
    private DateTime OriginDay { get { return rows.Count == 0 ? stationDate : rows[0].OriginDate ?? stationDate; } }
    private static string DateText(DateTime day) { return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

    private static bool CheckDate(Form owner, DateTime day)
    {
        try { PublicPeriod.Require(day); return true; }
        catch (ArgumentException ex)
        {
            MessageBox.Show(owner, ex.Message, "预售期限制", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
    }

    internal static void Open(Form owner, RailRow selected, DateTime stationDate, IList<RailRow> board = null)
    {
        if (!CheckDate(owner, stationDate)) return;
        foreach (var window in owner.OwnedForms.OfType<RouteWindow>())
        {
            var other = window.selected;
            if (window.ClosedAlready || window.stationDate != stationDate.Date || other.Train != selected.Train ||
                other.TrainNo != selected.TrainNo || other.OriginDate != selected.OriginDate ||
                other.Station != selected.Station || other.Arrival != selected.Arrival || other.Departure != selected.Departure ||
                other.Origin != selected.Origin || other.Destination != selected.Destination) continue;
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
            return;
        }
        new RouteWindow(owner, selected, stationDate.Date, board).Show(owner);
    }

    private TrainMapTrip Snapshot()
    {
        return TrainMapTrip.CanDraw(rows) ? new TrainMapTrip(selected.Train, stationDate, rows, true) : null;
    }

    internal static void DrawPath(Form owner, TrainMapTrip first, bool pair, IList<RailRow> board, DateTime day)
    {
        if (first == null || !CheckDate(owner, day) || !CheckDate(owner, first.QueryDay)) return;
        if (!pair) { ReachabilityWindow.OpenTrips(owner, first); return; }
        var main = owner is RouteWindow ? owner.Owner : owner;
        var others = (main ?? owner).OwnedForms.OfType<RouteWindow>()
            .Where(w => w != owner && !w.ClosedAlready && PublicPeriod.Contains(w.OriginDay))
            .Select(w => w.Snapshot()).Where(trip => trip != null && !first.SameService(trip)).ToList();
        var second = TrainPairDialog.Pick(owner, first, others, board, day);
        if (second != null && !owner.IsDisposed && CheckDate(owner, first.QueryDay) && CheckDate(owner, second.QueryDay))
            ReachabilityWindow.OpenTrips(owner, first, second);
    }

    private RouteWindow(Form owner, RailRow row, DateTime date, IList<RailRow> board)
    {
        selected = row.Copy();
        stationDate = date;
        stationBoard = board == null ? new RailRow[0] : board.ToArray();
        Text = row.Train + " · 列车时刻表 · 公开数据版";
        TimetableStyle.WindowChrome(this);
        Font = owner.Font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(680, 430);
        ClientSize = new Size(880, 530);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        var header = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(18, 12, 18, 12) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 4; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        string fullTitle = row.Train + "  列车时刻表";
        var title = new Label { Text = fullTitle, Dock = DockStyle.Fill,
            AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font.FontFamily, 18, FontStyle.Bold), Margin = Padding.Empty };
        title.SizeChanged += (s, e) => title.Text = title.Width >= TextRenderer.MeasureText(fullTitle, title.Font).Width ?
            fullTitle : row.Train;
        header.Controls.Add(title, 0, 0);
        TimetableForm.ConfigureButton(pathMap, "路径图", false);
        TimetableForm.ConfigureButton(pairMap, "合并绘图", false);
        TimetableForm.ConfigureButton(export, "导出 CSV", false);
        pathMap.AccessibleDescription = "用当前时刻表绘制列车路径";
        pairMap.AccessibleDescription = "再选一趟列车，合并绘制往返路径";
        pathMap.Anchor = pairMap.Anchor = export.Anchor = AnchorStyles.Right;
        pathMap.Enabled = pairMap.Enabled = export.Enabled = false;
        pathMap.Click += (s, e) => DrawPath(this, Snapshot(), false, stationBoard, stationDate);
        pairMap.Click += (s, e) => DrawPath(this, Snapshot(), true, stationBoard, stationDate);
        export.Click += (s, e) => {
            if (CheckDate(this, stationDate))
                TimetableForm.SaveResults(this, rows.ToList(), selected.Train.Replace('/','-') + "_" + DateText(OriginDay) + "_全程时刻表.csv");
        };
        header.Controls.Add(pathMap, 1, 0);
        header.Controls.Add(pairMap, 2, 0);
        header.Controls.Add(export, 3, 0);
        root.Controls.Add(header, 0, 0);
        var info = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(18, 10, 18, 10) };
        info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        info.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.Text = "正在查看 " + row.Train + " 的全程时刻表…";
        TimetableStyle.Link(retry);
        retry.LinkClicked += async (s, e) => await LoadRoute();
        info.Controls.Add(status, 0, 0);
        info.Controls.Add(retry, 1, 0);
        root.Controls.Add(info, 0, 1);
        TimetableForm.ConfigureGrid(grid, () => TimetableView.FullRoute);
        grid.AccessibleName = "沿途停站及到发时刻";
        grid.Margin = new Padding(18, 0, 18, 12);
        root.Controls.Add(grid, 0, 2);
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            header.BackColor = TimetableStyle.Header;
            title.ForeColor = TimetableStyle.HeaderText;
            info.BackColor = TimetableStyle.Panel;
            HighlightSelectedStation();
        });
        TimetableGridLayout.ReserveRows(this, root, grid, grid, 2);
        Shown += async (s, e) => await LoadRoute();
    }

    private async Task LoadRoute()
    {
        if (loading || ClosedAlready || rows.Count != 0) return;
        loading = true;
        retry.Visible = false;
        status.Text = "正在查看 " + selected.Train + " 的全程时刻表…";
        try
        {
            PublicPeriod.Require(stationDate);
            var route = await TrainLookup.FromStationAsync(selected, stationDate, lifetime.Token);
            if (ClosedAlready) return;
            PublicPeriod.Require(stationDate);
            if (route == null || route.Count < 2)
            {
                status.Text = "未取得该车次的全程表，可稍后重试。";
                return;
            }
            matchedIndex = TrainLookup.FindMapVisit(selected, route, stationDate);
            rows.AddRange(route);
            for (int i = 0; i < rows.Count; i++)
                grid.Rows.Add(TimetableCsv.Values(i + 1, rows[i]));
            HighlightSelectedStation();
            grid.ClearSelection();
            export.Enabled = true;
            pathMap.Enabled = pairMap.Enabled = TrainMapTrip.CanDraw(rows);
            status.Text = route[0].Station + " → " + route[route.Count - 1].Station + "   ·   " +
                route.Count + " 站   ·   " + DateText(OriginDay) + " 始发\r\n" + (route[0].IsRailGo ? "" : "本地时刻表 · ") + TimetableCsv.Source(route[0]);
            if (matchedIndex < 0) status.Text += "   ·   本站时刻按全程表显示";
        }
        catch (OperationCanceledException) { if (!ClosedAlready) status.Text = "已取消查看全程表。"; }
        catch (Exception ex) { if (!ClosedAlready) status.Text = "未取得全程表。" + ex.Message; }
        finally
        {
            loading = false;
            if (!ClosedAlready) retry.Visible = rows.Count == 0 && PublicPeriod.Contains(stationDate);
        }
    }

    private void HighlightSelectedStation()
    {
        if (matchedIndex >= 0 && matchedIndex < grid.Rows.Count)
            grid.Rows[matchedIndex].DefaultCellStyle.BackColor = TimetableStyle.Matched;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        lifetime.Cancel();
        base.OnFormClosed(e);
        lifetime.Dispose();
    }
}
