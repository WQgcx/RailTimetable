using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;

// Preference among legal complete paths for one interval. Never prune the
// junction walk, a forced itinerary, or a turn across a scheduled stop.
internal static class RouteTurnbacks
{
    // A positive index identifies a turn *inside* the interval. Its ends
    // are booked calls, so a change of direction there is always possible.
    internal const int Unknown=-1, Through=0;

    // Compare bearings outside the yard. A station and its adjacent line
    // post can be only metres apart, masking an almost complete U-turn.
    private static int OutsideYard(PointF[] points,int pivot,int step,Func<PointF,double> distance)
    {
        for(int i=pivot+step;i>=0 && i<points.Length;i+=step)
        {
            if(points[i].IsEmpty)break;
            if(distance(points[i])>=2)return i;
        }
        return -1;
    }

    // Sample the outgoing track in both directions. The drawing caches
    // in canonical name order, independent of the direction of the train.
    private static PointF TrackPoint(RailGeography geo,ReachabilityLeg path,string[] sites,
        int outside,int step,Func<PointF,double> distance)
    {
        string a=sites[outside-step], b=sites[outside];
        bool reverse=String.CompareOrdinal(a,b)>0;
        string line=path.Lines[Math.Min(outside-step,outside)];
        var points=geo.TraceSelectedLine(reverse?b:a,reverse?a:b,line).SelectMany(piece=>piece);
        return (reverse ? points.Reverse() : points).FirstOrDefault(p=>distance(p)>=1.5);
    }

    internal static int FindFold(ReachabilityLeg path,RailGeography geo)
    {
        PointF[] points=null;
        string[] sites=null;
        bool uncertain=false;
        for(int i=1;i<path.Lines.Length;i++)
        {
            if(path.Via[i-1]==path.Via[i+1])return i;
            if(path.Lines[i-1]==path.Lines[i])continue;
            // Keep the published 向塘西 interchange. A different point in
            // this same yard is no reason to reroute the whole train.
            if(path.Via[i]=="向塘西" &&
                ((path.Via[i-1]=="潭岗" && path.Via[i+1]=="三江镇" && path.Lines[i-1]=="向潭线" && path.Lines[i]=="京九线") ||
                 (path.Via[i+1]=="潭岗" && path.Via[i-1]=="三江镇" && path.Lines[i]=="向潭线" && path.Lines[i-1]=="京九线")))continue;
            if(points==null)
            {
                sites=geo.RouteStations(path.Via,path.Km);
                points=new PointF[sites.Length];
                for(int j=0;j<sites.Length;j++)geo.TryStation(sites[j],out points[j]);
            }
            var center=points[i];
            if(center.IsEmpty){uncertain=true;continue;}
            double scale=111.195*Math.Cos(center.Y*Math.PI/180);
            Func<PointF,PointF,double> dot=(a,b)=>
                (a.X-center.X)*(b.X-center.X)*scale*scale+(a.Y-center.Y)*(b.Y-center.Y)*111.195*111.195;
            Func<PointF,double> distance=p=>Math.Sqrt(dot(p,p));
            int left=OutsideYard(points,i,-1,distance),right=OutsideYard(points,i,1,distance);
            if(left<0 || right<0){uncertain=true;continue;}
            // The tracks can diverge after sharing the station throat.
            // Use station centres only as a broad 60-degree prefilter.
            if(dot(points[left],points[right])<.5*distance(points[left])*distance(points[right]))continue;
            var entry=TrackPoint(geo,path,sites,left,-1,distance);
            var exit=TrackPoint(geo,path,sites,right,1,distance);
            if(entry.IsEmpty || exit.IsEmpty){uncertain=true;continue;}
            // Both vectors point outwards: at most 30 degrees apart here
            // means the train changes heading by at least 150 degrees.
            if(dot(entry,exit)>=Math.Cos(Math.PI/6)*distance(entry)*distance(exit))return i;
        }
        return uncertain ? Unknown : Through;
    }

