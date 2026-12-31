using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;

internal sealed partial class ReachabilityDrawing
{
    // A locally cheapest arrival can put the next departure in the wrong
    // yard. Plan on a private copy of this service, never on a shared leg.
    private sealed class CallBacktrack
    {
        private readonly SmartRailGraph graph;
        private readonly MapRouteIssue[] calls;
        private readonly string train;
        private readonly CancellationToken token;
        private readonly RailGeography geo;
        private readonly Func<string,string,string,PointF[][]> trace;
        private readonly Dictionary<MapRouteIssue,List<PointF[]>> shapes;
        private readonly ReachabilityLeg[] chain;
        private readonly HashSet<string> booked;
        private readonly Dictionary<int,List<ReachabilityLeg>> cache=new Dictionary<int,List<ReachabilityLeg>>();
        private int budget;
        private const int MaxWindow=9;

        internal CallBacktrack(SmartRailGraph graph,ReachabilityService service,MapRouteIssue[] calls,
            Dictionary<MapRouteIssue,List<PointF[]>> shapes,RailGeography geo,
            Func<string,string,string,PointF[][]> trace,CancellationToken token)
        {
            this.graph=graph;this.calls=calls;this.shapes=shapes;this.geo=geo;this.trace=trace;this.token=token;
            train=service.Train;
            chain=calls.Select(c=>c.CurrentPath??c.PreviewPath).ToArray();
            booked=new HashSet<string>(calls.Select(c=>c.From)){calls.Last().To};
        }

        private bool Editable(int i)
        {
            var c=calls[i];
            return c.CanChoose && !c.ManualApplied && !c.FareApplied && !c.ConflictingEnds && c.ViaStops.Length==0 &&
                c.PreviewPath==null && !c.DisplayOnly && c.Minutes>=0 &&
                (chain[i]==null || !chain[i].Via.Contains("大河沿"));
        }

        private bool Joins(ReachabilityLeg a,ReachabilityLeg b)
        {
            if(a==null || b==null || a.To!=b.From || ReachabilityLeg.JoinConflict(a,b)!=null)return false;
            string x=a.Lines.Last(),y=b.Lines[0],code;
            if(x==y)return true;
            if(!graph.NodeCodes.TryGetValue(a.To,out code))return false;
            var at=graph.Positions[code];
            return at.Any(u=>graph.Names[u.Line]==x &&
                at.Any(v=>graph.Names[v.Line]==y && graph.CanChangeLine(code,u.Line,v.Line)));
        }

        private static bool Returns(ReachabilityLeg a,ReachabilityLeg b)
        {return a!=null && b!=null && a.Via[a.Via.Length-2]==b.Via[1];}

        // Generate direct alignments and a single connecting junction, including
        // changes before the first common call (e.g. at 赣县 rather than 瑞金).
        private IEnumerable<ReachabilityLeg> Routes(MapRouteIssue c,bool directOnly)
        {
            string from,to;
            if(!graph.NodeCodes.TryGetValue(c.From,out from) || !graph.NodeCodes.TryGetValue(c.To,out to))yield break;
            foreach(var first in graph.Positions[from])
            foreach(var last in graph.Positions[to])
            {
                if(first.Line==last.Line)
                {
                    if(first.Index==last.Index || (directOnly && c.CurrentPath!=null &&
                        c.CurrentPath.Lines.All(l=>l==graph.Names[first.Line])))continue;
                    var edges=new List<ReachabilityEdge>();
                    Append(edges,first.Line,first.Index,last.Index);
                    var path=MapCorridors.Build(graph,edges.ToArray(),c.Minutes);
                    if(path!=null)yield return path;
                    continue;
                }
                if(directOnly)continue;
                token.ThrowIfCancellationRequested();
                var a=graph.Lines[first.Line];var b=graph.Lines[last.Line];
                foreach(string site in a.Intersect(b))
                {
                    if(site==from || site==to || !graph.CanChangeLine(site,first.Line,last.Line))continue;
                    foreach(var u in graph.Positions[site].Where(p=>p.Line==first.Line))
                    foreach(var v in graph.Positions[site].Where(p=>p.Line==last.Line))
                    {
                        var edges=new List<ReachabilityEdge>();
                        Append(edges,first.Line,first.Index,u.Index);
                        Append(edges,last.Line,v.Index,last.Index);
                        var path=MapCorridors.Build(graph,edges.ToArray(),c.Minutes);
                        if(path!=null)yield return path;
                    }
                }
            }
        }

