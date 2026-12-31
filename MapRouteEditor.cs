using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

// Size the two train lists after WinForms has scaled fonts, borders and buttons.
// The grid receives any spare height. A tiny desktop can still scroll the form.
internal static class RouteListLayout
{
    internal static void Fit(Form dialog,Form owner,TableLayoutPanel layout,DataGridView grid,
        TableLayoutPanel filters=null,Label feedback=null)
    {
        var area=Screen.FromControl(owner).WorkingArea;
        int chromeWidth=dialog.Width-dialog.ClientSize.Width, chromeHeight=dialog.Height-dialog.ClientSize.Height;
        int minWidth=dialog.MinimumSize.Width-chromeWidth;
        if(filters!=null)
            minWidth=Math.Max(minWidth,layout.Padding.Horizontal+filters.Margin.Horizontal+
                filters.Controls.Cast<Control>().Sum(c=>c.Margin.Horizontal+
                    (c is TextBox ? Math.Max(115,4*c.Font.Height) : c.GetPreferredSize(Size.Empty).Width)));
        int columns=grid.Columns.Cast<DataGridViewColumn>().Sum(c=>c.AutoSizeMode==DataGridViewAutoSizeColumnMode.None ?
            c.Width : c.MinimumWidth);
        int tableWidth=columns+grid.Margin.Horizontal+layout.Padding.Horizontal+SystemInformation.VerticalScrollBarWidth;
        int width=Math.Max(dialog.ClientSize.Width,tableWidth+4*grid.Font.Height);

        int fixedHeight=layout.Padding.Vertical+layout.GetRowHeights().Where((h,i)=>i!=layout.GetRow(grid)).Sum()
            +grid.Margin.Vertical+grid.ColumnHeadersHeight;
        if(feedback!=null)fixedHeight+=Math.Max(0,2*(feedback.Font.Height+4)-feedback.Height);
        int minHeight=Math.Max(dialog.MinimumSize.Height-chromeHeight,
            fixedHeight+4*grid.RowTemplate.Height+SystemInformation.HorizontalScrollBarHeight);
        int height=Math.Max(dialog.ClientSize.Height,fixedHeight+9*grid.RowTemplate.Height);
        dialog.MinimumSize=new Size(Math.Min(area.Width,minWidth+chromeWidth),Math.Min(area.Height,minHeight+chromeHeight));
        dialog.Size=new Size(Math.Min(area.Width,width+chromeWidth),Math.Min(area.Height,height+chromeHeight));
        if(minWidth+chromeWidth>area.Width || minHeight+chromeHeight>area.Height)
            layout.AutoScrollMinSize=new Size(minWidth-layout.Padding.Horizontal,minHeight-layout.Padding.Vertical);
    }
}

internal sealed class MapRouteEditor : Form
{
    private enum View { Pending, Manual, Search, All, Ignored }

    private sealed class Row
    {
        internal ReachabilityService Service;
        internal ReachabilitySection[] Sections;
        internal MissingService Missing;
        internal ReachabilityLeg Added;
        internal MapPassage[] Passages;
        internal int AddedCount;
        internal string Train { get { return Missing==null ? Service.Train : Missing.Train; } }
        internal string RunKey { get { return Missing==null ? Service.Key : Missing.Key; } }
        internal string ReviewKey { get { return Missing!=null ? Missing.Key : Sections.Length==1 ? Sections[0].Key : null; } }
        internal string Key { get { return Missing==null ? Sections.Length==0 ? Service.Key : Sections[0].Key+"/"+Sections.Length :
            Added==null ? Missing.Key : Missing.SectionKey(Added.From,Added.To); } }
        // The unedited prefix and suffix identify the same visit after a
        // replacement changes the number of nodes inside the selected span.
        internal string RangeKey { get { return Key+(Passages==null ? "" : "/"+(Passages[0]==null?0:Passages[0].Start)+"/"+
            (Passages.Last()==null?-1:Passages.Last().Route.Lines.Length-Passages.Last().End)); } }
        internal string Start {get {return Passages==null || Passages[0]==null ? Sections[0].From : Passages[0].From;}}
        internal string End {get {return Passages==null || Passages.Last()==null ? Sections.Last().To : Passages.Last().To;}}
        private static string Visit(MapPassage span,int index)
        {
            string name=span.Route.Via[index];
            if(Array.IndexOf(span.Route.Via,name)==Array.LastIndexOf(span.Route.Via,name))return StationCatalog.GraphLabel(name);
            return StationCatalog.GraphLabel(name)+"（第"+span.Route.Via.Take(index+1).Count(s=>s==name)+"次）";
        }
        internal string Interval
        {
            get
            {
                var a=Passages==null ? null : Passages[0];
                var b=Passages==null ? null : Passages.Last();
                return (a==null ? StationCatalog.GraphLabel(Start) : Visit(a,a.Start))+" → "+(b==null ? StationCatalog.GraphLabel(End) : Visit(b,b.End));
            }
        }
        internal TrunkBan Ban { get { return Missing==null ? TrunkRules.For(Service) : TrunkRules.For(Missing); } }
        internal DateTime Date { get { return Missing==null ? Service.OriginDate : Missing.Day; } }
    }

    private readonly ReachabilityMap map;
    private readonly ReachabilityMap source;
    private readonly MapReview before;
    internal readonly MapReview Review;
    private readonly Dictionary<string,MapEndpoints> originalEnds=new Dictionary<string,MapEndpoints>(StringComparer.Ordinal);
    private readonly TextBox trainFilter=new TextBox { Name="filterRouteTrain",AccessibleName="筛选车次",Width=115,Anchor=AnchorStyles.Left|AnchorStyles.Right };
    private readonly Button endpoints=new Button { Name="editEndpoints" };
    private readonly Button confirmStops=new Button { Name="confirmServiceStops",Visible=false };
    private readonly Button ignore=new Button { Name="toggleIgnore" };
    private readonly ReachabilityDrawing drawing;
    private readonly IDictionary<string, ReachabilityLeg> original;
    private readonly Dictionary<string,string> graphCodes;
    internal readonly Dictionary<string, ReachabilityLeg> Selections =
        new Dictionary<string, ReachabilityLeg>(StringComparer.Ordinal);
    private readonly SearchTextBox from = new SearchTextBox { Name="intervalFrom", AccessibleName="区间起站" };
    private readonly SearchTextBox to = new SearchTextBox { Name="intervalTo", AccessibleName="区间到站" };
    private readonly DataGridView grid = new DataGridView { Name="routeServices", AccessibleName="可调整的车次区间",
        Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false, AllowUserToDeleteRows=false,
        AllowUserToResizeRows=false, RowHeadersVisible=false, MultiSelect=false,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        BorderStyle=BorderStyle.None, CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal };
    private readonly Label summary = new Label { Name="routeSummary", AutoSize=true, Anchor=AnchorStyles.Left };
    private readonly Label feedback = new Label { Name="routeFeedback", AutoSize=true, Dock=DockStyle.Fill };
    private readonly Button select = new Button { Name="editServiceSection" };
    private readonly Button previous = new Button { Name="editInboundSection",Visible=false };
    private readonly Button add = new Button { Name="addAnotherSection", Visible=false };
    private readonly Button fullRoute = new Button { Name="addFullRoute", Visible=false };
    private readonly Button remove = new Button { Name="removeAddedSection", Visible=false };
    private readonly Button close = new Button { DialogResult=DialogResult.Cancel };
    private readonly Button apply = new Button { Name="applyServiceRoutes" };
    private View view;
    private string first, last;

