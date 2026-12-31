using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ReachabilityEdge
{
    internal readonly string From, To, Line;
    internal ReachabilityEdge(string from, string to, string line) { From = from; To = to; Line = line; }
}

internal static partial class JinqinConnection
{
    internal static int ConflictIndex(IList<ReachabilityLeg> paths)
    {
        int state=0,branch=-1;
        string at=null;
        for(int i=0;i<paths.Count;i++)
        {
            var path=paths[i];
            if(path==null || path.Lines.Length==0){state=0;at=null;continue;}
            if(at!=path.From)state=0;
            for(int j=0;j<path.Lines.Length;j++)
            {
                int next=Advance(state,path.Via[j],path.Via[j+1],path.Lines[j]);
                if(next==2)return state==-1 ? branch : i;
                if(next==-1 && state!=-1)branch=i;
                state=next;
            }
            at=path.To;
        }
        return -1;
    }

    internal static bool Conflict(ReachabilityLeg leg)
    {
        for(int i=0;i<leg.Lines.Length;i++)
            if(leg.Lines[i].StartsWith("津秦",StringComparison.Ordinal))
                return ConflictIndex(new[]{leg})>=0;
        return false;
    }

    // Missing timetables may have been entered in several pieces in arbitrary
    // order. Only reject when every possible continuation at a join conflicts.
    internal static bool AdditionConflict(List<ReachabilityLeg> chain,ReachabilityLeg[] others,bool prepend)
    {
        if(ConflictIndex(chain)>=0)return true;
        string station=prepend ? chain[0].From : chain[chain.Count-1].To;
        if(chain.Count<=5 && IsNode(station))
        {
            var options=others.Where(p=>(prepend ? p.To : p.From)==station && !chain.Contains(p)).ToArray();
            if(options.Length>0)
            {
                foreach(var option in options)
                {
                    var longer=new List<ReachabilityLeg>(chain);
                    longer.Insert(prepend ? 0 : chain.Count,option);
                    if(!AdditionConflict(longer,others,prepend))return false;
                }
                return true;
            }
        }
        return prepend && AdditionConflict(chain,others,false);
    }
}

// Two adjacent verified calls in train order. Via and Lines are timetable-independent
// routing hints from the mileage network, and may be empty even for verified calls.
// Anchors are intermediate positions corroborated by a call on the same pair of track
// sections. They constrain the drawn geometry without adding a boarding opportunity.
internal sealed class ReachabilityLeg
{
    internal readonly string From, To;
    internal readonly string[] Via, Lines, Anchors;
    internal bool[] ManualEdges; // Mixed automatic and selected edges in a passage edit.
    internal bool Ambiguous, TimeRejected;
    internal string TrackConflictReason;
    internal ReachabilityLeg DisplayPath; // Neither a candidate nor evidence of a valid turn.
    internal ReachabilityLeg ManualAlternative; // Kept out of automatic tie resolution.
    internal ReachabilityLeg[] EqualPaths;
    internal ReachabilityLeg[] FoldedOptions; // Editor only, never automatic evidence.
    internal string[] Trains = new string[0];
    internal bool EqualPathsComplete;
    internal string ChoiceContext = "";
    internal string CorridorKey;
    internal int Minutes = -1, Km;
    internal string TrainConflict(bool requiresJinghu,TrunkBan ban=TrunkBan.None)
    {
        if(requiresJinghu || ban!=TrunkBan.None)
            for(int i=0;i<Lines.Length;i++)
            {
                string reason=TrunkRules.Conflict(ban,Lines[i],Via[i],Via[i+1]);
                if(reason==null && requiresJinghu)reason=ParallelSection.RestrictedLineMessage(Lines[i],Via[i],Via[i+1]);
                if(reason!=null)return reason;
            }
        return null;
    }

    internal bool ForbiddenFor(bool requiresJinghu,TrunkBan ban=TrunkBan.None)
    { return TrainConflict(requiresJinghu,ban)!=null; }

    internal bool HasForbiddenTurn()
    {
        for(int i=1;i<Lines.Length;i++)
            if(ParallelSection.ForbidsTurn(Via[i-1],Via[i],Via[i+1],Lines[i-1],Lines[i]))return true;
        return JinqinConnection.Conflict(this);
    }

    internal ReachabilityLeg(string from, string to, ReachabilityEdge[] path)
    {
        From = from;
        To = to;
        Via = path.Length == 0 ? new string[0] : new[] { from }.Concat(path.Select(e => e.To)).ToArray();
        Lines = path.Select(e => e.Line).ToArray();
        Anchors = new string[0];
    }

    internal ReachabilityLeg(ReachabilityLeg leg, string[] anchors)
    {
        From = leg.From;
        To = leg.To;
        Via = leg.Via;
        Lines = leg.Lines;
        Anchors = anchors;
        ManualEdges = leg.ManualEdges;
        Minutes = leg.Minutes;
        Km = leg.Km;
        Ambiguous = leg.Ambiguous;
        TimeRejected = leg.TimeRejected;
        TrackConflictReason = leg.TrackConflictReason;
        DisplayPath = leg.DisplayPath;
        ManualAlternative = leg.ManualAlternative;
        FoldedOptions = leg.FoldedOptions;
        EqualPaths = leg.EqualPaths;
        Trains = leg.Trains;
        EqualPathsComplete = leg.EqualPathsComplete;
        ChoiceContext = leg.ChoiceContext;
        CorridorKey = leg.CorridorKey;
    }

    // Via can visit a junction several times. Only retracing the incoming
    // edge on the same line marks a reversal at this particular occurrence.
    internal bool IsReversal(int index)
    {
        return index>0 && index<Lines.Length && Lines[index-1]==Lines[index] && Via[index-1]==Via[index+1];
    }

    internal string TrackConflict()
    {
        if(JinqinConnection.Conflict(this))return JinqinConnection.Message;
        for(int i=0;i<Lines.Length;i++)
            if(Lines[i]=="花都联络" && ((Via[i]=="花都" && Via[i+1]=="广州北") ||
                (Via[i]=="广州北" && Via[i+1]=="花都")))
                return "花都与广州北之间的零公里接算关系没有可核实的直通股道。";
        for (int i=1; i<Lines.Length; i++)
            if (StationTrackTurns.Check(Via[i-1],Via[i],Via[i+1],Lines[i-1],Lines[i])==TrackTurn.NoThrough)
                return DescribeTurn(Via[i-1],Via[i],Via[i+1],Lines[i-1],Lines[i]);
        return null;
    }

    internal static string DescribeTurn(string before,string station,string after,string inLine,string outLine)
    {
        if(ParallelSection.ForbidsTurn(before,station,after,inLine,outLine))
            return ParallelSection.Conflict(station,inLine,outLine);
        return station+"站区从"+before+"沿"+inLine+"驶入，转"+outLine+"往"+after+"，底图显示两侧股道未连通。";
    }

    internal static string JoinConflict(ReachabilityLeg before,ReachabilityLeg after)
    {
        if(before==null || after==null || before.To!=after.From || before.Lines.Length==0 || after.Lines.Length==0)return null;
        if(JinqinConnection.IsNode(before.To) && JinqinConnection.ConflictIndex(new[]{before,after})>=0)
            return JinqinConnection.Message;
        int i=before.Lines.Length-1;
        return StationTrackTurns.Check(before.Via[i],after.From,after.Via[1],before.Lines[i],after.Lines[0])==TrackTurn.NoThrough ?
            DescribeTurn(before.Via[i],after.From,after.Via[1],before.Lines[i],after.Lines[0]) : null;
    }
}

// Strip only identical mileage edges. The remaining alternatives must each
// follow one line; a circuit via other junctions is not a parallel alignment.
internal sealed class ParallelChoice
{
    internal readonly Dictionary<string,ReachabilityLeg> Routes =
        new Dictionary<string,ReachabilityLeg>(StringComparer.Ordinal);
    internal string Entry, Exit, From, To;

    private static bool SameEdge(ReachabilityLeg a,int i,ReachabilityLeg b,int j)
    {
        return a.Via[i]==b.Via[j] && a.Via[i+1]==b.Via[j+1] && a.Lines[i]==b.Lines[j];
    }

    internal static ParallelChoice Compare(ReachabilityLeg[] options)
    {
        if(options==null || options.Length<2)return null;
        var first=options[0];
        if(options.Any(p=>p.Lines.Length==0 || p.From!=first.From || p.To!=first.To))return null;
        int n=first.Lines.Length,min=options.Min(p=>p.Lines.Length),left=0,right=0;
        while(left<min && options.All(p=>SameEdge(first,left,p,left)))left++;
        while(left+right<min && options.All(p=>SameEdge(first,n-right-1,p,p.Lines.Length-right-1)))right++;
        if(left+right>=min)return null;
        var result=new ParallelChoice {
            From=first.Via[left],To=first.Via[n-right],
            Entry=left==0 ? null : ParallelSection.LineFamily(first.Lines[left-1]),
            Exit=right==0 ? null : ParallelSection.LineFamily(first.Lines[n-right])
        };
        foreach(var p in options)
        {
            string line=ParallelSection.LineFamily(p.Lines[left]);
            if(String.IsNullOrEmpty(line) || result.Routes.ContainsKey(line))return null;
            for(int i=left+1;i<p.Lines.Length-right;i++)
                if(ParallelSection.LineFamily(p.Lines[i])!=line)return null;
            result.Routes.Add(line,p);
        }
        return result;
    }

    // Both directions use the branch on the 新桥 side. The two legal
    // alternatives stay available for an explicit edit.
    internal ReachabilityLeg XinqiaoRoute()
    {
        if(!Routes.ContainsKey("沪昆线") || !Routes.ContainsKey("金山线"))return null;
        string line=From=="春申" && To=="新桥" ? Exit : From=="新桥" && To=="春申" ? Entry : null;
        return line=="沪昆线" || line=="金山线" ? Routes[line] : null;
    }
}

// A section belongs to one dated train even when many trains share its drawn corridor.
internal sealed class ReachabilitySection
{
    internal readonly string Key, From, To, Train, CorridorKey;
    internal readonly int Index, Minutes;

    internal ReachabilitySection(string serviceKey, int index, string from, string to, string train, int minutes, string corridorKey)
        : this(serviceKey,index,from,to,train,minutes,corridorKey,index) {}

    internal ReachabilitySection(string serviceKey, int index, string from, string to, string train, int minutes, string corridorKey, int sourceIndex)
    {
        Index = index;
        Key = serviceKey + "/" + sourceIndex.ToString(CultureInfo.InvariantCulture) + "/" + from + "/" + to;
        From = from;
        To = to;
        Train = train;
        Minutes = minutes;
        CorridorKey = corridorKey;
    }
}