        private void Append(List<ReachabilityEdge> edges,int line,int from,int to)
        {
            var nodes=graph.Lines[line];
            int step=Math.Sign(to-from);
            for(int i=from;i!=to;i+=step)
                edges.Add(new ReachabilityEdge(graph.NodeName(nodes[i]),graph.NodeName(nodes[i+step]),graph.Names[line]));
        }

        private bool Allowed(int i,ReachabilityLeg path)
        {
            var c=calls[i];
            if(!FitsSection(path,c.From,c.To,c.Minutes) || path.Km<=0 ||
                path.ForbiddenFor(c.RequiresJinghu,c.Ban) || !Jingjin.Fits(path,c.ExcludeJingjin) ||
                path.Via.Distinct().Count()!=path.Via.Length ||
                path.Via.Skip(1).Take(path.Via.Length-2).Any(booked.Contains) ||
                (c.PreferPassenger && graph.Emu.Conventional(path)) ||
                TrackNote(path).Length>0 || RouteTurnbacks.FindFold(path,geo)!=RouteTurnbacks.Through)return false;
            // Do not move a conventional train onto a high-speed trunk merely
            // because its alignment is shorter than the booked corridor.
            if(c.RequiresJinghu && path.Lines.Any(l=>l.Contains("高速线") &&
                (chain[i]==null || !chain[i].Lines.Contains(l))))return false;
            return true;
        }

        private List<ReachabilityLeg> Alternatives(int i)
        {
            List<ReachabilityLeg> paths;
            if(cache.TryGetValue(i,out paths))return paths;
            var c=calls[i];
            var prior=c.EditorCandidates.Where(p=>p!=null).Select(p=>InTrainOrder(p,c.From));
            // The old approach is the decision being reconsidered. Let the
            // planner propose through movements over a short connecting line
            // (昌福—朴树—京港), then recheck both boundaries in TryWindow.
            var planner=new MapRouteChoices(graph,c.From,c.To,c.Minutes)
                {Ban=c.Ban,RequiresJinghu=c.RequiresJinghu,ExcludeJingjin=c.ExcludeJingjin,Train=train};
            var suggested=planner.BuildOptions(planner.Start,token,true,new MapRouteChoices.SearchNote())
                .Where(o=>o.Suggested!=null).Select(o=>o.Suggested.ToLeg());
            paths=Routes(c,false).Concat(prior).Concat(suggested)
                .GroupBy(p=>PathKey(p,c.From)).Select(g=>g.First()).Where(p=>Allowed(i,p))
                .OrderBy(p=>p.Lines.Distinct().Count()).ThenBy(p=>p.Km).Take(12).ToList();
            return cache[i]=paths;
        }

        private bool NeedsRepair(int i)
        {
            if(!Editable(i))return false;
            var p=chain[i];
            if(p==null)return calls[i].TimeRejected || calls[i].StationTurnUnverified;
            if(RouteTurnbacks.FindFold(p,geo)>0 || calls[i].StationTurnUnverified)return true;
            if(i==0 || chain[i-1]==null)return false;
            // A faster, much shorter direct line was ruled out only because of
            // the selected approach. Do not rank ordinary parallel ties by km.
            var c=calls[i];
            if(c.RequiresJinghu || p.Km<40)return false;
            foreach(var direct in Routes(c,true))
                if(p.Km-direct.Km>=20 && p.Km*10>=direct.Km*12 &&
                    !Joins(chain[i-1],direct) && Allowed(i,direct))return true;
            return false;
        }