    internal MapRouteEditor(Form owner, ReachabilityMap map, ReachabilityDrawing drawing,
        IDictionary<string, ReachabilityLeg> choices)
        : this(owner,map,drawing,choices,map,new MapReview(),null) {}

    internal MapRouteEditor(Form owner,ReachabilityMap map,ReachabilityDrawing drawing,
        IDictionary<string,ReachabilityLeg> choices,ReachabilityMap source,MapReview applied,MapReview draft)
    {
        this.source=source;before=applied;Review=(draft??applied).Copy();
        foreach(var service in source.Services)originalEnds[service.Key]=new MapEndpoints(service.Origin,service.Destination);
        foreach(var service in source.MissingServices)originalEnds[service.Key]=new MapEndpoints(service.Origin,service.Destination);
        this.map=map; this.drawing=drawing; original=choices;
        graphCodes=(map.RouteGraph??SmartRailGraph.Embedded.Value).NodeCodes;
        Text="调整车次经由"; Font=owner.Font;
        AutoScaleDimensions=new SizeF(96,96); AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent; ShowInTaskbar=false; MinimizeBox=false;
        ClientSize=new Size(960,570); MinimumSize=new Size(700,445);
        TimetableStyle.WindowChrome(this);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(14), ColumnCount=1, RowCount=6,AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<root.RowCount;i++)
            root.RowStyles.Add(i==3 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var fields=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, RowCount=1, ColumnCount=5, Margin=Padding.Empty };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var search=new Button { Name="findRouteInterval" };
        TimetableForm.ConfigureButton(search,"查找区间",false);
        var entries=StationCatalog.Codes.Select(StationCatalog.ForGraphNode).ToDictionary(e=>e.Name,StringComparer.Ordinal);
        Func<string,StationCatalog.Entry> entry=name=>{
            StationCatalog.Entry station;
            if(!entries.TryGetValue(name,out station))entries[name]=station=StationCatalog.ForGraphNode("@"+name);
            return station;
        };
        var served=map.Services.SelectMany(s=>s.Stops).Concat(map.MissingServices.SelectMany(KnownStations))
            .Concat(map.Services.SelectMany(s=>s.Sections).Select(drawing.IssueFor)
                .Where(i=>i.DisplayedDefault!=null).SelectMany(i=>i.DisplayedDefault.Via))
            .Concat(choices.Values.Where(p=>p!=null).SelectMany(p=>p.Via))
            .Distinct(StringComparer.Ordinal).Select(entry).ToArray();
        foreach(var box in new[]{from,to})
        {
            box.Anchor=AnchorStyles.Left|AnchorStyles.Right; box.SearchButton=search;
            box.Suggestions=new StationSuggestions(this,box,box,()=>true,input=>StationCatalog.MatchEntries(
                served.Concat(Selections.Values.Where(p=>p!=null).SelectMany(p=>p.Via).Select(entry)).Distinct(),input));
            TimetableStyle.Input(box);
        }
        fields.Controls.Add(Caption("区间起站"),0,0); fields.Controls.Add(from,1,0);
        fields.Controls.Add(Caption("区间到站"),2,0); fields.Controls.Add(to,3,0);
        fields.Controls.Add(search,4,0); root.Controls.Add(fields,0,0);
        search.Click+=(s,e)=>Find();