internal sealed class ReachabilityService
{
    internal readonly string Key, Train, Origin, Destination, OriginDeparture;
    internal readonly DateTime OriginDate;
    internal readonly int LastDay;
    internal readonly string[] Stops;
    internal readonly ReachabilitySection[] Sections;
    internal readonly bool ExcludeJingjin;

    internal ReachabilityService(string key, string train, DateTime originDate, string origin, string destination, string originDeparture,
        string[] stops, ReachabilitySection[] sections,bool? excludeJingjin=null,int lastDay=0)
    {
        Key = key;
        Train = train;
        OriginDate = originDate;
        LastDay = lastDay;
        Origin = origin;
        Destination = destination;
        OriginDeparture = originDeparture;
        Stops = stops;
        Sections = sections;
        ExcludeJingjin=excludeJingjin ?? !Jingjin.Local(origin,destination,stops);
    }
}

internal sealed class ReachabilityInterval
{
    internal readonly ReachabilityService Service;
    // Both endpoints are inclusive passenger-call indices, always in timetable order.
    internal readonly int First, Last;
    internal ReachabilitySection[] Sections { get { return Service.Sections.Skip(First).Take(Last - First).ToArray(); } }

    internal ReachabilityInterval(ReachabilityService service, int first, int last)
    {
        Service = service;
        First = first;
        Last = last;
    }
}

// A station-board observation without a verified full timetable. Manual paths
// have a separate key space from the adjacent sections of verified services.
internal sealed class MissingService
{
    internal readonly string Key, Train, Origin, Destination;
    internal readonly DateTime Day;
    internal readonly RailRow[] Calls;
    internal readonly bool Unchecked;


    private MissingService(string key, DateTime day, RailRow[] calls, bool uncheckedVisits)
    {
        Key = key;
        Day = day;
        Calls = calls;
        Unchecked = uncheckedVisits;
        Train = String.Join("/", calls.Select(r => r.Train).Distinct(StringComparer.Ordinal));
        Origin = calls[0].Origin;
        Destination = calls[0].Destination;
    }

    internal string SectionKey(string from, string to)
    {
        return Key + "/" + Uri.EscapeDataString(from) + "/" + Uri.EscapeDataString(to);
    }

    internal bool Owns(string key) { return key != null && key.StartsWith(Key + "/", StringComparison.Ordinal); }

    internal MissingService WithEndpoints(MapEndpoints ends)
    {
        if(ends==null)return this;
        var calls=Calls.Select(c=>{var copy=c.Copy();copy.Origin=ends.From;copy.Destination=ends.To;return copy;}).ToArray();
        return new MissingService(Key,Day,calls,Unchecked);
    }

    // Missing-timetable runs can have several independently entered sections.
    // Only reject a join if all declared approaches at this endpoint conflict.
    internal static string AdditionJoinConflict(ReachabilityLeg leg,IEnumerable<ReachabilityLeg> others)
    {
        if(JinqinConnection.Conflict(leg) || ((JinqinConnection.IsNode(leg.From) || JinqinConnection.IsNode(leg.To)) &&
            JinqinConnection.AdditionConflict(new List<ReachabilityLeg>{leg},others.Where(p=>p.Lines.Length>0).ToArray(),true)))
            return JinqinConnection.Message;
        var incoming=others.Where(p=>p.To==leg.From && p.Lines.Length>0).ToArray();
        if(incoming.Length>0 && incoming.All(p=>ReachabilityLeg.JoinConflict(p,leg)!=null))
            return ReachabilityLeg.JoinConflict(incoming[0],leg);
        var outgoing=others.Where(p=>p.From==leg.To && p.Lines.Length>0).ToArray();
        if(outgoing.Length>0 && outgoing.All(p=>ReachabilityLeg.JoinConflict(leg,p)!=null))
            return ReachabilityLeg.JoinConflict(leg,outgoing[0]);
        return null;
    }

    internal bool OffersFull
    {
        get { return !String.IsNullOrWhiteSpace(Origin) && !String.IsNullOrWhiteSpace(Destination) &&
            Origin!=Destination && Calls.Any(c=>!String.IsNullOrWhiteSpace(c.Station) && c.Station!=Origin && c.Station!=Destination); }
    }

    internal bool IsFull(string from,string to)
    { return OffersFull && from==Origin && to==Destination; }

    // Remove earlier pieces in the same draft as the replacement. No changes
    // to other dates, trains or the displayed drawing until the user applies.
    internal void ReplaceParts(IDictionary<string,ReachabilityLeg> existing,IDictionary<string,ReachabilityLeg> edits)
    {
        if(!OffersFull)return;
        var key=SectionKey(Origin,Destination);
        ReachabilityLeg full;
        if(!edits.TryGetValue(key,out full) || full==null)return;
        foreach(string old in existing.Keys.Where(k=>Owns(k) && k!=key))edits[old]=null;
    }

    // The full journey is an editing shortcut, never an extra edge in the
    // directed graph used to infer call order and check coverage.
    internal IEnumerable<Tuple<string,string>> SupplementIntervals()
    {
        if(OffersFull)yield return Tuple.Create(Origin,Destination);
        foreach(var pair in KnownIntervals())
            if(!IsFull(pair.Item1,pair.Item2))yield return pair;
    }

    private bool TimedCalls
    { get {return Calls.All(c=>!String.IsNullOrEmpty(c.Arrival) || !String.IsNullOrEmpty(c.Departure));} }

    internal Tuple<string,string>[] KnownIntervals()
    {
        IEnumerable<Tuple<string,string>> pairs;
        if (TimedCalls)
        {
            var stops=new[]{Origin}.Concat(Calls.Select(c=>c.Station)).Concat(new[]{Destination}).ToArray();
            pairs=stops.Zip(stops.Skip(1),Tuple.Create);
        }
        else pairs=Calls.SelectMany(c=>new[]{Tuple.Create(Origin,c.Station),Tuple.Create(c.Station,Destination)});
        return pairs.Where(p=>!String.IsNullOrWhiteSpace(p.Item1) && !String.IsNullOrWhiteSpace(p.Item2) &&
            p.Item1!=p.Item2).Distinct().ToArray();
    }

    internal HashSet<string> Downstream(string station)
    {
        var next=KnownIntervals().ToLookup(p=>p.Item1,p=>p.Item2,StringComparer.Ordinal);
        var found=new HashSet<string>(StringComparer.Ordinal);
        var queue=new Queue<string>();
        queue.Enqueue(station);
        while(queue.Count>0)
            foreach(var name in next[queue.Dequeue()])
                if(found.Add(name))queue.Enqueue(name);
        return found;
    }

    internal string[] RequiredVia(string from,string to)
    {
        var after=Downstream(from);
        return Calls.Select(c=>c.Station).Where(s=>!String.IsNullOrWhiteSpace(s) && s!=from && s!=to)
            .Distinct(StringComparer.Ordinal).Where(s=>IsFull(from,to) || (after.Contains(s) && Downstream(s).Contains(to))).ToArray();
    }

    // A passing point may occur more than once, particularly after a reversal.
    // Without reliable times keep membership mandatory but do not assume an order.
    internal string MissedCall(ReachabilityLeg path)
    {
        var required=RequiredVia(path.From,path.To);
        if(!TimedCalls)return required.FirstOrDefault(name=>!path.Via.Contains(name));
        int next=0;
        foreach(string station in path.Via)
            if(next<required.Length && station==required[next])next++;
        return next<required.Length ? required[next] : null;
    }

    // Test coverage against the selected railway nodes, independently of the
    // tracks the basemap can draw. Split additions may form one directed route.
    internal Tuple<string,string>[] UncoveredIntervals(IEnumerable<ReachabilityLeg> added)
    {
        var outgoing=added.SelectMany(leg=>leg.Via.Zip(leg.Via.Skip(1),Tuple.Create)).ToLookup(p=>p.Item1,p=>p.Item2);
        return KnownIntervals().Where(p=>{
            var queue=new Queue<string>();
            var seen=new HashSet<string>(StringComparer.Ordinal) {p.Item1};
            queue.Enqueue(p.Item1);
            while(queue.Count>0)
                foreach(string next in outgoing[queue.Dequeue()])
                {
                    if(next==p.Item2)return false;
                    if(seen.Add(next))queue.Enqueue(next);
                }
            return true;
        }).ToArray();
    }

    internal bool NeedsRoute(IEnumerable<ReachabilityLeg> added)
    {
        return !added.Any() || UncoveredIntervals(added).Length>0;
    }

    internal static MissingService[] FromVisits(IEnumerable<RailRow> visits, DateTime day, ISet<RailRow> completed = null)
    {
        var records = visits.Select(v => {
            var row = v.Copy();
            row.Station = StationCatalog.PublishedName(row.Station);
            row.Origin = StationCatalog.PublishedName(row.Origin);
            row.Destination = StationCatalog.PublishedName(row.Destination);
            DateTime? originDay = row.OriginDate;
            if (!originDay.HasValue && row.Origin == row.Station && !String.IsNullOrEmpty(row.Departure))
                originDay = day;
            // The same internal number can be in service on consecutive origin
            // dates. Never group two stops solely by the local station-board date.
            string[] identity = !String.IsNullOrEmpty(row.TrainNo) && originDay.HasValue
                ? new[] { "run", row.TrainNo, originDay.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture), row.Origin, row.Destination }
                : new[] { "visit", row.TrainNo, row.Train, row.Station, row.Arrival, row.Departure, row.Origin, row.Destination,
                    originDay.HasValue ? originDay.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : "" };
            string key = "missing/" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "/" +
                String.Join("|", identity.Select(s => Uri.EscapeDataString(s ?? "")));
            return new { Key = key, Call = row, Unchecked = completed != null && !completed.Contains(v) };
        });
        return records.GroupBy(r => r.Key, StringComparer.Ordinal).Select(g => new MissingService(g.Key, day,
            g.Select(r => r.Call).OrderBy(r => String.IsNullOrEmpty(r.Departure) ? r.Arrival : r.Departure, StringComparer.Ordinal)
                .ThenBy(r => r.Station, StringComparer.Ordinal).ToArray(), g.All(r => r.Unchecked)))
            .OrderBy(s => s.Unchecked).ToArray();
    }
}

