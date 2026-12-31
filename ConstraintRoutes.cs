using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public sealed class RouteConstraint
{
    public string From { get; set; }
    public string Line { get; set; }
    public string To { get; set; }

    internal static bool Same(RouteConstraint[] left, RouteConstraint[] right)
    {
        int count = left == null ? 0 : left.Length;
        if (count != (right == null ? 0 : right.Length)) return false;
        for (int i = 0; i < count; ++i)
            if (left[i] == null || right[i] == null || StationCatalog.CurrentNode(left[i].From) != StationCatalog.CurrentNode(right[i].From) ||
                StationCatalog.CurrentNode(left[i].To) != StationCatalog.CurrentNode(right[i].To) || left[i].Line != right[i].Line) return false;
        return true;
    }
}

internal sealed partial class SmartSearch
{
    private int constraintLine = -1;
    private readonly HashSet<string> constraintStops = new HashSet<string>(StringComparer.Ordinal);
    // Keep one end-to-end witness for alternate paths between the required sections.
    // A verified stop can replace a connector in this witness, never a compulsory interval.
    private RequiredPath constraintWitness;
    private readonly Dictionary<int,Leg> witnessRoots = new Dictionary<int,Leg>();
    internal bool HasConstraints { get { return State.Constraints != null && State.Constraints.Length > 0; } }

    internal static SmartSearch CreateWithConstraints(RailRow selected, string originCode, string destinationCode,
        RouteConstraint[] constraints)
    {
        if (constraints == null || constraints.Length == 0) throw new InvalidDataException("请至少填写一条必经区间。");
        return new SmartSearch(selected, SettlementDataStore.Default.GraphFor(null), null, null,
            RouteSearchMode.ToDestination, originCode, destinationCode, constraints);
    }

    private void CheckTrainLine(string line, string prefix, string from, string to)
    {
        var problem = TrunkRules.Conflict(SeedBan,line,graph.NodeName(from),graph.NodeName(to));
        if(problem==null && ParallelSection.RequiresJinghu(seed.Train))
            problem=ParallelSection.RestrictedLineMessage(line, graph.NodeName(from), graph.NodeName(to));
        if (problem != null) throw new InvalidDataException(prefix + problem);
    }

    private RouteConstraint[] NormalizeConstraints(RouteConstraint[] constraints)
    {
        if (constraints == null || constraints.Length == 0) return null;
        var result = new List<RouteConstraint>();
        for (int index = 0; index < constraints.Length; index++)
        {
            var row = constraints[index];
            string prefix = "第 " + (index + 1) + " 条必经区间：";
            if (row == null || string.IsNullOrWhiteSpace(row.From) || string.IsNullOrWhiteSpace(row.To) ||
                string.IsNullOrWhiteSpace(row.Line)) throw new InvalidDataException(prefix + "请填全起点、线路和到站。");
            string from = SettlementCode(row.From), to = SettlementCode(row.To), line = row.Line.Trim();
            CheckTrainLine(line, prefix, from, to);
            if (from == to) throw new InvalidDataException(prefix + "起点和到站相同。");
            if (!graph.Positions[from].Any(p => graph.Names[p.Line] == line) ||
                !graph.Positions[to].Any(p => graph.Names[p.Line] == line))
                throw new InvalidDataException(prefix + "客里表中“" + line + "”未经过这两个站，请核对线路名和站名。");
            if (index > 0 && result[index-1].To == from &&
                ParallelSection.Forbids(graph.NodeName(from), result[index-1].Line, line))
                throw new InvalidDataException(prefix + ParallelSection.Conflict(graph.NodeName(from), result[index-1].Line, line));
            result.Add(new RouteConstraint { From = from, To = to, Line = line });
        }
        return result.ToArray();
    }

    private sealed class RequiredPath
    {
        internal List<string> Stops = new List<string>();
        internal List<int> Tracks = new List<int>();
    }

    private void StartConstraintRoute()
    {
        var sections = new List<RouteConstraint>();
        string first = State.OriginCode ?? ResolveEndpoint(seed.Origin);
        string last = State.DestinationCode ?? ResolveEndpoint(seed.Destination);
        string previous = first;
        foreach (var required in State.Constraints)
        {
            if (previous != null && previous != required.From)
                sections.Add(new RouteConstraint { From = previous, To = required.From });
            sections.Add(required);
            previous = required.To;
        }
        if (last != null && previous != last) sections.Add(new RouteConstraint { From = previous, To = last });

        var path = ConnectSections(sections);
        if (path == null || !path.Stops.Contains(seed.StationCode))
            path = ConnectThroughSeed(sections, first == null, last == null);
        if (path == null)
            throw new InvalidDataException("客里表中未找到依次经过这些区间和当前车站的无折返经由。请核对区间顺序、线路和接算站。");
        constraintStops.Clear();
        constraintStops.UnionWith(path.Stops);
        constraintLine = AddCorridor(path.Stops.ToArray(), path.Tracks.ToArray());
        constraintWitness = path;
        witnessRoots.Clear();
        int at = path.Stops.IndexOf(seed.StationCode);
        int inward = InwardDirection(seed);
        if (inward != 0 && MatchesRequestedEnd(seed.StationCode, -inward)) closed.Add(-inward);
        CheckEndAtSeed(first, -1);
        CheckEndAtSeed(last, 1);
        for (int order = -1; order <= 1; order += 2)
        {
            if (closed.Contains(order)) continue;
            int next = at + order;
            if (next >= 0 && next < path.Stops.Count)
            {
                directedCorridors[order] = constraintLine;
                SeedLeg(constraintLine, next, order, order);
            }
            else if ((order < 0 ? first : last) == null)
            {
                int incoming = order < 0 ? path.Tracks[0] : path.Tracks.Last();
                OpenSeed(order, incoming, path.Stops[at - order]);
            }
        }
    }

