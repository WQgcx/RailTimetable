using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class MapRouteDialog : Form
{
    private readonly SmartRailGraph graph;
    private readonly MapRouteIssue[] issues;
    private readonly IDictionary<string,ReachabilityLeg> existing;
    internal readonly Dictionary<string,ReachabilityLeg> Selections = new Dictionary<string,ReachabilityLeg>();

    private readonly ComboBox interval = new ComboBox { Name="routeInterval", AccessibleName="区间",
        DropDownStyle=ComboBoxStyle.DropDownList, AutoSize=true, Anchor=AnchorStyles.Left|AnchorStyles.Right,
        Margin=new Padding(3,3,3,7) };
    private readonly Label reason = new Label { AutoSize=true, Dock=DockStyle.Fill };
    private readonly RadioButton direct = new RadioButton { Name="wholeRoutes", Text="候选路径", AutoSize=true, Checked=true };
    private readonly RadioButton step = new RadioButton { Name="stepRoutes", Text="逐个结算点选择", AutoSize=true };
    private readonly CheckBox allowReversal = new CheckBox { Name="allowReversal", Text="允许换向",
        AutoSize=true, Visible=false, Margin=new Padding(15,3,3,3) };
    private readonly CheckBox showTurnbacks = new CheckBox { Name="showTurnbacks", Text="显示折返候选",
        AutoSize=true, Visible=false, Margin=new Padding(15,3,3,3) };
    private readonly Label guidance = new Label { Name="routeGuidance", AutoSize=true, Dock=DockStyle.Fill };
    private readonly ListBox options = new ListBox { Name="routeOptions", AccessibleName="可选经由",
        IntegralHeight=false, HorizontalScrollbar=true, Dock=DockStyle.Fill, BorderStyle=BorderStyle.FixedSingle };
    private readonly TextBox details = new TextBox { Name="routeDetails", AccessibleName="当前路径",
        ReadOnly=true, Multiline=true, ScrollBars=ScrollBars.Vertical, Dock=DockStyle.Fill };
    private readonly Button back = new Button {Name="previousJunction"}, advance = new Button {Name="nextJunction"},
        revert = new Button {Name="automaticRoute"}, apply = new Button {Name="applyRoutes"};
    private readonly Label changes = new Label {AutoSize=true, Anchor=AnchorStyles.Left};
    private sealed class Walk
    {
        internal readonly List<MapRouteChoices.Route> Steps = new List<MapRouteChoices.Route>();
        internal ReachabilityLeg BeforeFinish;
    }
    private readonly Dictionary<string,Walk> walks = new Dictionary<string,Walk>();
    private Walk walk = new Walk();
    private MapRouteChoices planner;
    private MapRouteChoices.Choice[] choices = new MapRouteChoices.Choice[0];
    private ReachabilityLeg[] fullPaths = new ReachabilityLeg[0];
    private readonly Dictionary<string,string> pathLabels = new Dictionary<string,string>(StringComparer.Ordinal);
    private CancellationTokenSource request;
    private bool ready;
    private bool editingService;
    private bool addingRoute;
    private Func<ReachabilityLeg,string> batchValidation;

    internal MapRouteDialog(Form owner, SmartRailGraph graph, MapRouteIssue[] issues, IDictionary<string,ReachabilityLeg> existing)
    {
        this.graph=graph; this.issues=issues; this.existing=existing;
        Text="选择铁路经由"; Font=owner.Font;
        AutoScaleDimensions=new SizeF(96,96); AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent; ShowInTaskbar=false; MinimizeBox=false;
        ClientSize=new Size(860,610); MinimumSize=new Size(590,435);
        TimetableStyle.WindowChrome(this);
        var frame=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=2, Padding=new Padding(14) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(frame);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=7,
            Margin=Padding.Empty, AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<root.RowCount;i++)
            root.RowStyles.Add(i==4 ? new RowStyle(SizeType.Percent,100) : i==6 ?
                new RowStyle(SizeType.Absolute) : new RowStyle(SizeType.AutoSize));
        frame.Controls.Add(root,0,0);
        var top=new TableLayoutPanel { ColumnCount=4, RowCount=1, AutoSize=true, Dock=DockStyle.Fill, Margin=Padding.Empty };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label {Text="区间", AutoSize=true, Anchor=AnchorStyles.Left},0,0);
        top.Controls.Add(interval,1,0);
        var previous=new Button {Name="previousInterval",Visible=issues.Length>1};
        var skip=new Button {Name="skipInterval",Visible=issues.Length>1};
        TimetableForm.ConfigureButton(previous,"上一区间",false); TimetableForm.ConfigureButton(skip,"下一区间",false);
        top.Controls.Add(previous,2,0); top.Controls.Add(skip,3,0);
        root.Controls.Add(top,0,0);
        TimetableStyle.Input(interval); TimetableStyle.NativeCombo(interval);
        root.Controls.Add(reason,0,1);
        var modes=new FlowLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,Margin=new Padding(0,7,0,0)};
        modes.Controls.Add(direct); modes.Controls.Add(step); modes.Controls.Add(allowReversal);
        modes.Controls.Add(showTurnbacks); root.Controls.Add(modes,0,2);
        root.Controls.Add(guidance,0,3); root.Controls.Add(options,0,4); TimetableStyle.Input(options);
        var actions=new FlowLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
        TimetableForm.ConfigureButton(back,"撤回上一段",false); TimetableForm.ConfigureButton(advance,"沿此线路继续",false);
        TimetableForm.ConfigureButton(revert,"恢复自动判断",false);
        actions.Controls.Add(back); actions.Controls.Add(advance); actions.Controls.Add(revert);
        root.Controls.Add(actions,0,5); root.Controls.Add(details,0,6); TimetableStyle.Input(details);
        var bottom=new TableLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0,8,0,0)};
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(changes,0,0);
        var buttons=new FlowLayoutPanel {AutoSize=true,WrapContents=false,Margin=Padding.Empty};
        var cancel=new Button {DialogResult=DialogResult.Cancel}; TimetableForm.ConfigureButton(cancel,"取消",false);
        TimetableForm.ConfigureButton(apply,"应用到地图",true);
        buttons.Controls.Add(cancel); buttons.Controls.Add(apply); bottom.Controls.Add(buttons,1,0);
        frame.Controls.Add(bottom,0,1);
        CancelButton=cancel;
        var repeated=new HashSet<Tuple<string,string,int>>(issues.GroupBy(i=>Tuple.Create(i.From,i.To,i.Minutes))
            .Where(g=>g.Count()>1).Select(g=>g.Key));
        foreach(var issue in issues)
        {
            string item=StationCatalog.GraphInterval(issue.From,issue.To)+(issue.Minutes>=0 ? "（"+issue.Minutes+" 分钟）" : "");
            if(issue.ViaStops.Length>0)
                item=String.Join(" → ",new[]{issue.From}.Concat(issue.ViaStops).Concat(new[]{issue.To}).Select(StationCatalog.GraphLabel));
            if(repeated.Contains(Tuple.Create(issue.From,issue.To,issue.Minutes)))
            {
                if(issue.Section!=null) item+="　第 "+(issue.Section.Index+1)+" 至 "+(issue.Section.Index+2)+" 站";
                else if(!String.IsNullOrEmpty(issue.Context)) item+="　"+issue.Context;
            }
            interval.Items.Add(item);
        }
        previous.Enabled=skip.Enabled=false;
        interval.SelectedIndexChanged+=(s,e)=>{
            previous.Enabled=interval.SelectedIndex>0;
            skip.Enabled=interval.SelectedIndex>=0 && interval.SelectedIndex+1<issues.Length;
            Restart();
        };
        if(issues.Length>0) interval.SelectedIndex=0;
        step.CheckedChanged+=(s,e)=>Restart();
        allowReversal.CheckedChanged+=(s,e)=>{if(ready && step.Checked)LoadOptions();};
        showTurnbacks.CheckedChanged+=(s,e)=>{if(ready && direct.Checked)LoadOptions();};
        options.SelectedIndexChanged+=(s,e)=>SelectOption();
        // A release can arrive after the next interval's choices have loaded.
        // Commit only the same item the user pressed, including when revisiting a step.
        MapRouteChoices.Choice pressed=null;
        options.MouseDown+=(s,e)=>{pressed=e.Button==MouseButtons.Left && e.Clicks==1 ? ChoiceAt(e.Location) : null;};
        options.MouseUp+=(s,e)=>{
            var choice=pressed;
            pressed=null;
            if(e.Button==MouseButtons.Left && choice!=null && choice==ChoiceAt(e.Location))
                Advance(Array.IndexOf(choices,choice));
        };
        options.KeyDown+=(s,e)=>{if(step.Checked && e.KeyCode==Keys.Enter) {Advance();e.SuppressKeyPress=true;}};
        advance.Click+=(s,e)=>Advance();
        back.Click+=(s,e)=>{
            if(walk.Steps.Count<2)return;
            if(walk.Steps.Last().Complete)
            {
                SelectPath(walk.BeforeFinish);
                walk.BeforeFinish=null;
            }
            walk.Steps.RemoveAt(walk.Steps.Count-1);
            if(walk.Steps.Count==1)walks.Remove(Issue.Key);
            LoadOptions();
        };
        revert.Click+=(s,e)=>{
            walks.Remove(Issue.Key);
            SelectPath(null);
            Restart();
        };
        previous.Click+=(s,e)=>interval.SelectedIndex--;
        skip.Click+=(s,e)=>interval.SelectedIndex++;
        apply.Click+=(s,e)=>DialogResult=DialogResult.OK;
        TimetableStyle.Watch(this,()=>{
            BackColor=TimetableStyle.Paper; ForeColor=TimetableStyle.Ink;
            guidance.ForeColor=changes.ForeColor=TimetableStyle.Muted;
        });
        bool sizing=false;
        int minimumWidth=590;
        Action fitWindow=()=>{
            if(sizing || !IsHandleCreated || IsDisposed || Disposing) return;
            sizing=true;
            try
            {
                var area=Screen.FromControl(this).WorkingArea;
                var rows=root.GetRowHeights();
                int fixedRows=rows.Where((height,index)=>index!=4).Sum();
                int minimumHeight=Height-ClientSize.Height+frame.Padding.Vertical+bottom.Height+bottom.Margin.Vertical
                    +fixedRows+options.MinimumSize.Height+options.Margin.Vertical;
                var minimum=new Size(Math.Min(minimumWidth,area.Width),Math.Min(minimumHeight,area.Height));
                if(MinimumSize!=minimum) MinimumSize=minimum;
            }
            finally {sizing=false;}
        };
        Load+=(s,e)=>{
            Action fitDetails=()=>{
                int lineHeight=TextRenderer.MeasureText("经由",details.Font,Size.Empty,
                    TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Height;
                // PreferredHeight includes the native edit border. Leave a little
                // space under the second line and keep the cell margins outside it.
                root.RowStyles[6].Height=details.Margin.Vertical+details.PreferredHeight+lineHeight+(lineHeight+3)/4;
            };
            fitDetails();
            details.FontChanged+=(sender,args)=>fitDetails();
            // Use the native item height after Windows has scaled the dialog. Long
            // paths may also need the horizontal scrollbar below the visible rows.
            options.MinimumSize=new Size(0, options.ItemHeight*4+SystemInformation.HorizontalScrollBarHeight
                +2*SystemInformation.BorderSize.Height);
            var area=Screen.FromControl(owner).WorkingArea;
            // Reserve enough room for both the step controls and an interval
            // with a via station, even if the user switches modes after sizing.
            int steps=actions.Controls.Cast<Control>().Sum(c=>c.GetPreferredSize(Size.Empty).Width+c.Margin.Horizontal);
            int routeWidth=TextRenderer.MeasureText("始发站 → 途经站 → 终到站",Font).Width+SystemInformation.VerticalScrollBarWidth+12;
            int topWidth=top.Width-interval.Width+routeWidth;
            minimumWidth=Math.Max(minimumWidth,Width-ClientSize.Width+frame.Padding.Horizontal+Math.Max(steps,topWidth));
            fitWindow();
            Size=new Size(Math.Min(Width,area.Width),Math.Min(Math.Max(Height,MinimumSize.Height+3*options.ItemHeight),area.Height));
            // Text may wrap to one more line when the window narrows. Wait
            // until the table has finished measuring before raising the minimum;
            // resizing it inside Layout can leave the old list bounds in place.
            bool queued=false;
            root.Layout+=(sender,args)=>{
                if(queued || !IsHandleCreated || IsDisposed || Disposing)return;
                queued=true;
                BeginInvoke((Action)(()=>{queued=false;fitWindow();}));
            };
        };
        Shown+=(s,e)=>{ready=true;Restart();};
    }

    private MapRouteIssue Issue { get {return issues[interval.SelectedIndex];} }
    internal void SetServiceCaption(string caption)
    {
        editingService=true;
        Text="选择经由　·　"+caption;
        apply.Text="确认区间修改";
    }

    internal void SetAdditionMode(bool full=false)
    {
        addingRoute=true;
        revert.Text=full ? "移除全程经由" : "移除此段经由";
        if(full)apply.Text="确认全程经由";
    }

    internal void ConfigureBatch(string caption,Func<ReachabilityLeg,string> validate)
    {
        batchValidation=validate;
        Text="选择批量经由　·　"+caption;
        apply.Text="使用此经由";
        revert.Visible=false;
    }

    private ReachabilityLeg CurrentSelection()
    {
        ReachabilityLeg value;
        if(Selections.TryGetValue(Issue.Key,out value))return value;
        existing.TryGetValue(Issue.Key,out value);return value;
    }
    private void Restart()
    {
        if(!ready || interval.SelectedIndex<0)return;
        reason.Text=Issue.Reason;
        if(!step.Checked || !walks.TryGetValue(Issue.Key,out walk))walk=new Walk();
        var prefix=walk.Steps.LastOrDefault();
        planner=prefix==null ? null : prefix.Planner;
        LoadOptions();
    }
    private void UpdateActions()
    {
        var current=CurrentSelection();
        var prefix=walk.Steps.LastOrDefault();
        bool walking=step.Checked;
        allowReversal.Visible=walking;
        allowReversal.Enabled=step.Enabled && (prefix==null || !prefix.Complete);
        back.Visible=advance.Visible=walking;
        back.Enabled=walking && walk.Steps.Count>1;
        advance.Enabled=walking && options.SelectedIndex>=0 && request==null;
        advance.Text=allowReversal.Checked ? "选定此项" : "沿此线路继续";
        revert.Enabled=current!=null;
        string label;
        string info=current==null ? (batchValidation!=null ? "尚未选择共用经由" : addingRoute ? "尚未指定此段人工经由" : !Issue.ManualApplied && Issue.CurrentPath!=null ?
            "自动经由　"+Describe(Issue.CurrentPath) : Issue.PreviewPath!=null ?
            "暂绘经由（待核）　"+Describe(Issue.PreviewPath) : "本区间使用自动判断") : "已选经由　"+
            (pathLabels.TryGetValue(PathKey(current),out label) ? label : Describe(current));
        if(walking && prefix!=null && !prefix.Complete) info+="\r\n逐段选择　"+prefix.Description;
        details.Text=info;
        changes.Text=batchValidation!=null ? "" : Selections.Count>0 ? "已修改 "+Selections.Count+" 个区间" :
            current==null ? "" : "当前经由无修改";
        apply.Enabled=Selections.Count>0 && (batchValidation==null || !walking || walk.Steps.Count<2 || prefix.Complete);
    }
    private string Describe(ReachabilityLeg leg)
    {
        return MapRouteChoices.DescribeWithStops(leg,Issue.ViaStops);
    }
    private static string PathKey(ReachabilityLeg leg)
    {
        return String.Join("\t",leg.Via)+"\n"+String.Join("\t",leg.Lines);
    }

    private static ReachabilityLeg[] CompletePaths(MapRouteIssue issue,MapRouteChoices.Choice[] options,MapRouteChoices planner)
    {
        return planner.DirectPaths().Concat(issue.EditorCandidates)
            .Concat(options.Where(c=>c.Suggested!=null).Select(c=>c.Suggested.ToLeg()))
            .Where(p=>p.TrackConflict()==null && planner.FitsEntryAndExit(p))
            .GroupBy(PathKey,StringComparer.Ordinal).Select(g=>g.First()).ToArray();
    }
    private void ListCompletePaths()
    {
        foreach(var group in fullPaths.GroupBy(Describe,StringComparer.Ordinal))
        {
            var peers=group.ToArray();
            foreach(var leg in peers)
            {
                string text=group.Key;
                if(peers.Length>1)
                {
                    var middle=leg.Via.Skip(1).Take(leg.Via.Length-2).ToArray();
                    var others=new HashSet<string>(peers.Where(p=>p!=leg).SelectMany(p=>p.Via),StringComparer.Ordinal);
                    string distinct=middle.FirstOrDefault(n=>!others.Contains(n));
                    text+=middle.Length==0 ? "（中间无其他节点）" : "（经"+(StationCatalog.GraphLabel(distinct)??String.Join("、",middle.Select(StationCatalog.GraphLabel)))+"）";
                }
                pathLabels[PathKey(leg)]=text;
            }
        }
        // A loop may even have the same nodes in the same order but change lines at
        // different occurrences of a repeated station. Spell out its individual hops.
        foreach(var group in fullPaths.GroupBy(p=>pathLabels[PathKey(p)]).Where(g=>g.Count()>1).ToArray())
            foreach(var leg in group)pathLabels[PathKey(leg)]=StationCatalog.GraphLabel(leg.From)+String.Concat(leg.Lines.Select((l,i)=>"（"+l+"）"+StationCatalog.GraphLabel(leg.Via[i+1])));
        foreach(var leg in fullPaths)options.Items.Add(pathLabels[PathKey(leg)]);
    }
    private async void LoadOptions()
    {
        if(request!=null){request.Cancel();request=null;}
        choices=new MapRouteChoices.Choice[0];fullPaths=new ReachabilityLeg[0];options.Items.Clear();
        var issue=Issue;
        direct.Enabled=step.Enabled=issue.CanChoose;
        if(!issue.CanChoose)
        {
            guidance.Text="此区间暂无可选线路。"; UpdateActions(); return;
        }
        var job=new CancellationTokenSource();request=job;
        var currentPlanner=planner;
        var prefix=walk.Steps.LastOrDefault();
        guidance.Text="正在读取客里表经由…";UpdateActions();
        var note=new MapRouteChoices.SearchNote();
        bool walking=step.Checked;
        bool reversing=walking && allowReversal.Checked;
        bool includeTurns=showTurnbacks.Checked, hasTurns=false;
        showTurnbacks.Visible=false;
        ReachabilityLeg[] paths=new ReachabilityLeg[0];
        string firstConflict=null;
        try
        {
            var result=await Task.Run(()=>{
                job.Token.ThrowIfCancellationRequested();
                if(currentPlanner==null)
                {
                    currentPlanner=issue.Planner(graph);
                    currentPlanner.BatchRoute=batchValidation!=null;
                }
                if(prefix==null)prefix=currentPlanner.Start;
                var candidates=reversing ? currentPlanner.ReversalOptions(prefix,job.Token,note) :
                    currentPlanner.BuildOptions(prefix,job.Token,addingRoute || batchValidation!=null,note);
                if(!walking)paths=CompletePaths(issue,candidates,currentPlanner);
                if(batchValidation!=null)
                {
                    Func<ReachabilityLeg,bool> fits=leg=>{
                        job.Token.ThrowIfCancellationRequested();
                        string conflict=batchValidation(leg);
                        if(String.IsNullOrEmpty(conflict))return true;
                        if(firstConflict==null)firstConflict=conflict;
                        return false;
                    };
                    if(walking)
                        candidates=candidates.Where(c=>!c.Next.Complete || fits(c.Next.ToLeg())).ToArray();
                    else paths=paths.Where(fits).ToArray();
                }
                // In a batch, a folded route can be the only one matching
                // every train. Never compare it against a rejected path.
                if(!walking && paths.Length>1 && issue.ViaStops.Length==0)
                {
                    var preferred=RouteTurnbacks.PreferThrough(paths,RailGeography.Default,job.Token);
                    hasTurns=preferred.Length<paths.Length;
                    if(!includeTurns)paths=preferred;
                }
                if(!walking && issue.PreferPassenger)
                    paths=paths.OrderBy(graph.Emu.Conventional).ToArray();
                return candidates;
            },job.Token);
            if(request!=job || IsDisposed || Disposing)return;
            planner=currentPlanner;
            if(prefix!=null && walk.Steps.Count==0)walk.Steps.Add(prefix);
            choices=result;
            fullPaths=paths;
            showTurnbacks.Visible=hasTurns;
            options.BeginUpdate();
            try
            {
                if(step.Checked)
                    foreach(var c in choices)options.Items.Add(c.Label);
                else ListCompletePaths();
            }
            finally {options.EndUpdate();}
            if(options.Items.Count==0 && note.BatchConflict!=null)
                guidance.Text=note.BatchConflict+"请分批选择车次，或扩大调整区间。";
            else if(options.Items.Count>0)guidance.Text=reversing ?
                "当前在"+StationCatalog.GraphLabel(prefix.Current)+"。点选线路继续，或选择换向。换向会保留来路，往返均计里程。" :
                step.Checked ? "从"+StationCatalog.GraphLabel(prefix.Current)+"选择线路和下一结算点，单击即可前进。" :
                "点选一条候选路径。需要折返时，切换到“逐个结算点选择”并勾选“允许换向”。";
            else if(firstConflict!=null)guidance.Text=walking ? firstConflict+" 可撤回上一段重选。" :
                firstConflict+" 可逐个结算点选其他线路，或返回调整勾选车次。";
            else if(choices.Length>0 && !step.Checked)guidance.Text="暂无完整候选，可逐个结算点选择线路。";
            else if(!String.IsNullOrEmpty(planner.Problem))guidance.Text=planner.Problem;
            else if(prefix!=null && prefix.Complete)guidance.Text=batchValidation!=null ? "已选到终点，可使用此经由或撤回上一段。" : editingService ? "已选到终点，可确认区间修改或退回上一步。" :
                "已选到终点，可应用到地图或退回上一步。";
            else if(reversing && note.TimeLimit)guidance.Text="当前区间的运行时分不足以继续，请检查已选经由。";
            else if(walking && !reversing)guidance.Text="未找到可直接接续的路径。如需原路折返，请勾选“允许换向”。"+
                (note.Conflict==null ? "" : note.Conflict);
            else if(!walking)guidance.Text="暂无完整候选，可切换到“逐个结算点选择”并勾选“允许换向”。"+
                (note.Conflict==null ? "" : note.Conflict);
            else if(note.Conflict!=null)guidance.Text="没有找到满足条件的候选。搜索时遇到的接续限制："+note.Conflict;
            else guidance.Text=issue.Minutes>=0 ?
                "两站间运行 "+issue.Minutes+" 分钟，未找到符合时分及站内接续条件的路径。" : "当前客里表和站内股道资料中未找到可接续至终点的路径。";
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) {if(request==job && !IsDisposed && !Disposing)guidance.Text="读取路径失败："+ex.Message;}
        finally
        {
            if(request==job && !IsDisposed && !Disposing){request=null;UpdateActions();}
            job.Dispose();
        }
    }
    private void SelectOption()
    {
        if(!ready || interval.SelectedIndex<0)return;
        int index=options.SelectedIndex;
        if(index>=0 && index<fullPaths.Length && direct.Checked)
        {
            walks.Remove(Issue.Key);
            SelectPath(fullPaths[index]);
        }
        UpdateActions();
    }
    private void SelectPath(ReachabilityLeg choice)
    {
        ReachabilityLeg before;
        existing.TryGetValue(Issue.Key,out before);
        if(ReferenceEquals(before,choice) || (before!=null && choice!=null && PathKey(before)==PathKey(choice)))
            Selections.Remove(Issue.Key);
        else Selections[Issue.Key]=choice;
    }
    private MapRouteChoices.Choice ChoiceAt(Point point)
    {
        if(!step.Checked || request!=null || !options.ClientRectangle.Contains(point))return null;
        int index=options.IndexFromPoint(point);
        return index>=0 && index<choices.Length && options.GetItemRectangle(index).Contains(point) ? choices[index] : null;
    }
    private void Advance() { Advance(options.SelectedIndex); }
    private void Advance(int index)
    {
        if(!step.Checked || request!=null || index<0 || index>=choices.Length)return;
        var next=choices[index].Next;
        walk.Steps.Add(next);
        walks[Issue.Key]=walk;
        if(next.Complete)
        {
            walk.BeforeFinish=CurrentSelection();
            SelectPath(next.ToLeg());
        }
        LoadOptions();
    }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ready=false;
        if(request!=null){request.Cancel();request=null;}
        base.OnFormClosed(e);
    }
}
