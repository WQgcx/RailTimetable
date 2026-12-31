using System;
using System.Collections.Generic;
using System.Linq;

// A route establishes order and connectivity. Only the published endpoints
// and the passenger calls explicitly selected by the user establish stops.
internal sealed class ManualStopPlan
{
    private sealed class Visit
    {
        internal RailRow Board;
        internal bool Inbound;
    }

    internal readonly string Key;
    internal readonly string[] Stations, Automatic;
    private readonly Dictionary<string,List<Visit>> visits=new Dictionary<string,List<Visit>>(StringComparer.Ordinal);

    internal ManualStopPlan(MissingService service,IEnumerable<ReachabilityLeg> routes,IEnumerable<string> origins)
    {
        Key=service.Key;
        var excluded=new HashSet<string>(origins,StringComparer.Ordinal);
        var legs=routes.Distinct().ToArray();
        var order=new List<string>();
        foreach(var call in service.Calls.Where(c=>excluded.Contains(c.Station)))
        {
            foreach(bool inbound in new[]{true,false})
            {
                if(call.Station==(inbound ? service.Origin : service.Destination) && service.Origin!=service.Destination)continue;
                var endpoint=inbound ? service.Origin : service.Destination;
                var names=Walk(legs,call.Station,endpoint,inbound);
                if(inbound)names.Reverse();
                foreach(string name in names.Distinct(StringComparer.Ordinal))
                {
                    if(excluded.Contains(name) || (name!=endpoint && !StationCatalog.ContainsName(name)))continue;
                    if(service.Origin!=service.Destination && name==(inbound ? service.Destination : service.Origin))continue;
                    List<Visit> at;
                    if(!visits.TryGetValue(name,out at))
                    {
                        visits.Add(name,at=new List<Visit>());
                        order.Add(name);
                    }
                    at.Add(new Visit{Board=call,Inbound=inbound});
                }
            }
        }
        Automatic=order.Where(n=>n==service.Origin || n==service.Destination).ToArray();
        Stations=order.Except(Automatic,StringComparer.Ordinal).ToArray();
    }

    // Start at each observed board call, even in the middle of a full route.
    // Follow directed pieces only at their joins. A disconnected piece or a
    // repeated node on a reversal cannot make the whole route bidirectional.
    private static List<string> Walk(ReachabilityLeg[] legs,string board,string endpoint,bool inbound)
    {
        var result=new List<string>();
        var queue=new Queue<ReachabilityLeg>();
        var seen=new HashSet<ReachabilityLeg>();
        foreach(var leg in legs)
            if(leg.Via.Contains(board) && seen.Add(leg))queue.Enqueue(leg);
        while(queue.Count>0)
        {
            var leg=queue.Dequeue();
            int at=leg.To==board && leg.From!=board ? leg.Via.Length-1 : Array.IndexOf(leg.Via,board);
            if(at<0)at=inbound ? leg.Via.Length : -1;
            int step=inbound ? -1 : 1;
            bool reached=false;
            for(int i=at+step;i>=0 && i<leg.Via.Length;i+=step)
            {
                result.Add(leg.Via[i]);
                if(leg.Via[i]==endpoint){reached=true;break;}
            }
            if(reached)continue;
            foreach(var next in legs)
            {
                if(seen.Contains(next))continue;
                var first=inbound ? next : leg;
                var second=inbound ? leg : next;
                if(first.To!=second.From || ReachabilityLeg.JoinConflict(first,second)!=null)continue;
                seen.Add(next);
                queue.Enqueue(next);
            }
        }
        return result;
    }

    internal string Direction(string station)
    {
        return String.Join("、",visits[station].Select(v=>v.Inbound ? "到达"+v.Board.Station : v.Board.Station+"出发").Distinct());
    }

    private static Dictionary<string,Dictionary<string,string[]>> CopyIndex(Dictionary<string,Dictionary<string,string[]>> index)
    {
        return index.ToDictionary(p=>p.Key,p=>new Dictionary<string,string[]>(p.Value,StringComparer.Ordinal),StringComparer.Ordinal);
    }

    private static void Add(Dictionary<string,string[]> index,string name,string train)
    {
        string[] old;
        if(!index.TryGetValue(name,out old))index[name]=new[]{train};
        else if(!old.Contains(train))index[name]=old.Concat(new[]{train}).OrderBy(t=>t,StringComparer.Ordinal).ToArray();
    }

    // Always rebuild from the immutable timetable snapshot. Removing a route
    // or unchecking one stop must not erase another train's evidence.
    internal static ReachabilityMap Apply(ReachabilityMap source,IEnumerable<ManualStopPlan> plans,MapReview review)
    {
        if(source.IsTrainMap || !plans.Any())return source;
        var result=source.Copy();
        result.TrainsByStop=new Dictionary<string,string[]>(source.TrainsByStop,StringComparer.Ordinal);
        result.InboundTrainsByStop=new Dictionary<string,string[]>(source.InboundTrainsByStop,StringComparer.Ordinal);
        result.OutboundByOrigin=CopyIndex(source.OutboundByOrigin);
        result.InboundByOrigin=CopyIndex(source.InboundByOrigin);
        var stops=new HashSet<string>(source.Stops,StringComparer.Ordinal);
        foreach(var plan in plans)
        {
            var selected=review==null ? new string[0] : review.StopsFor(plan.Key);
            foreach(var name in plan.Automatic.Concat(plan.Stations.Intersect(selected)))
            {
                stops.Add(name);
                foreach(var visit in plan.visits[name])
                {
                    var call=visit.Board;
                    Add(visit.Inbound ? result.InboundTrainsByStop : result.TrainsByStop,name,call.Train);
                    var index=visit.Inbound ? result.InboundByOrigin : result.OutboundByOrigin;
                    Dictionary<string,string[]> local;
                    if(!index.TryGetValue(call.Station,out local))
                        index.Add(call.Station,local=new Dictionary<string,string[]>(StringComparer.Ordinal));
                    Add(local,name,call.Train);
                }
            }
        }
        result.Stops=stops.OrderBy(n=>n,StringComparer.CurrentCulture).ToArray();
        return result;
    }
}
