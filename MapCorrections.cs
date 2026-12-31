using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Keys are the original dated runs and section occurrences, never the displayed train number.
internal sealed class MapEndpoints
{
    internal readonly string From, To;
    internal MapEndpoints(string from,string to) { From=from; To=to; }
    internal bool Same(MapEndpoints other) { return other!=null && From==other.From && To==other.To; }
    public override string ToString()
    { return (String.IsNullOrEmpty(From)?"未公布":From)+" → "+(String.IsNullOrEmpty(To)?"未公布":To); }
}

internal sealed class MapReview
{
    internal readonly HashSet<string> Ignored=new HashSet<string>(StringComparer.Ordinal);
    internal readonly Dictionary<string,MapEndpoints> Ends=new Dictionary<string,MapEndpoints>(StringComparer.Ordinal);
    private readonly Dictionary<string,string[]> stops=new Dictionary<string,string[]>(StringComparer.Ordinal);

    internal string[] StopsFor(string key)
    {
        string[] names;
        return stops.TryGetValue(key,out names) ? (string[])names.Clone() : new string[0];
    }

    internal void SetStops(string key,IEnumerable<string> names)
    {
        var selected=names.Distinct(StringComparer.Ordinal).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
        if(selected.Length==0)stops.Remove(key);else stops[key]=selected;
    }

    internal int ChangedStops(MapReview before)
    {
        return stops.Keys.Union(before.stops.Keys).Count(k=>!StopsFor(k).SequenceEqual(before.StopsFor(k)));
    }

    // Discard stale selections only once the new drawing has succeeded.
    internal void RetainStops(IDictionary<string,ManualStopPlan> plans)
    {
        foreach(var key in stops.Keys.ToArray())
        {
            ManualStopPlan plan;
            if(plans.TryGetValue(key,out plan))SetStops(key,stops[key].Intersect(plan.Stations));
            else stops.Remove(key);
        }
    }
    internal MapReview Copy()
    {
        var copy=new MapReview();
        copy.Ignored.UnionWith(Ignored);
        foreach(var p in Ends)copy.Ends.Add(p.Key,p.Value);
        foreach(var p in stops)copy.SetStops(p.Key,p.Value);
        return copy;
    }

    internal MapEndpoints Get(string key)
    { MapEndpoints value; Ends.TryGetValue(key,out value);return value; }

    internal int ChangedEnds(MapReview before)
    { return Ends.Count(p=>!p.Value.Same(before.Get(p.Key)))+before.Ends.Keys.Count(k=>!Ends.ContainsKey(k)); }

    internal int Changes(MapReview before)
    { return ChangedEnds(before)+ChangedStops(before)+Ignored.Except(before.Ignored).Count()+before.Ignored.Except(Ignored).Count(); }

    internal bool Pending(MapRouteIssue issue)
    { return issue.Section!=null && issue.NeedsUserReview && !Ignored.Contains(issue.Section.Key); }
}

// Capture the original timetable just once, including all board observations on a merged map.
// Replaying these observations is local and reversible, even if an end is shortened twice.
internal sealed class MapRun
{
    internal sealed class Visit
    {
        internal string Station,Train;
        internal int At;
    }
    internal readonly string Key;
    internal readonly List<RailRow> Calls;
    internal readonly List<Visit> Visits=new List<Visit>();
    internal MapRun(string key,List<RailRow> calls) { Key=key;Calls=calls; }
    internal void AddVisit(string station,string train,int index)
    {
        if(index<0 || index>=Calls.Count || Calls[index].Station!=station)
            index=Calls.FindIndex(r=>r.Station==station && ReachabilityData.IsMapCall(r));
        Visits.Add(new Visit { Station=station,Train=train,At=index });
    }