internal sealed class ReachabilityMap
{
    internal string Station, CurrentTrain, CurrentStation;
    internal string[] Stations = new string[0], BoardFailures = new string[0];
    internal string[] RevisedClocks = new string[0];
    internal TrainMapTrip[] Trips = new TrainMapTrip[0];
    internal bool IsTrainMap { get { return Trips.Length!=0; } }
    internal string[] OriginStations { get { return Stations.Length == 0 && !IsTrainMap ? new[] { Station } : Stations; } }
    internal DateTime Day;
    internal SmartRailGraph RouteGraph;
    internal int Checked, Total, Matched, DistinctServices, Unmapped;
    internal bool Stopped;
    internal string[] Stops = new string[0];
    internal ReachabilityEdge[] Edges = new ReachabilityEdge[0];
    internal ReachabilityLeg[] Legs = new ReachabilityLeg[0];
    internal ReachabilityService[] Services = new ReachabilityService[0];
    internal MissingService[] MissingServices = new MissingService[0];
    internal MapRun[] Runs = new MapRun[0];
    internal Dictionary<string,JinghaFares.Plan> FarePlans;
    internal int CorrectedServices;
    internal Dictionary<string,string[]> TrainsByStop = new Dictionary<string,string[]>(StringComparer.Ordinal);
    internal Dictionary<string,string[]> InboundTrainsByStop = new Dictionary<string,string[]>(StringComparer.Ordinal);
    internal Dictionary<string,Dictionary<string,string[]>> OutboundByOrigin = new Dictionary<string,Dictionary<string,string[]>>(StringComparer.Ordinal);
    internal Dictionary<string,Dictionary<string,string[]>> InboundByOrigin = new Dictionary<string,Dictionary<string,string[]>>(StringComparer.Ordinal);

    internal ReachabilityInterval[] FindIntervals(string from, string to)
    {
        from = StationCatalog.PublishedName(from);
        to = StationCatalog.PublishedName(to);
        var matches = new List<ReachabilityInterval>();
        if (from.Length == 0 || to.Length == 0) return matches.ToArray();
        foreach (var service in Services)
        {
            for (int first = 0; first < service.Stops.Length - 1; first++)
            {
                string start = service.Stops[first];
                if (start != from && start != to) continue;
                string end = start == from ? to : from;
                for (int last = first + 1; last < service.Stops.Length; last++)
                    if (service.Stops[last] == end) matches.Add(new ReachabilityInterval(service, first, last));
            }
        }
        return matches.ToArray();
    }

    internal KeyValuePair<string,string[]>[] EvidenceFor(string stop, bool inbound)
    {
        var result = new List<KeyValuePair<string,string[]>>();
        var byOrigin = inbound ? InboundByOrigin : OutboundByOrigin;
        var origins = OriginStations;
        foreach (string origin in origins)
        {
            Dictionary<string,string[]> index;
            if (origins.Length == 1) index = inbound ? InboundTrainsByStop : TrainsByStop;
            else if (!byOrigin.TryGetValue(origin, out index)) continue;
            string[] trains;
            if (index.TryGetValue(stop, out trains)) result.Add(new KeyValuePair<string,string[]>(origin, trains));
        }
        return result.ToArray();
    }

    // Published arrays and dictionaries are never changed after publication.
    internal ReachabilityMap Copy() { return (ReachabilityMap)MemberwiseClone(); }
}

