using System;
using System.Collections.Generic;
using System.Linq;

// Indices refer to a particular occurrence in a dated service's route. A name
// alone cannot identify the part to replace when a train visits it twice.
internal sealed class MapPassage
{
    internal readonly ReachabilityLeg Route;
    internal readonly int Start, End;
    internal string From { get { return Route.Via[Start]; } }
    internal string To { get { return Route.Via[End]; } }
    internal bool Whole { get { return Start==0 && End==Route.Lines.Length; } }
    internal MapPassage(ReachabilityLeg route,int start,int end) { Route=route; Start=start; End=end; }
    internal string Key(string sectionKey) { return sectionKey+"/via/"+Start+"/"+End; }

    internal static IEnumerable<KeyValuePair<int,MapPassage[]>> Find(ReachabilityService service,ReachabilityLeg[] routes,string from,string to)
    {
        // The shared passenger-call boundary occurs once, at offset zero in
        // the next section. A section with unknown geometry can still be edited
        // between its passenger calls using the normal whole-section chooser.
        var matches=new List<Tuple<int,int,string>>();
        for(int i=0;i<service.Stops.Length;i++)
        {
            string stop=service.Stops[i];
            if(stop==from || stop==to) matches.Add(Tuple.Create(i,0,stop));
            if(i>=routes.Length || routes[i]==null)continue;
            var via=routes[i].Via;
            for(int j=1;j<via.Length-1;j++)
                if(via[j]==from || via[j]==to) matches.Add(Tuple.Create(i,j,via[j]));
        }
        for(int a=0;a<matches.Count;a++)
        for(int b=a+1;b<matches.Count;b++)
        {
            var left=matches[a]; var right=matches[b];
            if(left.Item2==0 && right.Item2==0)continue; // FindIntervals handles two passenger calls.
            if(left.Item3==right.Item3 && from!=to)continue;
            int last=right.Item2==0 ? right.Item1-1 : right.Item1;
            var parts=new MapPassage[last-left.Item1+1];
            for(int s=left.Item1;s<=last;s++)
            {
                var route=routes[s];
                if(route==null) continue;
                parts[s-left.Item1]=new MapPassage(route,s==left.Item1 ? left.Item2 : 0,
                    s==right.Item1 ? right.Item2 : route.Lines.Length);
            }
            yield return new KeyValuePair<int,MapPassage[]>(left.Item1,parts);
        }
    }

    internal static IEnumerable<MapPassage> Within(ReachabilityLeg route,string a,string b)
    {
        for(int i=0;i<route.Via.Length-1;i++)
        {
            if(route.Via[i]!=a && route.Via[i]!=b)continue;
            string end=route.Via[i]==a ? b : a;
            for(int j=i+1;j<route.Via.Length;j++)
                if(route.Via[j]==end)yield return new MapPassage(route,i,j);
        }
    }

    internal ReachabilityLeg Slice()
    {
        var path=Enumerable.Range(Start,End-Start)
            .Select(i=>new ReachabilityEdge(Route.Via[i],Route.Via[i+1],Route.Lines[i])).ToArray();
        return new ReachabilityLeg(From,To,path);
    }

    internal MapPassage AutomaticPart(ReachabilityLeg automatic)
    {
        if(automatic==null)return null;
        var parts=Within(automatic,From,To).Where(p=>p.From==From && p.To==To).Take(2).ToArray();
        return parts.Length==1 ? parts[0] : null;
    }

    internal ReachabilityLeg Replace(ReachabilityLeg replacement,bool parentManual,bool restoring,
        SmartRailGraph graph,IDictionary<string,string> codes,int minutes)
    {
        if(replacement==null || replacement.From!=From || replacement.To!=To || replacement.Lines.Length==0)
            throw new InvalidOperationException("新的经由与所选区间两端不一致。");
        var prefix=Enumerable.Range(0,Start);
        var suffix=Enumerable.Range(End,Route.Lines.Length-End);
        var edges=prefix.Select(i=>new ReachabilityEdge(Route.Via[i],Route.Via[i+1],Route.Lines[i]))
            .Concat(Enumerable.Range(0,replacement.Lines.Length).Select(i=>
                new ReachabilityEdge(replacement.Via[i],replacement.Via[i+1],replacement.Lines[i])))
            .Concat(suffix.Select(i=>new ReachabilityEdge(Route.Via[i],Route.Via[i+1],Route.Lines[i]))).ToArray();
        int km=CheckedDistance(edges,graph,codes,minutes);
        Func<int,bool> manual=i=>Route.ManualEdges==null ? parentManual : Route.ManualEdges[i];
        var leg=new ReachabilityLeg(Route.From,Route.To,edges) {Km=graph.HasMileage ? km : 0,
            ManualEdges=prefix.Select(manual).Concat(Enumerable.Repeat(!restoring,replacement.Lines.Length))
                .Concat(suffix.Select(manual)).ToArray()};
        var conflict=leg.TrackConflict();
        if(conflict!=null)throw new InvalidOperationException(conflict);
        var flanks=Route.Via.Take(Start+1).Concat(Route.Via.Skip(End)).ToArray();
        return new ReachabilityLeg(leg,Route.Anchors.Where(flanks.Contains).Concat(replacement.Anchors).Distinct().ToArray());
    }

    internal static int CheckedDistance(ReachabilityEdge[] edges,SmartRailGraph graph,IDictionary<string,string> codes,int minutes)
    {
        // Distinct branches can have the same published line name. Follow the
        // actual graph positions, keeping each compatible occurrence in play.
        var costs=new Dictionary<SmartRailGraph.Position,int>();
        ReachabilityEdge incoming=null;
        foreach(var edge in edges)
        {
            if(incoming!=null && ParallelSection.ForbidsTurn(incoming.From,edge.From,edge.To,incoming.Line,edge.Line))
                throw new InvalidOperationException(ParallelSection.Conflict(edge.From,incoming.Line,edge.Line));
            incoming=edge;
            string a,b;
            if(!codes.TryGetValue(edge.From,out a) || !codes.TryGetValue(edge.To,out b))
                throw new InvalidOperationException("当前客里表中找不到途经节点 "+edge.From+" → "+edge.To+"。");
            var next=new Dictionary<SmartRailGraph.Position,int>();
            foreach(var depart in graph.Positions[a].Where(p=>graph.Names[p.Line]==edge.Line))
            {
                int before=costs.Count==0 ? 0 : costs.Where(c=>c.Key==depart ||
                    (c.Key.Line!=depart.Line && graph.CanChangeLine(a,c.Key.Line,depart.Line)))
                    .Select(c=>c.Value).DefaultIfEmpty(-1).Min();
                if(before<0)continue;
                foreach(var arrive in graph.Positions[b].Where(q=>q.Line==depart.Line && Math.Abs(q.Index-depart.Index)==1))
                {
                    int total=before+graph.EdgeDistance(depart.Line,depart.Index,arrive.Index);
                    int old;
                    if(!next.TryGetValue(arrive,out old) || total<old)next[arrive]=total;
                }
            }
            if(next.Count==0) throw new InvalidOperationException("客里表未找到可接续的 "+edge.From+" → "+edge.To+"（"+edge.Line+"）。");
            costs=next;
        }
        int km=costs.Values.Min();
        if(graph.HasMileage && minutes>=0 && !GapRoutes.FitsTime(km,minutes))
            throw new InvalidOperationException("拼接后的经由约 "+km+" 公里，超过两次停站之间 "+minutes+" 分钟可行驶的范围。");
        return km;
    }
}