    internal List<RailRow> Correct(MapEndpoints ends,out int shift,out int sectionOffset)
    {
        shift=sectionOffset=0;
        if(ends==null)return Calls;
        if(Visits.Any(v=>v.At<0))throw new InvalidOperationException("同一车次的两份时刻表停站不一致，无法安全修改。");
        // Standalone train maps have no mandatory board observation.
        int firstBoard=Visits.Count==0 ? Calls.Count : Visits.Min(v=>v.At);
        int lastBoard=Visits.Count==0 ? -1 : Visits.Max(v=>v.At);
        int first=Calls.FindIndex(r=>ReachabilityData.IsMapCall(r) && r.Station==ends.From);
        int last=Calls.FindLastIndex(r=>ReachabilityData.IsMapCall(r) && r.Station==ends.To);
        bool newFrom=first<0,newTo=last<0;
        // A new name replaces the old outer stop, except when the latter is a board observation.
        // In that case the confirmed stop is retained as an intermediate call.
        if(newFrom)first=Math.Min(firstBoard,Calls.FindIndex(ReachabilityData.IsMapCall)+1);
        if(newTo)last=Math.Max(lastBoard,Calls.FindLastIndex(ReachabilityData.IsMapCall)-1);
        if(first>firstBoard || last<lastBoard || first>last+(newFrom && newTo ? 1 : 0) || (first==last && !newFrom && !newTo))
            throw new InvalidOperationException("起讫站顺序应与列车运行方向一致，且须保留本图中已核对的车站。");
        var result=Calls.GetRange(first,last-first+1).Select(c=>c.Copy()).ToList();
        // Use the original section ordinal, including on loop services. A new leading
        // section gets a different key from any formerly selected section.
        string previous=null;
        for(int i=0;i<first;i++)
            if(ReachabilityData.IsMapCall(Calls[i]) && Calls[i].Station!=previous)
            { previous=Calls[i].Station; sectionOffset++; }
        shift=-first;
        if(newFrom)
        {
            result.Insert(0,new RailRow { Station=ends.From,ManualMapEndpoint=true });
            shift++; sectionOffset--;
        }
        if(newTo)result.Add(new RailRow { Station=ends.To,ManualMapEndpoint=true });
        int offset=newFrom ? 0 : Calls[first].DepartureDay;
        foreach(var row in result)
        {
            row.Origin=ends.From; row.Destination=ends.To;
            if(offset!=0 && row.OriginDate.HasValue)
            {
                row.OriginDate=row.OriginDate.Value.AddDays(offset);
                row.DepartureDay-=offset;row.ArrivalDay-=offset;
            }
        }
        return result;
    }
}

internal static partial class ReachabilityData
{
    internal static ReachabilityMap CorrectEndpoints(ReachabilityMap source,MapReview review,CancellationToken token)
    {
        if(review.Ends.Count==0)return source;
        var map=source.Copy();
        map.CorrectedServices=review.Ends.Count;
        map.MissingServices=source.MissingServices.Select(m=>m.WithEndpoints(review.Get(m.Key))).ToArray();
        if(!source.Services.Any(s=>review.Ends.ContainsKey(s.Key)))return map;
        if(source.Runs.Length!=source.Services.Length)throw new InvalidOperationException("缺少原始停站记录。");
        map.Services=new ReachabilityService[0];
        map.Stops=new string[0];map.Legs=new ReachabilityLeg[0];map.Edges=new ReachabilityEdge[0];
        map.TrainsByStop=new Dictionary<string,string[]>(StringComparer.Ordinal);
        map.InboundTrainsByStop=new Dictionary<string,string[]>(StringComparer.Ordinal);
        map.OutboundByOrigin=new Dictionary<string,Dictionary<string,string[]>>(StringComparer.Ordinal);
        map.InboundByOrigin=new Dictionary<string,Dictionary<string,string[]>>(StringComparer.Ordinal);
        if(source.IsTrainMap)
        {
            BuildTrainRuns(map,review,token);
            return map;
        }
        var builder=new RouteBuilder(source.RouteGraph,source.OriginStations);
        foreach(var run in source.Runs)
        {
            token.ThrowIfCancellationRequested();
            int shift,offset;
            var table=run.Correct(review.Get(run.Key),out shift,out offset);
            bool first=true;
            foreach(var visit in run.Visits)
            {
                if(visit.At<0)throw new InvalidOperationException(visit.Train+" 的停站记录有冲突。");
                builder.AddRun(map,table,visit.At+shift,visit.Station,visit.Train,first?run.Key:null,token,offset);
                first=false;
            }
        }
        return map;
    }
}