        private bool TryWindow(ReachabilityLeg[] plan,int first,int last,bool allowLonger=false)
        {
            token.ThrowIfCancellationRequested();
            if(--budget<0 || last-first>=MaxWindow)return false;
            if(first>0 && !Joins(plan[first-1],plan[first]))
            {
                if(!Editable(first-1) || chain[first-1]==null)return false;
                foreach(var alt in Alternatives(first-1))
                {
                    if(!Joins(alt,plan[first]))continue;
                    plan[first-1]=alt;
                    if(TryWindow(plan,first-1,last,allowLonger))return true;
                    plan[first-1]=chain[first-1];
                }
                return false;
            }
            if(last+1<plan.Length && !Joins(plan[last],plan[last+1]))
            {
                if(!Editable(last+1) || chain[last+1]==null)return false;
                foreach(var alt in Alternatives(last+1))
                {
                    if(!Joins(plan[last],alt))continue;
                    plan[last+1]=alt;
                    if(TryWindow(plan,first,last+1,allowLonger))return true;
                    plan[last+1]=chain[last+1];
                }
                return false;
            }
            int old=0,km=0;
            bool filling=false;
            for(int i=first;i<=last;i++)
            {
                if(chain[i]==null)filling=true;else old+=chain[i].Km;
                km+=plan[i].Km;
            }
            if(!allowLonger && !filling && km>=old)return false;
            for(int j=Math.Max(first,1);j<=Math.Min(last+1,plan.Length-1);j++)
                if(Returns(plan[j-1],plan[j]) && !Returns(chain[j-1],chain[j]))return false;
            if(JinqinConnection.ConflictIndex(plan)>=0)return false;
            int start,end;
            var conflict=MapCorridors.Conflict(graph,train,plan,out start,out end);
            if(conflict!=null)
            {
                // A legal interchange at 商丘 can still leave over 100 km
                // on each trunk. Reconsider the approach in the same commit.
                if(conflict!=MapCorridors.Mixed || first<=start || first>end ||
                    !Editable(first-1) || chain[first-1]==null)return false;
                string family=MapCorridors.Family(plan[first].Lines[0]);
                if(family!=MapCorridors.Xulan && family!=MapCorridors.Longhai)return false;
                foreach(var alt in Alternatives(first-1))
                {
                    if(MapCorridors.Family(alt.Lines.Last())!=family || !Joins(alt,plan[first]))continue;
                    plan[first-1]=alt;
                    if(TryWindow(plan,first-1,last,allowLonger))return true;
                    plan[first-1]=chain[first-1];
                }
                return false;
            }

            var drawings=new List<PointF[]>[last-first+1];
            for(int j=first;j<=last;j++)
            {
                var parts=drawings[j-first]=new List<PointF[]>();
                if(!RenderPath(plan[j],geo,trace,parts) || parts.Count==0)return false;
            }
            for(int j=first;j<=last;j++)
            {
                var item=calls[j];
                var previous=chain[j];
                var path=chain[j]=plan[j];
                shapes[item]=drawings[j-first];
                AcceptEquivalent(item,path,"已核对前后停站，从"+calls[first].From+"至"+calls[last].To+"连续选线");
                item.TimeRejected=item.StationTurnUnverified=item.DisplayOnly=item.SingleCandidate=false;
                item.ReviewNeighbor=null;
                item.Candidates=new[]{path,previous}.Where(p=>p!=null).Concat(item.Candidates??new ReachabilityLeg[0])
                    .GroupBy(p=>PathKey(p,item.From)).Select(g=>g.First()).ToArray();
            }
            cache.Clear();
            return true;
        }

