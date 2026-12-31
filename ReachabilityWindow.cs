using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ReachabilityWindow : Form
{
    private readonly string[] stations;
    private readonly TrainMapTrip[] trips;
    private readonly Label title;
    private readonly ToolTip stationList = new ToolTip();
    private readonly DateTime day;
    private readonly int sessionRevision;
    private readonly Label status = new Label { Name = "mapStatus", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button stop = new Button();
    private Dictionary<string,int> confirmedPrices=new Dictionary<string,int>();
    private bool canQuote;
    private readonly Button save = new Button();
    private readonly Button review = new Button { Name = "mapReviewRoutes", Visible = false };
    private readonly TableLayoutPanel pendingBar = new TableLayoutPanel { Name = "mapPendingBar",
        AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Visible = false,
        Margin = Padding.Empty, Padding = new Padding(12, 4, 12, 5) };
    private readonly LinkLabel pendingLink = new LinkLabel { Name = "mapPendingLink", AutoSize = true,
        Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
    private readonly Label pendingSample = new Label { Name = "mapPendingSample", AutoSize = true,
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    private Dictionary<string,ReachabilityLeg> routeChoices = new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
    private Dictionary<string,ReachabilityLeg> retryChoices;
    private ReachabilityMap sourceMap;
    private MapReview appliedReview=new MapReview(),retryReview;
    private readonly ReachabilityCanvas canvas = new ReachabilityCanvas();
    private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
    private readonly CancellationTokenSource windowLifetime = new CancellationTokenSource();
    private readonly System.Windows.Forms.Timer redraw = new System.Windows.Forms.Timer { Interval = 1200 };
    private ReachabilityMap latest, rendered, failedPreview;
    private bool building = true, layingOut, saving;

    internal static void Open(Form owner, string station, DateTime day, List<RailRow> board)
    {
        OpenMerged(owner, new[] { station }, day, station, board);
    }

    internal static void OpenTrips(Form owner,params TrainMapTrip[] trips)
    {
        if(trips==null || trips.Length<1 || trips.Length>2 || trips.Any(t=>t==null))
            throw new ArgumentException("请选择一趟或两趟车。");
        if(trips.Length==2 && trips[0].SameService(trips[1]))throw new ArgumentException("请选择不同的车次。");
        if (trips.Any(t => !InPeriod(owner,t.QueryDay))) return;
        // Reopening the exact same snapshots keeps any manual route edits intact.
        var existing=owner.OwnedForms.OfType<ReachabilityWindow>().FirstOrDefault(w=>
            w.trips!=null && w.trips.Length==trips.Length && w.trips.Select((t,i)=>t.SameSnapshot(trips[i])).All(v=>v));
        if(existing!=null)
        {
            if(existing.WindowState==FormWindowState.Minimized)existing.WindowState=FormWindowState.Normal;
            existing.Activate();return;
        }
        new ReachabilityWindow(owner,new string[0],trips[0].Day,trips).Show(owner);
    }

    private static bool InPeriod(Form owner, DateTime day)
    {
        try { PublicPeriod.Require(day); return true; }
        catch (ArgumentException ex)
        {
            MessageBox.Show(owner, ex.Message, "预售期提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
    }

    internal static void OpenMerged(Form owner, string[] stations, DateTime day, string knownStation, List<RailRow> board)
    {
        if (!InPeriod(owner, day)) return;
        var selected = stations.Select(StationCatalog.PublishedName).Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Length == 0) throw new ArgumentException("请先选择车站。", "stations");
        var set = new HashSet<string>(selected, StringComparer.Ordinal);
        // A newly viewed timetable must be reflected on the next drawing.
        // Keep any older map and its manual edits in their own window.
        int revision = PublicSession.Revision;
        var existing = owner.OwnedForms.OfType<ReachabilityWindow>().FirstOrDefault(w =>
            w.trips == null && w.day == day.Date && w.sessionRevision == revision &&
            set.SetEquals(w.stations) && (w.building || (w.latest != null && !w.latest.Stopped)));
        if (existing != null)
        {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            existing.Activate();
            return;
        }
        new ReachabilityWindow(owner, selected, day.Date).Show(owner);
    }

    private ReachabilityWindow(Form owner, string[] stations, DateTime day,
        TrainMapTrip[] trips=null)
    {
        sessionRevision = PublicSession.Revision;
        this.trips=trips;
        this.stations = stations;
        this.day = day;
        string names = String.Join(ReachabilityDrawing.StationSeparator, trips==null ? stations : trips.Select(t=>t.Train).ToArray());
        Text = names + (trips!=null ? " · 列车路径图" : stations.Length == 1 ? " · 铁路可达地图" : " · 铁路合并可达图") + " · 公开数据版";
        Font = owner.Font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(960, 660);
        MinimumSize = new Size(650, 400);
        TimetableStyle.WindowChrome(this);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var bar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 5,
            Margin = Padding.Empty, Padding = new Padding(12, 6, 12, 6) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        title = new Label { Text = names + "   /   " + day.ToString("yyyy-MM-dd"), Name = "mapTitle",
            AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font, FontStyle.Bold) };
        if(trips!=null)UpdateTrainTitle(trips);
        else stationList.SetToolTip(title,title.Text);
        var zoom = new ComboBox { Name = "mapZoom", DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "图像缩放",
            Anchor = AnchorStyles.Right, Margin = new Padding(4, 0, 8, 0) };
        zoom.Items.Add("适应窗口");
        foreach (int percent in ReachabilityCanvas.ZoomPercents) zoom.Items.Add(percent + "%");
        zoom.MaxDropDownItems = zoom.Items.Count;
        stationList.SetToolTip(zoom, "按住鼠标左键拖动地图，按 Ctrl 并滚动滚轮可围绕鼠标位置缩放。");
        zoom.Width = TextRenderer.MeasureText("适应窗口", Font).Width + SystemInformation.VerticalScrollBarWidth + 18;
        TimetableStyle.Input(zoom);
        TimetableStyle.NativeCombo(zoom);
        zoom.SelectedIndexChanged += (s, e) => {
            if (zoom.SelectedIndex >= 0)
                canvas.SetScale(zoom.SelectedIndex == 0 ? 0 : ReachabilityCanvas.ZoomPercents[zoom.SelectedIndex - 1] / 100f);
        };
        zoom.SelectionChangeCommitted += (s,e) => { if(zoom.SelectedIndex==0)canvas.SetScale(0); };
        canvas.WheelZoomed += index => zoom.SelectedIndex = index + 1;
        zoom.SelectedIndex = 0;
        TimetableForm.ConfigureButton(stop, "停止", false);
        if(trips!=null)stop.Visible=false;
        TimetableForm.ConfigureButton(save, "保存图片", true);
        TimetableForm.ConfigureButton(review, "调整经由", false);
        review.Click += (s, e) => ReviewRoutes();
        stop.Click += (s, e) => {
            if (!building) { if(canQuote)ReviewFares(); return; }
            cancellation.Cancel();
            stop.Enabled = false;
            status.Text = "正在停止，已核实的停站会保留在图中。";
        };
        save.Enabled = false;
        save.Click += async (s, e) => await ExportAsync();
        bar.Controls.Add(title, 0, 0);
        bar.Controls.Add(zoom, 1, 0);
        bar.Controls.Add(review, 2, 0);
        bar.Controls.Add(stop, 3, 0);
        bar.Controls.Add(save, 4, 0);
        root.Controls.Add(bar, 0, 0);
        pendingBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pendingBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        TimetableStyle.Link(pendingLink);
        pendingLink.LinkClicked += (s, e) => {
            if (failedPreview != null && failedPreview == latest)
            {
                failedPreview = null;
                RefreshDrawing();
            }
            else ReviewRoutes();
        };
        pendingBar.Controls.Add(pendingLink, 0, 0);
        pendingBar.Controls.Add(pendingSample, 1, 0);
        root.Controls.Add(pendingBar, 0, 1);
        root.Controls.Add(canvas, 0, 2);
        if(trips!=null)canvas.AccessibleName="列车路径图";
        status.Text = trips!=null ? "正在按停站顺序匹配列车经由…" :
            "正在匹配本地时刻表和已查看的车次，绘图全程离线。";
        status.Padding = new Padding(12, 6, 12, 6);
        status.Margin = Padding.Empty;
        root.Controls.Add(status, 0, 3);
        TimetableStyle.Watch(this, delegate {
            BackColor = TimetableStyle.Paper;
            ForeColor = TimetableStyle.Ink;
            bar.BackColor = status.BackColor = TimetableStyle.Panel;
            status.ForeColor = TimetableStyle.Muted;
            pendingBar.BackColor = TimetableStyle.Stripe;
            pendingSample.ForeColor = TimetableStyle.Ink;
        });
        redraw.Tick += (s, e) => RefreshDrawing();
        Shown += async (s, e) => await BuildAsync();
        FormClosed += (s, e) => {
            cancellation.Cancel();
            windowLifetime.Cancel();
            if (!layingOut) windowLifetime.Dispose();
            if (!building) cancellation.Dispose();
            redraw.Dispose();
            stationList.Dispose();
        };
    }

    private bool ClosedAlready { get { return IsDisposed || Disposing; } }

    private async Task BuildAsync()
    {
        if(trips==null)redraw.Start();
        var progress = new Progress<ReachabilityMap>(map => {
            if (ClosedAlready || !building || cancellation.IsCancellationRequested) return;
            latest = map;
            if (!String.IsNullOrEmpty(map.CurrentTrain))
                UpdateStatus(map, "正在本地匹配 " + map.CurrentStation + " " + map.CurrentTrain);
        });
        try
        {
            var token=cancellation.Token;
            var result = trips==null ?
                await ReachabilityData.BuildMergedAsync(stations, day, token, progress) :
                await Task.Run(()=>ReachabilityData.BuildTrainMap(trips,SettlementDataStore.Default.GraphFor(null),token),token);
            if (ClosedAlready) return;
            sourceMap = latest = result;
            if(!result.Stopped && result.Runs.Any(r=>JinghaFares.Relevant(r) || Jingjin.Relevant(r))) {
                var available=new RouteFares(confirmedPrices);
                JinghaFares.Evaluate(result,available,CancellationToken.None);
                canQuote=available.Questions.Count>0;
            }
            if(trips==null)UpdateStatus(result, result.Stopped ? "已停止" : result.BoardFailures.Length > 0 ? "部分站表未取得" : "核对完成");
            else status.Text="正在绘制列车路径…";
            if (result.Stops.Length == 0)
                canvas.ShowEmpty(result.MissingServices.Length > 0 ? "请回到站表点击车次补看全程表，再打开可达图。也可在待补列表手动新增经由。" :
                    result.Stopped ? "已停止，暂未取得其他停站。" : "已核实的时刻表中，暂无其他直达站。");
        }
        catch (Exception ex)
        {
            if (!ClosedAlready)
            {
                status.Text = "生成中断。" + ex.Message;
                canvas.ShowEmpty("尚未取得可绘制的停站。");
            }
        }
        finally
        {
            building = false;
            if (!ClosedAlready)
            {
                stop.Enabled = false;
                stop.Visible=canQuote;
                if(canQuote) {
                    stop.Text="核对票价";
                    stationList.SetToolTip(stop,"可选。手动核对京津或京哈方向的公布票价，不联网。");
                }
                UpdateExportButton();
                RefreshDrawing();
            }
            else cancellation.Dispose();
        }
    }

    private void UpdateTrainTitle(TrainMapTrip[] selected)
    {
        title.Text=String.Join(ReachabilityDrawing.StationSeparator,selected.Select(t=>t.Train));
        if(selected.All(t=>t.Day==selected[0].Day))title.Text+="   /   "+selected[0].Day.ToString("yyyy-MM-dd");
        stationList.SetToolTip(title,String.Join(Environment.NewLine,selected.Select(t=>t.Description)));
    }

    private void UpdateStatus(ReachabilityMap map, string stage)
    {
        if(map.IsTrainMap)
        {
            UpdateTrainTitle(map.Trips);
            status.Text=(stage=="核对完成"?"绘制完成":stage)+"　";
            if(map.Trips.Length==1)status.Text+=map.Services[0].Origin+" → "+map.Services[0].Destination+
                "　停靠 "+map.Stops.Length+" 站。";
            else
            {
                int shared=map.Services[0].Stops.Intersect(map.Services[1].Stops,StringComparer.Ordinal).Count();
                status.Text+="往返都停 "+shared+" 站，单停 "+(map.Stops.Length-shared)+" 站。";
            }
            if(map.Trips.Any(t=>!t.Complete))status.Text+=" 部分停站尚未核实。";
            return;
        }
        int both = map.TrainsByStop.Count + map.InboundTrainsByStop.Count - map.Stops.Length;
        string message = stations.Length == 1 ? String.Format("{0}    已核对 {1}/{2} 趟，本次匹配全程表 {3} 份。双向 {4} 站，单向 {5} 站。",
            stage, map.Checked, map.Total, map.Matched, both, map.Stops.Length - both) :
            String.Format("{0}    已核对 {1}/{2} 站次，本次匹配全程表 {3} 份。双向 {4} 站，单向 {5} 站。",
                stage, map.Checked, map.Total, map.DistinctServices, both, map.Stops.Length - both);
        int unavailable = map.Checked - map.Matched;
        if (unavailable > 0 && (map.Checked == map.Total || map.Stopped))
            message += " " + unavailable + (stations.Length == 1 ? " 趟" : " 站次") +
                "未匹配。可回到站表点击车次补看，再打开可达图。";
        if (map.BoardFailures.Length > 0)
        {
            string failed = String.Join("、", map.BoardFailures.Take(3));
            message += " 未取得站表：" + failed + (map.BoardFailures.Length > 3 ? "等 " + map.BoardFailures.Length + " 站。" : "。");
        }
        status.Text = message;
    }

    private void UpdateExportButton()
    {
        var drawing = canvas.Drawing;
        bool retryPreview = failedPreview != null && failedPreview == latest;
        save.Enabled = !saving && drawing != null && (building || (!layingOut && (rendered == latest || retryPreview)));
        review.Visible = !building && drawing != null && latest != null &&
            (latest.Services.Length > 0 || latest.MissingServices.Length > 0);
        review.Enabled = review.Visible && !saving && !layingOut && rendered == latest;
        if (!building) stop.Enabled = canQuote && review.Enabled;
        pendingLink.Enabled = review.Enabled || (retryPreview && !building && !layingOut && !saving);
    }

    private void ShowPendingRoutes(ReachabilityDrawing drawing)
    {
        var pendingTrains = rendered.MissingServices.Where(s=>!appliedReview.Ignored.Contains(s.Key)).Select(s => new { Service = s,
            Legs = routeChoices.Where(p => s.Owns(p.Key)).Select(p => p.Value).ToArray() })
            .Where(s => s.Service.NeedsRoute(s.Legs))
            .OrderBy(s => s.Legs.Length > 0 ? 2 : s.Service.Unchecked ? 1 : 0)
            .ThenBy(s => s.Service.Train, StringComparer.Ordinal)
            .ThenBy(s => s.Service.Key, StringComparer.Ordinal).Select(s => s.Service).ToArray();
        var missing = pendingTrains.FirstOrDefault();
        if (missing != null)
        {
            pendingLink.Text = "查看待补列表";
            string stationsSeen = String.Join("、", missing.Calls.Select(r => r.Station).Distinct(StringComparer.Ordinal));
            pendingSample.Text = String.Format("待补车次（{0}）　{1}（{2}）　始发：{3}　终到：{4}　站表：{5}",
                pendingTrains.Length, missing.Train, missing.Unchecked ? "停止前未核对" : "本次未匹配全程表",
                String.IsNullOrEmpty(missing.Origin) ? "未公布" : missing.Origin,
                String.IsNullOrEmpty(missing.Destination) ? "未公布" : missing.Destination, stationsSeen);
            pendingBar.Visible = true;
            return;
        }
        var pending = drawing.RouteIssues.Where(appliedReview.Pending)
            .OrderBy(i => i.Service.Train, StringComparer.Ordinal).ThenBy(i => i.Service.OriginDate)
            .ThenBy(i => i.Service.Key, StringComparer.Ordinal).ThenBy(i => i.Section.Index).ToArray();
        if (pending.Length == 0) { pendingBar.Visible = false; return; }
        var first = pending[0];
        pendingLink.Text = "查看待补区间（" + pending.Length + "）";
        pendingSample.Text = String.Format("{0}　始发：{1}　终到：{2}　区间：{3} → {4}",
            first.Service.Train, first.Service.Origin, first.Service.Destination, first.From, first.To);
        pendingBar.Visible = true;
    }

    // Validate independently against the same section and mileage rules used by the renderer.
    // A replacement that no longer fits must leave the existing choice for that train in place.
    private static string PrepareChanges(ReachabilityMap map, Dictionary<string,ReachabilityLeg> changes,
        Dictionary<string,ReachabilityLeg> next)
    {
        var sections = map.Services.SelectMany(s => s.Sections).ToDictionary(s => s.Key, StringComparer.Ordinal);
        var rejected = new List<string>();
        // A whole-route replacement and retirement of the old pieces must be
        // applied together, even if the endpoints were edited in this draft.
        foreach(var service in map.MissingServices)
        {
            var group=changes.Where(p=>service.Owns(p.Key)).ToArray();
            if(group.Any(p=>p.Value!=null && !ReachabilityDrawing.FitsAddition(service,p.Key,p.Value)))
                foreach(var removal in group.Where(p=>p.Value==null))changes.Remove(removal.Key);
        }
        foreach (var item in changes.ToArray())
        {
            if (item.Value == null) { next.Remove(item.Key); continue; }
            ReachabilitySection section;
            string interval;
            bool matches;
            if (sections.TryGetValue(item.Key, out section))
            {
                interval = section.Train + " " + section.From + " → " + section.To;
                var owner=map.Services.First(s=>s.Sections.Contains(section));
                matches = !item.Value.ForbiddenFor(ParallelSection.RequiresJinghu(section.Train),TrunkRules.For(owner,section)) &&
                    (!item.Value.Lines.Any(Jingjin.IsLine) ||
                     Jingjin.Fits(item.Value,Jingjin.Exclude(map,owner,section))) &&
                    ReachabilityDrawing.FitsSection(item.Value, section.From, section.To, section.Minutes);
            }
            else
            {
                var service = map.MissingServices.FirstOrDefault(s => s.Owns(item.Key));
                interval = (service == null ? "" : service.Train + " ") + item.Value.From + " → " + item.Value.To;
                matches = service != null && ReachabilityDrawing.FitsAddition(service, item.Key, item.Value);
            }
            if (matches) next[item.Key] = item.Value;
            else
            {
                changes.Remove(item.Key);
                var reason=item.Value.TrackConflict();
                rejected.Add(reason==null ? interval : interval+"，"+reason);
            }
        }
        return rejected.Count == 0 ? "" : rejected.Count + " 项未应用，请重新选择区间经由（" +
            String.Join("、", rejected.Take(2)) + (rejected.Count > 2 ? "等" : "") + "）。";
    }

    private bool CurrentPeriod()
    {
        return trips==null ? InPeriod(this,day) : trips.All(t=>InPeriod(this,t.QueryDay));
    }

    private async void ReviewFares()
    {
        if(!review.Enabled || rendered==null || sourceMap==null || !CurrentPeriod())return;
        var available=new RouteFares(confirmedPrices);
        JinghaFares.Evaluate(sourceMap,available,CancellationToken.None);
        if(available.Questions.Count==0)return;
        Dictionary<string,int> next;
        using(var dialog=new PublishedFareDialog(this,available.Questions)) {
            if(dialog.ShowDialog(this)!=DialogResult.OK || ClosedAlready || !CurrentPeriod())return;
            next=dialog.Answers;
        }
        if(confirmedPrices.Count==next.Count && next.All(e=>confirmedPrices.ContainsKey(e.Key) &&
            confirmedPrices[e.Key]==e.Value))return;
        var previous=canvas.Drawing;
        layingOut=true;
        UpdateExportButton();
        status.Text="正在按公布票价和运行时分核对经由…";
        try {
            var token=windowLifetime.Token;
            var original=JinghaFares.Evaluate(sourceMap,new RouteFares(next),token);
            var revised=await Task.Run(()=>ReachabilityData.CorrectEndpoints(original,appliedReview,token),token);
            var drawing=await Task.Run(()=>new ReachabilityDrawing(revised,token,routeChoices,previous,appliedReview),token);
            if(ClosedAlready)return;
            if(routeChoices.Any(kv=>kv.Value!=null && previous.HasAppliedChoice(kv.Key) && !drawing.HasAppliedChoice(kv.Key)))
                throw new InvalidOperationException("与已选的人工经由冲突，请先核对手动选择。");
            canvas.SetDrawing(drawing);
            confirmedPrices=next;
            sourceMap=original;
            latest=rendered=revised;
            ShowPendingRoutes(drawing);
            UpdateDrawingStatus(revised,drawing,next.Count==0?"已取消票价依据":"核价完成");
        } catch(Exception ex) {
            if(!ClosedAlready)status.Text="已保留原图和原票价依据。"+ex.Message;
        } finally {
            layingOut=false;
            if(ClosedAlready)windowLifetime.Dispose();
            else UpdateExportButton();
        }
    }

    private async void ReviewRoutes()
    {
        if (!review.Enabled || rendered == null || canvas.Drawing == null || !CurrentPeriod()) return;
        var map = rendered;
        var previous = canvas.Drawing;
        Dictionary<string,ReachabilityLeg> changes;
        MapReview draft;
        using (var dialog = new MapRouteEditor(this,map,previous,routeChoices,sourceMap??map,appliedReview,retryReview))
        {
            if (retryChoices != null) dialog.ResumeChanges(retryChoices);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                if (retryChoices != null)
                {
                    retryChoices = null;retryReview=null;
                    UpdateDrawingStatus(map, previous, "已取消待应用修改");
                }
                return;
            }
            changes = dialog.Selections;
            draft=dialog.Review;
        }
        retryChoices = null;retryReview=null;
        var next = new Dictionary<string,ReachabilityLeg>(routeChoices, StringComparer.Ordinal);
        bool endpointsChanged=draft.ChangedEnds(appliedReview)>0;
        int reviewChanges=draft.Changes(appliedReview);
        string incompatible="";
        // Hiding a reminder is a view change only. It never needs a new drawing.
        if(!endpointsChanged && changes.Count==0 && draft.ChangedStops(appliedReview)==0)
        {
            appliedReview=draft;
            ShowPendingRoutes(previous);
            UpdateDrawingStatus(map,previous,"已更新待补列表");
            return;
        }
        layingOut = true;
        status.Text = "正在按所选经由重绘…";
        UpdateExportButton();
        try
        {
            var token = windowLifetime.Token;
            if(endpointsChanged)
                map=await Task.Run(()=>ReachabilityData.CorrectEndpoints(sourceMap??rendered,draft,token),token);
            if(ClosedAlready)return;
            incompatible = PrepareChanges(map, changes, next);
            if(changes.Count==0 && reviewChanges==0){status.Text=incompatible;return;}
            var drawing = await Task.Run(() => new ReachabilityDrawing(map, token, next, previous, draft), token);
            if (ClosedAlready) return;
            foreach (var item in changes)
                if (drawing.HasAppliedChoice(item.Key) != (item.Value != null))
                    throw new InvalidOperationException("所选经由与当前班次区间或运行时分不匹配。");
            draft.RetainStops(drawing.StopPlans);
            canvas.SetDrawing(drawing);
            latest=rendered=map;
            appliedReview=draft;
            routeChoices = next;
            ShowPendingRoutes(drawing);
            UpdateDrawingStatus(map, drawing, "已应用 " + (changes.Count+reviewChanges) + " 项修改");
            if (incompatible.Length > 0) status.Text += " " + incompatible;
        }
        catch (Exception ex)
        {
            if (!ClosedAlready)
            {
                retryChoices = changes;retryReview=draft;
                status.Text = "修改未应用，原图和 " + (changes.Count+reviewChanges) + " 项选择已保留。点“调整经由”可重试。" + ex.Message + " " + incompatible;
            }
        }
        finally
        {
            layingOut = false;
            if (ClosedAlready) windowLifetime.Dispose();
            else UpdateExportButton();
        }
    }

    private void UpdateDrawingStatus(ReachabilityMap map, ReachabilityDrawing drawing, string stage)
    {
        UpdateStatus(drawing.DisplayMap, stage);
        if(confirmedPrices.Count>0) {
            int matched=map.FarePlans==null?0:map.Services.Count(s=>{
                JinghaFares.Plan p;
                return map.FarePlans.TryGetValue(s.Key,out p) && p.Matches(s) &&
                    s.Sections.Skip(p.Start).Take(p.Paths.Length).All(c=>drawing.IssueFor(c).Reason==p.Reason);
            });
            status.Text+=" 已核对 "+confirmedPrices.Count+" 段票价，"+matched+" 趟采用核价经由。";
        }
        if(map.CorrectedServices>0)status.Text+=" 已修改 "+map.CorrectedServices+" 趟车的始发终到。";
        int manual = drawing.RouteIssues.Count(i => i.ManualApplied);
        if (manual > 0) status.Text += " 已人工选择 " + manual + " 段经由。";
        if (drawing.AddedRouteCount > 0) status.Text += " 人工新增经由 " + drawing.AddedRouteCount + " 段。";
        AppendMapNotes(drawing);
    }

    // Keep diagnostics on the window, outside all three exported views.
    private void AppendMapNotes(ReachabilityDrawing drawing)
    {
        string details;
        status.Text+=MapNotes(drawing,appliedReview,out details);
        stationList.SetToolTip(status,details);
    }

    internal static string MapNotes(ReachabilityDrawing drawing,MapReview review,out string details)
    {
        var gaps=drawing.RouteIssues.Where(i=>!i.GeometryComplete && (i.CurrentPath!=null || i.DisplayOnly) &&
            !review.Ignored.Contains(i.Key)).Select(i=>(i.Section==null ? "" : i.Section.Train+" ")+i.From+" → "+i.To+
                "　"+ReachabilityDrawing.TrackNote(i.CurrentPath))
            .Concat(drawing.IncompleteAdditions).ToArray();
        var yards=drawing.ApproximateYards;
        var missing=drawing.UnlocatedStations;
        var summary=new List<string>();
        var lines=new List<string>();
        int previews=drawing.RouteIssues.Count(i=>i.PreviewPath!=null && !review.Ignored.Contains(i.Key));
        if(previews>0)
        {
            summary.Add(previews+" 段暂绘待核");
            lines.Add("多条经由均可匹配，已暂绘其中一条，可在“调整经由”中改选。");
        }
        if(drawing.RevisedClocks.Length>0)
        {
            summary.Add(drawing.RevisedClocks.Length+" 条站表时刻有差异");
            lines.Add("同日同车，按全程表绘制");
            for(int i=0;i<drawing.RevisedClocks.Length;i+=5)
                lines.Add(String.Join("、",drawing.RevisedClocks.Skip(i).Take(5)));
        }
        if(drawing.UsesQinBridge)
        {
            summary.Add("钦江桥按改建走向绘制");
            lines.Add("钦州至钦州东采用改建桥位。底图标注施工，实际开通情况请以铁路公告为准。");
        }
        if(gaps.Length>0)
        {
            summary.Add(gaps.Length+" 段底图轨迹不全，已保留可绘部分");
            lines.AddRange(gaps.Take(12));
            if(gaps.Length>12)lines.Add("另有 "+(gaps.Length-12)+" 段，可在“调整经由”中查看");
        }
        if(yards.Length>0)
        {
            summary.Add(yards.Length+" 处站区按相邻股道衔接");
            lines.Add("站内近似衔接　"+String.Join("、",yards));
        }
        if(missing.Length>0)
        {
            summary.Add(missing.Length+" 站缺少坐标");
            lines.Add("缺少坐标　"+String.Join("、",missing));
        }
        details=String.Join(Environment.NewLine,lines);
        return summary.Count==0 ? "" : " "+String.Join("，",summary)+"（悬停查看）。";
    }

    private async void RefreshDrawing()
    {
        if (layingOut || ClosedAlready) return;
        if (!building) redraw.Stop();
        var map = latest;
        if (map == null) return;
        if (map == failedPreview)
        {
            pendingBar.Visible = !building;
            UpdateExportButton();
            return;
        }
        if (map == rendered)
        {
            if (!building && canvas.Drawing != null)
            {
                UpdateDrawingStatus(map,canvas.Drawing,map.Stopped ? "已停止" : map.BoardFailures.Length>0 ? "部分站表未取得" : "核对完成");
                ShowPendingRoutes(canvas.Drawing);
            }
            UpdateExportButton();
            return;
        }
        if (building && (map.Matched == 0 || (rendered != null && map.Matched == rendered.Matched))) return;
        layingOut = true;
        var previous = canvas.Drawing;
        UpdateExportButton();
        try
        {
            var token = windowLifetime.Token;
            var selected = new Dictionary<string,ReachabilityLeg>(routeChoices, StringComparer.Ordinal);
            var drawing = await Task.Run(() => new ReachabilityDrawing(map, token, selected, previous, appliedReview),token);
            if (ClosedAlready) return;
            canvas.SetDrawing(drawing);
            rendered = map;
            failedPreview = null;
            if (!building && map == latest)
            {
                UpdateDrawingStatus(map, drawing, map.Stopped ? "已停止" : map.BoardFailures.Length > 0 ? "部分站表未取得" : "核对完成");
                ShowPendingRoutes(drawing);
            }
            UpdateExportButton();
        }
        catch (Exception ex)
        {
            if (!ClosedAlready)
            {
                failedPreview = map;
                status.Text = (previous == null ? "绘图未完成。" : "本次绘图未完成，已保留上一次预览。") + ex.Message;
                pendingLink.Text = "重试绘图";
                pendingSample.Text = "已取得的时刻表可直接用于重绘。";
                pendingBar.Visible = !building;
            }
        }
        finally
        {
            layingOut = false;
            if (ClosedAlready) windowLifetime.Dispose();
            if (!ClosedAlready && !building)
            {
                if (latest != map) RefreshDrawing();
                else UpdateExportButton();
            }
        }
    }

    private async Task ExportAsync()
    {
        var drawing = canvas.Drawing;
        if (drawing == null || saving || !CurrentPeriod()) return;
        using (var dialog = new SaveFileDialog { Filter = "高清平面 PNG (*.png)|*.png|SVG 矢量图 (*.svg)|*.svg|立体地形 PNG (*.png)|*.png",
            FilterIndex = drawing.FitsPng ? 1 : 2,
            FileName = trips!=null ? TrainFileName(rendered) :
                FileStem() + "_" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "_可达图" +
                (rendered != latest || rendered.Stopped || rendered.Checked < rendered.Total || rendered.BoardFailures.Length > 0 ? "_部分" : ""),
            AddExtension = true, OverwritePrompt = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK || !CurrentPeriod()) return;
            string path = dialog.FileName;
            bool svg = Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase);
            bool perspective = dialog.FilterIndex == 3 && !svg;
            saving = true;
            UpdateExportButton();
            try
            {
                await Task.Run(() => {
                    if (svg) drawing.SaveSvg(path);
                    else if (perspective) RailPerspective.SavePng(drawing,path);
                    else drawing.SavePng(path);
                });
                if (!ClosedAlready)
                {
                    status.Text = "图片已保存到 " + path;
                    if(canvas.Drawing!=null)AppendMapNotes(canvas.Drawing);
                }
            }
            catch (Exception ex)
            {
                if (!ClosedAlready) MessageBox.Show(this, ex.Message, "保存图片失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { saving = false; if (!ClosedAlready) UpdateExportButton(); }
        }
    }

    internal static string TrainFileName(ReachabilityMap map)
    {
        var parts=map.Trips.Select(t=>String.Join("-",t.Train.Split(Path.GetInvalidFileNameChars()))+
            "_"+t.Day.ToString("yyyyMMdd",CultureInfo.InvariantCulture));
        return String.Join("＋",parts)+"_列车路径图"+(map.Trips.Any(t=>!t.Complete)?"_已查区间":"");
    }

    private string FileStem()
    {
        if (stations.Length == 1) return stations[0];
        string names = String.Join("＋", stations);
        return (names.Length <= 60 ? names : stations[0] + "等" + stations.Length + "站") + "_合并";
    }
}

internal sealed class ReachabilityCanvas : Panel, IMessageFilter
{
    internal static readonly int[] ZoomPercents = { 10, 20, 25, 33, 50, 67, 75, 100, 125, 150, 200, 250, 300, 400, 600, 800 };
    internal event Action<int> WheelZoomed;
    private int wheelRemainder;
    private bool panning;
    private Point lastPointer, freeOffset;
    internal ReachabilityDrawing Drawing { get; private set; }
    private float scale = 1, requested;
    private readonly ToolTip hint = new ToolTip { AutoPopDelay=30000 };
    private ReachabilityDrawing hoverDrawing;
    private Point hoverOffset;
    private float hoverScale;
    private const int PaddingPixels = 12;
    private string emptyText = "正在核对时刻表。已确认的来向和去向会显示在地图上。";

    internal ReachabilityCanvas()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        AutoScroll = true;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "铁路地理可达图";
        TimetableStyle.Watch(this, () => { BackColor = TimetableStyle.Stripe; ForeColor = TimetableStyle.Muted; });
        MouseLeave += (s, e) => hint.SetToolTip(this,"");
        Scroll += (s, e) => Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if(e.Button!=MouseButtons.Left || Drawing==null || !ClientRectangle.Contains(e.Location))return;
        lastPointer=e.Location;
        panning=true;
        Capture=true;
        Cursor=Cursors.SizeAll;
        hint.SetToolTip(this,"");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(!panning) { UpdateHint(e.Location); return; }
        if((e.Button & MouseButtons.Left)==0 || Drawing==null) { EndPan(); return; }
        var delta=new Size(e.X-lastPointer.X,e.Y-lastPointer.Y);
        lastPointer=e.Location;
        if(delta.IsEmpty)return;
        // Scroll offsets are negative on read and positive on assignment.
        // On an axis that fits, only move within the available margins.
        var pos=AutoScrollPosition;
        var extent=AutoScrollMinSize;
        var next=new Point(
            Math.Max(0,Math.Min(extent.Width-ClientSize.Width,-pos.X-delta.Width)),
            Math.Max(0,Math.Min(extent.Height-ClientSize.Height,-pos.Y-delta.Height)));
        if(next.X!=-pos.X || next.Y!=-pos.Y)AutoScrollPosition=next;
        freeOffset=LimitFreeOffset(freeOffset+delta);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if(panning && e.Button==MouseButtons.Left) { EndPan(); UpdateHint(e.Location); }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if(!Capture)EndPan();
    }

    private void EndPan()
    {
        if(!panning)return;
        panning=false;
        Cursor=Cursors.Default;
        if(Capture)Capture=false;
        hoverDrawing=null;
        Invalidate();
    }

    private void UpdateHint(Point cursor)
    {
        if(panning)return;
        string label="";
        hoverDrawing=Drawing;
        if(Drawing!=null)
        {
            hoverOffset=Offset(); hoverScale=scale;
            if(ClientRectangle.Contains(cursor))
                label=Drawing.DescribeAt(new PointF((cursor.X-hoverOffset.X)/scale,(cursor.Y-hoverOffset.Y)/scale),scale);
        }
        if(hint.GetToolTip(this)!=label)hint.SetToolTip(this,label);
    }

    internal void SetDrawing(ReachabilityDrawing drawing)
    {
        EndPan();
        if(drawing==null || Drawing==null)freeOffset=Point.Empty;
        Drawing=drawing;
        Fit();
    }
    internal void ShowEmpty(string text) { emptyText = text; Invalidate(); }
    internal void SetScale(float value)
    {
        if (value != requested || (value==0 && !freeOffset.IsEmpty)) ChangeScale(value, new Point(ClientSize.Width / 2, ClientSize.Height / 2));
    }

    private void ChangeScale(float value, Point anchor)
    {
        var oldOffset = Drawing == null ? Point.Empty : Offset();
        var mapX = (anchor.X - oldOffset.X) / scale;
        var mapY = (anchor.Y - oldOffset.Y) / scale;
        EndPan();
        freeOffset=Point.Empty;
        requested = value;
        Fit();
        if (Drawing == null || value == 0) return;
        var at = Offset();
        AutoScrollPosition = new Point(
            (int)Math.Round(mapX * scale + at.X - AutoScrollPosition.X - anchor.X),
            (int)Math.Round(mapY * scale + at.Y - AutoScrollPosition.Y - anchor.Y));
        Invalidate();
    }

    private void ZoomWheel(Point anchor, int delta)
    {
        if (Drawing == null) return;
        if (Math.Sign(delta) != Math.Sign(wheelRemainder)) wheelRemainder = 0;
        wheelRemainder += delta;
        int notch = SystemInformation.MouseWheelScrollDelta;
        int steps = wheelRemainder / notch;
        wheelRemainder %= notch;
        if (steps == 0) return;
        int index = steps > 0
            ? Array.FindIndex(ZoomPercents, p => p / 100f > scale + .0001f)
            : Array.FindLastIndex(ZoomPercents, p => p / 100f < scale - .0001f);
        if (index < 0) return;
        index = Math.Max(0, Math.Min(ZoomPercents.Length - 1, index + steps - Math.Sign(steps)));
        ChangeScale(ZoomPercents[index] / 100f, anchor);
        if (WheelZoomed != null) WheelZoomed(index);
    }

    // Windows can send WM_MOUSEWHEEL to the focused toolbar control while
    // the pointer is over the map. Route that gesture to this canvas only.
    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        const int MouseWheel = 0x020A, ControlKey = 0x0008;
        if (message.Msg != MouseWheel || Drawing == null || !Visible) return false;
        long keys = message.WParam.ToInt64();
        if ((keys & ControlKey) == 0) { wheelRemainder = 0; return false; }
        var form = FindForm();
        var target = Control.FromChildHandle(message.HWnd);
        if (form == null || !form.Enabled || target == null || target.FindForm() != form) return false;
        long packed = message.LParam.ToInt64();
        var point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        var combo = target as ComboBox;
        if (!ClientRectangle.Contains(point) || (combo != null && combo.DroppedDown)) return false;
        ZoomWheel(point, unchecked((short)(keys >> 16)));
        return true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Application.AddMessageFilter(this);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Application.RemoveMessageFilter(this);
        base.OnHandleDestroyed(e);
    }
    protected override void OnResize(EventArgs e) { EndPan(); base.OnResize(e); Fit(); }

    private Point LimitFreeOffset(Point value)
    {
        int spareX=Math.Max(0,ClientSize.Width-(int)(Drawing.Size.Width*scale)-2*PaddingPixels);
        int spareY=Math.Max(0,ClientSize.Height-(int)(Drawing.Size.Height*scale)-2*PaddingPixels);
        return new Point(Math.Max(-spareX/2,Math.Min(spareX-spareX/2,value.X)),
            Math.Max(0,Math.Min(spareY,value.Y)));
    }
    private Point Offset()
    {
        int left = Math.Max(PaddingPixels, (ClientSize.Width - (int)(Drawing.Size.Width * scale)) / 2);
        return new Point(AutoScrollPosition.X + left + freeOffset.X, AutoScrollPosition.Y + PaddingPixels + freeOffset.Y);
    }

    private void Fit()
    {
        if (Drawing != null)
        {
            var size = Drawing.Size;
            scale = requested > 0 ? requested : Math.Min(1f, Math.Min(
                Math.Max(1, ClientSize.Width - 2 * PaddingPixels) / (float)size.Width,
                Math.Max(1, ClientSize.Height - 2 * PaddingPixels) / (float)size.Height));
            var extent = requested == 0 ? Size.Empty : new Size((int)Math.Ceiling(size.Width * scale) + 2 * PaddingPixels,
                (int)Math.Ceiling(size.Height * scale) + 2 * PaddingPixels);
            if (AutoScrollMinSize != extent) AutoScrollMinSize = extent;
            freeOffset=LimitFreeOffset(freeOffset);
        }
        else if (!AutoScrollMinSize.IsEmpty) AutoScrollMinSize = Size.Empty;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Drawing == null)
        {
            TextRenderer.DrawText(e.Graphics, emptyText, Font, ClientRectangle,
                ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        Point offset = Offset();
        if(hoverDrawing!=Drawing || hoverOffset!=offset || hoverScale!=scale)
            UpdateHint(PointToClient(MousePosition));
        var state = e.Graphics.Save();
        try
        {
            e.Graphics.TranslateTransform(offset.X, offset.Y);
            e.Graphics.ScaleTransform(scale, scale);
            Drawing.Draw(e.Graphics, Rectangle.Ceiling(e.Graphics.VisibleClipBounds));
        }
        finally { e.Graphics.Restore(state); }
    }

    protected override void Dispose(bool disposing) { if (disposing) hint.Dispose(); base.Dispose(disposing); }
}