internal static partial class ReachabilityData
{
    internal static Task<ReachabilityMap> BuildMergedAsync(string[] stations, DateTime day,
        CancellationToken token, IProgress<ReachabilityMap> progress)
    {
        PublicPeriod.Require(day);
        var names = stations.Select(StationCatalog.PublishedName).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0) throw new ArgumentException("请至少选择一个车站。");
        return Task.Run(() => BuildFromSession(names, day.Date, token, progress));
    }

    private static List<RailRow> UniqueVisits(List<RailRow> board, string station)
    {
        return board.Where(r => r != null && StationCatalog.PublishedName(r.Station) == station && !string.IsNullOrEmpty(r.Train))
            .GroupBy(r => new { r.TrainNo, r.Train, r.Arrival, r.Departure, r.Origin, r.Destination, r.OriginDate })
            .Select(g => g.First()).ToList();
    }

    // Use only local timetables and a snapshot of manually viewed details.
    // A missing timetable is a manual review item, never a request to fetch it.
    private static ReachabilityMap BuildFromSession(string[] names, DateTime day,
        CancellationToken token, IProgress<ReachabilityMap> progress)
    {
        var graph = SettlementDataStore.Default.GraphFor(null);
        var map = new ReachabilityMap { Station = names[0], Stations = names, Day = day.Date, CurrentTrain = "", CurrentStation = "", RouteGraph = graph };
        var builder = new RouteBuilder(graph, names);
        var visits = new List<RailRow>();
        var unmatched = new List<RailRow>();
        var completed = new HashSet<RailRow>();
        var originals = new Dictionary<string,MapRun>(StringComparer.Ordinal);
        var inputs = new List<MapRun>();
        var tables = new PublicSession.MapTables(names,day);
        foreach (string name in names)
        {
            var board = tables.Board(name);
            var matching = board == null ? null : UniqueVisits(board, name);
            if (matching == null || matching.Count == 0)
                throw new ArgumentException("公开时刻表中没有 " + name + " " + day.ToString("yyyy-MM-dd") + " 的停站记录，请重新选择或更新时刻表。");
            visits.AddRange(matching);
        }
        map.Total = visits.Count;
        try
        {
            foreach (RailRow visit in visits)
            {
                token.ThrowIfCancellationRequested();
                var next = map.Copy();
                next.CurrentTrain = visit.Train;
                next.CurrentStation = StationCatalog.PublishedName(visit.Station);
                var timetable = tables.Route(visit);
                if (progress != null && (timetable != null || next.Checked % 25 == 0)) progress.Report(next.Copy());
                token.ThrowIfCancellationRequested();
                int at = timetable == null || timetable.Count < 2 || !timetable[0].OriginDate.HasValue ? -1 :
                    TrainLookup.FindMapVisitOrRevision(visit, timetable, day);
                if (at >= 0)
                {
                    NoteRevision(next, visit, timetable[at]);
                    string key = TableKey(timetable,at);
                    bool newRun = !originals.ContainsKey(key);
                    var calls = timetable.Select(MapStation).ToList();
                    if(newRun)
                    {
                        var run = new MapRun(key,calls);
                        inputs.Add(run);
                        originals.Add(key,run);
                    }
                    var localNumber=String.IsNullOrEmpty(calls[at].Train) ? visit.Train : calls[at].Train;
                    originals[key].AddVisit(next.CurrentStation,localNumber,at);
                    // Finish one train before publishing a stopped snapshot.
                    builder.AddService(next, calls, at, next.CurrentStation, localNumber, newRun ? key : null, CancellationToken.None);
                    next.DistinctServices = inputs.Count;
                    next.Matched++;
                }
                else unmatched.Add(visit);
                next.Checked++;
                completed.Add(visit);
                next.CurrentTrain = next.CurrentStation = "";
                map = next;
            }
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested) throw;
            map = map.Copy();
            map.Stopped = true;
            unmatched.AddRange(visits.Where(visit => !completed.Contains(visit)));
        }
        if (unmatched.Count > 0)
        {
            map = map.Copy();
            map.MissingServices = MissingService.FromVisits(unmatched, day.Date, completed);
        }
        map = map.Copy();
        map.Runs = inputs.ToArray();
        if (progress != null) progress.Report(map);
        return map;
    }

    private static string TableKey(List<RailRow> timetable,int at)
    {
        string trainId=timetable[at].TrainNo;
        string runId=!string.IsNullOrEmpty(trainId) ? trainId : String.Join("\n", timetable.Select(r =>
            r.Station + "\t" + r.Train + "\t" + r.ArrivalDay + "/" + r.Arrival + "\t" + r.DepartureDay + "/" + r.Departure));
        return ServiceKey(timetable[0].OriginDate.Value.Date,trainId,runId);
    }

    private static string ServiceKey(DateTime day, string trainId, string runId)
    {
        string prefix = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(trainId)) return prefix + "/train/" + trainId;
        using (var sha = SHA256.Create())
            return prefix + "/table/" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(runId))).Replace("-", "");
    }

    private static RailRow MapStation(RailRow row)
    {
        string name = StationCatalog.PublishedName(row.Station);
        if (row.Station == name) return row;
        var copy = row.Copy();
        copy.Station = name;
        return copy;
    }

    private static void NoteRevision(ReachabilityMap map, RailRow visit, RailRow stop)
    {
        // The visible station board has no day suffix. Clock discrepancies are
        // informational and must not disqualify an otherwise unambiguous visit.
        if ((visit.Arrival ?? "").Split(' ')[0] != (stop.Arrival ?? "").Split(' ')[0] ||
            (visit.Departure ?? "").Split(' ')[0] != (stop.Departure ?? "").Split(' ')[0])
            map.RevisedClocks = map.RevisedClocks.Concat(new[]{visit.Train+"（"+visit.Station+"）"}).ToArray();
    }

    internal static bool IsMapCall(RailRow stop)
    {
        return stop.ManualMapEndpoint || !string.IsNullOrEmpty(stop.Arrival) || !string.IsNullOrEmpty(stop.Departure);
    }

    private sealed class RouteSegment
    {
        internal ReachabilityEdge[] Edges;
        internal string[] Nodes;
        internal int[] Tracks;
        internal ReachabilityLeg Leg;
        internal ReachabilityLeg DisplayPath;
        internal string UnverifiedReason;
        internal string PathKey;
        internal int FirstLine, LastLine, Km;
        internal RouteSegment[] Alternatives;
        internal RouteSegment Copy() { return (RouteSegment)MemberwiseClone(); }
    }

    private sealed class RouteBuilder
    {
        private readonly SmartRailGraph graph;
        private readonly HashSet<string> origins;
        // Keep evidence for a specific boarding/alighting station separate from the union.
        // The published snapshots share unchanged entries with their predecessor.
        private sealed class OriginEvidence
        {
            internal readonly Dictionary<string,SortedSet<string>> Outbound = new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
            internal readonly Dictionary<string,SortedSet<string>> Inbound = new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
        }
        private readonly Dictionary<string,OriginEvidence> byOrigin = new Dictionary<string,OriginEvidence>(StringComparer.Ordinal);
        private readonly Dictionary<string,string> codes;
        private readonly Dictionary<Tuple<string,string,char,int,string,string,int>,RouteSegment> pathCache =
            new Dictionary<Tuple<string,string,char,int,string,string,int>,RouteSegment>();
        private bool excludeJingjin;
        private TrunkBan ban;
        private readonly Dictionary<Tuple<string,string,string>,ReachabilityEdge> edges =
            new Dictionary<Tuple<string,string,string>,ReachabilityEdge>();
        private readonly Dictionary<string,SortedSet<string>> outbound = new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string,SortedSet<string>> inbound = new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<Tuple<string,string,string>,ReachabilityLeg> legs =
            new Dictionary<Tuple<string,string,string>,ReachabilityLeg>();
        private readonly HashSet<Tuple<string,string>> gaps = new HashSet<Tuple<string,string>>();
        private readonly HashSet<Tuple<string,string>> mappedPairs = new HashSet<Tuple<string,string>>();
        // A passenger call establishes a geographic anchor only for this exact
        // passage through the station. A different approach or branch has a different key.
        private readonly HashSet<Tuple<string,string,string>> verifiedPassages =
            new HashSet<Tuple<string,string,string>>();

        internal RouteBuilder(SmartRailGraph graph, string[] origins)
        {
            this.graph = graph;
            this.origins = new HashSet<string>(origins, StringComparer.Ordinal);
            if (origins.Length > 1)
                foreach (string origin in origins) byOrigin.Add(origin, new OriginEvidence());
            codes=graph.NodeCodes;
        }

        private string NodeName(string code)
        {
            return graph.NodeName(code);
        }

        private RouteSegment Path(string from, string to, string train, int incoming)
        { return SearchSection(from,to,train,incoming,null); }

        // Only consecutive timetable calls qualify. The two shorter itineraries
        // via 邵阳 tie at 邵东; keep them available for an explicit map edit.
        private RouteSegment PreferLoudiHuaihua(RouteSegment piece, int incoming, ReachabilityEdge arriving,
            string onward, string train, int minutes)
        {
            if(piece==null || piece.Leg==null)return piece;
            var leg=piece.Leg;
            bool adjacent=(leg.From=="娄底" && leg.To=="怀化") || (leg.From=="怀化" && leg.To=="娄底");
            // Also cover a longer non-stop run across this same corridor.
            // Removing the high-speed shortcut can otherwise leave two equal
            // detours via 邵东/邵阳 ahead of the conventional through line.
            if(!adjacent && ((ban&TrunkBan.Hukun)==0 || !leg.Via.Contains("娄底") ||
                !leg.Via.Contains("怀化")))return piece;
            if(!leg.Ambiguous && leg.Lines.All(l=>l=="沪昆线"))return piece;
            string before=null;
            if(arriving!=null)codes.TryGetValue(arriving.From,out before);
            int[] tracks;
            var nodes=graph.FindSegment(codes[leg.From],codes[leg.To],out tracks,null,train,null,
                incoming,"沪昆线",onward,before,ban);
            var direct=MakeSegment(leg.From,leg.To,nodes,tracks);
            if(direct==null || direct.Leg.TrackConflict()!=null ||
                (!adjacent && (!direct.Leg.Via.Contains("娄底") || !direct.Leg.Via.Contains("怀化"))) ||
                (graph.HasMileage && minutes>=0 && !GapRoutes.FitsTime(direct.Km,minutes)))return piece;
            direct.Leg.EqualPaths=leg.EqualPaths ?? new[]{leg};
            direct.Leg.EqualPathsComplete=leg.EqualPathsComplete;
            return direct;
        }

        // Do not switch a conventional through train at 南京 just to save a
        // few mileage kilometres. A call on a dedicated line stops the lookahead.
        // This is a preference for a compatible automatic route, not a ban on D trains.
        private RouteSegment PreferSongjiangApproach(RouteSegment piece,List<RailRow> stops,int at,
            int incoming, string train,int minutes)
        {
            if(piece==null || piece.Leg==null || !graph.HasMileage || minutes<0)return piece;
            string from=piece.Leg.From,to=piece.Leg.To,line=null;
            if(from=="南京" && incoming>=0 && graph.Names[incoming]=="京沪线" &&
               ParallelSection.ShanghaiNanjing(graph.Names[piece.FirstLine]))
            {
                var corridor=ParallelSection.At("苏州");
                var following=stops.Skip(at).Where(IsMapCall).Select(r=>r.Station)
                    .SkipWhile(corridor.IsShared).Take(2).ToArray();
                if(following.Length==2 && following[0]=="上海松江" &&
                    (following[1]=="嘉善" || following[1]=="嘉兴" || following[1]=="海宁"))
                    line="京沪线";
            }
            // Look past the shared calls on either side of 杭州南. Choosing
            // the high-speed yard one call earlier can block the through
            // conventional alignment before the train reaches 松江.
            if(graph.Names[piece.FirstLine]=="沪昆高速线" &&
               (incoming<0 || graph.Names[incoming]=="沪昆线") &&
               SongjiangCorridor(from) && SongjiangCorridor(to))
            {
                if(ViaXinqiao(stops.Take(at).Reverse()) || ViaXinqiao(stops.Skip(at)))line="沪昆线";
            }
            if(line==null || piece.Leg.Lines.All(l=>l==line))return piece;
            int[] tracks;
            var nodes=graph.FindSegment(codes[from],codes[to],out tracks,null,train,null,incoming,line,null,ban:ban);
            var direct=MakeSegment(from,to,nodes,tracks);
            // Only prefer the conventional line for a plausible running time
            // (at most 180 km/h on average). Other candidates stay selectable.
            if(line=="沪昆线" && direct!=null && direct.Km>3*minutes)return piece;
            return direct!=null && GapRoutes.FitsTime(direct.Km,minutes) && direct.Leg.TrackConflict()==null
                ? direct : piece;
        }

        private static bool SongjiangCorridor(string station)
        {
            return station=="义乌" || station=="诸暨" || station=="杭州南" || station=="杭州东" || station=="上海松江";
        }

        private static bool ViaXinqiao(IEnumerable<RailRow> stops)
        {
            bool songjiang=false;
            foreach(var stop in stops.Where(IsMapCall))
            {
                if(songjiang)return stop.Station=="苏州" || stop.Station=="昆山";
                if(!SongjiangCorridor(stop.Station))return false;
                songjiang=stop.Station=="上海松江";
            }
            return false;
        }

        // A later exclusive call (e.g. 惠山) fixes the approach to every
        // preceding shared call in this corridor. Do not send the train back
        // to a boundary to undo a locally cheaper choice of line.
        private string OnwardLine(List<RailRow> stops,int at,string train,string from)
        {
            // Both yards can reach either eastern line via 莱西东所. An exit
            // planned from 莱西 alone would force an early switch via 郎家庄.
            // Similarly, 德清—安吉 alone prefers 合杭, but a train from
            // 杭州东 stays on 宁杭 through 德清 and changes at 湖州.
            // Let ThroughCalls plan across these stops in both directions.
            if(stops[at].Station=="莱西" || stops[at].Station=="德清")return null;
            // Look beyond the Guangzhou North stop before committing to a yard.
            // A conventional arrival would otherwise force even a high-speed
            // departure onto 京广线 as far as 衡阳北. Do not infer this at a terminus.
            bool guangzhou=stops[at].Station=="广州北" &&
                (from=="广州" || from=="广州白云" || from=="广州东");
            if(guangzhou || ParallelSection.SharedYardsLocked(stops[at].Station))
            {
                // An incoming section can be ambiguous even when every feasible
                // departure uses the same yard. Never guess a yard at a terminus.
                for(int j=at+1;j<stops.Count;j++)
                {
                    if(!IsMapCall(stops[j]) || stops[j].Station==stops[at].Station)continue;
                    var exit=Path(stops[at].Station,stops[j].Station,train,-1);
                    // Retain the existing 新桥 approach when another shared
                    // call (e.g. 杭州南) is reachable on either 沪昆 alignment.
                    if(stops[at].Station=="上海松江")
                    {
                        int start=Minute(stops[at],true),end=Minute(stops[j],false);
                        exit=PreferSongjiangApproach(exit,stops,j,-1,train,
                            start>=0 && end>=start ? end-start : -1);
                    }
                    if(exit==null || exit.Leg==null || (exit.Leg.Ambiguous &&
                        (exit.Alternatives==null || exit.Alternatives.Any(p=>p.FirstLine!=exit.FirstLine))))return null;
                    if(guangzhou && ParallelSection.LineFamily(exit.Edges[0].Line)!="京广高速线")return null;
                    return exit.Edges[0].Line;
                }
                return null;
            }
            var section=ParallelSection.At(stops[at].Station);
            if(section==null || !section.IsShared(stops[at].Station))return null;
            for(int j=at+1;j<stops.Count;j++)
            {
                if(!IsMapCall(stops[j]) || section.IsShared(stops[j].Station))continue;
                string hint=section.ExclusiveLine(stops[j].Station);
                // A shorter route to 上饶 can bypass the advertised 黄山北
                // stop altogether. Infer the departure from the actual call.
                // Going south via 婺源 requires the 合福 yard already at 歙县北.
                if(hint==null && (stops[at].Station=="黄山北" || stops[at].Station=="歙县北"))
                {
                    var exit=Path(stops[at].Station,stops[j].Station,train,-1);
                    if(exit!=null && exit.Leg!=null && !exit.Leg.Ambiguous &&
                       exit.Edges.Any(e=>e.From=="黄山北" && e.To=="婺源" &&
                           ParallelSection.LineFamily(e.Line)=="合福高速线"))
                        return exit.Edges[0].Line;
                }
                if(hint==null || (section!=ParallelSection.Wujiu && section!=ParallelSection.Weinan &&
                    section!=ParallelSection.Jiaoji))return hint;
                // Resolve the family to a real mileage row at the shared call.
                // Keep exact line matching for user-specified constraints.
                string code;
                if(!codes.TryGetValue(stops[at].Station,out code))return null;
                return graph.Positions[code].Select(p=>graph.Names[p.Line])
                    .FirstOrDefault(name=>ParallelSection.LineFamily(name)==hint);
            }
            return null;
        }

        // Both approaches can pass 广州白云 and 江村西所. Match the actual
        // lines, and check the edge beyond 广州北 in either direction.
        private RouteSegment ViaGuangzhouBaiyun(RouteSegment piece,int incoming,string onward,string train,int minutes)
        {
            if(piece==null || piece.Leg==null || !graph.HasMileage)return piece;
            var leg=piece.Leg;
            int north=Array.IndexOf(leg.Via,"广州北");
            if(north<0)return piece;
            int city=Array.IndexOf(leg.Via,"广州");
            bool split=city<0;
            if(split)
            {
                if(leg.From!="广州白云" && leg.To!="广州白云")return piece;
                city=Array.IndexOf(leg.Via,"广州白云");
            }
            int step=city<north ? 1 : -1;
            string outside=step>0 ? (north<leg.Lines.Length ? leg.Lines[north] : onward) :
                (north>0 ? leg.Lines[north-1] : incoming>=0 ? graph.Names[incoming] : null);
            if(ParallelSection.LineFamily(outside)!="京广高速线")return piece;

            int start=Math.Min(city,north),end=Math.Max(city,north);
            // Do not settle an unrelated tie outside the approach.
            if(leg.Ambiguous && (start!=0 || end!=leg.Lines.Length))return piece;
            string baiyun,junction;
            if(!codes.TryGetValue("广州白云",out baiyun) || !codes.TryGetValue("江村西所",out junction))return piece;
            int link=graph.Names.IndexOf("花广联络线"),main=graph.Names.IndexOf("京广线");
            if(link<0 || main<0)return piece;
            var via=split ? new[]{junction} : new[]{baiyun,junction};
            var lines=split ? new[]{link,link} : new[]{main,link,link};
            if(step<0){Array.Reverse(via);Array.Reverse(lines);}
            if(!leg.Ambiguous && piece.Tracks.Skip(start).Take(end-start).SequenceEqual(lines) &&
                piece.Nodes.Skip(start+1).Take(end-start-1).SequenceEqual(via))return piece;
            var nodes=piece.Nodes.Take(start+1).Concat(via).Concat(piece.Nodes.Skip(end)).ToArray();
            var tracks=piece.Tracks.Take(start).Concat(lines).Concat(piece.Tracks.Skip(end)).ToArray();
            for(int i=start;i<=start+lines.Length && i<tracks.Length;i++)
            {
                int before=i==0 ? incoming : tracks[i-1];
                if(before>=0 && before!=tracks[i] && !graph.CanChangeLine(nodes[i],before,tracks[i]))return piece;
            }
            var result=MakeSegment(leg.From,leg.To,nodes,tracks);
            if(result==null || result.Leg.TrackConflict()!=null || result.Leg.ForbiddenFor(ParallelSection.RequiresJinghu(train),ban) ||
                (minutes>=0 && !GapRoutes.FitsTime(result.Km,minutes)))return piece;
            return result;
        }

        // A stop in the middle of parallel lines must not reset the choice
        // of yard. Plan through the shared calls to the next independent
        // stop, then cut the path back into the original timetable sections.
        // Only accept an unambiguous through path visiting every call in
        // order. If a call is bypassed, retain the ordinary per-call search.
        private Queue<RouteSegment> ThroughCalls(List<RailRow> stops,int at,RailRow previous,
            string train,int incoming,string approach,string onward)
        {
            string station=stops[at].Station;
            bool oneStop=station=="水家湖" || ParallelSection.SharedYardsLocked(station);
            bool jinqin=JinqinConnection.IsNode(station) && !ParallelSection.RequiresJinghu(train);
            if(!jinqin && !oneStop && !ParallelSection.Directional(station) && station!="歙县北")return null;
            var calls=new List<RailRow>{previous,stops[at]};
            for(int j=at+1;j<stops.Count;j++)
            {
                var call=stops[j];
                if(!IsMapCall(call) || call.Station==calls.Last().Station)continue;
                calls.Add(call);
                if(jinqin ? !JinqinConnection.IsNode(call.Station) :
                    oneStop || (!ParallelSection.Directional(call.Station) && call.Station!="歙县北"))break;
            }
            if(calls.Count<3 || calls.Select(r=>r.Station).Distinct().Count()!=calls.Count)return null;
            var route=SearchSection(previous.Station,calls.Last().Station,train,incoming,approach);
            if(route==null || route.Leg==null || route.Leg.Ambiguous || route.Leg.TrackConflict()!=null)return null;
            if(jinqin && !route.Leg.Lines.Any(l=>ParallelSection.LineFamily(l)=="津秦高速线"))return null;
            var pieces=new Queue<RouteSegment>();
            int begin=0;
            for(int j=1;j<calls.Count;j++)
            {
                var a=calls[j-1]; var b=calls[j];
                int end=Array.IndexOf(route.Leg.Via,b.Station,begin+1);
                if(end<0)return null;
                if(j==1 && ParallelSection.SharedYardsLocked(station) && onward!=null &&
                    ParallelSection.Forbids(station,route.Leg.Lines[end-1],onward))return null;
                var nodes=route.Nodes.Skip(begin).Take(end-begin+1).ToArray();
                var tracks=route.Tracks.Skip(begin).Take(end-begin).ToArray();
                var piece=MakeSegment(a.Station,b.Station,nodes,tracks);
                int startTime=Minute(a,true),endTime=Minute(b,false);
                if(piece==null || piece.Leg.ForbiddenFor(ParallelSection.RequiresJinghu(a.Train),ban) ||
                   (graph.HasMileage && startTime>=0 && endTime>=startTime &&
                    !GapRoutes.FitsTime(piece.Km,endTime-startTime)))return null;
                pieces.Enqueue(piece);
                begin=end;
            }
            return pieces;
        }

        // A train-class preference can make the 16 km via 杜科 look cheaper
        // than staying on the same line. Only reconsider a bypass between
        // the two alignments, never a call at 杜科 or a train heading to 桓台.
        private bool JiaojiBypass(RouteSegment path,int incoming,string onward)
        {
            var leg=path.Leg;
            int i=Array.IndexOf(leg.Via,"杜科");
            if(i<=0 || i>=leg.Lines.Length ||
                !((leg.Via[i-1]=="淄博" && leg.Via[i+1]=="金岭镇") ||
                  (leg.Via[i-1]=="金岭镇" && leg.Via[i+1]=="淄博")))return false;
            string left=i>1 ? leg.Lines[i-2] : incoming<0 ? null : graph.Names[incoming];
            string right=i+1<leg.Lines.Length ? leg.Lines[i+1] : onward;
            return ParallelSection.Forbids("淄博",left,right);
        }

        private RouteSegment PreferJiaojiThrough(RouteSegment path,string train,int incoming,string previousCode,string onward)
        {
            if(path.Alternatives!=null)
            {
                var through=path.Alternatives.Where(p=>!JiaojiBypass(p,incoming,onward)).ToArray();
                if(through.Length!=0)return through.Length==1 ? through[0] : path;
            }
            if(!JiaojiBypass(path,incoming,onward))return path;
            int[] tracks;
            var nodes=graph.FindSegment(path.Nodes[0],path.Nodes.Last(),out tracks,new HashSet<string>{codes["杜科"]},
                train,null,incoming,null,onward,previousCode,ban);
            var direct=MakeSegment(path.Leg.From,path.Leg.To,nodes,tracks);
            return direct!=null && direct.Km<=path.Km && direct.Leg.TrackConflict()==null &&
                Jingjin.Fits(direct.Leg,excludeJingjin) ? direct : path;
        }

        private RouteSegment SearchSection(string from,string to,string train,int incoming,string previousCode,string onward=null,
            bool passenger=false,RouteTurnbacks.Exclusions avoidTurns=null)
        {
            string a, b;
            if (!codes.TryGetValue(from, out a) || !codes.TryGetValue(to, out b)) return null;
            var key = Tuple.Create(a, b, char.ToUpperInvariant(train[0]), incoming,previousCode,onward,
                (passenger ? 1 : 0) | (excludeJingjin ? 2 : 0) | ((int)ban<<2));
            RouteSegment result;
            if (avoidTurns==null && pathCache.TryGetValue(key, out result)) return result;
            int[] tracks;
            bool ambiguous,encounteredRestriction;
            string[] nodes=graph.FindMapPathFrom(previousCode,a,b,out tracks,train,incoming,out ambiguous,
                out encounteredRestriction,onward,passenger,excludeJingjin,avoidTurns,ban);
            result = MakeSegment(from, to, nodes, tracks);
            if(avoidTurns==null && !passenger && previousCode==null && onward==null && nodes==null && encounteredRestriction)
            {
                bool unique;
                var reference=graph.FindUnverifiedMapPath(a,b,out tracks,train,incoming,out unique,excludeJingjin,ban);
                var uncheckedRoute=MakeSegment(from,to,reference,tracks);
                string problem=uncheckedRoute==null ? null : uncheckedRoute.Leg.TrackConflict();
                if(problem!=null)result=new RouteSegment { UnverifiedReason=problem,
                    DisplayPath=unique ? uncheckedRoute.Leg : null, PathKey=uncheckedRoute.PathKey };
            }
            if (result != null && result.Leg!=null && ambiguous)
            {
                bool complete;
                var options=graph.EqualMapPathsFrom(previousCode,a,b,train,incoming,out complete,onward,passenger,excludeJingjin,avoidTurns,ban);
                var paths = options.Select(p => MakeSegment(from, to, p.Codes, p.Edges)).ToArray();
                result.Leg.Ambiguous = true;
                result.Leg.EqualPaths = paths.Where(p => p != null).Select(p => p.Leg).ToArray();
                result.Leg.EqualPathsComplete = complete && paths.Length >= 2 && paths.All(p => p != null);
                if (result.Leg.EqualPathsComplete)
                {
                    var comparison=ParallelChoice.Compare(result.Leg.EqualPaths);
                    var selected=comparison==null ? null : comparison.XinqiaoRoute();
                    if(selected!=null && selected.TrackConflict()==null)
                    {
                        var choices=result.Leg.EqualPaths;
                        result=paths.First(p=>p.Leg==selected);
                        result.Leg=new ReachabilityLeg(selected,selected.Anchors) {
                            EqualPaths=choices,EqualPathsComplete=true };
                    }
                    else result.Alternatives = paths;
                }
                result.Leg.ChoiceContext = char.ToUpperInvariant(train[0]) + "/" + incoming;
                if(previousCode!=null)result.PathKey+="\nfrom "+previousCode;
                result.PathKey += "\n" + result.Leg.ChoiceContext;
            }
            if(!passenger && result!=null && result.Leg!=null)
                result=PreferJiaojiThrough(result,train,incoming,previousCode,onward);
            if(avoidTurns==null)pathCache.Add(key, result);
            return result;
        }

        // The mileage optimum can reverse at a junction just to save one
        // change of line. Search again without that specific movement, even
        // when there was no equal-cost alternative. Never join across calls.
        private RouteSegment PreferThrough(RouteSegment original,string train,int incoming,string approach,
            string onward,int minutes,bool passenger,CancellationToken token)
        {
            if(original==null || original.Leg==null || !graph.HasMileage)return original;
            var current=original;
            RouteTurnbacks.Exclusions avoid=null;
            for(int attempt=0;attempt<=4;attempt++)
            {
                if(current==null || current.Leg==null || (current.Leg.Ambiguous && current.Alternatives==null))break;
                bool retry=false,added=false;
                foreach(var option in current.Alternatives ?? new[]{current})
                {
                    token.ThrowIfCancellationRequested();
                    int pivot=RouteTurnbacks.FindFold(option.Leg,RailGeography.Default);
                    if(pivot>0)
                    {
                        if(avoid==null)avoid=new RouteTurnbacks.Exclusions();
                        // Equal-cost paths may share the same turn.
                        added |= avoid.Add(option.Nodes,option.Tracks,pivot);
                        retry=true;
                    }
                    else if(current!=original &&
                        (pivot==RouteTurnbacks.Unknown || option.Leg.TrackConflict()!=null ||
                         !Jingjin.Fits(option.Leg,excludeJingjin) ||
                         MapCorridors.Conflict(graph,train,new[]{option.Leg})!=null ||
                         (minutes>=0 && !GapRoutes.FitsTime(option.Km,minutes)) ||
                         option.Km>original.Km+Math.Max(25,original.Km/4) ||
                         !ReachabilityDrawing.CanDrawThrough(option.Leg,token)))return original;
                }
                if(!retry)
                {
                    if(current==original)return original;
                    // Search results can be shared by other dates and services.
                    var chosen=current.Copy();
                    chosen.Leg=new ReachabilityLeg(current.Leg,current.Leg.Anchors) {
                        FoldedOptions=original.Leg.EqualPaths??new[]{original.Leg} };
                    chosen.PathKey+="\nthrough:"+original.PathKey;
                    return chosen;
                }
                if(!added || attempt==4)break;
                current=SearchSection(original.Leg.From,original.Leg.To,train,incoming,approach,onward,passenger,avoid);
            }
            return original;
        }

        // Restrict only a route that would actually use one of the two
        // conventional alignments. Re-search the graph: node sequences and
        // junctions on the parallel passenger railway are often different.
        private RouteSegment PreferEmuAlignment(RouteSegment original,List<RailRow> stops,int at,
            string train,int minutes,int incoming,string approach,string onward,ReachabilityEdge arriving,
            CancellationToken token)
        {
            if(original==null || original.Leg==null)return original;
            var leg=original.Leg;
            if(!graph.Emu.Conventional(leg) &&
                (leg.EqualPaths==null || !leg.EqualPaths.Any(graph.Emu.Conventional)))return original;
            var changed=SearchSection(leg.From,leg.To,train,incoming,approach,onward,true);
            changed=PreferThrough(changed,train,incoming,approach,onward,minutes,true,token);
            changed=FollowTrain(changed,arriving,train,minutes,stops,at);
            if(changed==null || changed.Leg==null || changed.Leg.TrackConflict()!=null ||
                (graph.HasMileage && ((minutes>=0 && !GapRoutes.FitsTime(changed.Km,minutes)) ||
                    changed.Km>original.Km+Math.Max(25,original.Km/4))))return original;
            if(arriving!=null && StationTrackTurns.Check(arriving.From,leg.From,changed.Edges[0].To,
                arriving.Line,changed.Edges[0].Line)==TrackTurn.NoThrough)return original;
            // A cached result can also be used by a different service.
            var selected=changed.Copy();
            selected.Leg=new ReachabilityLeg(changed.Leg,changed.Leg.Anchors){ManualAlternative=leg};
            selected.PathKey+="\nemu";
            return selected;
        }

        private RouteSegment MakeSegment(string from, string to, string[] nodes, int[] tracks)
        {
            if (nodes == null || tracks == null || tracks.Length != nodes.Length - 1 || tracks.Length == 0) return null;
            tracks=LehuaConnector(nodes,tracks);
            if(ban!=TrunkBan.None)
                for(int j=0;j<tracks.Length;j++)
                    if(TrunkRules.Conflict(ban,graph.Names[tracks[j]],NodeName(nodes[j]),NodeName(nodes[j+1]))!=null)return null;
            var result = new RouteSegment { Nodes=nodes, Tracks=tracks, Edges = new ReachabilityEdge[tracks.Length],
                FirstLine = tracks[0], LastLine = tracks[tracks.Length - 1] };
            for (int i = 0; i < tracks.Length; i++)
            {
                int line = tracks[i];
                result.Edges[i] = new ReachabilityEdge(NodeName(nodes[i]), NodeName(nodes[i+1]), graph.Names[line]);
                if (graph.HasMileage)
                {
                    // Some lines visit a node twice. Only adjacent occurrences represent this edge.
                    int best = int.MaxValue;
                    foreach (var pos in graph.Positions[nodes[i]].Where(p => p.Line == line))
                        foreach (var end in graph.Positions[nodes[i+1]].Where(p => p.Line == line && Math.Abs(p.Index - pos.Index) == 1))
                            best = Math.Min(best, graph.EdgeDistance(line, pos.Index, end.Index));
                    if (best == int.MaxValue) return null;
                    result.Km += best;
                }
            }
            result.Leg = new ReachabilityLeg(from, to, result.Edges) { Km = result.Km };
            result.PathKey = String.Join("\t", nodes) + "\n" + String.Join(",", tracks);
            return result;
        }

        // A stop at 新桥 can split the parallel section from its deciding
        // branch. In isolation the mileage search saves a transfer by staying
        // on the 春申 approach. Recheck just this edge, never the cached path.
        private RouteSegment PreferXinqiaoBranch(RouteSegment piece,List<RailRow> stops,int at,
            int incoming,string train,int minutes)
        {
            if(piece==null || piece.Leg==null || piece.Leg.Ambiguous)return piece;
            var leg=piece.Leg;
            int j=Array.IndexOf(leg.Via,"新桥");
            if(j<0)return piece;
            int edge,branch;
            if(j>0 && leg.Via[j-1]=="春申")
            {
                edge=j-1;
                if(j<piece.Tracks.Length)branch=piece.Tracks[j];
                else
                {
                    var next=stops.Skip(at+1).FirstOrDefault(s=>IsMapCall(s) && s.Station!="新桥");
                    if(next==null)return piece;
                    var exit=Path("新桥",next.Station,train,-1);
                    if(exit==null || exit.Leg==null || (exit.Leg.Ambiguous &&
                        (exit.Alternatives==null || exit.Alternatives.Any(p=>p.FirstLine!=exit.FirstLine))))return piece;
                    int start=Minute(stops[at],true),end=Minute(next,false);
                    if(graph.HasMileage && start>=0 && end>=start && !GapRoutes.FitsTime(exit.Km,end-start))return piece;
                    branch=exit.FirstLine;
                }
            }
            else if(j<piece.Tracks.Length && leg.Via[j+1]=="春申")
            {
                edge=j;
                branch=j>0 ? piece.Tracks[j-1] : incoming;
            }
            else return piece;
            if(branch<0)return piece;
            string line=ParallelSection.LineFamily(graph.Names[branch]);
            string current=ParallelSection.LineFamily(leg.Lines[edge]);
            if(!((line=="金山线" && current=="沪昆线") || (line=="沪昆线" && current=="金山线")))return piece;
            int before=edge==0 ? incoming : piece.Tracks[edge-1];
            if(before>=0 && !graph.CanChangeLine(piece.Nodes[edge],before,branch))return piece;
            if(edge+1<piece.Tracks.Length && !graph.CanChangeLine(piece.Nodes[edge+1],branch,piece.Tracks[edge+1]))return piece;
            var tracks=(int[])piece.Tracks.Clone();
            tracks[edge]=branch;
            var result=MakeSegment(leg.From,leg.To,piece.Nodes,tracks);
            if(result==null || result.Leg.TrackConflict()!=null || result.Leg.ForbiddenFor(ParallelSection.RequiresJinghu(train),ban) ||
                (graph.HasMileage && minutes>=0 && !GapRoutes.FitsTime(result.Km,minutes)))return piece;
            result.Leg=new ReachabilityLeg(result.Leg,result.Leg.Anchors) {
                EqualPaths=new[]{result.Leg,leg},EqualPathsComplete=true };
            return result;
        }

        // A stop at 角美 can make the mileage search favour staying on 鹰厦
        // simply because the change of line falls outside the timed section.
        // Supply the other legal edge to the per-service decision as well.
        // For 厦门北, prefer the direct 杭深 alignment over the 北溪头 detour.
        private RouteSegment XiamenAlignments(RouteSegment piece,string train,int minutes)
        {
            if(piece==null || piece.Leg==null || !graph.HasMileage)return piece;
            var source=piece;
            RouteSegment alternative=null;
            if(piece.Leg.Ambiguous)
            {
                if(!piece.Leg.EqualPathsComplete || piece.Alternatives==null || piece.Alternatives.Length!=2)return piece;
                source=piece.Alternatives.FirstOrDefault(p=>p.Leg.Via.Contains("北溪头所"));
                if(source==null)return piece;
                alternative=piece.Alternatives.First(p=>p!=source);
            }
            var leg=source.Leg;
            int j=Array.IndexOf(leg.Via,"北溪头所");
            bool north=j>0 && j<leg.Lines.Length &&
                ((leg.Via[j-1]=="漳州" && leg.Via[j+1]=="厦门北") ||
                 (leg.Via[j+1]=="漳州" && leg.Via[j-1]=="厦门北"));
            int edge;
            string[] nodes=source.Nodes;
            int[] tracks;
            if(north)
            {
                edge=j-1;
                string jiaomei,qianchang;
                if(!codes.TryGetValue("角美",out jiaomei) || !codes.TryGetValue("前场",out qianchang))return piece;
                var via=leg.Via[edge]=="漳州" ? new[]{jiaomei,qianchang} : new[]{qianchang,jiaomei};
                nodes=nodes.Take(j).Concat(via).Concat(nodes.Skip(j+1)).ToArray();
                int line=graph.Names.IndexOf("杭深线");
                if(line<0)return piece;
                tracks=source.Tracks.Take(edge).Concat(Enumerable.Repeat(line,3)).Concat(source.Tracks.Skip(j+1)).ToArray();
            }
            else
            {
                if(alternative!=null)return piece;
                int jiaomei=Array.IndexOf(leg.Via,"角美"),qianchang=Array.IndexOf(leg.Via,"前场");
                if(jiaomei<0 || qianchang<0 || Math.Abs(jiaomei-qianchang)!=1)return piece;
                edge=Math.Min(jiaomei,qianchang);
                if(leg.Lines[edge]!="鹰厦线")return piece;
                tracks=(int[])piece.Tracks.Clone();
                tracks[edge]=graph.Names.IndexOf("杭深线");
                if(tracks[edge]<0)return piece;
            }
            for(int i=edge;i<=Math.Min(edge+(north?3:1),tracks.Length-1);i++)
                if(i>0 && !graph.CanChangeLine(nodes[i],tracks[i-1],tracks[i]))return piece;
            var changed=MakeSegment(leg.From,leg.To,nodes,tracks);
            if(changed==null || (alternative!=null && changed.PathKey!=alternative.PathKey) ||
                changed.Leg.TrackConflict()!=null || changed.Leg.ForbiddenFor(ParallelSection.RequiresJinghu(train),ban) ||
                (minutes>=0 && !GapRoutes.FitsTime(changed.Km,minutes)))return piece;
            var selected=north ? changed : MakeSegment(leg.From,leg.To,piece.Nodes,piece.Tracks);
            selected.Leg=new ReachabilityLeg(selected.Leg,selected.Leg.Anchors) {
                EqualPaths=new[]{changed.Leg,leg},EqualPathsComplete=true };
            return selected;
        }

        private static readonly HashSet<string> QinbeiStops=new HashSet<string>{"QRZ","QDZ","HVZ","BHZ"};

        // A timetable confirms the calls, not every intermediate track.
        // Only substitute a time-compatible route supported by both ends.
        // Temporary works do not change the route graph or force a dated detour.
        private RouteSegment PreferActiveTracks(RouteSegment original,string train,int minutes,
            int incoming,ReachabilityEdge arriving)
        {
            if(original==null || original.Leg==null || !graph.HasMileage || minutes<0)return original;
            string a,b,previous=null;
            var leg=original.Leg;
            if(!codes.TryGetValue(leg.From,out a) || !codes.TryGetValue(leg.To,out b))return original;
            if(!QinbeiStops.Contains(a) || !QinbeiStops.Contains(b) || !leg.Lines.Contains("钦北线"))return original;
            if(arriving!=null)codes.TryGetValue(arriving.From,out previous);
            // The old 钦北 alignment contains disused ways. The parallel
            // 邕北 alignment is a distinct line, via 钦州北 when starting at 钦州.
            int[] tracks;
            var nodes=graph.MapAlternative(a,b,out tracks,train,incoming,previous,"钦北线",ban);
            if(nodes==null)return original;
            var other=MakeSegment(leg.From,leg.To,nodes,tracks);
            if(other==null || !GapRoutes.FitsTime(other.Km,minutes) || other.Leg.TrackConflict()!=null)return original;
            if(other.Km>original.Km+15 || !other.Leg.Lines.Contains("邕北线") ||
                other.Leg.Lines.Any(l=>l!="邕北线" && l!="钦防线"))return original;
            return other.PathKey==original.PathKey ? original : other;
        }

        private int[] LehuaConnector(string[] nodes,int[] tracks)
        {
            int j=Array.IndexOf(nodes,"@乐化");
            if(j<=0 || j>=tracks.Length)return tracks;
            int direction=nodes[j-1]=="ACG" ? 1 : nodes[j+1]=="ACG" ? -1 : 0;
            if(direction==0 || nodes[j+direction]!="@南昌北")return tracks;
            int connectorEdge=direction==1 ? j : j-1;
            int cityEdge=direction==1 ? j-1 : j;
            if(graph.Names[tracks[cityEdge]]!="昌九城际线" || graph.Names[tracks[connectorEdge]]!="京九线")return tracks;
            var port=graph.Positions[nodes[j]].FirstOrDefault(p=>graph.Names[p.Line]=="昌北联络线" &&
                graph.Positions[nodes[j+direction]].Any(q=>q.Line==p.Line && Math.Abs(q.Index-p.Index)==1));
            if(port==null || !graph.CanChangeLine(nodes[j],tracks[cityEdge],port.Line) ||
                graph.ConflictingTurn("ACG",nodes[j],"@南昌北",tracks[cityEdge],port.Line))return tracks;
            int beyond=j+2*direction;
            if(beyond>=0 && beyond<nodes.Length)
            {
                int next=tracks[Math.Min(beyond,j+direction)];
                if(!graph.CanChangeLine(nodes[j+direction],port.Line,next) ||
                    graph.ConflictingTurn(nodes[j],nodes[j+direction],nodes[beyond],port.Line,next))return tracks;
            }
            var geo=RailGeography.Default;
            if(geo.TraceSelectedLine("永修",RailGeography.LehuaJunction,"昌九城际线").Length==0 ||
                geo.TraceSelectedLine(RailGeography.LehuaJunction,"南昌北","昌北联络线").Length==0)return tracks;
            var corrected=(int[])tracks.Clone();
            corrected[connectorEdge]=port.Line;
            return corrected;
        }

        private static int CallTurnPenalty(ReachabilityEdge arriving,ReachabilityEdge leaving)
        {
            if(arriving==null || leaving==null)return 0;
            var turn=StationTrackTurns.Check(arriving.From,arriving.To,leaving.To,arriving.Line,leaving.Line);
            // Among tied mileage paths prefer a track-connected station approach.
            if(turn==TrackTurn.NoThrough)return 8;
            if(arriving.To=="绩溪北" && ParallelSection.SecondaryJixiTurn(
                arriving.From,leaving.To,arriving.Line,leaving.Line))return 3;
            return arriving.Line==leaving.Line ? 0 : turn==TrackTurn.Through ? 1 : 2;
        }

        private RouteSegment FollowTrain(RouteSegment piece, ReachabilityEdge arriving, string train, int minutes, List<RailRow> stops, int index)
        {
            if (piece == null || piece.Alternatives == null) return piece;
            // Only break a tie against the adjacent calls of this same service.
            // With several equally continuous routes the user still gets a choice.
            ReachabilityEdge onward = null;
            for (int j=index+1; j<stops.Count; j++)
            {
                if (!IsMapCall(stops[j])) continue;
                var next = Path(stops[index].Station, stops[j].Station, train, -1);
                int leave = Minute(stops[index], true), arrive = Minute(stops[j], false);
                if (next != null && next.Leg!=null && !next.Leg.Ambiguous &&
                    (!graph.HasMileage || leave < 0 || arrive < 0 || GapRoutes.FitsTime(next.Km, arrive-leave))) onward = next.Edges[0];
                break;
            }
            // A small difference in yard confidence must not decide which
            // end to follow. The drawing checks actual joins and running time
            // before using the known tracks of the complete service.
            var parallel=ParallelChoice.Compare(piece.Leg.EqualPaths);
            if(parallel!=null && !(parallel.From=="新桥" && parallel.To=="春申") &&
                !(parallel.From=="春申" && parallel.To=="新桥"))
            {
                string left=parallel.Entry ?? (arriving==null ? null : ParallelSection.LineFamily(arriving.Line));
                string right=parallel.Exit ?? (onward==null ? null : ParallelSection.LineFamily(onward.Line));
                if(left!=null && right!=null && left!=right && parallel.Routes.ContainsKey(left) &&
                    parallel.Routes.ContainsKey(right))return piece;
            }
            int best = Int32.MaxValue;
            RouteSegment only = null;
            foreach (var route in piece.Alternatives)
            {
                if (graph.HasMileage && minutes >= 0 && !GapRoutes.FitsTime(route.Km, minutes)) continue;
                int changes = CallTurnPenalty(arriving,route.Edges[0]) +
                    CallTurnPenalty(route.Edges[route.Edges.Length-1],onward);
                if (changes < best) { only = route; best = changes; }
                else if (changes == best) only = null;
            }
            if(only!=null && piece.Leg.FoldedOptions!=null)
            {
                var selected=only.Copy();
                selected.Leg=new ReachabilityLeg(only.Leg,only.Leg.Anchors){FoldedOptions=piece.Leg.FoldedOptions};
                selected.PathKey+="\nthrough:"+piece.PathKey;
                return selected;
            }
            return only ?? piece;
        }

        private static bool Record(Dictionary<string,SortedSet<string>> index, string station, string train)
        {
            SortedSet<string> services;
            if (!index.TryGetValue(station, out services))
                index.Add(station, services = new SortedSet<string>(StringComparer.Ordinal));
            return services.Add(train);
        }

        private static Tuple<string,string,string> Passage(string at, string before, string beforeLine,
            string after, string afterLine)
        {
            var pair = OrderedPair(before + "\t" + beforeLine, after + "\t" + afterLine);
            return Tuple.Create(at, pair.Item1, pair.Item2);
        }

        private ReachabilityLeg PreserveCalls(ReachabilityLeg leg)
        {
            var anchors = new List<string>();
            for (int i = 1; i < leg.Via.Length - 1; i++)
            {
                string station = leg.Via[i];
                if (verifiedPassages.Contains(Passage(station, leg.Via[i-1], leg.Lines[i-1],
                    leg.Via[i+1], leg.Lines[i])))
                    anchors.Add(station);
            }
            return anchors.Count == 0 ? leg : new ReachabilityLeg(leg, anchors.ToArray());
        }

        // A shared drawing must fit every verified traversal of this particular corridor.
        // Publish a new leg when the bound changes so earlier progress snapshots stay intact.
        private bool RememberSection(ReachabilityLeg leg, string corridor, int minutes, string train,
            string serviceKey, List<ReachabilitySection> sections)
        {
            var key = Tuple.Create(leg.From, leg.To, corridor);
            ReachabilityLeg prior;
            legs.TryGetValue(key, out prior);
            string corridorKey = prior == null ? leg.From + "\t" + leg.To + "\t" + corridor : prior.CorridorKey;
            sections.Add(new ReachabilitySection(serviceKey, sections.Count, leg.From, leg.To, train, minutes, corridorKey,
                sections.Count+sourceOffset));
            string[] trains = new string[0];
            if (prior != null)
            {
                trains = prior.Trains;
                if (prior.Minutes >= 0 && (minutes < 0 || prior.Minutes < minutes)) minutes = prior.Minutes;
                if (minutes == prior.Minutes && trains.Contains(train)) return false;
            }
            if (!trains.Contains(train)) trains = trains.Concat(new[] { train }).ToArray();
            legs[key] = new ReachabilityLeg(leg, leg.Anchors) { Minutes = minutes, Trains = trains, CorridorKey = corridorKey };
            return true;
        }

        private static Dictionary<string,Dictionary<string,string[]>> PublishEvidence(
            Dictionary<string,Dictionary<string,string[]>> published, string origin,
            Dictionary<string,SortedSet<string>> current, HashSet<string> changed)
        {
            if (changed.Count == 0) return published;
            Dictionary<string,string[]> prior;
            var stops = published.TryGetValue(origin, out prior) ? new Dictionary<string,string[]>(prior, StringComparer.Ordinal) :
                new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach (string stop in changed) stops[stop] = current[stop].ToArray();
            var next = new Dictionary<string,Dictionary<string,string[]>>(published, StringComparer.Ordinal);
            next[origin] = stops;
            return next;
        }

        private int sourceOffset;

        internal void AddService(ReachabilityMap map, List<RailRow> timetable, int at, string origin, string train,
            string serviceKey, CancellationToken token)
        { AddRun(map,timetable,at,origin,train,serviceKey,token,0); }

        internal void AddRun(ReachabilityMap map, List<RailRow> timetable, int at, string origin, string train,
            string serviceKey, CancellationToken token, int offset)
        {
            sourceOffset=offset;
            // Decide once per dated service, including when neither endpoint
            // of an individual section is a booked Beijing or Tianjin stop.
            excludeJingjin=serviceKey!=null && !Jingjin.Local(StationCatalog.PublishedName(timetable[at].Origin),
                StationCatalog.PublishedName(timetable[at].Destination),timetable.Where(IsMapCall).Select(c=>c.Station));
            int incoming = -1;
            var sections = serviceKey == null ? null : new List<ReachabilitySection>();
            var calls = serviceKey == null ? null : new List<string>();
            bool newInbound = false, newOutbound = false;
            OriginEvidence originEvidence;
            byOrigin.TryGetValue(origin, out originEvidence);
            var changedIn = new HashSet<string>(StringComparer.Ordinal);
            var changedOut = new HashSet<string>(StringComparer.Ordinal);
            int oldEdgeCount = edges.Count, oldPassages = verifiedPassages.Count;
            bool legsChanged = false;
            RailRow lastCall = null;
            ReachabilityEdge arriving = null;
            Queue<RouteSegment> through=null;
            // Use the entire published run, independent of which station
            // was queried. A station lookup can occur before midnight.
            var originDay=timetable[at].OriginDate??map.Day;
            int lastDay=timetable.Max(r=>Math.Max(r.ArrivalDay,r.DepartureDay));
            for (int i = 0; i < timetable.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                RailRow next = timetable[i];
                if (!IsMapCall(next)) continue;
                if (!map.IsTrainMap && !origins.Contains(next.Station))
                {
                    if (i < at)
                    {
                        string boardingTrain = string.IsNullOrEmpty(next.Train) || next.TrainCodeFromRequest ? train : next.Train;
                        newInbound |= Record(inbound, next.Station, boardingTrain);
                        if (originEvidence != null && Record(originEvidence.Inbound, next.Station, boardingTrain)) changedIn.Add(next.Station);
                    }
                    if (i > at)
                    {
                        newOutbound |= Record(outbound, next.Station, train);
                        if (originEvidence != null && Record(originEvidence.Outbound, next.Station, train)) changedOut.Add(next.Station);
                    }
                }
                // A shared dated full timetable contributes tracks once, even when it calls at several selected stations.
                if (serviceKey == null) continue;
                RailRow previous = lastCall;
                lastCall = next;
                if (previous != null && previous.Station == next.Station) continue;
                calls.Add(next.Station);
                if (previous == null) continue;
                var interval = OrderedPair(previous.Station, next.Station);
                string segmentTrain = String.IsNullOrEmpty(previous.Train) || previous.TrainCodeFromRequest ? train : previous.Train;
                string routeTrain = ParallelSection.RequiresJinghu(segmentTrain) ? segmentTrain : train;
                ban=TrunkRules.For(train,originDay,lastDay)|TrunkRules.For(segmentTrain,originDay,lastDay);
                string onward=OnwardLine(timetable,i,routeTrain,previous.Station);
                if(ParallelSection.TrainForbids(routeTrain,onward,next.Station,null))onward=null;
                // For a directional interchange, plan against the actual entry
                // track from the outset, even when the adjacent node was skipped.
                string approach=null;
                if(arriving!=null && (ParallelSection.Directional(previous.Station) || JinqinConnection.IsNode(previous.Station)))
                    codes.TryGetValue(arriving.From,out approach);
                if(through==null || through.Count==0)
                    through=ThroughCalls(timetable,i,previous,routeTrain,incoming,approach,onward);
                bool planned=through!=null;
                var piece = planned ? through.Dequeue() :
                    SearchSection(previous.Station,next.Station,routeTrain,incoming,approach,onward);
                int start = Minute(previous, true), end = Minute(next, false);
                int minutes = start >= 0 && end >= start ? end-start : -1;
                bool passenger=EmuCorridors.PreferPassenger(routeTrain,timetable[at].OriginDate??map.Day);
                if(!planned)
                {
                    string entry=approach;
                    if(entry==null && arriving!=null)codes.TryGetValue(arriving.From,out entry);
                    piece=PreferThrough(piece,routeTrain,incoming,entry,onward,minutes,
                        passenger && piece!=null && piece.Leg!=null && !graph.Emu.Conventional(piece.Leg),token);
                }
                piece = PreferLoudiHuaihua(piece,incoming,arriving,onward,routeTrain,minutes);
                piece = PreferSongjiangApproach(piece,timetable,i,incoming,routeTrain,minutes);
                piece = XiamenAlignments(piece,routeTrain,minutes);
                piece = FollowTrain(piece, arriving, routeTrain, minutes, timetable, i);
                if(piece!=null && piece.Leg!=null && arriving!=null && incoming>=0)
                {
                    var leaving=piece.Edges[0];
                    string before;
                    if(StationTrackTurns.Check(arriving.From,previous.Station,leaving.To,arriving.Line,leaving.Line)==TrackTurn.NoThrough &&
                        codes.TryGetValue(arriving.From,out before))
                    {
                        var connected=SearchSection(previous.Station,next.Station,routeTrain,incoming,before,onward);
                        connected=PreferThrough(connected,routeTrain,incoming,before,onward,minutes,
                            passenger && connected!=null && connected.Leg!=null && !graph.Emu.Conventional(connected.Leg),token);
                        connected=FollowTrain(connected,arriving,routeTrain,minutes,timetable,i);
                        if(connected!=null && connected.Leg!=null && (!graph.HasMileage || minutes<0 || GapRoutes.FitsTime(connected.Km,minutes)))
                            piece=connected;
                    }
                }
                piece=PreferActiveTracks(piece,routeTrain,minutes,incoming,arriving);
                piece=PreferXinqiaoBranch(piece,timetable,i,incoming,routeTrain,minutes);
                piece=ViaGuangzhouBaiyun(piece,incoming,onward,routeTrain,minutes);
                if(passenger)
                    piece=PreferEmuAlignment(piece,timetable,i,routeTrain,minutes,incoming,approach,onward,arriving,token);
                if (piece == null || piece.UnverifiedReason!=null || (graph.HasMileage && start >= 0 && end >= 0 && !GapRoutes.FitsTime(piece.Km, end-start)))
                {
                    var gap = new ReachabilityLeg(previous.Station, next.Station, new ReachabilityEdge[0]) {
                        TimeRejected=piece!=null && piece.UnverifiedReason==null, TrackConflictReason=piece==null ? null : piece.UnverifiedReason };
                    string corridor=gap.TrackConflictReason ?? (gap.TimeRejected ? "time" : "missing");
                    if(piece!=null && piece.DisplayPath!=null)
                    {
                        gap.DisplayPath=piece.DisplayPath;
                        corridor+="\n"+piece.PathKey;
                    }
                    legsChanged |= RememberSection(gap, corridor, minutes, segmentTrain, serviceKey, sections);
                    if (!mappedPairs.Contains(interval)) gaps.Add(interval);
                    incoming = -1;
                    arriving = null;
                    continue;
                }
                legsChanged |= RememberSection(piece.Leg, (piece.Leg.Ambiguous ? "tie:" : "") + piece.PathKey,
                    minutes, segmentTrain, serviceKey, sections);
                if (piece.Leg.Ambiguous)
                {
                    if (!mappedPairs.Contains(interval)) gaps.Add(interval);
                    arriving = null;
                    // Different approaches can still agree on the arrival line
                    // (e.g. via 七宝 or 封浜 into 苏州). Carry only that line
                    // through a shared call, without treating either route as verified.
                    var parallel = ParallelSection.At(next.Station);
                    incoming = (ParallelSection.SharedYardsLocked(next.Station) ||
                        (parallel != null && parallel.IsShared(next.Station))) &&
                        piece.Alternatives != null && piece.Alternatives.All(p => p.LastLine == piece.LastLine)
                        ? piece.LastLine : -1;
                    continue;
                }
                if (arriving != null)
                {
                    var leaving = piece.Edges[0];
                    if(StationTrackTurns.Check(arriving.From,previous.Station,leaving.To,arriving.Line,leaving.Line)!=TrackTurn.NoThrough)
                        verifiedPassages.Add(Passage(previous.Station, arriving.From, arriving.Line,
                            leaving.To, leaving.Line));
                }
                arriving = piece.Edges[piece.Edges.Length - 1];
                mappedPairs.Add(interval);
                gaps.Remove(interval);
                incoming = piece.LastLine;
                foreach (var edge in piece.Edges)
                {
                    var names = OrderedPair(edge.From, edge.To);
                    var key = Tuple.Create(names.Item1, names.Item2, edge.Line);
                    if (edges.ContainsKey(key)) continue;
                    edges.Add(key, edge);
                }
            }
            if (newInbound || newOutbound)
                map.Stops = outbound.Keys.Union(inbound.Keys, StringComparer.Ordinal).OrderBy(s => s, StringComparer.CurrentCulture).ToArray();
            if (newOutbound) map.TrainsByStop = outbound.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
            if (newInbound) map.InboundTrainsByStop = inbound.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
            if (originEvidence != null)
            {
                map.OutboundByOrigin = PublishEvidence(map.OutboundByOrigin, origin, originEvidence.Outbound, changedOut);
                map.InboundByOrigin = PublishEvidence(map.InboundByOrigin, origin, originEvidence.Inbound, changedIn);
            }
            if (edges.Count != oldEdgeCount) map.Edges = edges.Values.ToArray();
            if (legsChanged || verifiedPassages.Count != oldPassages)
                map.Legs = legs.Values.Select(PreserveCalls).ToArray();
            if (serviceKey != null)
            {
                var visit = timetable[at];
                string from = map.IsTrainMap || String.IsNullOrWhiteSpace(visit.Origin) ? calls[0] : StationCatalog.PublishedName(visit.Origin);
                string to = map.IsTrainMap || String.IsNullOrWhiteSpace(visit.Destination) ? calls[calls.Count - 1] : StationCatalog.PublishedName(visit.Destination);
                var trainCodes = timetable.Where(IsMapCall).Select(r => String.IsNullOrEmpty(r.Train) || r.TrainCodeFromRequest ? train : r.Train)
                    .Distinct(StringComparer.Ordinal);
                var firstCall = timetable.First(IsMapCall);
                string originDeparture = from == firstCall.Station ? (firstCall.Departure ?? "") : "";
                var service = new ReachabilityService(serviceKey, String.Join("/", trainCodes), visit.OriginDate.Value.Date,
                    from, to, originDeparture, calls.ToArray(), sections.ToArray(),excludeJingjin,lastDay);
                map.Services = map.Services.Concat(new[] { service }).ToArray();
            }
            map.Unmapped = gaps.Count;
        }

        private static int Minute(RailRow stop, bool leaving)
        {
            bool useDeparture = leaving ? !string.IsNullOrEmpty(stop.Departure) : string.IsNullOrEmpty(stop.Arrival);
            string text = useDeparture ? stop.Departure : stop.Arrival;
            if (string.IsNullOrEmpty(text) || text.Length < 5) return -1;
            int minutes = TrainContinuity.Clock(text.Substring(0, 5), null);
            return minutes < 0 ? -1 : (useDeparture ? stop.DepartureDay : stop.ArrivalDay) * 1440 + minutes;
        }

        private static Tuple<string,string> OrderedPair(string a, string b)
        {
            return string.CompareOrdinal(a, b) < 0 ? Tuple.Create(a, b) : Tuple.Create(b, a);
        }
    }
}