        private void PreferWanGan(int i)
        {
            if(calls[i].To!="宁国南" || !Editable(i) || !Editable(i+1))return;
            string a=calls[i].From,b=calls[i+1].To;
            if(!((a=="宣城" && b=="绩溪县") || (a=="绩溪县" && b=="宣城")))return;
            var plan=(ReachabilityLeg[])chain.Clone();
            bool changed=false;
            for(int j=i;j<=i+1;j++)
            {
                if(plan[j]!=null && plan[j].Lines.All(l=>l=="皖赣线"))continue;
                plan[j]=Routes(calls[j],true).FirstOrDefault(p=>p.Lines.All(l=>l=="皖赣线") && Allowed(j,p));
                if(plan[j]==null)return;
                changed=true;
            }
            if(!changed || !Joins(plan[i],plan[i+1]))return;
            budget=120;
            TryWindow(plan,i,i+1,true);
        }

        private void PreferChengyang(int i)
        {
            if(calls[i].To!="城阳")return;
            int local=calls[i].From=="青岛北" ? i : calls[i+1].To=="青岛北" ? i+1 : -1;
            if(local<0)return;
            int outer=local==i ? i+1 : i;
            var through=chain[outer];
            var c=calls[local];
            if(through==null || calls[outer].CurrentPath==null || !c.CanChoose || c.ManualApplied ||
                c.FareApplied || c.ViaStops.Length!=0 || c.DisplayOnly || c.Minutes<0)return;
            // A train between 青岛北 and 城阳 must approach the yard used
            // on the north side. Do not follow the line south of 青岛北
            // through a pair of unconnected platforms at 城阳.
            string line=local==i ? through.Lines[0] : through.Lines.Last();
            if(line!="青荣城际线" && line!="胶济线" && line!="胶济客专线")return;
            if(c.CurrentPath!=null && !StationTrackTurns.SeparateYards("城阳",line,
                local==i ? c.CurrentPath.Lines.Last() : c.CurrentPath.Lines[0]))return;
            budget=120;
            foreach(var p in Routes(c,false).Where(p=>p.Lines.All(l=>l==p.Lines[0]))
                .OrderBy(p=>p.Lines[0]==line ? 0 : 1))
            {
                if(!Allowed(local,p) || !(local==i ? Joins(p,through) : Joins(through,p)))continue;
                var plan=(ReachabilityLeg[])chain.Clone();
                plan[local]=p;
                if(TryWindow(plan,local,local,true))break;
            }
        }

        internal void Run()
        {
            for(int i=0;i+1<chain.Length;i++)
            {
                PreferWanGan(i);
                PreferChengyang(i);
            }
            for(int i=0;i<chain.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                if(!NeedsRepair(i))continue;
                budget=120;
                var plan=(ReachabilityLeg[])chain.Clone();
                foreach(var alt in Alternatives(i))
                {
                    if(chain[i]!=null && alt.Km>=chain[i].Km)continue;
                    plan[i]=alt;
                    if(TryWindow(plan,i,i))break;
                }
            }
        }
    }

