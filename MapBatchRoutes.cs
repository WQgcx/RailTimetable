using System;
using System.Collections.Generic;
using System.Linq;

// An occurrence of an interval on one dated service, in that service's direction.
internal sealed class MapBatchTarget
{
    internal ReachabilityService Service;
    internal ReachabilitySection[] Sections;
    internal MapPassage[] Passages;
    internal MissingService Missing;
    internal ReachabilityLeg Added;
    internal string From,To;
    internal TrunkBan Ban { get { return Service!=null ? TrunkRules.For(Service) : TrunkRules.For(Missing); } }
    internal string Train { get { return Service!=null ? Service.Train : Missing.Train; } }
}

internal sealed class MapBatchRoutes
{
    private readonly SmartRailGraph graph;
    private readonly IDictionary<string,string> codes;
    private readonly ReachabilityDrawing drawing;
    private readonly Dictionary<string,ReachabilityLeg> effective;
    private readonly MapBatchTarget[] targets;

    internal MapBatchRoutes(SmartRailGraph graph,IDictionary<string,string> graphCodes,ReachabilityDrawing drawing,
        IDictionary<string,ReachabilityLeg> effective,IEnumerable<MapBatchTarget> targets)
    {
        this.graph=graph; codes=graphCodes; this.drawing=drawing;
        this.effective=new Dictionary<string,ReachabilityLeg>(effective,StringComparer.Ordinal);
        this.targets=targets.ToArray();
    }

    internal string[] RequiredVia(string from)
    {
        // Generate candidates through the most constrained board observation.
        // Prepare still checks every selected train, including opposite runs.
        return targets.Where(t=>t.Missing!=null).Select(t=>{
            var stops=t.Missing.RequiredVia(t.From,t.To);
            return t.From==from ? stops : stops.Reverse().ToArray();
        }).OrderByDescending(stops=>stops.Length).FirstOrDefault() ?? new string[0];
    }

    internal static Tuple<string,string> KnownDirection(MissingService service,string a,string b)
    {
        if(String.IsNullOrEmpty(a)||String.IsNullOrEmpty(b)||a==b)return null;
        bool forward=service.Downstream(a).Contains(b), reverse=service.Downstream(b).Contains(a);
        if(forward==reverse)return null;
        return forward ? Tuple.Create(a,b) : Tuple.Create(b,a);
    }

    private static ReachabilityEdge Edge(ReachabilityLeg path,int index)
    {
        return new ReachabilityEdge(path.Via[index],path.Via[index+1],path.Lines[index]);
    }

    private static ReachabilityLeg Orient(ReachabilityLeg path,string from,string to)
    {
        if(path==null || path.Lines.Length==0 || path.Via.Length!=path.Lines.Length+1)return null;
        if(path.From==from && path.To==to)return path;
        if(path.To!=from || path.From!=to)return null;
        var edges=Enumerable.Range(0,path.Lines.Length).Reverse()
            .Select(i=>new ReachabilityEdge(path.Via[i+1],path.Via[i],path.Lines[i])).ToArray();
        return new ReachabilityLeg(new ReachabilityLeg(from,to,edges){Km=path.Km},path.Anchors.Reverse().ToArray());
    }

    private ReachabilityLeg Current(ReachabilitySection section)
    {
        ReachabilityLeg value;
        return effective.TryGetValue(section.Key,out value) && value!=null ? value : drawing.IssueFor(section).AutomaticPath;
    }

    private bool ExcludesIntercity(MapBatchTarget t,ReachabilitySection section)
    {
        var issue=drawing==null ? null : drawing.IssueFor(section);
        return issue==null ? t.Service.ExcludeJingjin : issue.ExcludeJingjin;
    }

    internal bool ExcludeJingjin
    {
        get { return targets.Any(t=>t.Missing!=null ? !Jingjin.Local(t.Missing) :
            t.Sections.All(s=>ExcludesIntercity(t,s))); }
    }

