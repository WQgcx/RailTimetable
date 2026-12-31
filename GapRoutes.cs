using System;
using System.Collections.Generic;
using System.Linq;

// All distances on one graph use a single unit: published kilometres if available,
// otherwise physical station edges. Only measured distances are compared with times.
internal static class GapRoutes
{
    internal sealed class Path
    {
        internal string[] Codes;
        internal int[] Distances;
        internal int[] Tracks;
    }

    private sealed class Visit
    {
        internal Visit Previous;
        internal string Code;
        internal int Line, Index, Distance, Score, Changes;
    }

    internal static bool FitsTime(int km, int minutes)
    {
        // A permissive planning envelope, including rounding of distances and board minutes.
        // The published number of a provisional service does not identify its rolling stock.
        return minutes >= 0 && km <= 6.0 * minutes + 8;
    }

    private static string Edge(string a, string b)
    {
        return string.CompareOrdinal(a,b) < 0 ? a + "|" + b : b + "|" + a;
    }

    internal static List<Path> Alternatives(SmartRailGraph graph, string from, string to, int minutes,
        HashSet<string> blocked, string train = null,TrunkBan ban=TrunkBan.None)
    {
        var result = new List<Path>();
        if (!graph.Positions.ContainsKey(from) || !graph.Positions.ContainsKey(to)) return result;
        int limit = graph.HasMileage ? 6 * minutes + 8 : 80;
        var lower = LowerBounds(graph,to,limit,blocked,train,ban);
        if (!lower.ContainsKey(from)) return result;
        var penalty = new Dictionary<string,int>(StringComparer.Ordinal);
        // Prefer a different trunk on each pass. Penalising previously used edges, rather
        // than forbidding them, permits alternatives sharing the approach to a junction.
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; attempt < 7 && result.Count < 4; attempt++)
        {
            var path = Find(graph, from, to, limit, blocked, penalty, lower, train,ban);
            if (path == null) break;
            int length = path.Distances.Last();
            if (attempt == 0) limit = Math.Min(limit, length * 2 + (graph.HasMileage ? 15 : 2));
            for (int i = 1; i < path.Codes.Length; i++)
            {
                string edge = Edge(path.Codes[i-1], path.Codes[i]);
                int previous;
                penalty.TryGetValue(edge, out previous);
                penalty[edge] = previous + Math.Max(1, path.Distances[i] - path.Distances[i-1]) * 2;
            }
            string signature = string.Join("|", path.Codes.Where(c => !c.StartsWith("@",StringComparison.Ordinal)));
            if (shapes.Add(signature)) result.Add(path);
            else if (attempt >= (result.Count == 1 ? 2 : 4)) break;
        }
        return result;
    }

    // Ignoring transfer restrictions gives an admissible remaining distance,
    // even on overlapping lines. This bound is computed once for the interval.
    private static Dictionary<string,int> LowerBounds(SmartRailGraph graph, string target, int limit, HashSet<string> blocked, string train,TrunkBan ban)
    {
        var lower = new Dictionary<string,int> { { target,0 } };
        var open = new SortedDictionary<int,Queue<string>> { { 0,new Queue<string>(new[] { target }) } };
        while (open.Count != 0)
        {
            var layer = open.First();
            string here = layer.Value.Dequeue();
            if (layer.Value.Count == 0) open.Remove(layer.Key);
            if (layer.Key != lower[here]) continue;
            foreach (var pos in graph.Positions[here])
            {
                for (int step=-1; step<=1; step+=2)
                {
                    int i = pos.Index+step;
                    if (i<0 || i>=graph.Lines[pos.Line].Length) continue;
                    string code = graph.Lines[pos.Line][i];
                    if (blocked.Contains(code) || graph.TrainForbids(train,pos.Line,here,code,ban)) continue;
                    int value = layer.Key + graph.EdgeDistance(pos.Line,pos.Index,i);
                    int old;
                    if (value>limit || (lower.TryGetValue(code,out old) && old<=value)) continue;
                    lower[code] = value;
                    Queue<string> queue;
                    if (!open.TryGetValue(value,out queue)) open.Add(value,queue=new Queue<string>());
                    queue.Enqueue(code);
                }
            }
        }
        return lower;
    }

    private static Path Find(SmartRailGraph graph, string from, string to, int limit, HashSet<string> blocked,
        Dictionary<string,int> penalty, Dictionary<string,int> lower, string train,TrunkBan ban)
    {
        var open = new SortedDictionary<int,Queue<Visit>>();
        var costs = new Dictionary<Tuple<int, int, int, int>, int>();
        open.Add(0, new Queue<Visit>(new[]{new Visit { Code = from, Line = -1 }}));
        int expanded = 0;
        while (open.Count != 0 && expanded++ < 16000)
        {
            var layer = open.First();
            var visit = layer.Value.Dequeue();
            if (layer.Value.Count == 0) open.Remove(layer.Key);
            if (visit.Code == to)
            {
                var chain = new List<Visit>();
                for (var p = visit; p != null; p = p.Previous) chain.Add(p);
                chain.Reverse();
                return new Path { Codes = chain.Select(p => p.Code).ToArray(), Tracks = chain.Skip(1).Select(p => p.Line).ToArray(),
                    Distances = chain.Select(p => p.Distance).ToArray() };
            }
            foreach (var pos in graph.Positions[visit.Code])
            {
                if (pos.Line == visit.Line && pos.Index != visit.Index) continue;
                bool change = visit.Line >= 0 && visit.Line != pos.Line;
                if (change && (visit.Changes >= 4 || !graph.CanChangeLine(visit.Code, visit.Line, pos.Line))) continue;
                string[] line = graph.Lines[pos.Line];
                for (int step = -1; step <= 1; step += 2)
                {
                    int next = pos.Index + step;
                    if (next < 0 || next >= line.Length) continue;
                    string code = line[next];
                    if (graph.TrainForbids(train,pos.Line,visit.Code,code,ban)) continue;
                    if (blocked.Contains(code) || (visit.Previous != null && visit.Previous.Code == code)) continue;
                    if (change && graph.ConflictingTurn(visit.Previous.Code,visit.Code,code,visit.Line,pos.Line)) continue;
                    int distance = graph.EdgeDistance(pos.Line,pos.Index,next);
                    int total = visit.Distance + distance;
                    int remaining;
                    if (!lower.TryGetValue(code,out remaining) || total+remaining > limit) continue;
                    int extra;
                    penalty.TryGetValue(Edge(visit.Code,code),out extra);
                    int score = visit.Score + Math.Max(1,distance) + extra + (change ? (graph.HasMileage ? 8 : 2) : 0);
                    int changes = visit.Changes + (change ? 1 : 0);
                    var key = Tuple.Create(pos.Line, next, changes, graph.HasTrackRestriction(code) ? step : 0);
                    int best;
                    if (costs.TryGetValue(key,out best) && score >= best) continue;
                    bool repeated = false;
                    for (var p = visit; p != null; p = p.Previous)
                        if (p.Code == code) { repeated = true; break; }
                    if (repeated) continue;
                    costs[key] = score;
                    Queue<Visit> queue;
                    int priority = score+remaining;
                    if (!open.TryGetValue(priority,out queue)) open.Add(priority,queue = new Queue<Visit>());
                    queue.Enqueue(new Visit { Previous = visit, Code = code, Line = pos.Line, Index = next, Score = score,
                        Distance = total, Changes = changes });
                }
            }
        }
        return null;
    }
}