    // Exclusions are local to one search, not a ban on a station, a
    // connector, a train number, or a reversal explicitly chosen by the user.
    internal sealed class Exclusions
    {
        private readonly HashSet<string> sites=new HashSet<string>();
        private readonly HashSet<Tuple<string,string,string,int,int>> turns=
            new HashSet<Tuple<string,string,string,int,int>>();
        internal bool Add(string[] nodes,int[] tracks,int i)
        {
            sites.Add(nodes[i]);
            return turns.Add(Tuple.Create(nodes[i-1],nodes[i],nodes[i+1],tracks[i-1],tracks[i]));
        }
        internal bool At(string site) { return sites.Contains(site); }
        internal bool Blocks(string before,string site,string after,int arrival,int departure)
        { return At(site) && turns.Contains(Tuple.Create(before,site,after,arrival,departure)); }
    }

    internal static ReachabilityLeg[] PreferThrough(ReachabilityLeg[] paths,RailGeography geo,CancellationToken token,
        Func<ReachabilityLeg,bool> usable=null)
    {
        if(paths.Length<2)return paths;
        var directions=new int[paths.Length];
        for(int i=0;i<paths.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            directions[i]=FindFold(paths[i],geo);
        }
        if(!directions.Any(i=>i>0) ||
            !paths.Where((p,i)=>directions[i]==Through).Any(p=>usable==null || usable(p)))return paths;
        return paths.Where((p,i)=>directions[i]<=0).ToArray();
    }
}

// Each decision spans one line up to the next permitted junction or the requested
// destination. Ask for the next decisions on demand instead of enumerating all
// combinations of junctions in the national graph.
internal sealed class MapRouteChoices
{
    internal sealed class Step
    {
        internal Step Previous;
        internal string Code;
        internal SmartRailGraph.Position At;
        internal int Distance;
        internal int Direction;
        internal int Passed;
        internal int JinqinState;
        internal long Cost;
    }

    internal sealed class Route
    {
        internal readonly MapRouteChoices Planner;
        internal readonly Step End;
        internal string ViaHint="";
        internal Route(MapRouteChoices planner, Step end) { Planner=planner; End=end; }
        internal bool Complete { get { return End.Code==Planner.targetCode && End.Previous!=null &&
            End.Passed==Planner.required.Length; } }
        internal string Current { get { return Planner.Name(End.Code); } }
        private List<ReachabilityEdge> Edges()
        {
            var result=new List<ReachabilityEdge>();
            for(Step s=End;s.Previous!=null;s=s.Previous)
                result.Add(new ReachabilityEdge(Planner.Name(s.Previous.Code),Planner.Name(s.Code),Planner.graph.Names[s.At.Line]));
            result.Reverse();
            return result;
        }
        internal string Description
        {
            get
            {
                var edges=Edges();
                if(edges.Count==0)return StationCatalog.GraphLabel(Planner.Name(Planner.startCode));
                return Describe(new ReachabilityLeg(Planner.from,Current,edges.ToArray()))+ViaHint;
            }
        }
        internal ReachabilityLeg ToLeg()
        {
            if(!Complete) throw new InvalidOperationException("请先选择到区间终点。");
            return WalkedPart();
        }
        internal ReachabilityLeg WalkedPart()
        { return new ReachabilityLeg(Planner.from,Current,Edges().ToArray()) { Km=Planner.graph.HasMileage ? End.Distance : 0 }; }
    }

    internal static string Describe(ReachabilityLeg leg)
    { return DescribeWithStops(leg,null); }

    internal static string DescribeWithStops(ReachabilityLeg leg,string[] via)
    {
        if(leg.Lines.Length==0 || leg.Via.Length!=leg.Lines.Length+1)return StationCatalog.GraphInterval(leg.From,leg.To);
        var text=new StringBuilder(StationCatalog.GraphLabel(leg.From));
        for(int i=0;i<leg.Lines.Length;i++)
        {
            bool turn=leg.IsReversal(i+1);
            if(turn || i+1==leg.Lines.Length || leg.Lines[i+1]!=leg.Lines[i] ||
                (via!=null && Array.IndexOf(via,leg.Via[i+1])>=0))
                text.Append("（").Append(leg.Lines[i]).Append("）").Append(StationCatalog.GraphLabel(leg.Via[i+1]));
            if(turn)text.Append("〔换向〕");
        }
        return text.ToString();
    }