    // The first edge already determines whether the train can leave the
    // boundary station. Do not let the user walk to the last junction before
    // discovering a forbidden switch at the start of the batch.
    internal string DepartureProblem(ReachabilityEdge edge)
    {
        foreach(var t in targets)
        {
            if(t.Service!=null && t.Sections.Length==0)continue;
            bool forward=t.From==edge.From;
            int i=forward || t.Service==null ? 0 : t.Sections.Length-1;
            var span=t.Passages==null ? null : t.Passages[i];
            if(JinqinConnection.IsNode(edge.From))
            {
                var part=forward ? edge : new ReachabilityEdge(edge.To,edge.From,edge.Line);
                var walked=new ReachabilityLeg(part.From,part.To,new[]{part});
                if(t.Missing!=null)
                {
                    if(t.Missing.IsFull(t.From,t.To))continue;
                    var other=effective.Where(p=>t.Missing.Owns(p.Key) && p.Value!=null &&
                        !targets.Any(u=>u.Missing==t.Missing && u.Added==p.Value)).Select(p=>p.Value).ToList();
                    if(span!=null && forward && span.Start>0)other.Add(new MapPassage(span.Route,0,span.Start).Slice());
                    if(span!=null && !forward && span.End<span.Route.Lines.Length)
                        other.Add(new MapPassage(span.Route,span.End,span.Route.Lines.Length).Slice());
                    if(JinqinConnection.AdditionConflict(new List<ReachabilityLeg>{walked},other.Where(p=>
                        forward ? p.From!=part.To : p.To!=part.From).ToArray(),true))
                        return t.Train+"　"+JinqinConnection.Message;
                    continue;
                }
                var fixedParts=new List<ReachabilityLeg>();
                int step=forward ? -1 : 1;
                for(int j=t.Sections[i].Index+step;j>=0 && j<t.Service.Sections.Length;j+=step)
                {
                    var section=t.Service.Sections[j];
                    if(targets.Any(u=>u.Service==t.Service && u.Sections.Contains(section)))break;
                    var prior=Current(section);
                    if(prior==null)break;
                    fixedParts.Add(prior);
                    if(!JinqinConnection.IsNode(forward ? prior.From : prior.To))break;
                }
                if(forward)
                {
                    fixedParts.Reverse();
                    if(span!=null && span.Start>0)fixedParts.Add(new MapPassage(span.Route,0,span.Start).Slice());
                    fixedParts.Add(walked);
                }
                else
                {
                    if(span!=null && span.End<span.Route.Lines.Length)
                        fixedParts.Insert(0,new MapPassage(span.Route,span.End,span.Route.Lines.Length).Slice());
                    fixedParts.Insert(0,walked);
                }
                if(JinqinConnection.ConflictIndex(fixedParts)>=0)return t.Train+"　"+JinqinConnection.Message;
            }
            if(t.Service==null)continue;
            ReachabilityEdge adjacent;
            if(span!=null && forward && span.Start>0)adjacent=Edge(span.Route,span.Start-1);
            else if(span!=null && !forward && span.End<span.Route.Lines.Length)adjacent=Edge(span.Route,span.End);
            else
            {
                int j=t.Sections[i].Index+(forward?-1:1);
                if(j<0 || j>=t.Service.Sections.Length)continue;
                var previous=t.Service.Sections[j];
                if(targets.Any(u=>u.Service==t.Service && u.Sections.Contains(previous)))continue;
                var leg=Current(previous);
                if(leg==null || leg.Lines.Length==0)continue;
                adjacent=Edge(leg,forward ? leg.Lines.Length-1 : 0);
            }
            string a=forward ? adjacent.From : edge.To, b=forward ? edge.To : adjacent.To;
            string first=forward ? adjacent.Line : edge.Line, last=forward ? edge.Line : adjacent.Line;
            if(StationTrackTurns.Check(a,edge.From,b,first,last)==TrackTurn.NoThrough)
                return t.Train+"　"+ReachabilityLeg.DescribeTurn(a,edge.From,b,first,last);
        }
        return null;
    }

    // Include existing candidates for individual problematic sections, also
    // when the same interval on another train spans several published calls.
    internal ReachabilityLeg[] Suggestions(string from,string to)
    {
        var result=new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
        Action<ReachabilityLeg> include=leg=>{
            var path=Orient(leg,from,to);
            if(path!=null)result[String.Join("\t",path.Via)+"\n"+String.Join("\t",path.Lines)]=path;
        };
        foreach(var t in targets)
        {
            if(t.Missing!=null)
            {
                include(t.Passages==null ? t.Added : t.Passages[0].Slice());
                continue;
            }
            var pieces=new List<ReachabilityLeg[]>();
            for(int i=0;i<t.Sections.Length;i++)
            {
                var section=t.Sections[i];
                var candidates=drawing.IssueFor(section).EditorCandidates;
                var span=t.Passages==null ? null : t.Passages[i];
                var paths=new List<ReachabilityLeg>();
                foreach(var candidate in new[]{Current(section)}.Concat(candidates).Distinct())
                {
                    var path=Orient(candidate,section.From,section.To);
                    if(path==null)continue;
                    if(span!=null && !span.Whole)
                    {
                        var slice=ReferenceEquals(path,span.Route) ? span : span.AutomaticPart(path);
                        if(slice==null)continue;
                        path=slice.Slice();
                    }
                    paths.Add(path);
                }
                pieces.Add(paths.ToArray());
            }
            if(pieces.Any(p=>p.Length==0))continue;
            // Avoid the Cartesian product across stops. The interactive chooser
            // can still assemble other combinations along the settlement graph.
            var selected=pieces.Select(p=>p[0]).ToArray();
            Action addSelected=()=>{
                var edges=selected.SelectMany(p=>Enumerable.Range(0,p.Lines.Length).Select(j=>Edge(p,j))).ToArray();
                include(new ReachabilityLeg(t.From,t.To,edges));
            };
            addSelected();
            for(int i=0;i<pieces.Count;i++)
            {
                foreach(var leg in pieces[i].Skip(1))
                {
                    selected[i]=leg;
                    addSelected();
                }
                selected[i]=pieces[i][0];
            }
        }
        return result.Values.ToArray();
    }