    // The selected station may be inside a named interval, on a connection
    // between intervals, or outside the specified portion of the journey.
    private RequiredPath ConnectThroughSeed(List<RouteConstraint> sections, bool openStart, bool openEnd)
    {
        string here = seed.StationCode;
        if (sections.Any(s => s.From == here || s.To == here)) return null;
        var choices = new List<List<RouteConstraint>>();
        for (int i = 0; i < sections.Count; i++)
        {
            var segment = sections[i];
            if (segment.Line != null && !graph.Positions[here].Any(p => graph.Names[p.Line] == segment.Line)) continue;
            var split = new List<RouteConstraint>(sections);
            split[i] = new RouteConstraint { From = segment.From, Line = segment.Line, To = here };
            split.Insert(i + 1, new RouteConstraint { From = here, Line = segment.Line, To = segment.To });
            choices.Add(split);
        }
        if (openStart)
        {
            var before = new List<RouteConstraint>(sections);
            before.Insert(0, new RouteConstraint { From = here, To = sections[0].From });
            choices.Add(before);
        }
        if (openEnd)
        {
            var after = new List<RouteConstraint>(sections);
            after.Add(new RouteConstraint { From = sections.Last().To, To = here });
            choices.Add(after);
        }
        var possibilities = choices.Select(ConnectSections).Where(p => p != null);
        // A departure-only or arrival-only seed helps choose between the two
        // legal attachments when neither global endpoint was published.
        return possibilities.OrderBy(p => (string.IsNullOrEmpty(seed.Arrival) && !string.IsNullOrEmpty(seed.Departure)
                    && p.Stops[0] != here) || (string.IsNullOrEmpty(seed.Departure) && !string.IsNullOrEmpty(seed.Arrival)
                    && p.Stops.Last() != here) ? 1 : 0)
            .ThenBy(p => p.Tracks.Count).FirstOrDefault();
    }

    private RequiredPath ConnectSections(List<RouteConstraint> sections)
    {
        var path = JoinDirectedSections(sections);
        if (path != null) return path;
        var reverse = sections.AsEnumerable().Reverse().Select(s => new RouteConstraint {
            From = s.To, Line = s.Line, To = s.From }).ToList();
        path = JoinDirectedSections(reverse);
        if (path != null) { path.Stops.Reverse(); path.Tracks.Reverse(); }
        return path;
    }