    internal sealed class Choice
    {
        internal string Label;
        internal Route Next, Suggested;
        public override string ToString() { return Label; }
    }

    internal sealed class SearchNote
    {
        internal string Conflict;
        internal string BatchConflict;
        internal bool TimeLimit;
        internal Step Reject(string before,string station,string after,string inLine,string outLine)
        {
            if(Conflict==null)Conflict=ReachabilityLeg.DescribeTurn(before,station,after,inLine,outLine);
            return null;
        }
    }

    private readonly SmartRailGraph graph;
    private readonly SmartRailGraph.Position[][] places;
    private readonly string from,to,startCode,targetCode;
    private readonly string[] required;
    private readonly int minutes;
    internal string Problem { get; private set; }
    internal Route Start { get; private set; }
    internal ReachabilityEdge Approach, Exit;
    internal string Train;
    internal TrunkBan Ban;
    internal bool RequiresJinghu, ExcludeJingjin;
    // A batch route may include the quoted section and a continuation.
    // MapBatchRoutes checks the split pieces against each individual service.
    internal bool BatchRoute;
    internal Func<ReachabilityEdge,string> CheckDeparture;
    internal Func<ReachabilityLeg,string> CheckRoute;

    internal MapRouteChoices(SmartRailGraph graph,string from,string to,int minutes=-1)
        : this(graph,from,to,minutes,null) {}

    // The complete route can be constrained by stops seen on the station boards.
    // Keep progress on each individual step so undo and explicit reversals work
    // without mutating the search or discarding mileage and approach direction.
    internal MapRouteChoices(SmartRailGraph graph,string from,string to,int minutes,string[] via)
    {
        var codes=graph.NodeCodes;
        from=StationCatalog.GraphName(from,codes.ContainsKey);
        to=StationCatalog.GraphName(to,codes.ContainsKey);
        this.graph=graph; this.from=from; this.to=to; this.minutes=minutes;
        places=graph.Lines.Select(line=>new SmartRailGraph.Position[line.Length]).ToArray();
        foreach(var positions in graph.Positions.Values)
            foreach(var p in positions)places[p.Line][p.Index]=p;
        codes.TryGetValue(from,out startCode); codes.TryGetValue(to,out targetCode);
        Problem="";
        required=via==null ? new string[0] : via.Select(n=>StationCatalog.GraphName(n,codes.ContainsKey)).ToArray();
        if(startCode==null || targetCode==null || required.Any(n=>!codes.ContainsKey(n)))
            Problem=String.Join("、",new[]{from}.Concat(required).Concat(new[]{to}).Where(n=>!codes.ContainsKey(n)))+"未列入当前客里表的线路。";
        else if(startCode==targetCode) Problem="区间两端是同一车站。";
        Start=new Route(this,new Step {Code=startCode});
    }