    // Returns a complete draft only after every selected occurrence and its
    // neighbouring sections have passed validation. Also used for previews.
    internal string Prepare(ReachabilityLeg chosen,out Dictionary<string,ReachabilityLeg> edits)
    {
        edits=new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
        if(targets.Length==0)return "请勾选车次。";
        var proposed=new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
        foreach(var t in targets)
        {
            try
            {
                var path=Orient(chosen,t.From,t.To);
                if(path==null)throw new InvalidOperationException("所选经由与本车的区间两端不一致。");
                var restriction=path.TrainConflict(ParallelSection.RequiresJinghu(t.Train),t.Ban);
                if(restriction!=null)throw new InvalidOperationException(restriction);
                if(t.Missing!=null)PrepareMissing(t,path,proposed);
                else PrepareService(t,path,proposed);
            }
            catch(InvalidOperationException ex) {return Problem(t,ex);}
        }
        foreach(var t in targets.Where(item=>item.Missing!=null))
        {
            try { UpdateOverlappingAdditions(t,Orient(chosen,t.From,t.To),proposed); }
            catch(InvalidOperationException ex) {return Problem(t,ex);}
        }
        foreach(var t in targets)
        {
            try
            {
                if(t.Missing!=null)CheckMissingJoins(t,proposed);
                else CheckServiceJoins(t,proposed);
            }
            catch(InvalidOperationException ex) {return Problem(t,ex);}
        }
        edits=proposed;
        return null;
    }

    // Keep independently keyed pieces throughout preview and validation. In
    // particular, a reversal may make an old segment boundary ambiguous.
    // Only consolidate a new whole-route addition once the user confirms it.
    internal string Confirm(ReachabilityLeg chosen,out Dictionary<string,ReachabilityLeg> edits)
    {
        var error=Prepare(chosen,out edits);
        if(error!=null)return error;
        foreach(var t in targets.Where(t=>t.Missing!=null && t.Added==null && t.Passages==null && t.Missing.IsFull(t.From,t.To)))
            t.Missing.ReplaceParts(effective,edits);
        return null;
    }

    private static string Problem(MapBatchTarget t,Exception ex)
    { return t.Train+"（"+t.From+" → "+t.To+"） "+ex.Message; }

    private static void Put(Dictionary<string,ReachabilityLeg> proposed,string key,ReachabilityLeg path)
    {
        if(proposed.ContainsKey(key))
            throw new InvalidOperationException("同一趟车的同一停站区间被重复勾选，请分别调整这些经过位置。");
        proposed.Add(key,path);
    }

    // A passing point may occur more than once. Two directional scans show
    // whether the published intermediate calls identify unique split points.
    private static int[] Cuts(ReachabilityLeg path,string[] calls)
    {
        var cuts=new int[calls.Length+2];
        cuts[cuts.Length-1]=path.Lines.Length;
        int next=0;
        for(int i=0;i<calls.Length;i++)
        {
            while(++next<path.Lines.Length && path.Via[next]!=calls[i]){}
            if(next>=path.Lines.Length)
                throw new InvalidOperationException("所选经由未按运行顺序经过已知停站“"+calls[i]+"”。");
            cuts[i+1]=next;
        }
        next=path.Lines.Length;
        for(int i=calls.Length-1;i>=0;i--)
        {
            while(--next>0 && path.Via[next]!=calls[i]){}
            if(next!=cuts[i+1])
                throw new InvalidOperationException("经由多次经过“"+calls[i]+"”，无法确定停站位置，请拆分区间。");
        }
        return cuts;
    }