    private RequiredPath JoinDirectedSections(List<RouteConstraint> sections)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal) { sections[0].From };
        if (sections.Any(s => !anchors.Add(s.To))) return null;
        // Reserve the interior of named intervals as well as their endpoints.
        // A connector cannot cut through a compulsory segment before entering it.
        var reserved = new HashSet<string>(anchors);
        foreach (var s in sections.Where(s => s.Line != null))
        {
            int[] tracks;
            var named = graph.FindSegment(s.From, s.To, out tracks, anchors, seed.Train, null, -1, s.Line, null,ban:SeedBan);
            if (named == null) return null;
            reserved.UnionWith(named);
        }
        var visited = new HashSet<string> { sections[0].From };
        var path = new RequiredPath();
        path.Stops.Add(sections[0].From);
        int incoming = -1;
        for (int i = 0; i < sections.Count; i++)
        {
            var s = sections[i];
            var blocked = new HashSet<string>(s.Line == null ? reserved : anchors);
            blocked.UnionWith(visited);
            string outgoing = i + 1 < sections.Count ? sections[i + 1].Line : null;
            int[] tracks;
            string previous = path.Stops.Count > 1 ? path.Stops[path.Stops.Count-2] : null;
            var nodes = graph.FindSegment(s.From, s.To, out tracks, blocked, seed.Train, null, incoming, s.Line, outgoing, previous,ban:SeedBan);
            if (nodes == null || nodes.Skip(1).Any(code => !visited.Add(code))) return null;
            path.Stops.AddRange(nodes.Skip(1));
            path.Tracks.AddRange(tracks);
            incoming = tracks.Last();
        }
        return path;
    }

    private bool ConstraintAllowsEnd(string code, int order)
    {
        if (!HasConstraints || !constraintStops.Contains(code)) return true;
        var path = lines[constraintLine];
        return code == (order < 0 ? path[0] : path[path.Length - 1]);
    }

    private void ExtendConstraintRoute(Leg leg, int order, string anchor, int early, int late, int turns)
    {
        if (order == 0 || (order < 0 ? State.OriginCode ?? origin : State.DestinationCode ?? destination) == Code(leg)) return;
        int incoming = PhysicalLine(leg);
        string here = Code(leg);
        directedCorridors.Remove(order);
        foreach (var position in graph.Positions[here])
        {
            if (graph.TrainForbids(seed.Train,position.Line,here,here)) continue;
            if (!graph.CanChangeLine(here, incoming, position.Line)) continue;
            for (int step = -1; step <= 1; step += 2)
                Continue(leg, position.Line, position.Index + step, step, order, anchor, early, late,
                    turns + (position.Line == incoming ? 0 : 1));
        }
    }

    private void AddConfirmedOuterArm(int direction)
    {
        Leg arm, previous;
        if (!roots.TryGetValue(direction, out arm) ||
            (witnessRoots.TryGetValue(direction, out previous) && previous == arm)) return;
        witnessRoots[direction] = arm;
        var outward = new List<string>();
        var tracks = new List<int>();
        var leg = arm;
        while (leg != null && !constraintStops.Contains(Code(leg)))
        {
            outward.Add(Code(leg));
            tracks.Add(PhysicalLine(leg));
            leg = leg.Parent;
        }
        if (outward.Count == 0) return;
        outward.Add(leg == null ? seed.StationCode : Code(leg));
        outward.Reverse();
        tracks.Reverse();
        var stops = constraintWitness.Stops;
        int at = outward.IndexOf(direction < 0 ? stops[0] : stops.Last());
        if (at < 0 || at >= tracks.Count) return;
        var extra = outward.Skip(at + 1).ToList();
        if (extra.Any(stops.Contains)) return;
        var edges = tracks.Skip(at).ToList();
        int previousLine = direction < 0 ? constraintWitness.Tracks[0] : constraintWitness.Tracks.Last();
        if (!graph.CanChangeLine(outward[at], previousLine, edges[0])) return;
        string inward = direction < 0 ? stops[1] : stops[stops.Count-2];
        if (graph.ConflictingTurn(inward,outward[at],extra[0],previousLine,edges[0])) return;
        if (direction < 0)
        {
            extra.Reverse(); edges.Reverse();
            stops.InsertRange(0, extra);
            constraintWitness.Tracks.InsertRange(0, edges);
        }
        else
        {
            stops.AddRange(extra);
            constraintWitness.Tracks.AddRange(edges);
        }
    }

    private bool CanTestConstraintGap(string from, string to)
    {
        AddConfirmedOuterArm(-1);
        AddConfirmedOuterArm(1);
        var stops = constraintWitness.Stops;
        int a = stops.IndexOf(from), b = stops.IndexOf(to);
        if (a < 0 || b <= a) return false;
        foreach (var section in State.Constraints)
        {
            int begin = stops.IndexOf(section.From), end = stops.IndexOf(section.To);
            if (begin < 0 || end <= begin || (a < end && b > begin)) return false;
        }
        // The seed or another confirmed stop cannot disappear if its time was ambiguous.
        return !found.Values.Any(r => !r.InferredRenumbering &&
            stops.IndexOf(r.StationCode, a + 1, b - a - 1) >= 0);
    }

    // Endpoints and times alone cannot authorise a detour. Its physical tracks must
    // connect to the preserved prefix/suffix at legal junctions without revisiting either.
    private bool AllowConstraintGap(string[] path, int[] tracks)
    {
        var stops = constraintWitness.Stops;
        int a = stops.IndexOf(path[0]), b = stops.IndexOf(path.Last());
        if (!CanTestConstraintGap(path[0], path.Last())) return false;
        if ((a > 0 && !graph.CanChangeLine(path[0], constraintWitness.Tracks[a-1], tracks[0])) ||
            (b < stops.Count - 1 && !graph.CanChangeLine(path.Last(), tracks.Last(), constraintWitness.Tracks[b])))
            return false;
        if ((a > 0 && graph.ConflictingTurn(stops[a-1],path[0],path[1],constraintWitness.Tracks[a-1],tracks[0])) ||
            (b < stops.Count-1 && graph.ConflictingTurn(path[path.Length-2],path.Last(),stops[b+1],tracks.Last(),constraintWitness.Tracks[b])))
            return false;
        for (int i = 1; i < path.Length - 1; ++i)
        {
            int original = stops.IndexOf(path[i]);
            if (original >= 0 && (original <= a || original >= b)) return false;
        }
        return true;
    }

    private void RememberConstraintGap(string[] path, int[] tracks)
    {
        var stops = constraintWitness.Stops;
        int a = stops.IndexOf(path[0]), b = stops.IndexOf(path.Last());
        stops.RemoveRange(a+1, b-a-1);
        stops.InsertRange(a+1, path.Skip(1).Take(path.Length-2));
        constraintWitness.Tracks.RemoveRange(a, b-a);
        constraintWitness.Tracks.InsertRange(a, tracks);
    }
}