internal sealed partial class SmartSearch
{
    private sealed class GapProbe
    {
        internal string From, To, Code;
    }
    private sealed class TimedGap
    {
        internal string From, To;
        internal int Start, End;
    }
    private GapProbe gapProbe;
    private readonly HashSet<string> gapUnavailable = new HashSet<string>();
    private readonly Dictionary<string,RailRow> gapInferred = new Dictionary<string,RailRow>();
    private readonly Dictionary<string,List<GapRoutes.Path>> gapGeometry = new Dictionary<string,List<GapRoutes.Path>>();

    private void CheckTimetableGaps()
    {
        // Only same-service, dated observations may bound an alternative search.
        if (!HasTopology || string.IsNullOrEmpty(seed.TrainNo)) return;
        bool split;
        do
        {
            split = false;
            gapUnavailable.Clear();
            gapInferred.Clear();
            gapProbe = null;
            // A retained board can be on a dead-end arm that no through route can visit.
            // Only observations admitted on a viable route may bound the next segment.
            var stops = found.Values.Where(r => !r.InferredRenumbering && r.TrainNo == seed.TrainNo && CouldBelongToBoardDay(r))
                .GroupBy(r => r.StationCode).Where(g => g.Count() == 1).Select(g => g.First())
                .OrderBy(r => Clock(r.Departure,r.Arrival)).ThenBy(r => r.StationCode,StringComparer.Ordinal).ToList();
            var gaps = new List<TimedGap>();
            for (int i = 1; i < stops.Count; i++)
            {
                var previous = stops[i-1];
                var next = stops[i];
                int start = Clock(previous.Departure, null);
                int end = Clock(next.Arrival, null);
                if (start < 0 || end <= start || end > Clock(next.Departure, next.Arrival)) continue;
                if (HasConstraints && !CanTestConstraintGap(previous.StationCode, next.StationCode)) continue;
                gaps.Add(new TimedGap { From = previous.StationCode, To = next.StationCode, Start = start, End = end });
            }
            var allStops = new HashSet<string>(stops.Select(s => s.StationCode));
            allStops.UnionWith(new[] { origin, destination, State.OriginCode, State.DestinationCode }.Where(code => code != null));
            split = gaps.OrderByDescending(g => g.End - g.Start).Any(g => ScanGap(g, allStops));
        } while (split);
    }