internal sealed class MapEndpointDialog : Form
{
    private readonly SearchTextBox from=new SearchTextBox { Name="correctOrigin",AccessibleName="始发站" };
    private readonly SearchTextBox to=new SearchTextBox { Name="correctDestination",AccessibleName="终到站" };
    private readonly Label notice=new Label { AutoSize=true,Dock=DockStyle.Fill,Margin=new Padding(3,10,3,6) };
    internal MapEndpoints Result;
    internal MapEndpointDialog(Form owner,string train,MapEndpoints original,MapEndpoints current,MapRun run)
    {
        Text=train+" · 修改始发终到";Font=owner.Font;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;ShowInTaskbar=false;
        ClientSize=new Size(585,305);MinimumSize=new Size(455,285);
        TimetableStyle.WindowChrome(this);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=2,RowCount=5,AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<5;i++)root.RowStyles.Add(new RowStyle(i==3 ? SizeType.Percent : SizeType.AutoSize,100));
        Controls.Add(root);
        var caption=new Label { AutoSize=true,Text=train+"　原始记录　"+original,Margin=new Padding(3,3,3,12) };
        root.Controls.Add(caption,0,0);root.SetColumnSpan(caption,2);
        var cancel=new Button { DialogResult=DialogResult.Cancel };
        var restore=new Button { Name="restoreEndpoints" };
        var save=new Button { Name="confirmEndpoints" };
        TimetableForm.ConfigureButton(restore,"恢复原始",false);TimetableForm.ConfigureButton(cancel,"取消",false);
        TimetableForm.ConfigureButton(save,"确认修改",true);
        int row=1;
        foreach(var box in new[]{from,to})
        {
            root.Controls.Add(new Label { AutoSize=true,Text=box.AccessibleName,Anchor=AnchorStyles.Left },0,row);
            box.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            box.Margin=new Padding(4,5,4,5);
            root.Controls.Add(box,1,row++);
            box.SearchButton=save;
            box.Suggestions=new StationSuggestions(this,box,box,()=>true);
            TimetableStyle.Input(box);
        }
        from.Suggestions.Fill(current.From);to.Suggestions.Fill(current.To);
        notice.Text=run==null ? "补好经由后，已接通的始发站和终到站自动计入直达站。中间停站请点“确认停站”勾选。" :
            "选已有停站会截取对应区间。输入表外站名可替换原端站，新站时刻留空。"+
            (run.Visits.Count==0 ? "" : "本图已核对的查询站会保留。");
        root.Controls.Add(notice,0,3);root.SetColumnSpan(notice,2);
        var buttons=new FlowLayoutPanel {AutoSize=true,Anchor=AnchorStyles.Right,Margin=Padding.Empty};
        buttons.Controls.AddRange(new Control[]{restore,cancel,save});
        root.Controls.Add(buttons,0,4);root.SetColumnSpan(buttons,2);
        CancelButton=cancel;AcceptButton=save;
        restore.Click+=(s,e)=>{Result=null;DialogResult=DialogResult.OK;};
        save.Click+=(s,e)=>{
            try
            {
                var ends=new MapEndpoints(Resolve(from,original.From),Resolve(to,original.To));
                if(ends.Same(original))Result=null;
                else
                {
                    if(ends.From==ends.To && original.From!=original.To)throw new InvalidOperationException("始发站和终到站不能相同。");
                    if(run!=null){int shift,offset;run.Correct(ends,out shift,out offset);}
                    Result=ends;
                }
                DialogResult=DialogResult.OK;
            }
            catch(InvalidOperationException ex){notice.Text=ex.Message;}
        };
        TimetableStyle.Watch(this,()=>{BackColor=TimetableStyle.Paper;ForeColor=TimetableStyle.Ink;notice.ForeColor=TimetableStyle.Muted;});
    }
    private static string Resolve(SearchTextBox box,string original)
    {
        string value=StationCatalog.PublishedName(box.Text);
        if(value==original)return original;
        try {value=StationCatalog.NameFor(StationCatalog.Resolve(value));}
        catch(ArgumentException) {value="";}
        if(!StationCatalog.ContainsName(value))
        {box.Focus();throw new InvalidOperationException("请为"+box.AccessibleName+"选择有效的车站或输入电报码。");}
        return value;
    }
}