    private ReachabilityLeg Joined(MapPassage span,ReachabilityLeg section,bool manual,int minutes)
    {
        if(span!=null && !span.Whole)
            return span.Replace(section,manual,false,graph,codes,minutes);
        var edges=Enumerable.Range(0,section.Lines.Length).Select(i=>Edge(section,i)).ToArray();
        int km=MapPassage.CheckedDistance(edges,graph,codes,minutes);
        var conflict=section.TrackConflict();
        if(conflict!=null)throw new InvalidOperationException(conflict);
        return new ReachabilityLeg(section.From,section.To,edges){Km=graph.HasMileage ? km : 0};
    }

    private void PrepareService(MapBatchTarget t,ReachabilityLeg path,Dictionary<string,ReachabilityLeg> proposed)
    {
        var cuts=Cuts(path,t.Sections.Take(t.Sections.Length-1).Select(part=>part.To).ToArray());
        for(int i=0;i<t.Sections.Length;i++)
        {
            var section=t.Sections[i];
            var span=t.Passages==null ? null : t.Passages[i];
            var piece=new MapPassage(path,cuts[i],cuts[i+1]).Slice();
            var leg=Joined(span,piece,effective.ContainsKey(section.Key),section.Minutes);
            if(!Jingjin.Fits(leg,ExcludesIntercity(t,section)))
                throw new InvalidOperationException(Jingjin.Message);
            if(leg.From!=section.From || leg.To!=section.To)
                throw new InvalidOperationException("拼接后的经由与该车停站区间不一致。");
            Put(proposed,section.Key,leg);
        }
    }

    private void PrepareMissing(MapBatchTarget t,ReachabilityLeg path,Dictionary<string,ReachabilityLeg> proposed)
    {
        var span=t.Passages==null ? null : t.Passages[0];
        if(t.Added==null)
        {
            var direction=KnownDirection(t.Missing,t.From,t.To);
            if(direction==null || direction.Item1!=t.From)
                throw new InvalidOperationException("现有站表无法确认此区间的运行方向，请按车次单独补录。");
        }
        var leg=Joined(span,path,true,-1);
        string key=t.Missing.SectionKey(leg.From,leg.To);
        if(t.Added!=null && key!=t.Missing.SectionKey(t.Added.From,t.Added.To))
            throw new InvalidOperationException("原人工区间的端点发生改变。");
        Put(proposed,key,leg);
    }

    private static IEnumerable<MapPassage> OverlapParts(ReachabilityLeg path,string from,string to,MapPassage span=null)
    {
        // A shared endpoint is a section boundary, even when the train
        // passes it again on the way back. For a partial edit the unchanged
        // flanks identify which visit is meant in an overlapping addition.
        int start=from==path.From ? 0 : -1;
        int end=to==path.To ? path.Lines.Length : -1;
        if(span!=null)
        {
            if(from==span.From && path.Via.Take(span.Start+1).SequenceEqual(span.Route.Via.Take(span.Start+1)))
                start=span.Start;
            int suffix=span.Route.Lines.Length-span.End;
            if(to==span.To && path.Via.Skip(path.Lines.Length-suffix).SequenceEqual(span.Route.Via.Skip(span.End)))
                end=path.Lines.Length-suffix;
        }
        return MapPassage.Within(path,from,to).Where(p=>p.From==from &&
            (start<0 || p.Start==start) && (end<0 || p.End==end));
    }