    // Work on this dated service only. Shared corridor legs and shortest
    // path caches do not contain the train's preceding/following mileage.
    private void CheckServiceCorridors(ReachabilityService service,MapRouteIssue[] calls,
        Dictionary<MapRouteIssue,List<PointF[]>> byCall,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        var graph=map.RouteGraph??SmartRailGraph.Embedded.Value;
        var train=service.Train;
        var chain=calls.Select(c=>c==null ? null : c.CurrentPath??c.PreviewPath).ToArray();
        if(!chain.Any(MapCorridors.Relevant) && !calls.Any(c=>MayPreview(c) &&
            c.Candidates!=null && c.Candidates.Any(MapCorridors.Relevant)))return;
        int start,end;
        string problem;
        while((problem=MapCorridors.Conflict(graph,train,chain,out start,out end))!=null)
        {
            token.ThrowIfCancellationRequested();
            bool fixedRoute=false;
            // Try the train's own class of line first, but keep every
            // booked call, its running time, both joins and manual edits.
            var order=MapCorridors.IsG(train) ? new[]{MapCorridors.Xulan,MapCorridors.Longhai} :
                new[]{MapCorridors.Longhai,MapCorridors.Xulan};
            if(problem==MapCorridors.Hefei)order=new[]{"宁蓉线"};
            foreach(string preferred in order)
            {
                for(int i=start;i<=end;i++)
                {
                    var item=calls[i];
                    var old=chain[i];
                    if(old==null || item.ManualApplied || !item.CanChoose)continue;
                    if(problem==MapCorridors.Mixed && !old.Lines.Any(l=>MapCorridors.Family(l)==
                        (preferred==MapCorridors.Longhai ? MapCorridors.Xulan : MapCorridors.Longhai)))continue;
                    var before=i==0 ? null : chain[i-1];
                    var after=i+1==chain.Length ? null : chain[i+1];
                    var path=problem==MapCorridors.Hefei ? MapCorridors.Ningrong(graph,old,item.Minutes) :
                        MapCorridors.Reroute(graph,old,item.Section.Train,item.Minutes,preferred,before,after);
                    if(path==null || path.ForbiddenFor(item.RequiresJinghu,item.Ban) ||
                        ReachabilityLeg.JoinConflict(before,path)!=null || ReachabilityLeg.JoinConflict(path,after)!=null)continue;
                    chain[i]=path;
                    int nextStart,nextEnd;
                    var next=MapCorridors.Conflict(graph,train,chain,out nextStart,out nextEnd);
                    var parts=new List<PointF[]>();
                    if((next==null || nextStart>end) && RenderPath(path,geo,trace,parts) && parts.Count>0)
                    {
                        byCall[item]=parts;
                        AcceptEquivalent(item,path,problem==MapCorridors.Hefei ? "合肥西方向在长安集与宁蓉线接续" :
                            "结合本车前后经由，沿"+preferred+"走行");
                        item.StationTurnUnverified=item.DisplayOnly=false;
                        item.Candidates=new[]{path}.Concat(item.Candidates??new ReachabilityLeg[0])
                            .GroupBy(p=>PathKey(p,item.From)).Select(g=>g.First()).ToArray();
                        fixedRoute=true;
                        break;
                    }
                    chain[i]=old;
                }
                if(fixedRoute)break;
            }
            if(fixedRoute)continue;
            // Keep the remaining verified parts. A missing replacement
            // must not silently confirm a forbidden route.
            int gap=end;
            while(gap>start && calls[gap].ManualApplied)gap--;
            var bad=calls[gap];
            byCall[bad]=new List<PointF[]>();
            chain[gap]=bad.CurrentPath=bad.AutomaticPath=bad.PreviewPath=null;
            bad.SingleCandidate=bad.GeometryComplete=bad.ManualApplied=bad.AllowPreview=false;
            bad.NeedsChoice=bad.StationTurnUnverified=true;
            bad.Reason=problem+"请核对本车前后的线路。";
        }

        for(int i=0;i<calls.Length;i++)
        {
            var item=calls[i];
            if(item==null || item.Candidates==null || !item.Candidates.Any(MapCorridors.Relevant))continue;
            var original=chain[i];
            var legal=new List<ReachabilityLeg>();
            foreach(var candidate in item.Candidates)
            {
                chain[i]=InTrainOrder(candidate,item.From);
                if(MapCorridors.Conflict(graph,train,chain)==null)legal.Add(candidate);
            }
            chain[i]=original;
            if(legal.Count==item.Candidates.Length)continue;
            // A continuous-line option can be available only as the
            // preview. If all tied detours violate this train's corridor,
            // promote the fully drawn through route.
            if(MayPreview(item) && item.CandidatesComplete && item.PreviewPath!=null &&
                legal.All(p=>PathKey(p,item.From)==PathKey(original,item.From)) &&
                original.Lines.All(l=>l==original.Lines[0]) &&
                FitsSection(original,item.From,item.To,item.Minutes))
            {
                AcceptEquivalent(item,original,"已排除长距离混行，沿"+original.Lines[0]+"走行");
                legal.Clear();legal.Add(original);
            }
            item.Candidates=legal.ToArray();
        }
    }
}