    // Returns true only for a new independently verified stop, which splits the interval.
    private bool ScanGap(TimedGap gap, HashSet<string> allStops)
    {
        var blocked = new HashSet<string>(allStops);
        blocked.Remove(gap.From);
        blocked.Remove(gap.To);
        string key = gap.From + "|" + gap.To + "|" + gap.Start + "|" + gap.End + "|" +
            string.Join(",", blocked.OrderBy(c => c, StringComparer.Ordinal));
        List<GapRoutes.Path> paths;
        if (!gapGeometry.TryGetValue(key, out paths))
        {
            if (gapGeometry.Count >= 128) gapGeometry.Clear();
            paths = GapRoutes.Alternatives(graph, gap.From, gap.To, gap.End - gap.Start, blocked, seed.Train,SeedBan);
            gapGeometry[key] = paths;
        }
        // A split may leave one possible path. Its unchecked passenger stations still need boards.
        foreach (var path in paths)
        {
            if (HasConstraints && !AllowConstraintGap(path.Codes, path.Tracks)) continue;
            for (int i = 1; i + 1 < path.Codes.Length; i++)
            {
                string code = path.Codes[i];
                if (code.StartsWith("@", StringComparison.Ordinal)) continue;
                if (deferred.Contains(code)) { gapUnavailable.Add(code); continue; }
                List<RailRow> board;
                if (!boards.TryGetValue(code, out board) && !verified.TryGetValue(code, out board))
                {
                    if (gapProbe == null) gapProbe = new GapProbe { From = gap.From, To = gap.To, Code = code };
                    continue;
                }
                var matches = TrainContinuity.Select(seed, board, 1, gap.Start, gap.End, true)
                    .Where(r => FitsGap(r, gap, path.Distances[i], path.Distances.Last() - path.Distances[i])).ToList();
                if (matches.Count != 1) continue;
                RailRow match = matches[0];
                string rowKey = RowKey(match);
                if (match.InferredRenumbering) { gapInferred[rowKey] = match; continue; }
                if (match.TrainNo != seed.TrainNo || found.ContainsKey(rowKey)) continue;
                if (HasConstraints) RememberConstraintGap(path.Codes, path.Tracks);
                found[rowKey] = match;
                return true;
            }
        }
        return false;
    }

    private bool FitsGap(RailRow row, TimedGap gap, int inboundKm, int outboundKm)
    {
        int arrive = Clock(row.Arrival, row.Departure);
        int depart = Clock(row.Departure, row.Arrival);
        if (arrive <= gap.Start || depart < arrive || depart >= gap.End) return false;
        return !graph.HasMileage || (GapRoutes.FitsTime(inboundKm, arrive - gap.Start) &&
            GapRoutes.FitsTime(outboundKm, gap.End - depart));
    }
}
