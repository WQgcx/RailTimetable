using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

// Fares identify a corridor, never a stop. Build per-service sections from
// the active mileage graph, without changing shared paths or stop evidence.
internal static class JinghaFares
{
    internal sealed class Plan
    {
        internal int Start;
        internal string[] Keys;
        internal ReachabilityLeg[] Paths;
        internal string Reason;
        internal ReachabilityService QuotedService;
        internal bool Intercity;
        internal bool Matches(ReachabilityService current)
        {
            return QuotedService==null || QuotedService==current ||
                (QuotedService.Origin==current.Origin && QuotedService.Destination==current.Destination &&
                QuotedService.OriginDate==current.OriginDate && QuotedService.Stops.SequenceEqual(current.Stops));
        }
    }

    private const string Main="京哈线", West="津山线", East="沈山线";
    private static bool IsEast(string name) { return name=="沈阳北" || name=="沈阳"; }

    // Only observed adult hard-seat prices, in tenths of a yuan. The two
    // routes cost the same between 唐山 and 山海关, so never use that pair.
    internal static string Line(string a,string b,int amount)
    {
        if((IsEast(a) && !IsEast(b)) || (a=="山海关" && b=="天津"))return Line(b,a,amount);
        if(a=="天津" && b=="山海关")return amount==465 ? Main : amount==435 ? West : null;
        if(!IsEast(b))return null;
        switch(a)
        {
            case "山海关": return amount==545 ? Main : amount==625 ? East : null;
            case "秦皇岛": return amount==625 ? Main : amount==645 ? East : null;
            case "唐山": return amount==780 ? Main : amount==810 ? East : null;
            case "天津": return amount==930 ? Main : amount==980 ? East : null;
            default: return null;
        }
    }

    internal static bool Relevant(MapRun run)
    {
        var rows=run.Calls;
        return rows.Count>=2 && ParallelSection.RequiresJinghu(rows[0].Train) &&
            ((rows.Any(c=>c.Station=="天津") && rows.Any(c=>c.Station=="山海关")) ||
            (rows.Any(c=>IsEast(c.Station)) && rows.Any(c=>c.Station=="天津" || c.Station=="唐山" ||
                c.Station=="山海关" || c.Station=="秦皇岛")));
    }

    internal static ReachabilityMap Evaluate(ReachabilityMap source,RouteFares client,CancellationToken token)
    {
        var result=source.Copy();
        result.FarePlans=null;
        if(source.RouteGraph==null || source.Stopped)return result;
        var plans=new Dictionary<string,Plan>(StringComparer.Ordinal);
        var services=source.Services.ToDictionary(s=>s.Key);
        foreach(var run in source.Runs.Where(r=>Relevant(r) || Jingjin.Relevant(r)))
        {
            if(token.IsCancellationRequested)break;
            ReachabilityService service;
            if(!services.TryGetValue(run.Key,out service))continue;
            var rows=run.Calls.Where(ReachabilityData.IsMapCall).ToArray();
            if(rows.Any(c=>c.ManualMapEndpoint) || !service.Stops.SequenceEqual(rows.Select(c=>c.Station)) ||
                service.Sections.Length!=rows.Length-1)continue;
            client.Service=service;
            var plan=Relevant(run) ? Resolve(source.RouteGraph,client,service,rows,token) :
                Jingjin.Resolve(source.RouteGraph,client,service,rows,token);
            if(plan!=null) {
                plan.QuotedService=service;
                plans[run.Key]=plan;
            }
        }
        token.ThrowIfCancellationRequested();
        if(plans.Count==0)return result;
        result.FarePlans=plans;
        return result;
    }

    private static string Quote(RailRow a,RailRow b,int amount)
    {
        return a.Station+"→"+b.Station+" "+(amount/10m).ToString("0.#",CultureInfo.InvariantCulture)+" 元";
    }