// These restrictions concern a train's route, not a transfer between
// two adjacent edges. A timetable call need not end either corridor.
internal static class MapCorridors
{
    internal const string Longhai="陇海线", Xulan="徐兰高速线";
    internal const string Mixed="同一趟列车不能在陇海线和徐兰高速线上各走满 100 公里。可保留枢纽内的短距离接续。";
    internal const string Hefei="合肥西与六安间的 G 字头列车，长安集至六安往返均须走宁蓉线。";
    private const int LongRunKm=100;

    internal static string Family(string line)
    {
        return line=="陇海铁路" || line=="陇海" ? Longhai : ParallelSection.LineFamily(line);
    }

    internal static bool IsG(string train)
    { return !String.IsNullOrEmpty(train) && Char.ToUpperInvariant(train[0])=='G'; }

    internal static bool Relevant(ReachabilityLeg path)
    {
        if(path==null)return false;
        if(path.Via.Contains("长安集"))return true;
        foreach(var name in path.Lines)
        {
            string line=Family(name);
            if(line==Longhai || line==Xulan)return true;
        }
        return false;
    }

    internal static ReachabilityLeg Build(SmartRailGraph graph,ReachabilityEdge[] edges,int minutes)
    {
        if(edges.Length==0)return null;
        int km;
        try {km=MapPassage.CheckedDistance(edges,graph,graph.NodeCodes,minutes);}
        catch(InvalidOperationException){return null;}
        var path=new ReachabilityLeg(edges[0].From,edges.Last().To,edges){Km=graph.HasMileage?km:0};
        return path.TrackConflict()==null ? path : null;
    }

    internal static ReachabilityLeg Ningrong(SmartRailGraph graph,ReachabilityLeg path,int minutes)
    {
        var edges=path.Lines.Select((line,i)=>new ReachabilityEdge(path.Via[i],path.Via[i+1],
            Changanji(path.Via[i],path.Via[i+1]) ? "宁蓉线" : line)).ToArray();
        return Build(graph,edges,minutes);
    }

    private static bool Changanji(string a,string b)
    { return (a=="长安集" && b=="六安") || (a=="六安" && b=="长安集"); }

    // Trace outwards from 长安集, across any booked stop in the approach.
    // 合肥西 has several parallel exits. A train via 集贤路所 is unrelated.
    private static bool ViaHefeiWest(IList<ReachabilityLeg> chain,int i,int node,int step)
    {
        var path=chain[i];
        for(;;)
        {
            if(node+step<0 || node+step>=path.Via.Length)
            {
                i+=step;
                if(i<0 || i>=chain.Count || chain[i]==null || chain[i].Lines.Length==0)return false;
                int join=step>0 ? 0 : chain[i].Lines.Length;
                if(path.Via[node]!=chain[i].Via[join])return false;
                path=chain[i];node=join;
            }
            node+=step;
            var name=path.Via[node];
            if(name=="合肥西")return true;
            if(name!="蜀山东" && name!="桃花镇所")return false;
        }
    }