    internal static IEnumerable<KeyValuePair<string,string>> NamedNodes(SmartRailGraph graph)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var code in graph.Positions.Keys.OrderBy(c=>c.StartsWith("@",StringComparison.Ordinal)).ThenBy(c=>c,StringComparer.Ordinal))
        {
            string name=StationCatalog.ForGraphNode(code).Name;
            while(!seen.Add(name)) name+="（线路节点）";
            yield return new KeyValuePair<string,string>(name,code);
        }
    }

    private string Name(string code) { return code==null ? from : graph.NodeName(code); }
    private string Label(string code) { return StationCatalog.GraphLabel(Name(code)); }

    private bool CanPass(string before,string station,string after,string inLine,string outLine)
    {
        return StationTrackTurns.Check(before,station,after,inLine,outLine)!=TrackTurn.NoThrough;
    }

    private static int Advance(int state,ReachabilityEdge edge)
    { return edge==null ? state : JinqinConnection.Advance(state,edge.From,edge.To,edge.Line); }

    internal bool FitsEntryAndExit(ReachabilityLeg leg)
    {
        if(leg.ForbiddenFor(RequiresJinghu,Ban) || ((!BatchRoute || ExcludeJingjin) && !Jingjin.Fits(leg,ExcludeJingjin)))return false;
        int passed=0;
        for(int i=1;i<leg.Via.Length-1 && passed<required.Length;i++)
            if(leg.Via[i]==required[passed])passed++;
        if(passed<required.Length)return false;
        // Existing suggestions do not necessarily originate from Move.
        int state=Advance(0,Approach);
        for(int i=0;i<leg.Lines.Length;i++)
        {
            state=JinqinConnection.Advance(state,leg.Via[i],leg.Via[i+1],leg.Lines[i]);
            if(state==2)return false;
        }
        if(Advance(state,Exit)==2 || (CheckRoute!=null && CheckRoute(leg)!=null) ||
            MapCorridors.Conflict(graph,Train,new[]{leg})!=null)return false;
        int last=leg.Lines.Length-1;
        return last>=0 && (Approach==null || CanPass(Approach.From,leg.From,leg.Via[1],Approach.Line,leg.Lines[0])) &&
            (Exit==null || CanPass(leg.Via[last],leg.To,Exit.To,leg.Lines[last],Exit.Line));
    }

    private Step Move(Step current,SmartRailGraph.Position departure,int direction,SearchNote note)
    {
        int next=departure.Index+direction;
        if(next<0 || next>=places[departure.Line].Length) return null;
        string nextCode=graph.Lines[departure.Line][next];
        int passed=current.Passed;
        if(passed<required.Length)
        {
            if(nextCode==targetCode)return null;
            if(Name(nextCode)==required[passed])passed++;
        }
        string line=graph.Names[departure.Line];
        if(ExcludeJingjin && Jingjin.IsLine(line)){note.Conflict=Jingjin.Message;return null;}
        if(Ban!=TrunkBan.None && TrunkRules.Conflict(Ban,line,Name(current.Code),Name(nextCode))!=null)return null;
        if(RequiresJinghu && ParallelSection.RestrictedLineMessage(line,Name(current.Code),Name(nextCode))!=null)return null;
        if(current.Previous==null && CheckDeparture!=null)
        {
            var conflict=CheckDeparture(new ReachabilityEdge(from,Name(nextCode),line));
            if(conflict!=null){note.BatchConflict=conflict;return null;}
        }
        if(current.Previous!=null && graph.ConflictingTurn(current.Previous.Code,current.Code,nextCode,current.At.Line,departure.Line))
            return note.Reject(Name(current.Previous.Code),Name(current.Code),Name(nextCode),graph.Names[current.At.Line],line);
        if(current.Previous==null && Approach!=null && !CanPass(Approach.From,from,Name(nextCode),Approach.Line,line))
            return note.Reject(Approach.From,from,Name(nextCode),Approach.Line,line);
        if(nextCode==targetCode && Exit!=null && !CanPass(Name(current.Code),to,Exit.To,line,Exit.Line))
            return note.Reject(Name(current.Code),to,Exit.To,line,Exit.Line);
        int state=current.Previous==null ? Advance(0,Approach) : current.JinqinState;
        state=JinqinConnection.Advance(state,Name(current.Code),Name(nextCode),line);
        if(state==2 || (nextCode==targetCode && Advance(state,Exit)==2))
        {
            note.Conflict=JinqinConnection.Message;
            return null;
        }
        int distance=graph.EdgeDistance(departure.Line,departure.Index,next);
        int total=current.Distance+distance;
        if(minutes>=0 && graph.HasMileage && !GapRoutes.FitsTime(total,minutes))
        {
            note.TimeLimit=true;
            return null;
        }
        bool transfer=current.At!=null && current.At.Line!=departure.Line;
        // Prefer physical distance; among equal distances prefer fewer changes and fewer edges.
        var result=new Step { Previous=current, Code=nextCode, At=places[departure.Line][next], Direction=direction, Passed=passed,
            JinqinState=state,
            Distance=total, Cost=current.Cost+1000000L*distance+(transfer?8:0)+1 };
        // The fixed approach can start several timetable calls earlier. Block
        // a bad branch while walking it, including in manual reversal mode.
        if(nextCode==targetCode || Name(current.Code)=="长安集" || Name(nextCode)=="合肥西" ||
            (CheckRoute!=null && JinqinConnection.IsNode(Name(current.Code))))
        {
            var walked=new Route(this,result).WalkedPart();
            if(!BatchRoute && !Jingjin.Fits(walked,ExcludeJingjin)){note.Conflict=Jingjin.Message;return null;}
            string problem=MapCorridors.Conflict(graph,Train,new[]{walked}) ?? (CheckRoute==null ? null : CheckRoute(walked));
            if(problem!=null){note.Conflict=problem;return null;}
        }
        return result;
    }

    private bool CanDepart(Step current,SmartRailGraph.Position departure)
    {
        return current.At==null || current.At==departure || (current.At.Line!=departure.Line &&
            graph.CanChangeLine(current.Code,current.At.Line,departure.Line));
    }

    private bool IsJunction(Step step)
    {
        return graph.Positions[step.Code].Any(p=>p.Line!=step.At.Line &&
            graph.CanChangeLine(step.Code,step.At.Line,p.Line));
    }

    // Keep the entire walk for mileage and drawing. Only the current direction
    // is off limits to the ordinary no-loop search after an explicit reversal.
    private static HashSet<string> Visited(Step end)
    {
        var visited=new HashSet<string>(StringComparer.Ordinal);
        for(var s=end;s!=null;s=s.Previous)
        {
            visited.Add(s.Code);
            if(s.Previous!=null && s.Previous.At!=null && s.At.Line==s.Previous.At.Line &&
                s.Direction!=s.Previous.Direction)
            {
                visited.Add(s.Previous.Code);
                break;
            }
        }
        return visited;
    }

    private IEnumerable<Step> NextJunctions(Step start,HashSet<string> visited,CancellationToken cancel,SearchNote note,
        bool includeIntermediate=false)
    {
        foreach(var departure in graph.Positions[start.Code].Where(p=>CanDepart(start,p)))
        for(int direction=-1;direction<=1;direction+=2)
        {
            var passed=new HashSet<string>(visited,StringComparer.Ordinal);
            Step edge=Move(start,departure,direction,note);
            while(edge!=null && passed.Add(edge.Code))
            {
                cancel.ThrowIfCancellationRequested();
                bool stop=edge.Code==targetCode || IsJunction(edge);
                if(stop || includeIntermediate)yield return edge;
                if(stop)break;
                edge=Move(edge,edge.At,direction,note);
            }
        }
    }

    // Replay the incoming rails in reverse, never pop the outward steps.
    // Each edge goes through Move so both journeys count against the timetable.
    private Step ReturnAlongLine(Step end,Step until,CancellationToken cancel,SearchNote note)
    {
        Step returning=end;
        for(Step s=end;s!=until;s=s.Previous)
        {
            cancel.ThrowIfCancellationRequested();
            if(s.Previous==null || s.At.Line!=returning.At.Line)return null;
            returning=Move(returning,returning.At,-s.Direction,note);
            if(returning==null || returning.Code!=s.Previous.Code)return null;
        }
        return returning;
    }

    // Explicit, one-decision-at-a-time mode only. A spur ending short of the
    // destination is useful here even though a simple completion would reject it.
    internal Choice[] ReversalOptions(Route prefix,CancellationToken cancel,SearchNote note)
    {
        cancel.ThrowIfCancellationRequested();
        if(prefix==null || prefix.Planner!=this)throw new ArgumentException("区间起点不匹配。");
        if(Problem.Length>0 || prefix.Complete)return new Choice[0];
        var current=prefix.End;
        var result=new List<Choice>();
        if(current.Previous!=null)
        {
            var prior=current.Previous;
            while(prior.Previous!=null && prior.At.Line==current.At.Line &&
                prior.Direction==current.Direction && !IsJunction(prior))prior=prior.Previous;
            var back=ReturnAlongLine(current,prior,cancel,note);
            if(back!=null)result.Add(new Choice {Next=new Route(this,back),
                Label="在"+StationCatalog.GraphLabel(prefix.Current)+"换向，沿"+graph.Names[current.At.Line]+"返回"+Label(back.Code)});
        }
        var turns=new List<Choice>();
        foreach(var step in NextJunctions(current,Visited(current),cancel,note,true))
        {
            string label=graph.Names[step.At.Line]+" → "+Label(step.Code);
            if(step.Code==targetCode || IsJunction(step))
                result.Add(new Choice {Next=new Route(this,step), Label=label});
            else
            {
                // Ordinary stations and line ends are not normally selectable.
                // Offer one explicit out-and-back action, without creating a transfer there.
                var back=ReturnAlongLine(step,current,cancel,note);
                if(back!=null)turns.Add(new Choice {Next=new Route(this,back),
                    Label=label+"（换向返回"+StationCatalog.GraphLabel(prefix.Current)+"）"});
            }
        }
        result.AddRange(turns);
        foreach(var group in result.GroupBy(c=>c.Label).Where(g=>g.Count()>1))
            Distinguish(group.ToArray(),false);
        return result.ToArray();
    }

    // On overlapping lines a shortest walk can revisit a station on another line
    // to circumvent a forbidden transfer. A simple route cannot use both arrival
    // positions of that station. Split just that conflict and try again. This
    // returns one real witness per offered branch without bounding its transfers.
    private Step Completion(Step prefix,HashSet<string> visited,CancellationToken cancel,bool bounded,out bool truncated,SearchNote note)
    {
        truncated=false;
        if(prefix.Code==targetCode) return prefix;
        var pending=new Stack<HashSet<SmartRailGraph.Position>>();
        pending.Push(new HashSet<SmartRailGraph.Position>());
        int attempts=0;
        while(pending.Count>0)
        {
            // Without a timetable there is no travel-time bound. If a candidate
            // repeatedly loops, let the reader continue from its next junction.
            if(bounded && attempts++>=3) {truncated=true;return null;}
            var forbidden=pending.Pop();
            var end=Shortest(prefix,visited,forbidden,cancel,note);
            if(end==null) continue;
            var seen=new Dictionary<string,SmartRailGraph.Position>(StringComparer.Ordinal);
            bool conflict=false;
            for(var p=end;p!=prefix;p=p.Previous)
            {
                SmartRailGraph.Position other;
                if(seen.TryGetValue(p.Code,out other))
                {
                    var left=new HashSet<SmartRailGraph.Position>(forbidden) { other };
                    forbidden.Add(p.At);
                    pending.Push(left); pending.Push(forbidden);
                    conflict=true; break;
                }
                seen.Add(p.Code,p.At);
            }
            if(!conflict) return end;
        }
        return null;
    }

    private Step Shortest(Step prefix,HashSet<string> visited,HashSet<SmartRailGraph.Position> forbidden,CancellationToken cancel,SearchNote note)
    {
        var queue=new SortedDictionary<long,Queue<Step>>();
        // A shorter approach which skipped a required call cannot dominate
        // another which already visited it. Opposite approaches to restricted
        // stations can also lead to different switches.
        // Two arrivals on 京哈线 at the same node may have different onward
        // options depending on how they entered the 秦皇岛—山海关 corridor.
        var costs=new Dictionary<SmartRailGraph.Position,long>[6*(required.Length+1)];
        Func<Step,Dictionary<SmartRailGraph.Position,long>> approaches=s=>{
            int bucket=6*s.Passed+2*(s.JinqinState+1)+(s.Direction<0 && graph.HasTrackRestriction(s.Code) ? 1 : 0);
            return costs[bucket] ?? (costs[bucket]=new Dictionary<SmartRailGraph.Position,long>());
        };
        queue.Add(prefix.Cost,new Queue<Step>(new[]{prefix}));
        approaches(prefix).Add(prefix.At,prefix.Cost);
        while(queue.Count>0)
        {
            cancel.ThrowIfCancellationRequested();
            var layer=queue.First(); var current=layer.Value.Dequeue();
            if(layer.Value.Count==0) queue.Remove(layer.Key);
            if(approaches(current)[current.At]!=current.Cost) continue;
            if(current.Code==targetCode) return current;
            foreach(var departure in graph.Positions[current.Code])
            {
                if(!CanDepart(current,departure)) continue;
                for(int direction=-1;direction<=1;direction+=2)
                {
                    var next=Move(current,departure,direction,note);
                    if(next==null || visited.Contains(next.Code) || forbidden.Contains(next.At)) continue;
                    long prior;
                    var arrivals=approaches(next);
                    if(arrivals.TryGetValue(next.At,out prior) && prior<=next.Cost) continue;
                    arrivals[next.At]=next.Cost;
                    Queue<Step> bucket;
                    if(!queue.TryGetValue(next.Cost,out bucket)) queue.Add(next.Cost,bucket=new Queue<Step>());
                    bucket.Enqueue(next);
                }
            }
        }
        return null;
    }

    // The shortest completion from a junction may leave the line and miss
    // the direct service. Offer the continuous route as well, using the
    // same timing, via and boundary checks as the step-by-step editor.
    internal IEnumerable<ReachabilityLeg> DirectPaths()
    {
        if(Problem.Length>0)yield break;
        foreach(var first in graph.Positions[startCode])
        foreach(var last in graph.Positions[targetCode])
        {
            if(first.Line!=last.Line)continue;
            int direction=Math.Sign(last.Index-first.Index);
            var step=Start.End;
            var note=new SearchNote();
            for(int i=first.Index;i!=last.Index && step!=null;i+=direction)
            {
                step=Move(step,places[first.Line][i],direction,note);
                if(step!=null && step.Code==targetCode)break;
            }
            if(step==null)continue;
            var route=new Route(this,step);
            if(route.Complete)yield return route.ToLeg();
        }
    }

    internal Choice[] Options(Route prefix,CancellationToken cancel)
    {
        return BuildOptions(prefix,cancel,false,new SearchNote());
    }

    internal Choice[] AdditionOptions(Route prefix,CancellationToken cancel)
    {
        return BuildOptions(prefix,cancel,true,new SearchNote());
    }

    internal Choice[] BuildOptions(Route prefix,CancellationToken cancel,bool bounded,SearchNote note)
    {
        cancel.ThrowIfCancellationRequested();
        if(prefix==null || prefix.Planner!=this) throw new ArgumentException("区间起点不匹配。");
        if(Problem.Length>0 || prefix.Complete) return new Choice[0];
        var visited=Visited(prefix.End);
        var result=new List<Choice>();
        foreach(var step in NextJunctions(prefix.End,visited,cancel,note))
        {
            var blocked=new HashSet<string>(visited,StringComparer.Ordinal);
            for(var s=step;s!=prefix.End;s=s.Previous) blocked.Add(s.Code);
            bool truncated;
            var finish=Completion(step,blocked,cancel,bounded,out truncated,note);
            if(finish==null && !truncated) continue;
            result.Add(new Choice { Next=new Route(this,step), Suggested=finish==null ? null : new Route(this,finish),
                Label=graph.Names[step.At.Line]+" → "+Label(step.Code) });
        }
        foreach(var group in result.GroupBy(c=>c.Label).Where(g=>g.Count()>1))
            Distinguish(group.ToArray(),false);
        foreach(var group in result.Where(c=>c.Suggested!=null).GroupBy(c=>c.Suggested.Description).Where(g=>g.Count()>1))
            Distinguish(group.ToArray(),true);
        return result.OrderBy(o=>o.Suggested==null ? Int64.MaxValue : o.Suggested.End.Cost).ThenBy(o=>o.Label,StringComparer.Ordinal).ToArray();
    }

    // Branches of a single named line can have the same endpoints. Show just
    // the differing intermediate stations in that case, also in the full preview.
    private void Distinguish(Choice[] group,bool preview)
    {
        var paths=group.Select(c=>{
            var path=new List<string>();
            for(var p=preview?c.Suggested.End:c.Next.End;p!=null;p=p.Previous) path.Add(Name(p.Code));
            path.Reverse(); return path;
        }).ToArray();
        int shortest=paths.Min(p=>p.Count), start=0, suffix=0;
        while(start<shortest && paths.All(p=>p[start]==paths[0][start])) start++;
        if(start==shortest) return;
        while(suffix<shortest-start && paths.All(p=>p[p.Count-1-suffix]==paths[0][paths[0].Count-1-suffix])) suffix++;
        for(int i=0;i<group.Length;i++)
        {
            string via=String.Join("、",paths[i].Skip(start).Take(paths[i].Count-start-suffix).Select(StationCatalog.GraphLabel));
            if(via.Length==0) continue;
            string hint="（经"+via+"）";
            if(preview) group[i].Suggested.ViaHint=hint;
            else group[i].Label+=hint;
        }
    }
}