    // Missing-timetable sections are independently keyed. When extending a
    // prior manual A→B to A→C, redraw the uniquely covered A→B as well, or
    // the old alignment would still be displayed on top of the selected one.
    private void UpdateOverlappingAdditions(MapBatchTarget t,ReachabilityLeg path,Dictionary<string,ReachabilityLeg> proposed)
    {
        string ownKey=t.Added==null ? t.Missing.SectionKey(t.From,t.To) : t.Missing.SectionKey(t.Added.From,t.Added.To);
        var span=t.Passages==null ? null : t.Passages[0];
        foreach(var item in effective.Where(p=>p.Key!=ownKey && t.Missing.Owns(p.Key) && p.Value!=null))
        {
            var old=item.Value;
            if(old.From==path.To || old.To==path.From)continue;
            if(span!=null && ((old.Lines.Length<=span.Start && span.Route.Via.Take(old.Via.Length).SequenceEqual(old.Via)) ||
                (span.End+old.Lines.Length<=span.Route.Lines.Length &&
                    span.Route.Via.Skip(span.Route.Via.Length-old.Via.Length).SequenceEqual(old.Via))))continue;
            var overlaps=(from a in new[]{old.From,path.From}.Distinct()
                from b in new[]{old.To,path.To}.Distinct() where a!=b
                from previous in OverlapParts(old,a,b,span)
                from replacement in OverlapParts(path,a,b)
                select new {Previous=previous, Replacement=replacement}).Take(2).ToArray();
            if(overlaps.Length==0 && old.From!=path.From && old.To!=path.To)continue;
            string conflict="与原人工区间 "+old.From+" → "+old.To+" 的重叠范围无法唯一确定，请先单独调整该区间。";
            if(overlaps.Length!=1)throw new InvalidOperationException(conflict);
            var previousPart=overlaps[0].Previous;
            var replacementPart=overlaps[0].Replacement.Slice();
            var updated=Joined(previousPart,replacementPart,true,-1);
            ReachabilityLeg other;
            if(proposed.TryGetValue(item.Key,out other))
            {
                if(!SameRoute(updated,other))throw new InvalidOperationException(conflict);
            }
            else if(!SameRoute(old,updated))proposed.Add(item.Key,updated);
        }
    }

    private static bool SameRoute(ReachabilityLeg a,ReachabilityLeg b)
    { return a.Via.SequenceEqual(b.Via) && a.Lines.SequenceEqual(b.Lines); }

    // Check the final parent interval, including edits made between passing
    // points: a board call inside that subrange is still a compulsory stop.
    internal static void CheckBoardCalls(MissingService service,ReachabilityLeg path)
    {
        if(!Jingjin.Fits(path,!Jingjin.Local(service)))throw new InvalidOperationException(Jingjin.Message);
        var missed=service.MissedCall(path);
        if(missed!=null)
            throw new InvalidOperationException("所选经由未按运行顺序经过站表已记录的停站“"+missed+"”。");
    }

    private void CheckServiceJoins(MapBatchTarget target,Dictionary<string,ReachabilityLeg> proposed)
    {
        var service=target.Service;
        var chain=service.Sections.Select(section=>{
            ReachabilityLeg path;
            return proposed.TryGetValue(section.Key,out path) ? path : Current(section);
        }).ToArray();
        if(JinqinConnection.ConflictIndex(chain)>=0)throw new InvalidOperationException(JinqinConnection.Message);
        var corridor=MapCorridors.Conflict(graph,service.Train,chain);
        if(corridor!=null)throw new InvalidOperationException(corridor);
        int start=Math.Max(1,target.Sections[0].Index);
        int end=Math.Min(service.Sections.Length-1,target.Sections.Last().Index+1);
        for(int i=start;i<=end;i++)
        {
            var problem=JoinProblem(chain[i-1],chain[i]);
            if(problem!=null)throw new InvalidOperationException(problem);
        }
    }

    private string JoinProblem(ReachabilityLeg before,ReachabilityLeg after)
    {
        if(before==null || after==null || before.Lines.Length==0 || after.Lines.Length==0)return null;
        var conflict=ReachabilityLeg.JoinConflict(before,after);
        if(conflict!=null)return conflict;
        try { MapPassage.CheckedDistance(new[]{Edge(before,before.Lines.Length-1),Edge(after,0)},graph,codes,-1); }
        catch(InvalidOperationException ex){return ex.Message;}
        return null;
    }

    private void CheckMissingJoins(MapBatchTarget t,Dictionary<string,ReachabilityLeg> proposed)
    {
        var own=effective.Where(p=>t.Missing.Owns(p.Key) && p.Value!=null && !proposed.ContainsKey(p.Key))
            .Concat(proposed.Where(p=>t.Missing.Owns(p.Key))).ToArray();
        foreach(var change in own.Where(p=>proposed.ContainsKey(p.Key)))
        {
            var rest=own.Where(p=>p.Key!=change.Key).Select(p=>p.Value).ToArray();
            var path=change.Value;
            CheckBoardCalls(t.Missing,path);
            string conflict=MissingService.AdditionJoinConflict(path,rest) ??
                MapCorridors.AdditionConflict(graph,t.Train,path,rest);
            if(conflict!=null)throw new InvalidOperationException(conflict);
            foreach(var problems in new[]{rest.Where(p=>p.To==path.From).Select(p=>JoinProblem(p,path)),
                rest.Where(p=>p.From==path.To).Select(p=>JoinProblem(path,p))})
            {
                var results=problems.ToArray();
                if(results.Length>0 && results.All(s=>s!=null))throw new InvalidOperationException(results[0]);
            }
        }
    }
}