    // Reroute between the same two booked stops. A small amount of the
    // other alignment is often necessary to reach the station platforms.
    internal static ReachabilityLeg Reroute(SmartRailGraph graph,ReachabilityLeg path,string train,
        int minutes,string preferred,ReachabilityLeg before,ReachabilityLeg after)
    {
        string a,b,entry=null;
        if(!graph.NodeCodes.TryGetValue(path.From,out a) || !graph.NodeCodes.TryGetValue(path.To,out b))return null;
        int incoming=-1;
        if(before!=null)
        {
            incoming=graph.Names.IndexOf(before.Lines.Last());
            graph.NodeCodes.TryGetValue(before.Via[before.Lines.Length-1],out entry);
        }
        int[] tracks;
        var nodes=graph.FindSegment(a,b,out tracks,null,train,preferred,incoming,null,
            after==null ? null : after.Lines[0],entry);
        if(nodes==null || tracks==null || !tracks.Any(k=>Family(graph.Names[k])==preferred))return null;
        var edges=tracks.Select((line,j)=>new ReachabilityEdge(graph.NodeName(nodes[j]),
            graph.NodeName(nodes[j+1]),graph.Names[line])).ToArray();
        return Build(graph,edges,minutes);
    }

    // Measure the actual adjacent edge in the active mileage table. A slice
    // may not have a total Km, and that total can include unrelated lines.
    private static int Km(SmartRailGraph graph,string from,string to,string line)
    {
        string a,b;
        if(!graph.NodeCodes.TryGetValue(from,out a) || !graph.NodeCodes.TryGetValue(to,out b))return -1;
        int best=Int32.MaxValue;
        foreach(var p in graph.Positions[a])
        {
            if(Family(graph.Names[p.Line])!=line)continue;
            foreach(var q in graph.Positions[b])
                if(q.Line==p.Line && Math.Abs(q.Index-p.Index)==1)
                    best=Math.Min(best,graph.EdgeDistance(p.Line,p.Index,q.Index));
        }
        return best==Int32.MaxValue ? -1 : best;
    }

    internal static string Conflict(SmartRailGraph graph,string train,IList<ReachabilityLeg> chain)
    {
        int start,end;
        return Conflict(graph,train,chain,out start,out end);
    }

    internal static string Conflict(SmartRailGraph graph,string train,IList<ReachabilityLeg> chain,
        out int start,out int end)
    {
        int conventional=0,express=0;
        bool checkHefei=IsG(train);
        string last=null;
        start=end=-1;
        for(int i=0;i<chain.Count;i++)
        {
            var p=chain[i];
            if(p==null || p.Lines.Length==0){last=null;continue;}
            if(last!=p.From)
            {
                conventional=express=0;
                start=-1;
            }
            last=p.To;
            for(int j=0;j<p.Lines.Length;j++)
            {
                string a=p.Via[j],b=p.Via[j+1],line=Family(p.Lines[j]);
                if(checkHefei && line!="宁蓉线" && Changanji(a,b) &&
                    (a=="长安集" ? ViaHefeiWest(chain,i,j,-1) : ViaHefeiWest(chain,i,j+1,1)))
                { start=end=i; return Hefei; }
                if(!graph.HasMileage || (line!=Longhai && line!=Xulan))continue;
                int distance=Km(graph,a,b,line);
                if(distance<0)continue;
                if(start<0)start=i;
                if(line==Longhai)conventional+=distance;
                else express+=distance;
                if(conventional>=LongRunKm && express>=LongRunKm)
                { end=i;return Mixed; }
            }
        }
        return null;
    }

    // Missing schedules may be filled one piece at a time, in either order.
    // Use only unambiguous adjoining pieces from this same train.
    internal static string AdditionConflict(SmartRailGraph graph,string train,ReachabilityLeg path,
        IEnumerable<ReachabilityLeg> others)
    {
        var chain=new List<ReachabilityLeg>{path};
        var rest=others.Where(p=>p!=null && p.Lines.Length>0 && p!=path).ToList();
        foreach(bool prepend in new[]{true,false})
            while(rest.Count>0)
            {
                var adjacent=rest.Where(p=>prepend ? p.To==chain[0].From : p.From==chain.Last().To).Take(2).ToArray();
                if(adjacent.Length!=1)break;
                chain.Insert(prepend?0:chain.Count,adjacent[0]);
                rest.Remove(adjacent[0]);
            }
        return Conflict(graph,train,chain);
    }
}