        var bar=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, ColumnCount=7, RowCount=1, Margin=new Padding(0,5,0,3) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=2;i<7;i++)bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        TimetableStyle.Input(trainFilter);
        bar.Controls.Add(Caption("筛选车次"),0,0);bar.Controls.Add(trainFilter,1,0);
        trainFilter.TextChanged+=(s,e)=>ShowRows();
        trainFilter.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;grid.Focus();}};
        var pending=ViewLink("showPendingRoutes","待补区间",View.Pending);
        var manual=ViewLink("showManualRoutes","人工调整",View.Manual);
        bar.Controls.Add(ViewLink("showAllRoutes","全部车次",View.All),2,0);
        bar.Controls.Add(ViewLink("showIgnoredRoutes","已忽略",View.Ignored),5,0);
        var batch=new Button { Name="batchServiceRoutes" };
        TimetableForm.ConfigureButton(batch,"批量选经由…",false);
        batch.Click+=(s,e)=>BatchEdit();
        bar.Controls.Add(pending,3,0); bar.Controls.Add(manual,4,0);
        bar.Controls.Add(batch,6,0); root.Controls.Add(bar,0,1);

        var tools=new TableLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=new Padding(0,0,0,4)};
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        TimetableForm.ConfigureButton(confirmStops,"确认停站…",false);
        confirmStops.Click+=(s,e)=>ChooseStops();
        TimetableForm.ConfigureButton(endpoints,"修改始发终到…",false);
        TimetableForm.ConfigureButton(ignore,"忽略此段",false);
        endpoints.Click+=(s,e)=>ChangeEndpoints();
        ignore.Click+=(s,e)=>ToggleIgnore();
        tools.Controls.Add(summary,0,0);tools.Controls.Add(confirmStops,1,0);
        tools.Controls.Add(endpoints,2,0);tools.Controls.Add(ignore,3,0);
        root.Controls.Add(tools,0,2);

        TimetableStyle.Grid(grid);
        grid.RowTemplate.Height=Math.Max(30,Font.Height+12);
        grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        string[] names={"车次","始发站","终到站",map.MissingServices.Length==0?"始发日期 / 时刻":"日期 / 时刻","调整区间","状态"};
        string[] samples={"G8888/G8889","景德镇北","景德镇北","2026-12-25 23:59","连云港 → 合肥南","已应用·缺轨迹"};
        int[] widths={132,105,105,185,210,165};
        for(int i=0;i<names.Length;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=names[i], FillWeight=widths[i],
                MinimumWidth=TextRenderer.MeasureText(samples[i],Font).Width+12,
                SortMode=DataGridViewColumnSortMode.NotSortable });
        root.Controls.Add(grid,0,3);
        feedback.Margin=new Padding(2,7,0,3); root.Controls.Add(feedback,0,4);
        var actions=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, RowCount=1, ColumnCount=3, Margin=Padding.Empty };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        select.Anchor=AnchorStyles.Left;
        TimetableForm.ConfigureButton(select,"选择经由…",false);
        TimetableForm.ConfigureButton(close,"关闭",false); TimetableForm.ConfigureButton(apply,"应用到地图",true);
        // The parent measures its percentage cell at zero width on the first
        // pass. Wrapping here reserved one full row for each visible button.
        var left=new FlowLayoutPanel {AutoSize=true,WrapContents=false,Dock=DockStyle.Fill,Margin=Padding.Empty};
        TimetableForm.ConfigureButton(remove,"移除此段",false);
        remove.Click+=(s,e)=>{
            var row=SelectedRow;
            if(row==null || row.Added==null || row.Passages!=null) return;
            Stage(row.Key,Removing(row) ? row.Added : null);
            ShowRows();
        };
        TimetableForm.ConfigureButton(add,"新增经由…",false);
        add.Click+=(s,e)=>Edit(true);
        TimetableForm.ConfigureButton(fullRoute,"补全程…",false);
        fullRoute.Click+=(s,e)=>Edit(false,false,true);
        TimetableForm.ConfigureButton(previous,"调整进站段…",false);
        previous.Click+=(s,e)=>Edit(false,true);
        left.Controls.Add(previous);left.Controls.Add(fullRoute);left.Controls.Add(select); left.Controls.Add(add); left.Controls.Add(remove);
        actions.Controls.Add(left,0,0); actions.Controls.Add(close,1,0); actions.Controls.Add(apply,2,0);
        root.Controls.Add(actions,0,5); CancelButton=close;
        select.Click+=(s,e)=>Edit();
        grid.CellDoubleClick+=(s,e)=>{ if(e.RowIndex>=0) {if(view==View.All || e.ColumnIndex==1 || e.ColumnIndex==2)ChangeEndpoints();else Edit();} };
        grid.KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Enter) { e.SuppressKeyPress=true; if(view==View.All)ChangeEndpoints();else Edit(); } };
        grid.CurrentCellChanged+=(s,e)=>ShowSelected();
        apply.Click+=(s,e)=>DialogResult=DialogResult.OK;
        TimetableStyle.Watch(this,()=>{ BackColor=TimetableStyle.Paper; ForeColor=TimetableStyle.Ink; feedback.ForeColor=TimetableStyle.Muted; });
        if(!Rows().Any() && Review.Ignored.Count==0)view=original.Count>0 ? View.Manual : View.All;
        ShowRows();
        Load+=(s,e)=>RouteListLayout.Fit(this,owner,root,grid,bar,feedback);
    }

    private static Label Caption(string text)
    {
        return new Label { Text=text, Anchor=AnchorStyles.Left, AutoSize=true };
    }

    internal void ResumeChanges(IDictionary<string,ReachabilityLeg> changes)
    {
        foreach(var entry in changes) Stage(entry.Key,entry.Value);
        view=changes.Count>0 ? View.Manual : View.All;
        ShowRows();
    }

    private void ToggleIgnore()
    {
        var row=SelectedRow;
        if(row==null || row.ReviewKey==null)return;
        string what=row.Train+(row.Missing==null ? " "+row.Interval : "");
        bool restore=Review.Ignored.Remove(row.ReviewKey);
        if(!restore)Review.Ignored.Add(row.ReviewKey);
        ShowRows();
        feedback.Text=what+(restore?" 已恢复提醒。":" 已忽略，保留原图和经由。可在“已忽略”中恢复。")+
            (apply.Enabled?"请点“应用到地图”。":"");
    }

    private void ChooseStops()
    {
        var row=SelectedRow;
        if(row==null || row.Missing==null)return;
        var service=row.Missing;
        var routes=Effective().Where(p=>service.Owns(p.Key) && ReachabilityDrawing.FitsAddition(service,p.Key,p.Value))
            .Select(p=>p.Value);
        var plan=new ManualStopPlan(service,routes,map.OriginStations);
        if(plan.Stations.Length==0)
        {
            feedback.Text=plan.Automatic.Length==0 ? "请先补齐与所选车站相连的经由，再确认中间停站。" :
                String.Join("、",plan.Automatic)+"自动计入。该经由暂无可勾选的中间客运站。";
            return;
        }
        using(var dialog=new ManualStopsDialog(this,service,plan,Review.StopsFor(service.Key)))
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            Review.SetStops(service.Key,dialog.SelectedStops);
        }
        ShowRows();
        feedback.Text=service.Train+" 已勾选 "+Review.StopsFor(service.Key).Length+" 个中间停站。"+
            (apply.Enabled ? "点“应用到地图”更新站点和图例。" : "停站未改变。");
    }

    private void ChangeEndpoints()
    {
        var row=SelectedRow;
        if(row==null)return;
        string key=row.RunKey;
        var raw=originalEnds[key];
        using(var dialog=new MapEndpointDialog(this,row.Train,raw,Review.Get(key)??raw,
            source.Runs.FirstOrDefault(r=>r.Key==key)))
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            if(dialog.Result==null)Review.Ends.Remove(key);else Review.Ends[key]=dialog.Result;
        }
        ShowRows();
        feedback.Text=row.Train+"　"+(Review.Get(key)??raw)+(apply.Enabled ? "。点“应用到地图”后更新本图。" : "。")+
            (row.Missing==null ? "" : "可按新起讫站新增经由，已有人工经由可在“人工调整”中移除。");
    }

    private bool Changed(string key)
    {
        var current=Review.Get(key);var prior=before.Get(key);
        return current==null ? prior!=null : !current.Same(prior);
    }

    private IEnumerable<MissingService> MissingRows()
    {
        return source.MissingServices.Select(m=>m.WithEndpoints(Review.Get(m.Key)));
    }

    private LinkLabel ViewLink(string name,string label, View next)
    {
        var link=new LinkLabel { Name=name, Text=label, AutoSize=true, Anchor=AnchorStyles.Right, Margin=new Padding(9,3,2,3) };
        TimetableStyle.Link(link);
        link.LinkClicked+=(s,e)=>{ view=next; ShowRows(); };
        return link;
    }

    private string Station(string value)
    {
        string text=StationCatalog.GraphName(value,graphCodes.ContainsKey);
        if(graphCodes.ContainsKey(text))return text;
        try { return StationCatalog.NameFor(StationCatalog.Resolve(text)); }
        catch(ArgumentException) { return text; }
    }

    private void Find()
    {
        first=Station(from.Text); last=Station(to.Text);
        view=View.Search; ShowRows();
        if(first.Length==0) from.Focus();
        else if(last.Length==0) to.Focus();
    }

    private static IEnumerable<string> KnownStations(MissingService service)
    {
        return service.Calls.Select(r=>r.Station).Concat(new[]{service.Origin,service.Destination})
            .Where(s=>!String.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal);
    }

    private Dictionary<string,ReachabilityLeg> Effective()
    {
        var effective=new Dictionary<string,ReachabilityLeg>(original,StringComparer.Ordinal);
        foreach(var item in Selections)
            if(item.Value==null) effective.Remove(item.Key); else effective[item.Key]=item.Value;
        return effective;
    }

    private IEnumerable<Row> Rows() { return Rows(view,first,last,Effective()); }

    private IEnumerable<Row> Rows(View view,string first,string last,Dictionary<string,ReachabilityLeg> effective)
    {
        foreach(var missing in MissingRows())
        {
            var added=effective.Where(p=>missing.Owns(p.Key)).Select(p=>p.Value).ToArray();
            if(view==View.All || view==View.Ignored)
            {
                if(view==View.All || Review.Ignored.Contains(missing.Key))
                    yield return new Row {Missing=missing,AddedCount=added.Length};
            }
            else if(view==View.Pending)
            {
                if(Review.Ignored.Contains(missing.Key))continue;
                if(missing.NeedsRoute(added) || (Selections.Keys.Any(missing.Owns) &&
                    missing.NeedsRoute(original.Where(p=>missing.Owns(p.Key)).Select(p=>p.Value))))
                    yield return new Row {Missing=missing,AddedCount=added.Length};
            }
            else
            {
                bool hasFull=added.Any(p=>missing.IsFull(p.From,p.To));
                var removing=original.Where(p=>!hasFull && missing.Owns(p.Key) && !effective.ContainsKey(p.Key)).Select(p=>p.Value);
                var matching=added.Concat(removing).Where(p=>view==View.Manual || (p.From==first && p.To==last) ||
                    (p.To==first && p.From==last)).ToArray();
                foreach(var leg in matching) yield return new Row {Missing=missing,Added=leg,AddedCount=added.Length};
                bool found=matching.Length!=0;
                if(view==View.Search)
                    foreach(var leg in added)
                        foreach(var span in MapPassage.Within(leg,first,last).Where(p=>!p.Whole))
                        {
                            found=true;
                            yield return new Row {Missing=missing,Added=leg,AddedCount=added.Length,Passages=new[]{span}};
                        }
                if(view==View.Search && !found && first!=last &&
                    KnownStations(missing).Contains(first) && KnownStations(missing).Contains(last))
                    yield return new Row {Missing=missing,AddedCount=added.Length};
            }
        }
        if(view==View.Search)
        {
            if(first.Length==0 || last.Length==0) yield break;
            foreach(var interval in map.FindIntervals(first,last))
                yield return new Row { Service=interval.Service, Sections=interval.Sections };
            foreach(var service in map.Services)
            {
                var routes=service.Sections.Select(section=>{
                    ReachabilityLeg selected;
                    return effective.TryGetValue(section.Key,out selected) ? selected : drawing.IssueFor(section).DisplayedDefault;
                }).ToArray();
                foreach(var match in MapPassage.Find(service,routes,first,last))
                    yield return new Row { Service=service, Sections=service.Sections.Skip(match.Key).Take(match.Value.Length).ToArray(),
                        Passages=match.Value };
            }
            yield break;
        }
        if(view==View.All)
        {
            foreach(var service in map.Services)yield return new Row {Service=service,Sections=service.Sections};
            yield break;
        }
        if(view==View.Ignored)
        {
            foreach(var service in map.Services)
                foreach(var section in service.Sections.Where(s=>Review.Ignored.Contains(s.Key)))
                    yield return new Row {Service=service,Sections=new[]{section}};
            yield break;
        }
        if(view==View.Pending)
        {
            foreach(var issue in drawing.RouteIssues.Where(Review.Pending))
                yield return new Row { Service=issue.Service, Sections=new[]{issue.Section} };
            yield break;
        }
        foreach(var service in map.Services)
            foreach(var section in service.Sections)
                if(original.ContainsKey(section.Key) || Selections.ContainsKey(section.Key))
                    yield return new Row { Service=service, Sections=new[]{section} };
    }

    private void ShowRows()
    {
        var selected=SelectedRow;
        var effective=Effective();
        string keyword=trainFilter.Text.Trim();
        var rows=Rows(view,first,last,effective).Where(r=>r.Train.IndexOf(keyword,StringComparison.OrdinalIgnoreCase)>=0)
            .OrderBy(r=>r.Missing==null ? 3 : r.AddedCount>0 ? 2 : r.Missing.Unchecked ? 1 : 0)
            .ThenBy(r=>r.Train,StringComparer.Ordinal).ThenBy(r=>r.Date)
            .ThenBy(r=>r.Missing==null ? r.Service.Key : r.Missing.Key,StringComparer.Ordinal)
            .ThenBy(r=>r.Missing==null && r.Sections.Length>0 ? r.Sections[0].Index : 0).ToArray();
        grid.SuspendLayout();
        grid.Rows.Clear();
        foreach(var row in rows)
        {
            int index;
            if(row.Missing!=null)
            {
                var m=row.Missing;
                bool whole=m.OffersFull && effective.ContainsKey(m.SectionKey(m.Origin,m.Destination));
                string interval=row.Added==null ? "站表："+String.Join("、",m.Calls.Select(c=>c.Station).Distinct()) :
                    row.Passages==null ? StationCatalog.GraphInterval(row.Added.From,row.Added.To) : row.Interval;
                if(whole && row.Added!=null && row.Passages==null)interval="全程 · "+interval;
                string state=row.Added==null ? (Selections.Keys.Any(m.Owns) ? "待应用" :
                    whole ? "已补全程经由" :
                    (m.Unchecked ? "停止前未核对" : "缺全程表")+(row.AddedCount==0 ? "" : " · 已补 "+row.AddedCount+" 段")) :
                    Removing(row) ? "待移除" : Selections.ContainsKey(row.Key) ? "待应用" :
                    drawing.IsAddedRouteComplete(row.Key) ? "已应用" : "已应用·缺轨迹";
                index=grid.Rows.Add(m.Train,Published(m.Origin),Published(m.Destination),
                    m.Day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" 站表",interval,state);
                grid.Rows[index].Cells[3].ToolTipText=BoardTimes(m);
            }
            else
            {
                var service=row.Service; var parts=row.Sections;
                var ends=Review.Get(service.Key)??originalEnds[service.Key];
                string interval=view==View.All ? "全程 · "+service.Stops.Length+" 站" : row.Interval;
                string state=view==View.All ? (parts.Any(p=>Review.Pending(drawing.IssueFor(p))) ? "有待补区间" :
                    parts.Any(p=>Review.Ignored.Contains(p.Key)) ? "已忽略部分" : "已有全程表") : State(parts);
                index=grid.Rows.Add(service.Train,ends.From,ends.To,
                    service.OriginDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" "+(Changed(service.Key)?"":service.OriginDeparture),interval,state);
                grid.Rows[index].Cells[4].ToolTipText=parts.Length==0 ? service.Origin : StopSequence(parts);
            }
            if(row.ReviewKey!=null && Review.Ignored.Contains(row.ReviewKey) && row.Added==null)
                grid.Rows[index].Cells[5].Value="已忽略";
            if(Changed(row.RunKey))grid.Rows[index].Cells[5].Value="起讫待应用";
            else if(row.Missing!=null && row.AddedCount>0 && !Review.StopsFor(row.RunKey).SequenceEqual(before.StopsFor(row.RunKey)))
                grid.Rows[index].Cells[5].Value="停站待应用";
            else if(Review.Ends.ContainsKey(row.RunKey) && view==View.All)grid.Rows[index].Cells[5].Value="已改起讫";
            if(Review.Ends.ContainsKey(row.RunKey))
                grid.Rows[index].Cells[1].ToolTipText=grid.Rows[index].Cells[2].ToolTipText="原始记录　"+originalEnds[row.RunKey];
            grid.Rows[index].Cells[5].ToolTipText=Convert.ToString(grid.Rows[index].Cells[5].Value);
            grid.Rows[index].Tag=row;
            if(selected!=null && selected.RangeKey==row.RangeKey)
                grid.CurrentCell=grid.Rows[index].Cells[0];
        }
        grid.ResumeLayout();
        summary.Text=(view==View.Search ? "区间匹配" : view==View.Manual ? "人工调整" : view==View.All ? "全部车次" :
            view==View.Ignored ? "已忽略" : "待补区间")+"　"+rows.Length+" 条";
        int changes=Selections.Count+Review.Changes(before);
        if(changes>0) summary.Text+=" · "+changes+" 项待应用";
        else if(original.Count>0) summary.Text+=" · 已应用";
        apply.Enabled=changes>0;
        close.Text=apply.Enabled ? "取消" : "关闭";
        ShowSelected();
    }

    private Row SelectedRow { get { return grid.CurrentRow==null ? null : grid.CurrentRow.Tag as Row; } }
    private bool Removing(Row row)
    {
        ReachabilityLeg choice;
        return Selections.TryGetValue(row.Key,out choice) && choice==null;
    }

    private static string Published(string value) { return String.IsNullOrWhiteSpace(value) ? "未公布" : value; }
    private static string BoardTimes(MissingService service)
    {
        return String.Join("；",service.Calls.Select(r=>r.Station+
            (String.IsNullOrWhiteSpace(r.Arrival) ? "" : " 到 "+r.Arrival)+
            (String.IsNullOrWhiteSpace(r.Departure) ? "" : " 开 "+r.Departure)));
    }

    private string State(ReachabilitySection[] sections)
    {
        if(sections.Any(s=>Selections.ContainsKey(s.Key))) return "待应用";
        var issues=sections.Select(drawing.IssueFor).ToArray();
        if(issues.Any(i=>i.StationTurnUnverified))return "站内走法待核";
        if(issues.Any(i=>i.NeedsUserReview && !i.CanChoose)) return "缺线路节点";
        if(issues.Any(i=>i.NeedsUserReview)) return "待补";
        if(issues.Any(i=>i.ManualApplied && !i.GeometryComplete)) return "已应用·缺轨迹";
        if(issues.Any(i=>i.SingleCandidate && !i.GeometryComplete)) return "自动经由·缺轨迹";
        return issues.Any(i=>i.ManualApplied) ? "已应用" : "已自动绘制";
    }

    private static string StopSequence(ReachabilitySection[] sections)
    {
        return String.Join(" → ",new[]{sections[0].From}.Concat(sections.Select(s=>s.To)));
    }

    private void ShowSelected()
    {
        var row=SelectedRow;
        endpoints.Enabled=row!=null;
        confirmStops.Visible=row!=null && row.Missing!=null && row.AddedCount>0;
        bool hidden=row!=null && row.ReviewKey!=null && Review.Ignored.Contains(row.ReviewKey);
        ignore.Text=hidden ? "恢复提醒" : row!=null && row.Missing!=null ? "忽略此车" : "忽略此段";
        ignore.Enabled=row!=null && row.ReviewKey!=null && (hidden || view==View.Pending ||
            (row.Service!=null && Review.Pending(drawing.IssueFor(row.Sections[0]))));
        select.Enabled=row!=null && !(row.Added!=null && Removing(row)) &&
            (row.Service==null || (row.Sections.Length>0 && !Changed(row.RunKey)));
        bool offers=row!=null && row.Missing!=null && row.Missing.OffersFull && row.Passages==null;
        bool whole=offers && Effective().ContainsKey(row.Missing.SectionKey(row.Missing.Origin,row.Missing.Destination));
        fullRoute.Visible=offers && row.Added==null && !whole;
        remove.Visible=row!=null && row.Added!=null && row.Passages==null;
        add.Visible=remove.Visible && !whole;
        if(remove.Visible) remove.Text=Removing(row) ? "撤销移除" : whole ? "移除全程" : "移除此段";
        bool pair=select.Enabled && row.Service!=null && row.Passages==null && row.Sections.Length==1 &&
            drawing.IssueFor(row.Sections[0]).ReviewNeighbor!=null;
        previous.Visible=pair;
        select.Text=pair ? "调整出站段…" : whole ? "修改全程…" :
            row!=null && row.Missing!=null && row.Added==null ? "新增经由…" : "选择经由…";
        if(row==null)
        {
            if(trainFilter.Text.Trim().Length>0) feedback.Text="此列表中没有匹配车次。可切换到“全部车次”或清空车次筛选。";
            else if(apply.Enabled) feedback.Text="点击“应用到地图”以保存本次修改。";
            else if(view==View.Ignored) feedback.Text="暂无已忽略的提醒。";
            else if(view==View.All) feedback.Text="本图没有可调整的车次。";
            else if(view==View.Pending) feedback.Text="没有待补区间。可在“全部车次”中修改起讫站，或在“已忽略”中恢复提醒。";
            else if(view==View.Manual) feedback.Text="当前图还没有人工调整。输入两站可查找要修改的车次。";
            else feedback.Text=first.Length==0 || last.Length==0 ? "请输入区间起站和到站。" : "本图没有匹配这两个站的车次区间。";
            return;
        }
        if(row.Service!=null && (view==View.All || Changed(row.RunKey)))
        {
            feedback.Text=Changed(row.RunKey) ? "起讫站已修改。请先应用到地图，再按新的区间调整经由。" :
                "双击车次可修改始发站和终到站。原始记录　"+originalEnds[row.RunKey]+"。";
            return;
        }
        if(view==View.Ignored)
        {
            feedback.Text="仅隐藏本图的待补提醒。点“恢复提醒”后应用，仍需核对的区间会重新列出。";
            return;
        }
        if(row.Passages!=null)
        {
            string parent=row.Missing==null ? "时刻表第 "+(row.Sections[0].Index+1)+" 至 "+(row.Sections.Last().Index+2)+
                " 站（"+StationCatalog.GraphInterval(row.Sections[0].From,row.Sections.Last().To)+"）" : "人工区间 "+StationCatalog.GraphInterval(row.Added.From,row.Added.To);
            feedback.Text=parent+" 内的 "+row.Interval+"。只调整所选范围内的经由。";
            return;
        }
        if(row.Missing!=null)
        {
            string action=row.Added==null ? (Selections.Keys.Any(row.Missing.Owns) ? "点击“应用到地图”保存本车修改。" :
                whole ? "已补全程经由，可查找区间单独调整。" : offers ? "可直接补全程，或点“新增经由”分段补录。" : "可按运行方向新增区间。") :
                Removing(row) ? "点击“应用到地图”移除此段。" : Selections.ContainsKey(row.Key) ? "已选择经由，点击“应用到地图”重绘。" :
                drawing.IsAddedRouteComplete(row.Key) ? "此段经由已应用。" : "此段经由已应用，底图轨迹尚不完整。";
            if(row.AddedCount>0)
            {
                feedback.Text=action+"接通的起讫站自动计入。中间停站已选 "+Review.StopsFor(row.RunKey).Length+" 站，点“确认停站”修改。";
                return;
            }
            feedback.Text=(row.Missing.Unchecked ? "停止前尚未核对全程时刻表。" : "未取得全程时刻表。")+"站表记录："+BoardTimes(row.Missing)+"。"+action;
            return;
        }
        var parts=row.Sections;
        string range="时刻表第 "+(parts[0].Index+1)+" 至 "+(parts[parts.Length-1].Index+2)+" 站";
        if(parts.Length>1)
            feedback.Text=range+"，含 "+parts.Length+" 个相邻停站区间，可分别调整经由。";
        else
        {
            ReachabilityLeg choice;
            feedback.Text=range+"。"+(Selections.TryGetValue(parts[0].Key,out choice) ?
                (choice==null ? "点击“应用到地图”恢复自动经由。" : "已选好经由，点击“应用到地图”重绘。") : drawing.IssueFor(parts[0]).Reason);
        }
    }

    private IEnumerable<Tuple<string,string>> BatchIntervals(Row row)
    {
        string a=Station(from.Text),b=Station(to.Text);
        bool typed=a.Length>0 && b.Length>0 && a!=b;
        if(typed && (view==View.Search || a!=first || b!=last))yield return Tuple.Create(a,b);
        if(row!=null)
        {
            if(row.Service!=null && row.Sections.Length==0)yield break;
            if(row.Service!=null || row.Passages!=null)yield return Tuple.Create(row.Start,row.End);
            else if(row.Added!=null)yield return Tuple.Create(row.Added.From,row.Added.To);
            else foreach(var interval in row.Missing.SupplementIntervals())yield return interval;
        }
        if(typed)yield return Tuple.Create(a,b);
        foreach(var service in MissingRows().Where(m=>!Review.Ignored.Contains(m.Key)))
            foreach(var interval in service.SupplementIntervals())yield return interval;
        foreach(var issue in drawing.RouteIssues.Where(Review.Pending))
            yield return Tuple.Create(issue.From,issue.To);
    }

    private IEnumerable<MapBatchTarget> BatchTargets(string a,string b,Dictionary<string,ReachabilityLeg> effective)
    {
        var matches=Rows(View.Search,a,b,effective).Where(row=>row.Added==null || !Removing(row)).ToArray();
        var supplemented=new HashSet<MissingService>(matches.Where(row=>row.Added!=null).Select(row=>row.Missing));
        foreach(var row in matches)
        {
            string start,end;
            if(row.Service!=null || row.Passages!=null) { start=row.Start; end=row.End; }
            else if(row.Added!=null) { start=row.Added.From; end=row.Added.To; }
            else
            {
                if(supplemented.Contains(row.Missing))continue;
                var direction=MapBatchRoutes.KnownDirection(row.Missing,a,b);
                if(direction==null)continue;
                start=direction.Item1; end=direction.Item2;
            }
            yield return new MapBatchTarget {Service=row.Service,Sections=row.Sections,Missing=row.Missing,
                Passages=row.Passages,Added=row.Added,From=start,To=end};
        }
    }

    private void BatchEdit()
    {
        var intervals=BatchIntervals(SelectedRow).ToArray();
        if(intervals.Length==0)
        {
            feedback.Text="请输入批量调整的区间起站和到站，再点“批量选经由”。";
            (from.Text.Trim().Length==0 ? from : to).Focus();
            return;
        }
        var graph=map.RouteGraph??SmartRailGraph.Embedded.Value;
        var effective=Effective();
        using(var dialog=new MapBatchDialog(this,graph,intervals,(a,b)=>BatchTargets(a,b,effective),
            targets=>new MapBatchRoutes(graph,graphCodes,drawing,effective,targets)))
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            foreach(var p in dialog.Edits)Stage(p.Key,p.Value);
            from.Suggestions.Fill(StationCatalog.GraphLabel(dialog.From));to.Suggestions.Fill(StationCatalog.GraphLabel(dialog.To));
            Find();
            feedback.Text="已为 "+dialog.SelectedCount+" 条车次区间选定经由。"+
                (Selections.Count>0 ? "点击“应用到地图”保存并重绘。" : "所选车次已使用这条经由。");
        }
    }

    private void Edit(bool addSection=false,bool inbound=false,bool full=false)
    {
        var row=SelectedRow;
        if(row!=null && row.Service!=null && (row.Sections.Length==0 || Changed(row.RunKey)))return;
        if(row==null || (addSection && row.Passages!=null) || (!addSection && row.Added!=null && Removing(row))) return;
        if(inbound)
        {
            var neighbor=drawing.IssueFor(row.Sections[0]).ReviewNeighbor;
            if(neighbor==null)return;
            row=new Row { Service=row.Service,Sections=new[]{neighbor} };
        }
        var effective=Effective();
        MapRouteIssue[] issues;
        string caption;
        var graph=map.RouteGraph??SmartRailGraph.Embedded.Value;
        var partial=new Dictionary<string,MapPassage>(StringComparer.Ordinal);
        var parentKeys=new Dictionary<string,string>(StringComparer.Ordinal);
        if(row.Passages!=null)
        {
            issues=new MapRouteIssue[row.Passages.Length];
            for(int i=0;i<issues.Length;i++)
            {
                var span=row.Passages[i];
                var parent=row.Missing==null ? drawing.IssueFor(row.Sections[i]) : null;
                if(span==null || span.Whole) { issues[i]=parent; continue; }
                string parentKey=parent==null ? row.Key : parent.Key;
                string key=span.Key(parentKey);
                var slice=span.Slice();
                var auto=parent==null ? null : span.AutomaticPart(parent.AutomaticPath);
                bool preview=parent!=null && parent.PreviewPath==span.Route;
                bool manual=effective.ContainsKey(parentKey) && (span.Route.ManualEdges==null ||
                    span.Route.ManualEdges.Skip(span.Start).Take(span.End-span.Start).Any(m=>m));
                if(manual && auto!=null)effective[key]=slice;
                issues[i]=new MapRouteIssue {Key=key, From=span.From,To=span.To,Minutes=-1, CanChoose=true,
                    ExcludeJingjin=parent==null ? !Jingjin.Local(row.Missing) : parent.ExcludeJingjin,
                Ban=parent==null ? row.Ban : parent.Ban,
                    RequiresJinghu=parent==null ? ParallelSection.RequiresJinghu(row.Train) : parent.RequiresJinghu,
                    PreferPassenger=EmuCorridors.PreferPassenger(row.Train,row.Date),
                    ViaStops=parent==null ? row.Missing.RequiredVia(span.From,span.To) : new string[0],
                    CurrentPath=preview ? null : slice,PreviewPath=preview ? slice : null,Candidates=new[]{slice},ManualApplied=manual,
                    Approach=span.Start==0 ? null : new ReachabilityEdge(span.Route.Via[span.Start-1],span.From,span.Route.Lines[span.Start-1]),
                    Exit=span.End==span.Route.Lines.Length ? null : new ReachabilityEdge(span.To,span.Route.Via[span.End+1],span.Route.Lines[span.End]),
                    Reason="调整 "+StationCatalog.GraphInterval(span.Route.From,span.Route.To)+" 之间的途经区间。前后线路沿用当前经由。"};
                partial.Add(key,span); parentKeys.Add(key,parentKey);
            }
            caption=row.Train+"　始发站 "+Published(row.Missing==null ? row.Service.Origin : row.Missing.Origin)+
                "　终到站 "+Published(row.Missing==null ? row.Service.Destination : row.Missing.Destination);
        }
        else if(row.Missing!=null)
        {
            var m=row.Missing;
            string start, end;
            if(m.OffersFull && (full || (row.Added==null && effective.ContainsKey(m.SectionKey(m.Origin,m.Destination)))))
            { start=m.Origin; end=m.Destination; }
            else if(row.Added==null || addSection)
            {
                using(var entry=new MissingIntervalDialog(this,graph,m,view==View.Search?first:null,view==View.Search?last:null,effective))
                {
                    if(entry.ShowDialog(this)!=DialogResult.OK) return;
                    start=entry.From; end=entry.To;
                }
            }
            else { start=row.Added.From; end=row.Added.To; }
            issues=new[]{AdditionIssue(m,start,end,effective,graph)};
            caption=m.Train+"　始发站 "+Published(m.Origin)+"　终到站 "+Published(m.Destination);
        }
        else
        {
            issues=row.Sections.Select(drawing.IssueFor).ToArray();
            caption=row.Service.Train+"　始发站 "+row.Service.Origin+"　终到站 "+row.Service.Destination;
        }
        if(row.Service!=null)
        {
            var service=row.Service;
            int firstSection=row.Sections.First().Index, lastSection=row.Sections.Last().Index;
            var before=firstSection==0 ? null : CurrentLeg(service.Sections[firstSection-1],effective);
            var after=lastSection+1==service.Sections.Length ? null : CurrentLeg(service.Sections[lastSection+1],effective);
            if(before!=null)issues[0]=issues[0].WithBoundaries(LastEdge(before),null);
            if(after!=null)issues[issues.Length-1]=issues.Last().WithBoundaries(null,FirstEdge(after));
            // Only the two outside flanks are fixed. The reader can change any
            // of the other sections in this same dialog before confirming.
            foreach(int i in Enumerable.Range(0,issues.Length))
            {
                var left=service.Sections.Take(i==0 ? firstSection : 0).Select(s=>CurrentLeg(s,effective)).ToList();
                var right=service.Sections.Skip(i==issues.Length-1 ? lastSection+1 : service.Sections.Length)
                    .Select(s=>CurrentLeg(s,effective)).ToList();
                var span=row.Passages==null ? null : row.Passages[i];
                if(span!=null && span.Start>0)left.Add(new MapPassage(span.Route,0,span.Start).Slice());
                if(span!=null && span.End<span.Route.Lines.Length)
                    right.Insert(0,new MapPassage(span.Route,span.End,span.Route.Lines.Length).Slice());
                var picker=issues[i]=issues[i].WithBoundaries(null,null);
                picker.CheckRoute=path=>{
                    var chain=new List<ReachabilityLeg>(left){path};
                    if(path.To==picker.To)chain.AddRange(right);
                    return JinqinConnection.ConflictIndex(chain)>=0 ? JinqinConnection.Message :
                        MapCorridors.Conflict(graph,service.Train,chain);
                };
            }
        }
        else if(row.Missing!=null && row.Passages!=null)
        {
            var span=row.Passages[0];
            var other=effective.Where(p=>p.Key!=row.Key && row.Missing.Owns(p.Key) && p.Value!=null).Select(p=>p.Value).ToList();
            if(span.Start>0)other.Add(new MapPassage(span.Route,0,span.Start).Slice());
            if(span.End<span.Route.Lines.Length)other.Add(new MapPassage(span.Route,span.End,span.Route.Lines.Length).Slice());
            CheckAddition(issues[0],other.ToArray(),row.Train,graph);
        }
        using(var dialog=new MapRouteDialog(this,graph,issues,effective))
        {
            dialog.SetServiceCaption(caption);
            if(row.Missing!=null && row.Passages==null) dialog.SetAdditionMode(row.Missing.IsFull(issues[0].From,issues[0].To));
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            var edits=new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
            try
            {
                foreach(var item in dialog.Selections)
                {
                    MapPassage span;
                    if(!partial.TryGetValue(item.Key,out span)) { edits[item.Key]=item.Value; continue; }
                    string key=parentKeys[item.Key];
                    var section=row.Missing==null ? row.Sections.First(s=>s.Key==key) : null;
                    var replacement=item.Value;
                    if(replacement==null)
                    {
                        var auto=section==null ? null : span.AutomaticPart(drawing.IssueFor(section).AutomaticPath);
                        if(auto==null)throw new InvalidOperationException("这两个途经站之间缺少唯一的自动经由，请选择一条候选线路。");
                        replacement=auto.Slice();
                    }
                    var leg=span.Replace(replacement,effective.ContainsKey(key),item.Value==null,graph,graphCodes,
                        section==null ? -1 : section.Minutes);
                    edits[key]=leg.ManualEdges.Any(flag=>flag) ? leg : null;
                }
                if(row.Ban!=TrunkBan.None || ParallelSection.RequiresJinghu(row.Train))
                    foreach(var leg in edits.Values.Where(l=>l!=null))
                    {
                        var restriction=leg.TrainConflict(ParallelSection.RequiresJinghu(row.Train),row.Ban);
                        if(restriction!=null)throw new InvalidOperationException(restriction);
                    }
                if(row.Service!=null)
                {
                    var service=row.Service;
                    var next=new Dictionary<string,ReachabilityLeg>(effective,StringComparer.Ordinal);
                    foreach(var item in edits)next[item.Key]=item.Value;
                    if(edits.Values.Any(leg=>leg!=null))
                    {
                        var chain=service.Sections.Select(s=>CurrentLeg(s,next)).ToArray();
                        if(service.Sections.Any(s=>chain[s.Index]!=null && chain[s.Index].Lines.Any(Jingjin.IsLine) &&
                            !Jingjin.Fits(chain[s.Index],drawing.IssueFor(s).ExcludeJingjin)))
                            throw new InvalidOperationException(Jingjin.Message);
                        if(JinqinConnection.ConflictIndex(chain)>=0)throw new InvalidOperationException(JinqinConnection.Message);
                        var conflict=MapCorridors.Conflict(graph,service.Train,chain);
                        if(conflict!=null)throw new InvalidOperationException(conflict);
                    }
                    for(int i=1;i<service.Sections.Length;i++)
                    {
                        var a=service.Sections[i-1];var b=service.Sections[i];
                        // Restoring both sections to automatic remains possible even
                        // when their automatically inferred connection still needs review.
                        if(!(edits.ContainsKey(a.Key) && edits[a.Key]!=null) && !(edits.ContainsKey(b.Key) && edits[b.Key]!=null))continue;
                        var prev=CurrentLeg(a,next);var following=CurrentLeg(b,next);
                        var problem=ReachabilityLeg.JoinConflict(prev,following);
                        if(problem!=null)throw new InvalidOperationException(problem);
                    }
                }
                else if(row.Missing!=null)
                {
                    if(row.Passages==null)row.Missing.ReplaceParts(effective,edits);
                    var additions=effective.Where(p=>row.Missing.Owns(p.Key) && !edits.ContainsKey(p.Key)).Concat(edits)
                        .Where(p=>p.Value!=null).ToArray();
                    foreach(var edit in edits.Where(p=>p.Value!=null))
                    {
                        MapBatchRoutes.CheckBoardCalls(row.Missing,edit.Value);
                        var rest=additions.Where(p=>p.Key!=edit.Key).Select(p=>p.Value).ToArray();
                        string problem=MissingService.AdditionJoinConflict(edit.Value,rest) ??
                            MapCorridors.AdditionConflict(graph,row.Train,edit.Value,rest);
                        if(problem!=null)throw new InvalidOperationException(problem);
                    }
                }
            }
            catch(InvalidOperationException ex)
            {
                MessageBox.Show(this,ex.Message,"无法接续此段经由",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            foreach(var item in edits) Stage(item.Key,item.Value);
        }
        ShowRows();
    }

    internal static MapRouteIssue AdditionIssue(MissingService m,string start,string end,IDictionary<string,ReachabilityLeg> effective,
        SmartRailGraph activeGraph=null)
    {
        string key=m.SectionKey(start,end);
        var via=m.RequiredVia(start,end);
        string reason=m.Unchecked ? "停止前尚未核对此车全程时刻表。" : "未取得此车全程时刻表。";
        if(m.IsFull(start,end))
        {
            reason="补录全程经由，必经"+String.Join("、",via.Select(StationCatalog.GraphLabel))+"。";
            int parts=effective.Keys.Count(k=>m.Owns(k) && k!=key);
            if(parts>0)reason+="应用后将替换本车已补的 "+parts+" 段。";
        }
        ReachabilityLeg current;
        effective.TryGetValue(key,out current);
        // A new full route replaces old pieces. For split supplements keep
        // unique adjoining tracks in the picker, just as for timed sections.
        var others=effective.Where(p=>p.Key!=key && m.Owns(p.Key) && p.Value!=null && p.Value.Lines.Length>0 &&
            !m.IsFull(start,end)).Select(p=>p.Value).ToArray();
        var before=others.Where(p=>p.To==start).ToArray();
        var after=others.Where(p=>p.From==end).ToArray();
        var issue=new MapRouteIssue {Key=key,From=start,To=end,Minutes=-1,CanChoose=true,ViaStops=via,
            Ban=TrunkRules.For(m), RequiresJinghu=ParallelSection.RequiresJinghu(m.Train), ExcludeJingjin=!Jingjin.Local(m),
            PreferPassenger=EmuCorridors.PreferPassenger(m.Train,m.Day),
            Approach=before.Length==1 ? LastEdge(before[0]) : null,
            Exit=after.Length==1 ? FirstEdge(after[0]) : null,
            Candidates=current==null ? null : new[]{current},
            Reason=reason+"已接通的始发站和终到站自动计入。选好经由后点“确认停站”勾选中间停站。"};
        CheckAddition(issue,others,m.Train,activeGraph??SmartRailGraph.Embedded.Value);
        return issue;
    }

    private static void CheckAddition(MapRouteIssue issue,ReachabilityLeg[] others,string train,SmartRailGraph activeGraph)
    {
        issue.CheckRoute=path=>{
            var fixedParts=path.To==issue.To ? others : others.Where(p=>p.From!=path.To).ToArray();
            return MissingService.AdditionJoinConflict(path,fixedParts) ??
                MapCorridors.AdditionConflict(activeGraph,train,path,fixedParts);
        };
    }

    private ReachabilityLeg CurrentLeg(ReachabilitySection section,IDictionary<string,ReachabilityLeg> choices)
    {
        ReachabilityLeg leg;
        return choices.TryGetValue(section.Key,out leg) && leg!=null ? leg : drawing.IssueFor(section).AutomaticPath;
    }

    private static ReachabilityEdge FirstEdge(ReachabilityLeg leg)
    { return new ReachabilityEdge(leg.From,leg.Via[1],leg.Lines[0]); }

    private static ReachabilityEdge LastEdge(ReachabilityLeg leg)
    { int i=leg.Lines.Length-1; return new ReachabilityEdge(leg.Via[i],leg.To,leg.Lines[i]); }

    private void Stage(string key, ReachabilityLeg value)
    {
        ReachabilityLeg before;
        original.TryGetValue(key,out before);
        if(SamePath(before,value)) Selections.Remove(key); else Selections[key]=value;
    }

    private static bool SamePath(ReachabilityLeg a,ReachabilityLeg b)
    {
        return ReferenceEquals(a,b) || a!=null && b!=null && a.Via.SequenceEqual(b.Via) && a.Lines.SequenceEqual(b.Lines)
            && (a.ManualEdges??Enumerable.Repeat(true,a.Lines.Length)).SequenceEqual(b.ManualEdges??Enumerable.Repeat(true,b.Lines.Length));
    }
}