    // Orient the calls geographically for construction, but always query
    // the ticket in travel order, using the boarding station's calendar day.
    private static Plan Resolve(SmartRailGraph graph,RouteFares client,
        ReachabilityService service,RailRow[] rows,CancellationToken token)
    {
        string[] names=rows.Select(c=>c.Station).ToArray();
        int anchor=Array.FindIndex(names,n=>n=="天津" || n=="唐山" || n=="秦皇岛" || n=="山海关");
        int eastern=Array.FindIndex(names,IsEast);
        if(anchor<0)return null;
        bool reverse=eastern>=0 ? eastern<anchor : Array.IndexOf(names,"山海关")<Array.IndexOf(names,"天津");
        if(reverse){Array.Reverse(names);Array.Reverse(rows);}
        int tj=Array.IndexOf(names,"天津"),ts=Array.IndexOf(names,"唐山"),qh=Array.IndexOf(names,"秦皇岛");
        int sh=Array.IndexOf(names,"山海关"),sy=Array.FindIndex(names,IsEast);
        var ordered=new[]{tj,ts,qh,sh,sy}.Where(i=>i>=0).ToArray();
        if(!ordered.SequenceEqual(ordered.OrderBy(i=>i)) ||
            ordered.Any(i=>Array.LastIndexOf(names,names[i])!=i))return null;
        var evidence=new List<string>();
        string west=null,east=null;
        if(tj>=0 && sh>tj)
        {
            var a=rows[reverse ? sh : tj];
            var b=rows[reverse ? tj : sh];
            int price=client.HardSeat(a,b,token);
            west=Line(a.Station,b.Station,price);
            if(west!=null)evidence.Add(Quote(a,b,price));
        }
        int start=sh>=0 ? sh : qh>=0 ? qh : ts>=0 ? ts : tj;
        if(start>=0 && sy>start)
        {
            var a=rows[reverse ? sy : start];
            var b=rows[reverse ? start : sy];
            int price=client.HardSeat(a,b,token);
            east=Line(a.Station,b.Station,price);
            if(east!=null)evidence.Add(Quote(a,b,price));
        }
        if(evidence.Count==0)return null;
        // A 京哈 through train stays on the main line from 狼窝铺.
        // The converse is unsafe: a train via 滦县 can still run via 锦州.
        if(east==Main && west==West)return null;
        if(east==Main)west=Main;
        if(west==null && sh<0)return null;
        int left=west==null ? sh : tj>=0 ? tj : ts>=0 ? ts : qh>=0 ? qh : sh;
        int right=east==null ? sh : sy;
        if(left<0 || right<=left)return null;
        var route=new Corridor(graph,names[left]);
        if(west!=null && left!=sh)
        {
            if((left==tj || left==ts) && !route.Append(West,"狼窝铺"))return null;
            if(!route.Append(west,"山海关"))return null;
        }
        if(east==Main)
        {
            if(names[sy]=="沈阳北") { if(!route.Append(Main,"沈阳北"))return null; }
            else if(!route.Append(Main,"前丁香西所") || !route.AppendHub("沈阳",service.Train))return null;
        }
        if(east==East)
        {
            if(!route.Append(East,"裕国") || !route.AppendHub(names[sy],service.Train))return null;
        }
        int first=reverse ? names.Length-1-right : left;
        return route.Split(service,first,right-left,reverse,
            "按手动核对的成人硬座公布票价推断（"+String.Join("，",evidence)+"），可手动改选。");
    }

    internal sealed class Corridor
    {
        private readonly SmartRailGraph graph;
        private readonly List<ReachabilityEdge> edges=new List<ReachabilityEdge>();
        private readonly List<int> lengths=new List<int>();
        private string at;
        private int previous=-1;
        internal Corridor(SmartRailGraph graph,string from) { this.graph=graph;at=from; }

        // A fare does not identify a particular connection inside 沈阳.
        // Follow the active graph's unique legal station approach.
        internal bool AppendHub(string to,string train)
        {
            string a,b,entry;
            if(!graph.NodeCodes.TryGetValue(at,out a) || !graph.NodeCodes.TryGetValue(to,out b) ||
                !graph.NodeCodes.TryGetValue(edges.Last().From,out entry))return false;
            int[] tracks;
            bool ambiguous,restricted;
            var nodes=graph.FindMapPathFrom(entry,a,b,out tracks,train,previous,out ambiguous,out restricted);
            if(nodes==null || ambiguous || nodes.Contains(entry))return false;
            for(int i=0;i<tracks.Length;i++)
                if(!Append(graph.Names[tracks[i]],graph.NodeName(nodes[i+1])))return false;
            return true;
        }

        internal bool Append(string line,string to)
        {
            int id=graph.Names.IndexOf(line);
            string a,b;
            if(id<0 || !graph.NodeCodes.TryGetValue(at,out a) || !graph.NodeCodes.TryGetValue(to,out b))return false;
            var nodes=graph.Lines[id];
            int start=Array.IndexOf(nodes,a),end=Array.IndexOf(nodes,b);
            if(start<0 || end<0 || start==end || Array.LastIndexOf(nodes,a)!=start || Array.LastIndexOf(nodes,b)!=end ||
                (previous>=0 && previous!=id && !graph.CanChangeLine(a,previous,id)))return false;
            int step=Math.Sign(end-start);
            for(int i=start;i!=end;i+=step)
            {
                var next=graph.NodeName(nodes[i+step]);
                edges.Add(new ReachabilityEdge(at,next,line));
                lengths.Add(graph.EdgeDistance(id,i,i+step));
                at=next;
            }
            previous=id;
            return true;
        }

        // Every intermediate timetable call must occur on the proposed
        // route in order. This rejects contradictory stops and detours.
        internal Plan Split(ReachabilityService service,int start,int count,bool reverse,string reason)
        {
            if(reverse)
            {
                edges.Reverse();
                lengths.Reverse();
                for(int i=0;i<edges.Count;i++)
                    edges[i]=new ReachabilityEdge(edges[i].To,edges[i].From,edges[i].Line);
            }
            var paths=new ReachabilityLeg[count];
            var keys=new string[count];
            int pos=0;
            for(int i=0;i<count;i++)
            {
                var section=service.Sections[start+i];
                if(pos>=edges.Count || edges[pos].From!=section.From)return null;
                int first=pos,km=0;
                do { km+=lengths[pos++]; } while(pos<edges.Count && edges[pos-1].To!=section.To);
                if(edges[pos-1].To!=section.To)return null;
                keys[i]=section.Key;
                paths[i]=new ReachabilityLeg(section.From,section.To,edges.GetRange(first,pos-first).ToArray())
                    { Km=km, Minutes=section.Minutes };
            }
            return pos==edges.Count ? new Plan { Start=start,Keys=keys,Paths=paths,Reason=reason } : null;
        }
    }
}
