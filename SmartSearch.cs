using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public enum RouteSearchMode { Legacy, AlongLine, ToDestination }

// A journal of successful station lookups is sufficient to replay the deterministic frontier.
// A pending or interrupted lookup is never journaled.
public sealed class SmartSearchState
{
    public int PlannerRevision { get; set; }
    public string Version { get; set; }
    public string Seed { get; set; }
    public RouteSearchMode SearchMode { get; set; }
    public string OriginCode { get; set; }
    public string DestinationCode { get; set; }
    public string[] Waypoints { get; set; }
    public string[] SegmentLines { get; set; }
    public RouteConstraint[] Constraints { get; set; }
    public List<SmartObservation> Observations { get; set; }
    public List<RailRow> VerifiedStops { get; set; }
    public string PendingDeferredStation { get; set; }
    public List<string> DeferredStations { get; set; }
    public string ReferenceDate { get; set; }
    public string[] ReferenceStations { get; set; }
    public string[] ReferenceEarlierStations { get; set; }

    internal bool SameRoute(SmartSearchState other)
    {
        return SearchMode == other.SearchMode && string.Equals(OriginCode ?? "", other.OriginCode ?? "", StringComparison.OrdinalIgnoreCase)
            && string.Equals(DestinationCode ?? "", other.DestinationCode ?? "", StringComparison.OrdinalIgnoreCase)
            && RouteConstraint.Same(Constraints, other.Constraints)
            && (Waypoints ?? new string[0]).Select(StationCatalog.CurrentNode)
                .SequenceEqual((other.Waypoints ?? new string[0]).Select(StationCatalog.CurrentNode))
            && (SegmentLines ?? new string[0]).SequenceEqual(other.SegmentLines ?? new string[0]);
    }
}

public sealed class SmartObservation
{
    public string Code { get; set; }
    public List<RailRow> Matches { get; set; }
    public bool RetainVerifiedStop { get; set; }
}

internal sealed class SmartRailGraph
{
    internal sealed class Position
    {
        internal int Line, Index;
    }

    internal readonly List<string[]> Lines = new List<string[]>();
    internal readonly List<string> Names = new List<string>();
    internal readonly List<bool> ConnectorOnly = new List<bool>();
    private readonly HashSet<int> shortLinks = new HashSet<int>();
    internal readonly List<int> AwayFromBeijing = new List<int>();
    private readonly MileageRouting mileage;
    internal readonly Dictionary<string, List<Position>> Positions = new Dictionary<string, List<Position>>();
    private readonly Dictionary<string,string> trackStationNames;
    internal readonly Dictionary<string,string> NodeCodes;
    internal readonly EmuCorridors Emu;

    internal string NodeName(string code) { return trackStationNames[code]; }

    internal bool TrainForbids(string train,int line,string from,string to,TrunkBan ban=TrunkBan.None)
    {
        if(ban==TrunkBan.None)ban=TrunkRules.For(train,null);
        return (ban!=TrunkBan.None && TrunkRules.Conflict(ban,Names[line],NodeName(from),NodeName(to))!=null) ||
            ParallelSection.RequiresJinghu(train) &&
            ParallelSection.RestrictedLineMessage(Names[line],NodeName(from),NodeName(to))!=null;
    }

    internal string FindNode(string input)
    {
        string value=StationCatalog.CurrentNode((input??"").Trim());
        if(Positions.ContainsKey(value))return value;
        string code;
        string name=StationCatalog.GraphName(value,NodeCodes.ContainsKey);
        if(NodeCodes.TryGetValue(name,out code))return code;
        code=SmartSearch.ResolveEndpoint(name);
        return code!=null && Positions.ContainsKey(code) ? code : null;
    }
    private readonly HashSet<string> restrictedStations;
    internal readonly string Version;
    internal readonly int WebsiteLineCount, SupplementCount;
    private readonly Dictionary<string, HashSet<long>> transfers = new Dictionary<string, HashSet<long>>();
    private static readonly Lazy<HashSet<string>> EmbeddedTransfers = new Lazy<HashSet<string>>(() => {
        var result = new HashSet<string>(StringComparer.Ordinal);
        using (var stream = typeof(SmartRailGraph).Assembly.GetManifestResourceStream("rail-junctions.tsv"))
        {
            if (stream == null) return result;
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string row;
                while ((row = reader.ReadLine()) != null)
                {
                    var fields = row.Split('\t');
                    if (fields.Length != 3) throw new InvalidDataException("内置接算线路资料格式有误。");
                    result.Add(TransferKey(fields[0], fields[1], fields[2]));
                }
            }
        }
        return result;
    });
    internal static readonly Lazy<SmartRailGraph> Embedded = new Lazy<SmartRailGraph>(()=>ReadEmbedded(true,true,true));
    internal static readonly Lazy<SmartRailGraph> BeforeXinggong = new Lazy<SmartRailGraph>(()=>ReadEmbedded(true,true));
    internal static readonly Lazy<SmartRailGraph> BeforeChengyang = new Lazy<SmartRailGraph>(()=>ReadEmbedded(true));
    internal static readonly Lazy<SmartRailGraph> BeforeLinks = new Lazy<SmartRailGraph>(()=>ReadEmbedded(false));

    private static SmartRailGraph ReadEmbedded(bool throughLinks,bool chengyang=false,bool xinggong=false)
    {
        using (var stream = typeof(SmartSearch).Assembly.GetManifestResourceStream("rail-lines.tsv"))
        {
            if (stream == null) throw new InvalidDataException("程序缺少线路站序资料。");
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string text=reader.ReadToEnd();
                return new SmartRailGraph(text,MileageRouting.ForTopology(text),null,false,false,throughLinks,chengyang,xinggong);
            }
        }
    }

    internal SmartRailGraph(string tsv) : this(tsv, MileageRouting.ForTopology(tsv), null) { }

    internal SmartRailGraph(string tsv, MileageRouting distances, string persistedVersion)
        : this(tsv, distances, persistedVersion, false) { }

    internal SmartRailGraph(string tsv, MileageRouting distances, string persistedVersion, bool supplement)
        : this(tsv, distances, persistedVersion, supplement, supplement) { }

    internal SmartRailGraph(string tsv, MileageRouting distances, string persistedVersion, bool supplement, bool reviseStations, bool throughLinks=false,bool chengyang=false,bool xinggong=false)
    {
        mileage = distances;
        var marked = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> mapPairs = null;
        using (var sha = SHA256.Create())
            Version = persistedVersion ?? ("4-" + Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(tsv))));
        using (var reader = new StringReader(tsv))
        {
            string row;
            while ((row = reader.ReadLine()) != null)
            {
                if (persistedVersion != null && row.StartsWith("# sources\t", StringComparison.Ordinal))
                {
                    string[] parts = row.Split('\t');
                    if (parts.Length != 3 || !int.TryParse(parts[1], out WebsiteLineCount) || WebsiteLineCount <= 0 ||
                        !int.TryParse(parts[2], out SupplementCount) || SupplementCount < 0)
                        throw new InvalidDataException("客里表目录记录不完整。");
                    continue;
                }
                if (row == "# map-junctions-v1")
                {
                    if (mapPairs != null) throw new InvalidDataException("接算图换线目录重复。");
                    mapPairs = new HashSet<string>(StringComparer.Ordinal);
                    continue;
                }
                if (row.StartsWith("# map-node\t", StringComparison.Ordinal))
                {
                    // Expand each node separately: two graph IDs may display the same station name.
                    string[] parts = row.Split('\t');
                    if (mapPairs == null || parts.Length < 5) throw new InvalidDataException("接算图换线节点不完整。");
                    for (int i = 3; i < parts.Length; ++i)
                        for (int j = i + 1; j < parts.Length; ++j)
                            mapPairs.Add(TransferKey(parts[2], parts[i], parts[j]));
                    continue;
                }
                if (row.StartsWith("# junctions\t", StringComparison.Ordinal))
                {
                    string[] parts = row.Split('\t');
                    if (parts.Length < 2 || parts[1].Length == 0 || marked.ContainsKey(parts[1]))
                        throw new InvalidDataException("接算站标记缺少线路或有重复线路。");
                    marked.Add(parts[1], new HashSet<string>(parts.Skip(2).Select(StationCatalog.CurrentNode), StringComparer.Ordinal));
                    continue;
                }
                if (row.Length == 0 || row[0] == '#') continue;
                string[] cells = row.Split('\t');
                if (cells.Length < 3) throw new InvalidDataException("线路资料缺少站序。");
                string[] stops = cells.Skip(1).Select(StationCatalog.CurrentNode).ToArray();
                if (stops.Any(s => s.Length == 0)) throw new InvalidDataException("线路资料含有空站码。");
                Lines.Add(stops);
                Names.Add(cells[0]);
            }
        }
        if (Lines.Count == 0 || (persistedVersion != null && WebsiteLineCount == 0))
            throw new InvalidDataException("线路资料为空或缺少网站线路目录。");
        if (supplement) SupplementCount += SupplementChengdu(marked);
        var extraPairs = new HashSet<string>(StringComparer.Ordinal);
        if (reviseStations) SupplementCount += SupplementStations(marked, mapPairs, extraPairs);
        bool addXinggong=xinggong || (reviseStations && Version.EndsWith("+stations7",StringComparison.Ordinal));
        bool addChengyang=addXinggong || chengyang || (reviseStations && Version.EndsWith("+stations6",StringComparison.Ordinal));
        if (mileage!=null && (addChengyang || throughLinks || (reviseStations && Version.EndsWith("+stations5",StringComparison.Ordinal))))
        {
            SupplementCount+=SupplementThroughLinks(extraPairs);
            if (addChengyang)InfillChengyang();
            if (addXinggong)SupplementCount+=SupplementXinggong(extraPairs);
            if (persistedVersion==null)Version+=addXinggong?"+links3":addChengyang?"+links2":"+links1";
        }
        for (int line = 0; line < Lines.Count; ++line)
        {
            string[] stops = Lines[line];
            ConnectorOnly.Add(stops.All(s => s.StartsWith("@", StringComparison.Ordinal)));
            // The through movement 贵阳—秦祺村所—双龙南—孟关 uses one short
            // connector, just like 上牛 and 小新. Its passenger endpoint must
            // not add a second transfer penalty or cease to be a real stop.
            bool qinshuang = Names[line]=="秦双联络线" && stops.Length==2 &&
                stops.Contains("@秦祺村所") && stops.Contains("SNE");
            if (qinshuang || Names[line]=="石家庄西北联络线" || Names[line]=="向东D2线" || Names[line]=="邢贡联络线" || (mileage!=null && stops.Length==2 && ConnectorOnly[line] &&
                Names[line].Contains("联络") && stops.All(s=>s.EndsWith("所",StringComparison.Ordinal)) &&
                mileage.Distance(line,0,1)<=10))
                shortLinks.Add(line);
            // This zero-mile tariff link joins two passenger facilities,
            // not two tracks. Keep the mileage row and its index intact.
            if(Names[line]=="花都联络" && stops.Length==2 &&
               ((stops[0]=="HAA" && stops[1]=="GBQ") || (stops[1]=="HAA" && stops[0]=="GBQ")))continue;
            for (int i = 0; i < stops.Length; ++i)
            {
                List<Position> places;
                if (!Positions.TryGetValue(stops[i], out places))
                    Positions.Add(stops[i], places = new List<Position>());
                places.Add(new Position { Line = line, Index = i });
            }
        }
        NodeCodes = MapRouteChoices.NamedNodes(this).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        trackStationNames = NodeCodes.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        Emu = new EmuCorridors(this);
        IndexTransfers(marked, mapPairs, extraPairs);
        restrictedStations = new HashSet<string>(trackStationNames.Where(p => StationTrackTurns.HasRestrictionAt(p.Value))
            .Select(p => p.Key), StringComparer.Ordinal);
        // A Beijing terminus is a direct orientation anchor. Else use the two ends'
        // relative network distance only when they are clearly separated.
        var distance = new Dictionary<string, int>();
        var queue = new Queue<string>();
        foreach (string terminal in new[] {"BJP","BXP","VNP","VAP","IFP","FTP"})
            if (Positions.ContainsKey(terminal)) { distance[terminal] = 0; queue.Enqueue(terminal); }
        while (queue.Count > 0)
        {
            string here = queue.Dequeue();
            foreach (Position at in Positions[here])
                for (int step = -1; step <= 1; step += 2)
                {
                    int i = at.Index + step;
                    if (i < 0 || i >= Lines[at.Line].Length) continue;
                    string next = Lines[at.Line][i];
                    if (distance.ContainsKey(next)) continue;
                    distance.Add(next, distance[here] + 1);
                    queue.Enqueue(next);
                }
        }
        foreach (string[] line in Lines)
        {
            int a, b;
            AwayFromBeijing.Add(distance.TryGetValue(line[0], out a) && distance.TryGetValue(line[line.Length-1], out b)
                && (a == 0 || b == 0 || Math.Abs(b - a) >= 3) ? Math.Sign(b - a) : 0);
        }
    }

    // Insert the missing stop on each alignment, without inventing a
    // crossover. Keep original distances and respect updated source rows.
    private void InfillChengyang()
    {
        for(int i=0;i<Names.Count;i++)
        {
            if(Names[i]=="青荣城际线" || Names[i]=="青荣城际铁路")
                InfillStop(i,"@刘家所","@柘车河所","CEK","@城阳",9,9);
            // 青岛北 is at the same chainage on 胶济 and 胶济客专.
            if(Names[i]=="胶济线")
                InfillStop(i,"CEK","@四方","QHK","@青岛北",16,9);
        }
    }

    private void InfillStop(int line,string from,string to,string code,string alias,int first,int second)
    {
        var stops=new List<string>(Lines[line]);
        int a=stops.IndexOf(from), b=stops.IndexOf(to);
        if(a<0 || b<0 || Math.Abs(a-b)!=1 || stops.Contains(code) || stops.Contains(alias) ||
            mileage.Distance(line,a,b)!=first+second)return;
        mileage.InsertJunction(line,Math.Min(a,b),a<b ? first : second);
        stops.Insert(Math.Max(a,b),code);
        Lines[line]=stops.ToArray();
    }

    // 石德 west <-> 京九 north via the two surveyed turnouts west of
    // 衡水. The new through nodes are not passenger stops. Preserve the
    // published mileage of both main lines, including in reversed tables.
    private int SupplementXinggong(HashSet<string> pairs)
    {
        const string chord="邢贡联络线", gong="@贡家台", xing="@邢家村";
        int shide=Names.IndexOf("石德线"), jingjiu=Names.IndexOf("京九线");
        if(shide<0 || jingjiu<0 || Names.Contains(chord) || Names.Contains("邢贡线") ||
            Lines.Any(l=>l.Contains(gong) && l.Contains(xing)))return 0;
        if(!CanInfill(shide,"ENP",gong,47) || !CanInfill(jingjiu,"OZP",xing,35))return 0;
        InfillStop(shide,"ENP","HSP",gong,gong,36,11);
        InfillStop(jingjiu,"OZP","HSP",xing,xing,24,11);
        Names.Add(chord);
        Lines.Add(new[]{gong,xing});
        mileage.AppendLink(chord,8);
        pairs.Add(TransferKey(gong,chord,"石德线"));
        pairs.Add(TransferKey(xing,chord,"京九线"));
        return 1;
    }

    private bool CanInfill(int line,string westOrNorth,string station,int total)
    {
        var row=Lines[line];
        int i=Array.IndexOf(row,westOrNorth), j=Array.IndexOf(row,"HSP");
        if(i<0 || j<0)return false;
        int k=Array.IndexOf(row,station);
        if(k>=0)return Math.Min(i,j)<k && k<Math.Max(i,j);
        return Math.Abs(i-j)==1 && mileage.Distance(line,i,j)==total;
    }

    // Routing distances in km, rounded from the mapped links. Keep the
    // published end-to-end mileage, station calls and old checkpoint indices.
    private int SupplementThroughLinks(HashSet<string> pairs)
    {
        int added=0;
        const string northwest="石家庄西北联络线", east="向东D2线";
        int main=Names.IndexOf("京广线"), west=Names.IndexOf("石太线");
        if(main>=0 && west>=0 && Lines[west].Contains("VVP") && !Names.Contains(northwest))
        {
            var stops=new List<string>(Lines[main]);
            int a=stops.IndexOf("ZDP"), b=stops.IndexOf("SJP");
            if(a>=0 && b>=0 && Math.Abs(b-a)==1 && !stops.Contains("@柳辛庄") &&
                mileage.Distance(main,a,b)==18)
            {
                stops.Insert(Math.Max(a,b),"@柳辛庄");
                mileage.InsertJunction(main,Math.Min(a,b),a<b?8:10);
                Lines[main]=stops.ToArray();
            }
            if(stops.Contains("@柳辛庄"))
            {
                Names.Add(northwest);
                Lines.Add(new[]{"@柳辛庄","VVP"});
                mileage.AppendLink(northwest,6);
                pairs.Add(TransferKey("@柳辛庄",northwest,"京广线"));
                pairs.Add(TransferKey("VVP",northwest,"石太线"));
                // The 石获 approach uses the same 获鹿 side of the west throat.
                pairs.Add(TransferKey("VVP",northwest,"石获线"));
                ++added;
            }
        }
        int eastWest=Names.IndexOf("沪昆线"),south=Names.IndexOf("京九线");
        if(eastWest>=0 && south>=0 && Lines[eastWest].Contains("@梁家渡") &&
            Lines[south].Contains("@向塘西") && !Names.Contains(east) &&
            !Lines.Any(l=>l.Contains("@梁家渡") && l.Contains("@向塘西")))
        {
            Names.Add(east);
            Lines.Add(new[]{"@梁家渡","@向塘西"});
            mileage.AppendLink(east,7);
            pairs.Add(TransferKey("@梁家渡",east,"沪昆线"));
            pairs.Add(TransferKey("@向塘西",east,"京九线"));
            ++added;
        }
        return added;
    }

    // Older website snapshots already contain their own supplementary lines.
    // Enrich only the missing Chengdu connections in memory. An explicit
    // website line and its own station/line pair table take precedence.
    private int SupplementChengdu(Dictionary<string, HashSet<string>> marked)
    {
        var source = Embedded.Value;
        int added = 0;
        foreach (string name in new[] {"成花线","十院联络线","成都北环线","旗公联络线"})
        {
            if (Names.Contains(name)) continue;
            int row = source.Names.IndexOf(name);
            Names.Add(name);
            Lines.Add((string[])source.Lines[row].Clone());
            mileage.AppendFrom(source.mileage, row);
            ++added;
        }
        if (!marked.ContainsKey("成花线"))
        {
            Infill(source, marked, "达成线", "@金堂", "@龙潭寺");
            Infill(source, marked, "成昆线成攀段", "@公兴", "@普兴");
        }
        if (!marked.ContainsKey("十院联络线")) Infill(source, marked, "成渝线", "@龙潭寺", "@石板滩");
        // A junction marked only on a newly supplied branch would otherwise
        // be rejected before the embedded transfer-pair check.
        foreach (var row in new[] {new[]{"宝成线","@青白江","成都北环线"},
            new[]{"川青线青黄段","@青白江","成都北环线"},new[]{"成昆线成攀段","@公兴","旗公联络线"}})
            if (marked.ContainsKey(row[0]) && !marked.ContainsKey(row[2])) marked[row[0]].Add(row[1]);
        return added;
    }

    // Apply corrections to a verified download in memory. Keep the order,
    // mileage and junction choices of any newer website sections intact.
    private int SupplementStations(Dictionary<string, HashSet<string>> marked, HashSet<string> mapPairs,
        HashSet<string> extraPairs)
    {
        bool firstVersion = Version.EndsWith(SettlementDataStore.FirstStationRevision, StringComparison.Ordinal);
        bool secondVersion = Version.EndsWith(SettlementDataStore.SecondStationRevision, StringComparison.Ordinal);
        bool thirdVersion = Version.EndsWith(SettlementDataStore.ThirdStationRevision, StringComparison.Ordinal);
        // A saved search stores line and point indices. Even the earlier "add"
        // rows must use the station order of that specific revision.
        var source = firstVersion ? SettlementDataStore.NationalEmbedded.Value :
            secondVersion ? SettlementDataStore.BeforeYixing.Value :
            thirdVersion ? SettlementDataStore.BeforeReview.Value : Embedded.Value;
        if (source == null) throw new InvalidDataException("此断点需要的历史线路表不可用。");
        int added = 0;
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var stream = typeof(SmartRailGraph).Assembly.GetManifestResourceStream("rail-revisions.tsv"))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            string text;
            while ((text = reader.ReadLine()) != null)
            {
                string[] r = text.Split('\t');
                string line = r[1];
                if (r[0] == "revision")
                {
                    if (firstVersion || (secondVersion && line=="3") || (thirdVersion && line=="4")) break;
                    continue;
                }
                switch (r[0])
                {
                    case "add":
                        if (Names.Contains(line)) break;
                        int index = source.Names.IndexOf(line);
                        Names.Add(line);
                        Lines.Add((string[])source.Lines[index].Clone());
                        mileage.AppendFrom(source.mileage, index);
                        ++added;
                        break;
                    case "join":
                        // Only the named pair can use this supplemental link.
                        // Two website lines still require the website's own junction.
                        extraPairs.Add(TransferKey(r[1], r[2], r[3]));
                        break;
                    case "infill":
                        Infill(source, null, line, r[2], r[3]);
                        break;
                    case "extend":
                        ExtendEnd(source,line,r[2],r[3]);
                        break;
                    case "skip":
                        string[] oldRoute = r[2].Split(' ');
                        int[] oldLengths = r[3].Split(' ').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        for (int i=0; i<Names.Count; ++i)
                        {
                            if (Names[i] != line) continue;
                            int m = Array.IndexOf(Lines[i],oldRoute[1]);
                            if (m <= 0 || m+1 >= Lines[i].Length) continue;
                            int dir = Lines[i][m-1] == oldRoute[0] ? 1 : -1;
                            if (Lines[i][m-dir] != oldRoute[0] || Lines[i][m+dir] != oldRoute[2] ||
                                mileage.Distance(i,m-dir,m) != oldLengths[0] || mileage.Distance(i,m,m+dir) != oldLengths[1]) continue;
                            Lines[i] = Lines[i].Where((s,j) => j != m).ToArray();
                            mileage.RemovePoint(i,m);
                        }
                        break;
                    case "order":
                        // Same junctions, reversed order. Their transfer flags stay
                        // with the junction names. Only adjust an exact old profile.
                        string[] pattern = r[2].Split(' ');
                        int[] oldSpans = r[3].Split(' ').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        int refLine = source.Names.IndexOf(line);
                        int refStart = Array.IndexOf(source.Lines[refLine],pattern[0]);
                        for (int i=0; i<Names.Count; ++i)
                        {
                            if (Names[i] != line) continue;
                            int start = Array.IndexOf(Lines[i],pattern[0]);
                            int last = Array.IndexOf(Lines[i],pattern[3]);
                            if (start < 0 || last < 0 || Math.Abs(last-start) != 3) continue;
                            int dir = Math.Sign(last-start);
                            if (Lines[i][start+dir] != pattern[1] || Lines[i][start+2*dir] != pattern[2] ||
                                oldSpans.Where((d,j) => mileage.Distance(i,start+dir*j,start+dir*(j+1)) != d).Any()) continue;
                            Lines[i][start+dir] = pattern[2];
                            Lines[i][start+2*dir] = pattern[1];
                            mileage.AlignInterval(i,start,dir,source.mileage,refLine,refStart);
                        }
                        break;
                    case "distance":
                        int[] spans = r[3].Split(' ').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        int original = source.Names.IndexOf(line);
                        string[] reference = source.Lines[original];
                        int at = Array.IndexOf(reference,r[2]);
                        for (int i=0; i<Names.Count; ++i)
                        {
                            if (Names[i] != line) continue;
                            int m = Array.IndexOf(Lines[i],r[2]);
                            if (m <= 0 || m+1 >= Lines[i].Length) continue;
                            int step = Lines[i][m-1] == reference[at-1] ? 1 : -1;
                            if (Lines[i][m-step] == reference[at-1] && Lines[i][m+step] == reference[at+1])
                                mileage.CorrectInterval(i,m,step,spans[0],spans[1],spans[2]);
                        }
                        break;
                    case "rename":
                    case "sequence":
                        string[] before = r[2].Split(' '), after = r[3].Split(' ');
                        for (int i=0; i<Names.Count; ++i)
                        {
                            if (Names[i] != line) continue;
                            string[] row = Lines[i];
                            int start = Array.IndexOf(row, before[0]);
                            if (start < 0 || Array.LastIndexOf(row,before[0]) != start ||
                                after.Except(before).Any(row.Contains)) continue;
                            if (before.Length == 1)
                            {
                                // The same old name can also refer to a new station.
                                // A matching line alone is insufficient on newer downloads.
                                string[] expected = source.Lines[source.Names.IndexOf(line)];
                                int k = Array.IndexOf(expected,after[0]);
                                if (k < 0 || !((k > 0 && row.Contains(expected[k-1])) ||
                                    (k+1 < expected.Length && row.Contains(expected[k+1])))) continue;
                            }
                            int step = 1;
                            if (before.Length > 1 && (start+1 >= row.Length || row[start+1] != before[1])) step = -1;
                            if (start + step*(before.Length-1) < 0 ||
                                !before.Select((n,j) => row[start+step*j] == n).All(v => v)) continue;
                            HashSet<string> flags;
                            marked.TryGetValue(line, out flags);
                            var prior = flags == null ? null : new HashSet<string>(flags);
                            if (flags != null) flags.ExceptWith(before);
                            for (int j=0; j<before.Length; ++j)
                            {
                                row[start+step*j] = after[j];
                                changed[line+"\t"+before[j]] = after[j];
                                if (prior != null && prior.Contains(before[j])) flags.Add(after[j]);
                            }
                        }
                        break;
                    default: throw new InvalidDataException("未知的站序更新类型。");
                }
            }
        }
        // A former name can still belong to a different station elsewhere.
        // Move a downloaded transfer only if both lines agree on the new node.
        if (mapPairs != null && changed.Count != 0)
            foreach (string key in mapPairs.ToArray())
            {
                string[] pair = key.Split('\t');
                string a,b;
                bool first = changed.TryGetValue(pair[1]+"\t"+pair[0], out a);
                bool second = changed.TryGetValue(pair[2]+"\t"+pair[0], out b);
                if (!first && !second) continue;
                mapPairs.Remove(key);
                if (first && second && a == b) mapPairs.Add(TransferKey(a,pair[1],pair[2]));
            }
        return added;
    }

    // Match the old terminal and its neighbour, including reversed downloads.
    // A longer or diverging website route always wins over a local extension.
    private void ExtendEnd(SmartRailGraph source,string line,string original,string terminal)
    {
        int row=source.Names.IndexOf(line);
        string[] full=source.Lines[row];
        int start=Array.IndexOf(full,original), end=Array.IndexOf(full,terminal);
        int dir=Math.Sign(end-start);
        if(start<0 || end<0 || dir==0 || start-dir<0 || start-dir>=full.Length) return;
        string[] extra=Enumerable.Range(1,Math.Abs(end-start)).Select(n=>full[start+dir*n]).ToArray();
        for(int i=0;i<Names.Count;i++)
        {
            if(Names[i]!=line)continue;
            string[] old=Lines[i];
            bool prepend=old[0]==original;
            if(!prepend && old[old.Length-1]!=original)continue;
            if(old[prepend?1:old.Length-2]!=full[start-dir] || extra.Any(old.Contains))continue;
            mileage.ExtendEnd(i,prepend,source.mileage,row,start,end);
            Lines[i]=prepend ? extra.Reverse().Concat(old).ToArray() : old.Concat(extra).ToArray();
        }
    }

    private void Infill(SmartRailGraph source, Dictionary<string, HashSet<string>> marked,
        string line, string left, string right)
    {
        int row = source.Names.IndexOf(line);
        string[] full = source.Lines[row];
        int a = Array.IndexOf(full,left), b = Array.IndexOf(full,right);
        if (a < 0 || b <= a+1) return;
        for (int i=0; i<Names.Count; ++i)
        {
            if (Names[i]!=line) continue;
            var stops = new List<string>(Lines[i]);
            int x = stops.IndexOf(left), y = stops.IndexOf(right);
            if (x<0 || y<0 || Math.Abs(x-y)!=1) continue;
            var middle = full.Skip(a+1).Take(b-a-1).ToList();
            if (middle.Any(stops.Contains)) continue;
            if (x>y) middle.Reverse();
            stops.InsertRange(Math.Min(x,y)+1,middle);
            mileage.SplitInterval(i,Math.Min(x,y),source.mileage,row,x<y?a:b,x<y?b:a);
            Lines[i] = stops.ToArray();
            if (marked != null && marked.ContainsKey(line)) marked[line].UnionWith(middle);
        }
    }

    private static string TransferKey(string code, string a, string b)
    {
        code = StationCatalog.CurrentNode(code);
        // Keep the published names for display, but let a downloaded
        // “杭昌高铁” row match the 黄山北 junction stored as “杭昌高速线”.
        if(code=="SQH" || code=="COH")
        {
            a=ParallelSection.ShangheLineFamily(a);
            b=ParallelSection.ShangheLineFamily(b);
        }
        else if(code=="NYH" || code=="NRH")
        {
            a=ParallelSection.LineFamily(a);
            b=ParallelSection.LineFamily(b);
        }
        return string.CompareOrdinal(a, b) <= 0 ? code + "\t" + a + "\t" + b : code + "\t" + b + "\t" + a;
    }

    private static long LinePair(int a, int b)
    {
        return ((long)Math.Min(a,b) << 32) | (uint)Math.Max(a,b);
    }

    private void IndexTransfers(Dictionary<string, HashSet<string>> marked, HashSet<string> mapPairs,
        HashSet<string> extraPairs)
    {
        foreach (var station in Positions)
        {
            string code = station.Key;
            var places = station.Value;
            for (int i = 0; i < places.Count; i++)
                for (int j = i + 1; j < places.Count; j++)
                {
                    var a = places[i]; var b = places[j];
                    if (a.Line == b.Line) continue;
                    string first = Names[a.Line], second = Names[b.Line];
                    // This veto also covers updated mileage data and display-only
                    // searches that intentionally relax uncertain yard geometry.
                    if (ParallelSection.Forbids(NodeName(code), first, second) ||
                        StationTrackTurns.SeparateYards(NodeName(code),first,second)) continue;
                    HashSet<string> aStops, bStops;
                    marked.TryGetValue(first, out aStops);
                    marked.TryGetValue(second, out bStops);
                    bool permitted;
                    if (first == second)
                        permitted = (aStops != null && aStops.Contains(code)) || BranchFork(a, b);
                    else if ((aStops == null || bStops == null) && extraPairs.Contains(TransferKey(code, first, second)))
                        permitted = true;
                    else if ((aStops != null && !aStops.Contains(code)) || (bStops != null && !bStops.Contains(code)))
                        permitted = false;
                    else if (aStops != null && bStops != null)
                        permitted = mapPairs == null || mapPairs.Contains(TransferKey(code, first, second));
                    else
                        permitted = EmbeddedTransfers.Value.Contains(TransferKey(code, first, second));
                    if (!permitted) continue;
                    HashSet<long> pairs;
                    if (!transfers.TryGetValue(code, out pairs)) transfers.Add(code, pairs = new HashSet<long>());
                    pairs.Add(LinePair(a.Line, b.Line));
                }
        }
    }

    private bool BranchFork(Position a, Position b)
    {
        // Two branches of one named line may share several rows. Change branch
        // only at a common end, or where the shared track actually diverges.
        var left = Adjacent(a);
        var right = Adjacent(b);
        return left.Count == 1 && right.Count == 1 && !left.SetEquals(right)
            || left.Overlaps(right) && !left.SetEquals(right);
    }

    private HashSet<string> Adjacent(Position pos)
    {
        var stops = Lines[pos.Line];
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (pos.Index > 0) result.Add(stops[pos.Index-1]);
        if (pos.Index+1 < stops.Length) result.Add(stops[pos.Index+1]);
        return result;
    }

    internal bool CanChangeLine(string code, int fromLine, int toLine)
    {
        HashSet<long> pairs;
        return fromLine == toLine || (transfers.TryGetValue(code, out pairs) && pairs.Contains(LinePair(fromLine, toLine)));
    }

    internal bool HasMileage { get { return mileage != null; } }
    internal bool HasTrackRestriction(string stationCode) { return restrictedStations.Contains(stationCode); }

    internal bool ConflictingTurn(string before, string at, string after, int arrivalLine, int departureLine)
    {
        if(arrivalLine<0 || arrivalLine==departureLine || !restrictedStations.Contains(at))return false;
        string first=null,last=null;
        if(before!=null)trackStationNames.TryGetValue(before,out first);
        if(after!=null)trackStationNames.TryGetValue(after,out last);
        return StationTrackTurns.Check(first, trackStationNames[at], last,
                Names[arrivalLine], Names[departureLine]) == TrackTurn.NoThrough;
    }
    internal int EdgeDistance(int line, int index, int next)
    {
        return mileage == null ? 1 : mileage.Distance(line, index, next);
    }

    private sealed class PathVisit
    {
        internal Position Position;
        internal int ArrivalBucket, JinqinApproach;
        internal PathVisit Parent;
        internal int Cost;
        internal bool TiedPrefix;
        internal List<PathVisit> OtherParents;
    }

    private string CodeAt(PathVisit visit) { return Lines[visit.Position.Line][visit.Position.Index]; }

    // Physical positions in duplicated source rows can represent the same route.
    // Compare station codes and the published name of each traversed line.
    private bool SameMapPath(PathVisit first, PathVisit second)
    {
        while (first != second)
        {
            if (first == null || second == null || CodeAt(first) != CodeAt(second)) return false;
            if (first.Parent != null && second.Parent != null && Names[first.Position.Line] != Names[second.Position.Line]) return false;
            first = first.Parent;
            second = second.Parent;
        }
        return true;
    }

    private string[] UnpackPath(PathVisit visit, out int[] edges)
    {
        edges = null;
        if (visit == null) return null;
        var path = new List<string>();
        var edgeLines = new List<int>();
        for (var v = visit; v != null; v = v.Parent)
        {
            string code = CodeAt(v);
            if (path.Count == 0 || path[path.Count-1] != code) path.Add(code);
            if (v.Parent != null) edgeLines.Add(v.Position.Line);
        }
        path.Reverse();
        edgeLines.Reverse();
        edges = edgeLines.ToArray();
        return path.ToArray();
    }

    internal string[] FindMapPath(string start, string target, out int[] edges, string train, int incomingLine, out bool ambiguous)
    {
        bool ignored;
        return FindMapPathChecked(start,target,out edges,train,incomingLine,out ambiguous,out ignored);
    }

    internal string[] FindMapPathChecked(string start, string target, out int[] edges, string train, int incomingLine,
        out bool ambiguous, out bool encounteredRestriction)
    {
        return FindMapPathFrom(null,start,target,out edges,train,incomingLine,out ambiguous,out encounteredRestriction);
    }

    internal string[] FindMapPathFrom(string previousCode, string start, string target, out int[] edges, string train, int incomingLine,
        out bool ambiguous, out bool encounteredRestriction, string outgoingLine = null, bool passenger = false,
        bool excludeJingjin = false, RouteTurnbacks.Exclusions avoidTurns = null, TrunkBan ban=TrunkBan.None)
    {
        bool encountered = false;
        var first = FindBestVisit(start, target, null, train, null, incomingLine, null, outgoingLine, true, null, int.MaxValue,
            previousCode: previousCode, onConflict: () => encountered = true, passenger: passenger,excludeJingjin:excludeJingjin,avoidTurns:avoidTurns,ban:ban);
        encounteredRestriction = encountered;
        ambiguous = false;
        if (first != null && first.TiedPrefix)
        {
            // Two different loop-free routes must disagree on at least one named edge.
            // Validate a real equal-cost witness before asking about a merged prefix:
            // one earlier branch might already have visited a station in the suffix.
            for (var omit = first; omit.Parent != null; omit = omit.Parent)
            {
                var other = FindBestVisit(start, target, null, train, null, incomingLine, null, outgoingLine, false, omit, first.Cost,
                    previousCode: previousCode, passenger: passenger,excludeJingjin:excludeJingjin,avoidTurns:avoidTurns,ban:ban);
                if (other != null && other.Cost == first.Cost) { ambiguous = true; break; }
            }
        }
        return UnpackPath(first, out edges);
    }

    // Keep an unambiguous approach to a disputed turn for display only.
    // Never use it to establish connectivity or as evidence for other trains.
    internal string[] FindUnverifiedMapPath(string start, string target, out int[] edges, string train, int incomingLine,
        out bool unique,bool excludeJingjin=false,TrunkBan ban=TrunkBan.None)
    {
        var first=FindBestVisit(start,target,null,train,null,incomingLine,null,null,true,null,int.MaxValue,
            checkTracks:false,excludeJingjin:excludeJingjin,ban:ban);
        unique=first!=null && !first.TiedPrefix;
        return UnpackPath(first,out edges);
    }

    internal sealed class MapPathOption
    {
        internal string[] Codes;
        internal int[] Edges;
    }

    internal MapPathOption[] EqualMapPaths(string start, string target, string train, int incomingLine, out bool complete)
    {
        return EqualMapPathsFrom(null,start,target,train,incomingLine,out complete);
    }

    internal MapPathOption[] EqualMapPathsFrom(string previousCode,string start, string target, string train, int incomingLine,
        out bool complete, string outgoingLine = null, bool passenger = false,bool excludeJingjin=false,RouteTurnbacks.Exclusions avoidTurns=null,TrunkBan ban=TrunkBan.None)
    {
        complete = true;
        var first = FindBestVisit(start, target, null, train, null, incomingLine, null, outgoingLine, false, null, int.MaxValue,
            previousCode: previousCode, passenger: passenger,excludeJingjin:excludeJingjin,avoidTurns:avoidTurns,ban:ban);
        if (first == null) return new MapPathOption[0];
        var ordinary = new MapPathOption();
        ordinary.Codes = UnpackPath(first, out ordinary.Edges);
        // Retain every predecessor at the shortest unrestricted walk cost. If the
        // cheapest walk is cheaper than the valid simple route, the DAG cannot
        // certify *all* simple optima; keep the question open.
        var ends = new List<PathVisit>();
        var lower = FindBestVisit(start, target, null, train, null, incomingLine, null, outgoingLine, false, null,
            first.Cost, ends,previousCode,passenger:passenger,excludeJingjin:excludeJingjin,avoidTurns:avoidTurns,ban:ban);
        if (lower == null || lower.Cost != first.Cost) { complete = false; return new[] { ordinary }; }
        var result = new List<MapPathOption>();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        var backwards = new List<PathVisit>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        bool exhausted = true;
        int examined = 0;
        Action<PathVisit> trace = null;
        trace = v => {
            if (!exhausted) return;
            if (++examined > 16384 || backwards.Count >= 512) { exhausted = false; return; }
            string here = CodeAt(v);
            if (!used.Add(here)) return;
            backwards.Add(v);
            if (v.Parent == null)
            {
                var sequence = backwards.AsEnumerable().Reverse().ToArray();
                var codes = sequence.Select(CodeAt).ToArray();
                var lines = sequence.Skip(1).Select(p => p.Position.Line).ToArray();
                string key = String.Join("\t", codes) + "\n" + String.Join("\t", lines.Select(i => Names[i]));
                if (signatures.Add(key))
                {
                    // Two consecutive pairs of aliases (e.g. 泰州—海安—东台)
                    // already have four descriptions of the same alignment.
                    if (result.Count == 16) exhausted = false;
                    else result.Add(new MapPathOption { Codes = codes, Edges = lines });
                }
            }
            else
            {
                trace(v.Parent);
                if (v.OtherParents != null)
                    foreach (var parent in v.OtherParents) trace(parent);
            }
            backwards.RemoveAt(backwards.Count - 1);
            used.Remove(here);
        };
        foreach (var end in ends) trace(end);
        complete = exhausted && result.Count > 0;
        return result.Count == 0 ? new[] { ordinary } : result.ToArray();
    }

    internal string[] Path(string start, string target, HashSet<string> excluded = null,
        string train = null, string preferredLine = null)
    {
        int[] edges;
        return FindPath(start, target, out edges, excluded, train, preferredLine, -1);
    }

    internal string[] FindPath(string start, string target, out int[] edges, HashSet<string> excluded,
        string train, string preferredLine, int incomingLine,TrunkBan ban=TrunkBan.None)
    {
        return FindSegment(start, target, out edges, excluded, train, preferredLine, incomingLine, null, null,ban:ban);
    }

    internal string[] FindSegment(string start, string target, out int[] edges, HashSet<string> excluded,
        string train, string preferredLine, int incomingLine, string requiredLine, string outgoingLine, string previousCode = null, TrunkBan ban=TrunkBan.None)
    {
        return UnpackPath(FindBestVisit(start, target, excluded, train, preferredLine, incomingLine, requiredLine, outgoingLine,
            false, null, int.MaxValue, null, previousCode,ban:ban), out edges);
    }

    // Used only by the reachability map. A closed alignment is not removed
    // from the user's mileage graph or from an explicit manual route.
    internal string[] MapAlternative(string start,string target,out int[] edges,string train,int incoming,
        string previous,string avoidLine,TrunkBan ban=TrunkBan.None)
    {
        return UnpackPath(FindBestVisit(start,target,null,train,null,incoming,null,null,false,null,
            int.MaxValue,previousCode:previous,avoidLine:avoidLine,ban:ban),out edges);
    }

    private PathVisit FindBestVisit(string start, string target, HashSet<string> excluded,
        string train, string preferredLine, int incomingLine, string requiredLine, string outgoingLine,
        bool detectTies, PathVisit omit, int maxCost, List<PathVisit> tiedEnds = null, string previousCode = null,
        bool checkTracks = true, Action onConflict = null, string avoidLine = null, bool passenger = false,
        bool excludeJingjin = false, RouteTurnbacks.Exclusions avoidTurns = null, TrunkBan ban=TrunkBan.None)
    {
        if (target == start || !Positions.ContainsKey(start) || !Positions.ContainsKey(target)) return null;
        if ((incomingLine >= 0 && TrainForbids(train,incomingLine,start,start)) ||
            (outgoingLine != null && ParallelSection.TrainForbids(train,outgoingLine,NodeName(target),null)) ||
            (requiredLine != null && ParallelSection.TrainForbids(train,requiredLine,NodeName(start),NodeName(target)))) return null;
        // The apparent shortcut between these two passenger stations via 成都
        // runs into the mapped construction gap east of 成都. Prefer the
        // continuous southern approach when available. Keep explicit routes
        // and searches to 成都 itself possible.
        bool preferSouth = (start == "CEE" && target == "CMW" || start == "CMW" && target == "CEE") &&
            requiredLine == null && preferredLine == null && Positions.ContainsKey("@旗江");
        // Distance in listed stations plus a modest penalty for changing lines. Using
        // physical line positions avoids shortcuts through overlapping interchanges.
        // The two approaches can enter separately mapped track groups. Keep
        // both until their physical connections to the next line are known.
        var best = new Dictionary<Position,PathVisit>[9];
        int initialApproach=incomingLine<0 ? 0 : JinqinConnection.Advance(
            0,previousCode==null ? null : NodeName(previousCode),NodeName(start),Names[incomingLine]);
        var pending = new SortedDictionary<int, Queue<PathVisit>>();
        string skipFrom = omit == null ? null : CodeAt(omit.Parent);
        string skipTo = omit == null ? null : CodeAt(omit);
        string skipLine = omit == null ? null : Names[omit.Position.Line];
        PathVisit result = null;
        Action<Position, PathVisit, int, int> offer = (p, parent, cost, step) => {
            if (cost > maxCost) return;
            string at=Lines[p.Line][p.Index];
            int bucket = step == 0 || (!HasTrackRestriction(at) && (avoidTurns==null || !avoidTurns.At(at)))
                ? 0 : step > 0 ? 1 : 2;
            // A train from 津秦 and one from regular 京哈 can reach the same
            // position with different onward options. Do not merge their costs.
            int approach=initialApproach;
            if(parent!=null)
            {
                string destination=NodeName(Lines[p.Line][p.Index]);
                approach=parent.JinqinApproach==0 && !JinqinConnection.IsNode(destination) ? 0 :
                    JinqinConnection.Advance(parent.JinqinApproach,NodeName(CodeAt(parent)),destination,Names[p.Line]);
                if(approach==2){if(onConflict!=null)onConflict();return;}
            }
            if(approach!=0)bucket+=approach==1 ? 3 : 6;
            if(best[bucket]==null)best[bucket]=new Dictionary<Position,PathVisit>();
            PathVisit previous;
            if (best[bucket].TryGetValue(p, out previous) && previous.Cost <= cost)
            {
                if (detectTies && previous.Cost == cost && parent != null && !previous.TiedPrefix &&
                    (parent.TiedPrefix || !SameMapPath(previous.Parent, parent))) previous.TiedPrefix = true;
                if (tiedEnds != null && previous.Cost == cost && parent != previous.Parent)
                {
                    if (previous.OtherParents == null) previous.OtherParents = new List<PathVisit>();
                    if (!previous.OtherParents.Contains(parent)) previous.OtherParents.Add(parent);
                }
                return;
            }
            var next = new PathVisit { Position = p, Parent = parent, Cost = cost, ArrivalBucket = bucket,
                JinqinApproach=approach,
                TiedPrefix = detectTies && parent != null && parent.TiedPrefix };
            best[bucket][p] = next;
            Queue<PathVisit> layer;
            if (!pending.TryGetValue(cost, out layer)) pending.Add(cost, layer = new Queue<PathVisit>());
            layer.Enqueue(next);
        };
        foreach (Position p in Positions[start])
            if ((requiredLine == null || Names[p.Line] == requiredLine) &&
                !TrainForbids(train,p.Line,start,start) &&
                (incomingLine < 0 || p.Line == incomingLine || CanChangeLine(start, incomingLine, p.Line)))
            {
                // A timetable call splits the search. Keep the same preference
                // for a through track here as for an unadvertised junction.
                bool changeAtCall = incomingLine >= 0 && incomingLine != p.Line &&
                    ParallelSection.Directional(NodeName(start)) &&
                    ParallelSection.LineFamily(Names[incomingLine]) != ParallelSection.LineFamily(Names[p.Line]);
                offer(p, null, changeAtCall ? (mileage == null ? 4 : mileage.TransferCost) : 0, 0);
            }
        while (pending.Count > 0)
        {
            var layer = pending.First();
            if (result != null && layer.Key > result.Cost) break;
            PathVisit visit = layer.Value.Dequeue();
            if (layer.Value.Count == 0) pending.Remove(layer.Key);
            Position pos = visit.Position;
            if (best[visit.ArrivalBucket][pos] != visit) continue;
            string here = Lines[pos.Line][pos.Index];
            if (here == target)
            {
                // With only a required exit line, at least one of its two
                // directions must be reachable from this actual approach.
                if (outgoingLine != null && !Positions[target].Any(p => Names[p.Line] == outgoingLine &&
                    (visit.JinqinApproach==0 || Adjacent(p).Any(n=>JinqinConnection.Advance(
                        visit.JinqinApproach,NodeName(target),NodeName(n),outgoingLine)!=2)) &&
                    CanChangeLine(target, pos.Line, p.Line) && (pos.Line==p.Line || !ParallelSection.Directional(NodeName(target)) ||
                    Adjacent(p).Any(n=>!ConflictingTurn(CodeAt(visit.Parent),target,n,pos.Line,p.Line))))) continue;
                if (tiedEnds != null) tiedEnds.Add(visit);
                else if (!detectTies) return visit;
                if (result == null) result = visit;
                else if (visit.TiedPrefix || !SameMapPath(result, visit)) result.TiedPrefix = true;
                if (detectTies && result.TiedPrefix) return result;
                maxCost = result.Cost;
                continue;
            }
            // A transfer must be followed by travel. Two successive zero-length
            // transfers at the same station would evade the permitted line pairs.
            foreach (Position departure in Positions[here])
            {
                if (avoidLine != null && Names[departure.Line] == avoidLine) continue;
                if (excludeJingjin && Jingjin.IsLine(Names[departure.Line]))continue;
                if (requiredLine != null && Names[departure.Line] != requiredLine) continue;
                bool change = departure != pos;
                if (change && (visit.Parent == null || departure.Line == pos.Line ||
                    !CanChangeLine(here, pos.Line, departure.Line))) continue;
                var line = Lines[departure.Line];
                for (int step = -1; step <= 1; step += 2)
                {
                    int next = departure.Index + step;
                    if (next < 0 || next >= line.Length) continue;
                    string code = line[next];
                    if (TrainForbids(train,departure.Line,here,code,ban)) continue;
                    if (passenger && Emu.Avoid(this,departure.Line,here,code))continue;
                    if (excluded != null && excluded.Contains(code) && code != target) continue;
                    // A display-only path may relax uncertain survey data,
                    // never a directional veto at 黄山北 or 绩溪北.
                    if ((checkTracks || ParallelSection.Directional(NodeName(here))) && (visit.Parent == null
                        ? ConflictingTurn(previousCode, here, code, incomingLine, departure.Line)
                        : change && ConflictingTurn(CodeAt(visit.Parent), here, code, pos.Line, departure.Line)))
                    {
                        if (onConflict != null) onConflict();
                        continue;
                    }
                    if(avoidTurns!=null && change && avoidTurns.Blocks(CodeAt(visit.Parent),here,code,pos.Line,departure.Line))continue;
                    if (omit != null && here == skipFrom && code == skipTo && Names[departure.Line] == skipLine) continue;
                    bool repeated = false;
                    for (var prior = tiedEnds == null ? visit : null; prior != null; prior = prior.Parent)
                        if (Lines[prior.Position.Line][prior.Position.Index] == code) { repeated = true; break; }
                    if (repeated) continue;
                    Position neighbor = Positions[code].First(p => p.Line == departure.Line && p.Index == next);
                    int cost = mileage == null ? 1 : mileage.StepCost(departure.Line, departure.Index, next, train, preferredLine);
                    int transfer = change ? (mileage == null ? 4 : mileage.TransferCost) : 0;
                    // Entering and leaving a short bypass is one manoeuvre.
                    // Split its cost evenly to keep both directions symmetric.
                    if(change && shortLinks.Contains(pos.Line)!=shortLinks.Contains(departure.Line))transfer/=2;
                    if (preferSouth && change && (here == "@旗江" || here == "@公兴" ||
                        here == "@双流" || here == "@红牌楼")) transfer = mileage == null ? 1 : 100;
                    if (preferSouth && code == "CDW") cost += mileage == null ? 4 : mileage.TransferCost;
                    // Preserve explicit constraints and all hard turn checks. On
                    // the parallel south approach one cost unit resolves ties in
                    // either direction, including a stop splitting the search.
                    int entry=visit.Parent==null ? incomingLine : pos.Line;
                    if(entry>=0 && entry!=departure.Line && NodeName(here)=="绩溪北" &&
                       ParallelSection.SecondaryJixiTurn(visit.Parent==null ?
                           (previousCode==null ? null : NodeName(previousCode)) : NodeName(CodeAt(visit.Parent)),
                           NodeName(code),Names[entry],Names[departure.Line]))cost++;
                    offer(neighbor, visit, visit.Cost + cost + transfer, step);
                }
            }
        }
        return result;
    }


}

internal sealed partial class SmartSearch
{
    private sealed class Leg
    {
        internal int Line, Index, Step, Order, Earlier, Later;
        internal int Transfers, UnconfirmedStops;
        internal Leg Parent;
        internal string Anchor, RootNeighbor, QueueKey;
        internal int RootLine;
        internal int Priority;
    }

    private sealed class LegQueue
    {
        private readonly SortedDictionary<int, Queue<Leg>> groups = new SortedDictionary<int, Queue<Leg>>();
        internal int Count { get { return groups.Count; } }
        internal void Clear() { groups.Clear(); }
        internal Leg Peek() { return groups.First().Value.Peek(); }
        internal void Dequeue()
        {
            var group = groups.First();
            group.Value.Dequeue();
            if (group.Value.Count == 0) groups.Remove(group.Key);
        }
        internal void Enqueue(Leg leg)
        {
            Queue<Leg> group;
            if (!groups.TryGetValue(leg.Priority, out group)) groups.Add(leg.Priority, group = new Queue<Leg>());
            group.Enqueue(leg);
        }
    }

    private readonly SmartRailGraph graph;
    private readonly RailRow seed;
    private TrunkBan SeedBan {get{return TrunkRules.For(seed);}}
    private readonly List<string[]> lines;
    private readonly LegQueue frontier = new LegQueue();
    private readonly Dictionary<string,int> scheduled = new Dictionary<string,int>();
    // Direction -1 is towards the origin, +1 towards the destination. A queued
    // hypothesis is valid only while its last confirmed stop is still the anchor.
    private readonly Dictionary<int, string> anchors = new Dictionary<int, string>();
    private readonly Dictionary<int, Leg> roots = new Dictionary<int, Leg>();
    private readonly HashSet<int> closed = new HashSet<int>();
    private readonly Dictionary<int, int[]> pathEdges = new Dictionary<int, int[]>();
    private readonly Dictionary<int, int> directedCorridors = new Dictionary<int, int>();
    private readonly Dictionary<string, List<RailRow>> boards = new Dictionary<string, List<RailRow>>();
    private readonly HashSet<string> deferred = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<Leg> deferredLegs = new List<Leg>();
    private readonly Dictionary<string, RailRow> found = new Dictionary<string, RailRow>();
    private readonly Dictionary<string, RailRow> historical = new Dictionary<string, RailRow>();
    private readonly Dictionary<string, List<RailRow>> verified = new Dictionary<string, List<RailRow>>();
    // A reference can rank a real outgoing edge. It never schedules a lookup.
    private readonly Dictionary<int, HashSet<Tuple<string, int, string>>> referenceEdges =
        new Dictionary<int, HashSet<Tuple<string, int, string>>>();
    private readonly Dictionary<int, HashSet<string>> referenceDepartures = new Dictionary<int, HashSet<string>>();
    private string origin, destination;
    private readonly int trainParity;
    internal bool HasSettlementPath { get { return State.Waypoints != null && State.Waypoints.Length > 0; } }
    internal bool BothEndsReached { get { return closed.Count == 2; } }
    internal bool OriginReached { get { return closed.Contains(-1); } }
    internal bool DestinationReached { get { return closed.Contains(1); } }
    internal string ConfirmedOriginCode { get { return OriginReached ? anchors[-1] : null; } }
    internal string ConfirmedDestinationCode { get { return DestinationReached ? anchors[1] : null; } }
    internal bool NextIsExploratory
    {
        get { return gapProbe == null && frontier.Count != 0 && frontier.Peek().Priority > 0 && frontier.Peek().Line < graph.Lines.Count &&
            frontier.Peek().Transfers >= 2; }
    }
    internal string NextLineName
    {
        get
        {
            if (gapProbe != null) return "核对" + StationCatalog.NameFor(gapProbe.From) + "至" +
                StationCatalog.NameFor(gapProbe.To) + "的其他经由";
            if (frontier.Count == 0) return "";
            var leg = frontier.Peek();
            int physical = PhysicalLine(leg);
            return physical < 0 ? "" : graph.Names[physical];
        }
    }
    internal SmartSearchState State { get; private set; }
    internal bool HasTopology { get { return graph.Positions.ContainsKey(seed.StationCode); } }
    internal int CheckedCount { get { return boards.Count; } }
    // Keep every unavailable board in the journal so replay can pass it without
    // making a request. Only retry boards on the confirmed path or a still viable arm.
    private IEnumerable<string> RecordedDeferred { get { return State.DeferredStations ?? Enumerable.Empty<string>(); } }
    internal IEnumerable<string> DeferredCodes
    {
        get
        {
            if (deferred.Count == 0) return new string[0];
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arm in roots.Values)
                for (var leg = arm; leg != null; leg = leg.Parent)
                    if (deferred.Contains(Code(leg))) needed.Add(Code(leg));
            foreach (var leg in deferredLegs)
                if (Active(leg, false)) needed.Add(Code(leg));
            needed.UnionWith(gapUnavailable);
            return RecordedDeferred.Where(needed.Contains).ToArray();
        }
    }
    internal IEnumerable<RailRow> Rows
    {
        get { return (HasConstraints ? found.Values.Concat(gapInferred.Values) : found.Values.Concat(historical.Values).Concat(gapInferred.Values)
            .Concat(verified.Values.SelectMany(rows => rows))).Where(CouldBelongToBoardDay)
            .GroupBy(RowKey).Select(group => group.First())
            .OrderBy(r => Clock(r.Departure, r.Arrival)).ThenBy(r => r.StationCode, StringComparer.Ordinal); }
    }

    internal static SmartSearch Create(RailRow selected)
    {
        return new SmartSearch(selected, SettlementDataStore.Default.GraphFor(null));
    }

    internal static SmartSearch CreateForMode(RailRow selected, RouteSearchMode mode, string destinationCode)
    {
        return new SmartSearch(selected, SettlementDataStore.Default.GraphFor(null), null, null, mode, destinationCode);
    }

    internal static SmartSearch CreateForEndpoints(RailRow selected, string originCode, string destinationCode)
    {
        return new SmartSearch(selected, SettlementDataStore.Default.GraphFor(null), null, null,
            RouteSearchMode.ToDestination, originCode, destinationCode);
    }

    // Kept distinct from Create(RailRow) for callers that bind it by name via reflection.
    internal static SmartSearch CreateWithWaypoints(RailRow selected, string[] orderedWaypoints)
    {
        return CreateWithSegments(selected, orderedWaypoints, null);
    }

    internal static SmartSearch CreateWithSegments(RailRow selected, string[] orderedWaypoints, string[] segmentLines)
    {
        return new SmartSearch(selected, SettlementDataStore.Default.GraphFor(null), orderedWaypoints, segmentLines);
    }

    internal static SmartSearch Restore(RailRow selected, SmartSearchState state)
    {
        var graph = SettlementDataStore.Default.GraphFor(state == null ? null : state.Version);
        var search = new SmartSearch(selected, graph, state == null ? null : state.Waypoints, state == null ? null : state.SegmentLines,
            state == null ? RouteSearchMode.Legacy : state.SearchMode, state == null ? null : state.OriginCode,
            state == null ? null : state.DestinationCode, state == null ? null : state.Constraints);
        search.Replay(state);
        return search;
    }

    internal SmartSearch(RailRow selected, SmartRailGraph graph, string[] orderedWaypoints = null, string[] segmentLines = null)
        : this(selected, graph, orderedWaypoints, segmentLines, RouteSearchMode.Legacy, null) { }

    internal SmartSearch(RailRow selected, SmartRailGraph graph, string[] orderedWaypoints, string[] segmentLines,
        RouteSearchMode mode, string destinationCode)
        : this(selected, graph, orderedWaypoints, segmentLines, mode, null, destinationCode) { }

    internal SmartSearch(RailRow selected, SmartRailGraph graph, string[] orderedWaypoints, string[] segmentLines,
        RouteSearchMode mode, string originCode, string destinationCode)
        : this(selected, graph, orderedWaypoints, segmentLines, mode, originCode, destinationCode, null) { }

    internal SmartSearch(RailRow selected, SmartRailGraph graph, string[] orderedWaypoints, string[] segmentLines,
        RouteSearchMode mode, string originCode, string destinationCode, RouteConstraint[] constraints)
    {
        if (selected == null || string.IsNullOrEmpty(selected.StationCode))
            throw new InvalidDataException("该车站记录缺少电报码。");
        this.graph = graph;
        seed = selected;
        var required = NormalizeConstraints(constraints);
        if (required != null && mode != RouteSearchMode.ToDestination)
            throw new InvalidDataException("必经区间只能用于经由搜索。");
        if (!Enum.IsDefined(typeof(RouteSearchMode), mode) ||
            (mode != RouteSearchMode.Legacy && orderedWaypoints != null && orderedWaypoints.Length > 0))
            throw new InvalidDataException("车次搜索模式与经由资料不符。");
        string start = null, end = null;
        if (mode == RouteSearchMode.ToDestination)
        {
            start = ValidateEndpoint(originCode, seed.Origin, "始发站");
            end = ValidateEndpoint(destinationCode, seed.Destination, "终到站");
            if (start == null && end == null)
            {
                end = ResolveEndpoint(seed.Destination);
                start = ResolveEndpoint(seed.Origin);
                if (start == null && end == null && required == null) throw new InvalidDataException("请填写可识别的始发站或终到站。");
            }
            if (!HasTopology) throw new InvalidDataException("客里表线路未覆盖当前站，无法规划径路。");
        }
        string number = (seed.Train ?? "").Trim();
        if (number.Length > 0 && number[number.Length-1] >= '0' && number[number.Length-1] <= '9')
            trainParity = (number[number.Length-1] - '0') % 2 == 1 ? 1 : -1;
        lines = new List<string[]>(graph.Lines);
        State = new SmartSearchState {
            PlannerRevision = 6,
            SearchMode = mode, OriginCode = start, DestinationCode = end,
            Constraints = required,
            Version = graph.Version,
            Seed = string.Join("|", new[]{seed.StationCode, seed.TrainNo, seed.Train, seed.Arrival, seed.Departure,
                                           seed.Origin, seed.Destination}),
            Observations = new List<SmartObservation>()
        };
        boards.Add(seed.StationCode, new List<RailRow> { seed });
        Start(orderedWaypoints, segmentLines);
    }

    private static string ValidateEndpoint(string input, string published, string label)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string code = ResolveEndpoint(input);
        if (code == null) throw new InvalidDataException("请填写可识别的" + label + "名称或电报码。");
        string known = ResolveEndpoint(published);
        if (known != null && code != known) throw new InvalidDataException("所选" + label + "与该车次当日公布的“" + published + "”不符。");
        return code;
    }

    private void Start(string[] orderedWaypoints, string[] segmentLines)
    {
        frontier.Clear();
        gapProbe = null;
        gapUnavailable.Clear();
        gapInferred.Clear();
        gapGeometry.Clear();
        deferredLegs.Clear();
        referenceEdges.Clear();
        referenceDepartures.Clear();
        scheduled.Clear();
        roots.Clear();
        closed.Clear();
        pathEdges.Clear();
        directedCorridors.Clear();
        if (lines.Count > graph.Lines.Count) lines.RemoveRange(graph.Lines.Count, lines.Count - graph.Lines.Count);
        found.Clear();
        found.Add(RowKey(seed), seed);
        origin = ResolveEndpoint(seed.Origin);
        destination = ResolveEndpoint(seed.Destination);
        foreach (var rows in verified.Values)
        {
            if (origin == null) origin = ResolveEndpoint(rows[0].Origin);
            if (destination == null) destination = ResolveEndpoint(rows[0].Destination);
        }
        anchors[-1] = anchors[1] = seed.StationCode;
        if (HasConstraints)
        {
            StartConstraintRoute();
            Drain();
            return;
        }
        int inward = InwardDirection(seed);
        if (inward != 0 && MatchesRequestedEnd(seed.StationCode, -inward)) closed.Add(-inward);
        if (orderedWaypoints != null && orderedWaypoints.Length > 0)
        {
            StartSettlementPath(orderedWaypoints, segmentLines);
            Drain();
            return;
        }
        if (!HasTopology) return;
        if (State.SearchMode == RouteSearchMode.ToDestination) StartEndpointRoute();
        else StartAutomatic(inward);
        Drain();
    }

    // The caller supplies boards for the same query date. A display number or
    // a guessed renumbering alone cannot make an independently verified anchor.
    internal SmartSearch WithVerifiedStops(IEnumerable<RailRow> stops)
    {
        if (string.IsNullOrEmpty(seed.TrainNo) || stops == null) return this;
        var additional = stops.Where(row => VerifiedRow(row) && FitsReferenceSide(row)).ToList();
        if (additional.All(row => verified.ContainsKey(row.StationCode) &&
            verified[row.StationCode].Any(old => RowKey(old) == RowKey(row)) || found.ContainsKey(RowKey(row)))) return this;
        var merged = (State.VerifiedStops ?? new List<RailRow>()).Concat(additional).Concat(found.Values).Where(VerifiedRow)
            .GroupBy(RowKey).Select(group => group.First())
            .GroupBy(row => row.StationCode).Where(group => group.Count() == 1).Select(group => group.First())
            .OrderBy(row => row.StationCode, StringComparer.Ordinal).ToList();
        if (merged.Select(RowKey).SequenceEqual((State.VerifiedStops ?? new List<RailRow>()).Select(RowKey))) return this;
        return Rebuild(merged, State.Observations, RecordedDeferred.Where(code => !merged.Any(row => row.StationCode == code)));
    }

    private SmartSearch Rebuild(List<RailRow> stops, List<SmartObservation> observations, IEnumerable<string> unavailable)
    {
        var copy = new SmartSearch(seed, graph, State.Waypoints, State.SegmentLines, State.SearchMode, State.OriginCode, State.DestinationCode, State.Constraints);
        copy.Replay(new SmartSearchState {
            PlannerRevision = State.PlannerRevision, Version = State.Version, Seed = State.Seed,
            Waypoints = State.Waypoints, SegmentLines = State.SegmentLines, SearchMode = State.SearchMode,
            OriginCode = State.OriginCode, DestinationCode = State.DestinationCode,
            Constraints = State.Constraints,
            Observations = observations, VerifiedStops = stops,
            PendingDeferredStation = State.PendingDeferredStation, DeferredStations = unavailable.ToList(),
            ReferenceDate = State.ReferenceDate, ReferenceStations = State.ReferenceStations,
            ReferenceEarlierStations = State.ReferenceEarlierStations
        });
        return copy;
    }

    private bool VerifiedRow(RailRow row)
    {
        return row != null && !string.IsNullOrEmpty(row.StationCode) && row.StationCode != seed.StationCode &&
            !string.IsNullOrEmpty(row.Train) && !string.IsNullOrEmpty(seed.TrainNo) && row.TrainNo == seed.TrainNo &&
            !row.InferredRenumbering && CouldBelongToBoardDay(row) &&
            (string.IsNullOrEmpty(seed.Origin) || string.IsNullOrEmpty(row.Origin) || row.Origin == seed.Origin) &&
            (string.IsNullOrEmpty(seed.Destination) || string.IsNullOrEmpty(row.Destination) || row.Destination == seed.Destination);
    }

    internal void Replay(SmartSearchState saved)
    {
        bool legacy = saved != null && State.Version.StartsWith("4-", StringComparison.Ordinal) && saved.Version == "3-" + State.Version.Substring(2);
        if (saved == null || (!legacy && saved.Version != State.Version) || saved.Seed != State.Seed || saved.Observations == null
            || !saved.SameRoute(State))
            throw new InvalidDataException("断点与当前车次或线路资料不符。");
        State.ReferenceDate = saved.ReferenceDate;
        State.ReferenceStations = saved.ReferenceStations;
        State.ReferenceEarlierStations = saved.ReferenceEarlierStations;
        // Older queues included speculative remote requests. An unsuccessful
        // lookup has no board to preserve; retry it when this frontier reaches it.
        if (saved.PlannerRevision == State.PlannerRevision && saved.DeferredStations != null)
        {
            foreach (string code in saved.DeferredStations)
                if (string.IsNullOrEmpty(code) || !IsPlannedStation(code) || code == seed.StationCode ||
                    code.StartsWith("@", StringComparison.Ordinal) || !deferred.Add(code))
                    throw new InvalidDataException("断点中的待补查站无效。");
            State.DeferredStations = saved.DeferredStations.ToList();
        }
        State.PendingDeferredStation = deferred.Contains(saved.PendingDeferredStation) ? saved.PendingDeferredStation : null;
        if (saved.VerifiedStops != null && saved.VerifiedStops.Count > 0)
        {
            foreach (var row in saved.VerifiedStops)
            {
                if (row != null && !CouldBelongToBoardDay(row)) continue;
                if (!VerifiedRow(row) || verified.ContainsKey(row.StationCode) || deferred.Contains(row.StationCode))
                    throw new InvalidDataException("断点中的已核实停站无效。");
                verified.Add(row.StationCode, new List<RailRow> { row });
            }
            SaveVerifiedRows();
        }
        foreach (SmartObservation item in saved.Observations)
        {
            if (item == null || item.Code == null || !IsPlannedStation(item.Code) || boards.ContainsKey(item.Code) || deferred.Contains(item.Code) || item.Matches == null ||
                item.Matches.Any(row => row == null || string.IsNullOrEmpty(row.Train)))
                throw new InvalidDataException("断点中的车站记录无效。");
            // Version 3 retained only exact identities. Its negative observations do
            // not rule out a renumbered train, but its positive boards remain useful.
            if (legacy && item.Matches.Count == 0) continue;
            foreach (var row in item.Matches) row.StationCode = item.Code;
            item.Matches.RemoveAll(row => !CouldBelongToBoardDay(row));
            // Older searches could visit a spur that the new graph rules won't
            // explore. Preserve a unique, independently identified stop for
            // display. Never use it to authorize a turn or an inferred renumbering.
            if ((saved.PlannerRevision < State.PlannerRevision || item.RetainVerifiedStop) && item.Matches.Count == 1)
            {
                var row = item.Matches[0];
                if (!row.InferredRenumbering && !string.IsNullOrEmpty(seed.TrainNo) && row.TrainNo == seed.TrainNo &&
                    (string.IsNullOrEmpty(seed.Origin) || string.IsNullOrEmpty(row.Origin) || row.Origin == seed.Origin) &&
                    (string.IsNullOrEmpty(seed.Destination) || string.IsNullOrEmpty(row.Destination) || row.Destination == seed.Destination))
                {
                    item.RetainVerifiedStop = true;
                    historical[RowKey(row)] = row;
                }
            }
            boards.Add(item.Code, item.Matches);
            State.Observations.Add(item);
        }
        // Older journals stored all +/-1 and +/-3 candidates. Filtering that
        // superset before replay preserves successful lookups, including misses.
        // A guessed alias cannot justify another guess.
        var exactNumbers = boards.Values.Concat(verified.Values).SelectMany(rows => rows)
            .Where(row => !row.InferredRenumbering && !string.IsNullOrEmpty(seed.TrainNo) && row.TrainNo == seed.TrainNo)
            .Select(row => row.Train).Concat(new[] { seed.Train }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var observation in State.Observations)
            observation.Matches.RemoveAll(row => row.InferredRenumbering &&
                !exactNumbers.Any(number => TrainContinuity.AreVariantNumbers(number, row.Train)));
        Start(State.Waypoints, State.SegmentLines);
        if (State.PendingDeferredStation != null && !DeferredCodes.Contains(State.PendingDeferredStation))
            State.PendingDeferredStation = null;
    }

    internal string NextCode
    {
        get { return gapProbe != null ? gapProbe.Code : frontier.Count == 0 ? null : Code(frontier.Peek()); }
    }

    private bool IsPlannedStation(string code)
    {
        return graph.Positions.ContainsKey(code) || (State.ReferenceStations != null && State.ReferenceStations.Contains(code));
    }

    // The reference supplies candidate codes only. No row, time, endpoint or
    // identity from another date can enter this search's results or its journal.
    internal void SetReference(string date, IEnumerable<string> prioritizedCodes, IEnumerable<string> earlierStations = null)
    {
        if (HasSettlementPath || HasConstraints || State.ReferenceStations != null) return;
        State.ReferenceDate = date;
        State.ReferenceStations = (prioritizedCodes ?? Enumerable.Empty<string>())
            .Where(c => c != null && c.Length == 3 && c.All(ch => ch >= 'A' && ch <= 'Z') && c != seed.StationCode)
            .Distinct(StringComparer.Ordinal).ToArray();
        State.ReferenceEarlierStations = earlierStations == null ? null :
            earlierStations.Intersect(State.ReferenceStations, StringComparer.Ordinal).ToArray();
        if (State.ReferenceStations.Length == 0) return;
        foreach (SmartObservation record in State.Observations)
            record.Matches.RemoveAll(row => !CouldBelongToBoardDay(row));
        foreach (var code in verified.Where(group => !FitsReferenceSide(group.Value[0])).Select(group => group.Key).ToList())
            verified.Remove(code);
        SaveVerifiedRows();
        Start(State.Waypoints, State.SegmentLines);
    }

    private bool FitsReferenceSide(RailRow row)
    {
        if (State.ReferenceEarlierStations == null || !State.ReferenceStations.Contains(row.StationCode)) return true;
        // A daily overnight train can appear on both boards under the same ID,
        // yet belong to different runs. The station board is dated at departure.
        int seedIn = Clock(seed.Arrival, seed.Departure), seedOut = Clock(seed.Departure, seed.Arrival);
        int rowIn = Clock(row.Arrival, row.Departure), rowOut = Clock(row.Departure, row.Arrival);
        if (seedIn < 0 || seedOut < 0 || rowIn < 0 || rowOut < 0) return false;
        if (State.ReferenceEarlierStations.Contains(row.StationCode))
            return seedIn <= seedOut && rowOut <= seedIn;
        return rowIn <= rowOut && rowIn >= seedOut;
    }

    private bool CouldBelongToBoardDay(RailRow row)
    {
        if (State.ReferenceEarlierStations == null || !State.ReferenceStations.Contains(row.StationCode)) return true;
        int seedIn = Clock(seed.Arrival, seed.Departure), seedOut = Clock(seed.Departure, seed.Arrival);
        int rowIn = Clock(row.Arrival, row.Departure), rowOut = Clock(row.Departure, row.Arrival);
        if (seedIn < 0 || seedOut < 0 || rowIn < 0 || rowOut < 0) return true;
        // A modest, same-day change of order can still be established by the
        // line search. With a reversed gap of over half a day the adjacent day's
        // run is nearer: its identical ID cannot verify this stop for this date.
        if (State.ReferenceEarlierStations.Contains(row.StationCode))
            return seedIn <= seedOut && rowOut - seedIn <= 720;
        return rowIn <= rowOut && seedOut - rowIn <= 720;
    }

    private void SaveVerifiedRows()
    {
        State.VerifiedStops = verified.Values.Select(group => group[0])
            .OrderBy(row => row.StationCode, StringComparer.Ordinal).ToList();
    }

    internal void Accept(string code, IList<RailRow> board)
    {
        if (code == null || code != NextCode) throw new InvalidOperationException("没有对应的待查站。");
        var observation = ObservationFor(code, board);
        State.Observations.Add(observation);
        boards.Add(code, observation.Matches);
        Drain();
    }

    private SmartObservation ObservationFor(string code, IList<RailRow> board)
    {
        if (board == null) throw new ArgumentNullException("board");
        var matches = TrainContinuity.Candidates(seed, found.Values.Concat(verified.Values.SelectMany(rows => rows)),
            board.Where(row => row != null && (string.IsNullOrEmpty(row.StationCode) || row.StationCode == code)));
        foreach (var row in matches) row.StationCode = code;
        matches.RemoveAll(row => !CouldBelongToBoardDay(row));
        return new SmartObservation { Code = code, Matches = matches };
    }

    internal void Defer(string code)
    {
        if (code == null || code != NextCode || !deferred.Add(code))
            throw new InvalidOperationException("没有对应的待查站。");
        if (State.DeferredStations == null) State.DeferredStations = new List<string>();
        State.DeferredStations.Add(code);
        Drain();
    }

    internal SmartSearch ResolveDeferred(string code, IList<RailRow> board)
    {
        if (code == null || !deferred.Contains(code)) throw new InvalidOperationException("该站不在待补查列表中。");
        var observation = ObservationFor(code, board);
        var observations = new List<SmartObservation>(State.Observations) { observation };
        var copy = Rebuild(State.VerifiedStops, observations, RecordedDeferred.Where(pending => pending != code));
        // A newly available board can change the preferred corridor. Keep
        // independently confirmed stops from both arms when that happens.
        var retained = found.Values.Concat(observation.Matches).Where(VerifiedRow);
        return copy.WithVerifiedStops(retained);
    }

    private static string RowKey(RailRow row)
    {
        return row.StationCode + "|" + row.Train + "|" + row.Arrival + "|" + row.Departure;
    }

    internal static string ResolveEndpoint(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try { return StationCatalog.Resolve(name); }
        catch (ArgumentException) { return null; }
    }

    private string SettlementCode(string value)
    {
        string text = StationCatalog.CurrentNode((value ?? "").Trim());
        string code = graph.FindNode(text);
        if (code != null) return code;
        throw new InvalidDataException("线路资料无法定位径路中的“" + text + "”。");
    }

    private void StartSettlementPath(string[] ordered, string[] segmentLines)
    {
        if (segmentLines != null && segmentLines.Length != ordered.Length - 1)
            throw new InvalidDataException("区段线路数与经由站数不符，请重新读入经由。");
        var anchors = new List<string>();
        var hints = new List<string>();
        for (int i = 0; i < ordered.Length; i++)
        {
            string code = SettlementCode(ordered[i]);
            string hint = i == 0 || segmentLines == null ? "" : (segmentLines[i-1] ?? "").Trim();
            if (hint.Length > 0) CheckTrainLine(hint, "", anchors.Last(), code);
            if (anchors.Count > 0 && anchors.Last() == code)
            {
                if (hint.Length > 0) throw new InvalidDataException("同一个经由站之间无法定位指定线路：" + hint);
                continue;
            }
            if (anchors.Count > 0) hints.Add(hint);
            anchors.Add(code);
        }
        if (anchors.Count == 0) throw new InvalidDataException("请提供列车的有序接算站。");
        if (anchors.Count > 1 && (origin != null && anchors.Last() == origin && anchors[0] != origin ||
            destination != null && anchors[0] == destination && anchors.Last() != destination))
        { anchors.Reverse(); hints.Reverse(); }
        if (!string.IsNullOrEmpty(origin) && !anchors.Contains(origin))
        { anchors.Insert(0, SettlementCode(origin)); hints.Insert(0, ""); }
        if (!string.IsNullOrEmpty(destination) && !anchors.Contains(destination))
        { anchors.Add(SettlementCode(destination)); hints.Add(""); }
        if (anchors.Count < 2) throw new InvalidDataException("至少需要两个不同的径路站点。");
        var segments = new List<string[]>();
        var traversed = new HashSet<string>();
        var otherAnchors = new HashSet<string>(anchors);
        for (int i = 1; i < anchors.Count; i++)
        {
            string a = anchors[i-1], b = anchors[i];
            string hint = hints[i-1];
            if (hint.Length > 0)
            {
                var named = NamedSegment(a, b, hint, null);
                if (named == null)
                    throw new InvalidDataException("本地线路资料无法沿“" + hint + "”连接" + StationCatalog.NameFor(a)
                        + "与" + StationCatalog.NameFor(b) + "。若要改按里程估算此段，请删除对应的 [线路名]。");
                segments.Add(named);
                traversed.UnionWith(named);
                continue;
            }
            var avoid = new HashSet<string>(otherAnchors);
            avoid.Remove(a);
            avoid.Remove(b);
            var preferForward = new HashSet<string>(avoid);
            preferForward.UnionWith(traversed);
            var path = graph.Path(a, b, preferForward, seed.Train);
            if (path == null && !preferForward.SetEquals(avoid)) path = graph.Path(a, b, avoid, seed.Train);
            // Some explicitly ordered legs really do retrace track, even passing a
            // later junction on the approach. Honour that order if it is unavoidable.
            if (path == null && avoid.Count > 0) path = graph.Path(a, b, null, seed.Train);
            if (path == null) throw new InvalidDataException("线路资料无法连接 " + StationCatalog.NameFor(a)
                + " 与 " + StationCatalog.NameFor(b) + "，请检查径路顺序。");
            segments.Add(path);
            traversed.UnionWith(path);
        }
        if (!segments.Any(path => Array.IndexOf(path, seed.StationCode) >= 0))
        {
            // Parallel lines between the same anchors can both serve the train's
            // known station. Prefer the shortest through segment on a shared line.
            int best = -1;
            string[] replacement = null;
            for (int i = 0; i < segments.Count; i++)
            {
                var existing = segments[i];
                if (hints[i].Length > 0)
                {
                    var viaSeed = NamedSegment(existing[0], existing.Last(), hints[i], seed.StationCode);
                    if (viaSeed != null && (replacement == null || viaSeed.Length < replacement.Length))
                    { replacement = viaSeed; best = i; }
                    continue;
                }
                List<SmartRailGraph.Position> places;
                if (!graph.Positions.TryGetValue(seed.StationCode, out places)) break;
                foreach (var pos in places)
                {
                    var line = graph.Lines[pos.Line];
                    int from = Array.IndexOf(line, existing[0]), to = Array.IndexOf(line, existing.Last());
                    if (from < 0 || to < 0 || pos.Index <= Math.Min(from, to) || pos.Index >= Math.Max(from, to)) continue;
                    var through = line.Skip(Math.Min(from, to)).Take(Math.Abs(from-to)+1).ToArray();
                    if (through.Skip(1).Where((c,j) => graph.TrainForbids(seed.Train,pos.Line,through[j],c,SeedBan)).Any()) continue;
                    if (through.Skip(1).Take(through.Length-2).Any(otherAnchors.Contains)) continue;
                    if (replacement != null && replacement.Length <= through.Length) continue;
                    if (from > to) Array.Reverse(through);
                    replacement = through;
                    best = i;
                }
            }
            if (best < 0) throw new InvalidDataException("给定径路未经过所选车站“" + seed.Station + "”，请核对径路或补上中间接算站。");
            segments[best] = replacement;
        }
        var corridor = new List<string> { anchors[0] };
        var edgeHints = new List<string>();
        for (int i = 0; i < segments.Count; i++)
        {
            corridor.AddRange(segments[i].Skip(1));
            edgeHints.AddRange(Enumerable.Repeat(hints[i], segments[i].Length - 1));
        }
        int at = corridor.IndexOf(seed.StationCode);
        if (corridor.LastIndexOf(seed.StationCode) != at)
            throw new InvalidDataException("该径路多次经过所选站，无法确定本站所在区间。");
        State.Waypoints = anchors.ToArray();
        State.SegmentLines = hints.Any(s => s.Length > 0) ? hints.ToArray() : null;
        // A missing clock alone cannot close a side that the specified route traverses.
        if (at > 0 && !CouldBeEndpoint(seed, -1)) closed.Remove(-1);
        if (at < corridor.Count - 1 && !CouldBeEndpoint(seed, 1)) closed.Remove(1);
        int[] edges = ResolveEdges(corridor, edgeHints);
        int lineId = AddCorridor(corridor.ToArray(), edges);
        if (!closed.Contains(1)) SeedLeg(lineId, at + 1, 1, 1);
        if (!closed.Contains(-1)) SeedLeg(lineId, at - 1, -1, -1);
    }

    private string[] NamedSegment(string start, string end, string name, string requiredStop)
    {
        string[] best = null;
        foreach (var a in graph.Positions[start])
        {
            if (graph.Names[a.Line] != name) continue;
            foreach (var b in graph.Positions[end].Where(p => p.Line == a.Line))
            {
                int length = Math.Abs(a.Index - b.Index) + 1;
                if (best != null && length >= best.Length) continue;
                var path = graph.Lines[a.Line].Skip(Math.Min(a.Index, b.Index)).Take(length).ToArray();
                if (requiredStop != null && !path.Contains(requiredStop)) continue;
                if (path.Skip(1).Where((c,j) => graph.TrainForbids(seed.Train,a.Line,path[j],c,SeedBan)).Any()) continue;
                if (a.Index > b.Index) Array.Reverse(path);
                best = path;
            }
        }
        return best;
    }

    // Keep an actual physical line for each edge. At a shared station two
    // separately valid prescribed segments must also form a valid junction.
    private int[] ResolveEdges(List<string> corridor, List<string> hints)
    {
        var layers = new List<Dictionary<SmartRailGraph.Position, SmartRailGraph.Position>>();
        for (int i = 1; i < corridor.Count; i++)
        {
            string here = corridor[i-1], next = corridor[i];
            var layer = new Dictionary<SmartRailGraph.Position, SmartRailGraph.Position>();
            foreach (var p in graph.Positions[here])
            {
                if (hints[i-1].Length > 0 && graph.Names[p.Line] != hints[i-1]) continue;
                if (graph.TrainForbids(seed.Train,p.Line,here,next,SeedBan)) continue;
                SmartRailGraph.Position previous = null;
                if (layers.Count > 0)
                {
                    var last = layers[layers.Count-1];
                    if (last.ContainsKey(p)) previous = p;
                    else previous = last.Keys.FirstOrDefault(prior => prior.Line != p.Line && graph.CanChangeLine(here, prior.Line, p.Line) &&
                        !graph.ConflictingTurn(corridor[i-2],here,next,prior.Line,p.Line));
                    if (previous == null) continue;
                }
                foreach (var n in graph.Positions[next])
                    if (n.Line == p.Line && Math.Abs(n.Index - p.Index) == 1 && !layer.ContainsKey(n))
                        layer.Add(n, previous);
            }
            if (layer.Count == 0) throw new InvalidDataException("客里表没有可在“" + StationCatalog.NameFor(here)
                + "”接续到下一段的线路，请核对接算站和区段线路。");
            layers.Add(layer);
        }
        var edges = new int[layers.Count];
        var cursor = layers.Last().Keys.First();
        for (int i = edges.Length-1; i >= 0; i--)
        {
            edges[i] = cursor.Line;
            cursor = layers[i][cursor];
        }
        return edges;
    }

    private int AddCorridor(string[] path, int[] edges)
    {
        int id = lines.Count;
        lines.Add(path);
        pathEdges.Add(id, edges);
        return id;
    }

    private int PhysicalLine(Leg leg)
    {
        if (leg.Line < graph.Lines.Count) return leg.Line;
        int edge = leg.Step > 0 ? leg.Index - 1 : leg.Index;
        return pathEdges[leg.Line][edge];
    }

    private int InwardDirection(RailRow row)
    {
        if (row.StationCode == origin && row.StationCode != destination) return 1;
        if (row.StationCode == destination && row.StationCode != origin) return -1;
        if (!string.IsNullOrEmpty(row.Station) && row.Origin != row.Destination)
        {
            if (row.Station == row.Origin) return 1;
            if (row.Station == row.Destination) return -1;
        }
        if (string.IsNullOrEmpty(row.Arrival) && !string.IsNullOrEmpty(row.Departure) && CouldBeEndpoint(row, -1)) return 1;
        if (string.IsNullOrEmpty(row.Departure) && !string.IsNullOrEmpty(row.Arrival) && CouldBeEndpoint(row, 1)) return -1;
        return 0;
    }

    private bool CouldBeEndpoint(RailRow row, int direction)
    {
        if (!ConstraintAllowsEnd(row.StationCode, direction)) return false;
        string target = direction < 0 ? origin : destination;
        if (target != null) return row.StationCode == target;
        string name = direction < 0 ? row.Origin : row.Destination;
        if (!string.IsNullOrEmpty(name)) return row.Station == name || row.StationCode == ResolveEndpoint(name);
        if (HasSettlementPath) return row.StationCode == (direction < 0 ? State.Waypoints[0] : State.Waypoints.Last());
        if (EqualTimes(row) && !MatchesRequestedEnd(row.StationCode, direction)) return false;
        return NextVerified(row.StationCode, direction, Clock(row.Arrival, row.Departure), Clock(row.Departure, row.Arrival), false) == null;
    }

    private string NextVerified(string here, int direction, int earlier, int later, bool requireTopology)
    {
        int limit = direction < 0 ? earlier : later;
        if (limit < 0) return null;
        var possible = verified.Values.Select(group => group[0]).Where(row => row.StationCode != here &&
            (!requireTopology || graph.Positions.ContainsKey(row.StationCode)))
            .Select(row => new { row.StationCode, Time = direction < 0 ? Clock(row.Departure, row.Arrival) : Clock(row.Arrival, row.Departure) })
            .Where(item => item.Time >= 0 && (direction < 0 ? item.Time < limit : item.Time > limit))
            .OrderBy(item => Math.Abs(limit - item.Time)).ThenBy(item => item.StationCode, StringComparer.Ordinal).FirstOrDefault();
        return possible == null ? null : possible.StationCode;
    }

    private string Target(string here, int order, int early, int late)
    {
        if (State.SearchMode == RouteSearchMode.AlongLine) return null;
        string requested = RequestedEnd(order);
        if (requested != null) return requested;
        return NextVerified(here, order, early, late, true) ?? (order < 0 ? origin : destination);
    }

    private string RequestedEnd(int direction)
    {
        return direction < 0 ? State.OriginCode : State.DestinationCode;
    }

    private bool MatchesRequestedEnd(string code, int direction)
    {
        string target = RequestedEnd(direction);
        return (target == null || target == code) && ConstraintAllowsEnd(code, direction);
    }

    private static bool EqualTimes(RailRow row)
    {
        return !string.IsNullOrEmpty(row.Arrival) && row.Arrival == row.Departure;
    }

    // At an unnamed equal-time seed, the confirmed service's other endpoint
    // gives us a direction. Infer the seed endpoint only at the end of the
    // track actually used to reach it, with no evidence of a through service.
    private bool SeedEndsOppositeArm(Leg leg, RailRow endpoint, int direction)
    {
        if (!EqualTimes(seed) || !VerifiedRow(endpoint) || roots.ContainsKey(direction) ||
            !CouldBeEndpoint(seed, direction)) return false;
        int seedTime = Clock(seed.Arrival, seed.Departure);
        int endTime = direction > 0 ? Clock(endpoint.Departure, endpoint.Arrival) : Clock(endpoint.Arrival, endpoint.Departure);
        if (endTime < 0 || seedTime < 0 || (direction > 0 ? endTime >= seedTime : endTime <= seedTime)) return false;

        var knownStops = State.Observations.SelectMany(o => o.Matches).Concat(verified.Values.SelectMany(group => group));
        var knownTimes = knownStops.Where(VerifiedRow).Select(row => direction > 0
            ? Clock(row.Arrival, row.Departure) : Clock(row.Departure, row.Arrival));
        if (knownTimes.Any(time => time >= 0 && (direction > 0 ? time > seedTime : time < seedTime))) return false;
        if (HasSettlementPath)
            return (direction < 0 ? State.Waypoints[0] : State.Waypoints.Last()) == seed.StationCode;
        if (State.ReferenceEarlierStations != null && State.ReferenceStations != null &&
            (direction < 0 ? State.ReferenceEarlierStations.Any() :
             State.ReferenceStations.Except(State.ReferenceEarlierStations).Any())) return false;

        bool onConfirmedTrack = false;
        foreach (var position in graph.Positions[seed.StationCode])
        {
            if (graph.TrainForbids(seed.Train,position.Line,seed.StationCode,leg.RootNeighbor,SeedBan)) continue;
            var line = graph.Lines[position.Line];
            int i = position.Index;
            bool usesEdge = (i > 0 && line[i - 1] == leg.RootNeighbor) ||
                (i + 1 < line.Length && line[i + 1] == leg.RootNeighbor);
            if (!usesEdge) continue;
            if ((i > 0 && i + 1 < line.Length) || line[0] == line[line.Length - 1]) return false;
            if (position.Line == leg.RootLine) onConfirmedTrack = true;
        }
        return onConfirmedTrack;
    }

    private static int Clock(string time, string other)
    {
        TimeSpan parsed;
        if (!TimeSpan.TryParseExact(string.IsNullOrEmpty(time) ? other : time, @"hh\:mm",
            CultureInfo.InvariantCulture, out parsed)) return -1;
        return (int)parsed.TotalMinutes;
    }

    private void StartEndpointRoute()
    {
        string from = State.OriginCode ?? origin, to = State.DestinationCode ?? destination;
        if (from != null && from == to)
            throw new InvalidDataException("始发站和终到站相同，无法据此确定经过当前站的单向径路。");
        CheckEndAtSeed(from, -1);
        CheckEndAtSeed(to, 1);
        if (!OriginReached && !DestinationReached && from != null && to != null)
        {
            if (TryThroughRoute(to, from, 1) || TryThroughRoute(from, to, -1)) return;
            if (State.OriginCode != null && State.DestinationCode != null)
                throw new InvalidDataException("客里表中未找到由始发站经过当前站、再接续到终到站的无折返径路。请核对两端站名。");
        }
        int direction = to != null && !DestinationReached && (State.DestinationCode != null || from == null || OriginReached) ? 1 : -1;
        if (closed.Contains(direction)) direction = -direction;
        string target = direction < 0 ? from : to;
        if (target == null)
        {
            RankOpenArm(direction, new[] { seed.StationCode }, -1);
            OpenSeed(direction, -1, null);
            return;
        }
        int[] tracks;
        var corridor = PathFromSeed(target, direction, null, -1, out tracks);
        if (corridor == null)
            throw new InvalidDataException("客里表中没有能从“" + StationCatalog.NameFor(seed.StationCode) +
                "”接续到“" + StationCatalog.NameFor(target) + "”的径路。");
        SeedCorridor(corridor, tracks, direction);
        if (!closed.Contains(-direction))
        {
            RankOpenArm(-direction, corridor, tracks[0]);
            OpenSeed(-direction, tracks[0], corridor[1]);
        }
    }

    private void CheckEndAtSeed(string target, int direction)
    {
        if (target == null) return;
        if (target == seed.StationCode)
        {
            if (!closed.Contains(direction) && (closed.Contains(-direction) || !EqualTimes(seed) || !CouldBeEndpoint(seed, direction)))
                throw new InvalidDataException("当前站的当日到发记录无法确认它是所选的" + (direction < 0 ? "始发站。" : "终到站。"));
            closed.Add(direction);
        }
        else if (closed.Contains(direction))
            throw new InvalidDataException("所选始发或终到方向与本站当日记录不符。");
    }

    private IEnumerable<string> ReferenceSide(int direction)
    {
        if (State.ReferenceEarlierStations == null || State.ReferenceStations == null) return Enumerable.Empty<string>();
        var earlier = new HashSet<string>(State.ReferenceEarlierStations);
        return State.ReferenceStations.Where(s => earlier.Contains(s) == (direction < 0));
    }

    private void RankOpenArm(int direction, string[] oppositeArm, int incoming)
    {
        AddReferenceArm(direction, ReferenceSide(direction), new HashSet<string>(oppositeArm), incoming,
            oppositeArm.Length>1 ? oppositeArm[1] : null);
    }

    private void SeedCorridor(string[] path, int[] tracks, int order)
    {
        int line = AddCorridor(path, tracks);
        directedCorridors[order] = line;
        SeedLeg(line, 1, 1, order);
    }

    private void StartAutomatic(int inward)
    {
        int early = Clock(seed.Arrival, seed.Departure), late = Clock(seed.Departure, seed.Arrival);
        string before = Target(seed.StationCode, -1, early, late), after = Target(seed.StationCode, 1, early, late);
        if (State.ReferenceEarlierStations != null && State.ReferenceStations != null)
        {
            var earlier = new HashSet<string>(State.ReferenceEarlierStations, StringComparer.Ordinal);
            var occupied = new HashSet<string> { seed.StationCode };
            int incoming = AddReferenceArm(-1, State.ReferenceStations.Where(earlier.Contains), occupied, -1);
            string approach=incoming<0 ? null : referenceEdges[-1].First(e=>e.Item1==seed.StationCode).Item3;
            AddReferenceArm(1, State.ReferenceStations.Where(code => !earlier.Contains(code)), occupied, incoming,approach);
            if (referenceEdges.Count > 0)
            {
                OpenSeed(inward, -1, null);
                return;
            }
        }
        if (before != null && after != null && before != seed.StationCode && after != seed.StationCode)
        {
            // The seeded station must be on the actual itinerary. Two independent
            // shortest paths can meet on incompatible lines or double back here.
            if (TryThroughRoute(before, after, -1) || TryThroughRoute(after, before, 1)) return;
        }

        string target = before != null && before != seed.StationCode ? before :
            after != null && after != seed.StationCode ? after : null;
        int direction = target == before ? -1 : 1;
        if (target != null && !closed.Contains(direction))
        {
            int[] edges;
            var path = graph.FindPath(seed.StationCode, target, out edges, null, seed.Train, null, -1,ban:SeedBan);
            if (path == null && target == before && after != null && !closed.Contains(1))
            {
                path = graph.FindPath(seed.StationCode, after, out edges, null, seed.Train, null, -1,ban:SeedBan);
                direction = 1;
            }
            if (path == null)
            {
                OpenSeed(inward, -1, null);
                return;
            }
            SeedCorridor(path, edges, direction);
            if (closed.Contains(-direction)) return;
            // Keep the unresolved half only. It must leave the seed on a
            // compatible arm, away from the first edge of the known half.
            OpenSeed(-direction, edges[0], path[1]);
            return;
        }
        OpenSeed(inward, -1, null);
    }

    // Expand successive historical stops into legal physical edges. The next
    // arm cannot reverse over this one or transfer at an unlisted junction.
    private int AddReferenceArm(int direction, IEnumerable<string> stops, HashSet<string> occupied, int incoming,
        string previousCode=null)
    {
        if (closed.Contains(direction)) return -1;
        string here = seed.StationCode;
        int firstLine = -1;
        var edges = new HashSet<Tuple<string, int, string>>();
        var departures = new HashSet<string>();
        foreach (string stop in stops)
        {
            if (occupied.Contains(stop) || !graph.Positions.ContainsKey(stop)) continue;
            int[] tracks;
            var path = graph.FindSegment(here, stop, out tracks, occupied, seed.Train,
                incoming < 0 || here == seed.StationCode ? null : graph.Names[incoming], incoming,null,null,previousCode,ban:SeedBan);
            if (path == null) continue;
            if (firstLine < 0) firstLine = tracks[0];
            for (int i = 0; i < tracks.Length; i++)
            {
                edges.Add(Tuple.Create(path[i], tracks[i], path[i+1]));
                departures.Add(path[i]);
                occupied.Add(path[i+1]);
            }
            incoming = tracks[tracks.Length-1];
            previousCode = path[path.Length-2];
            here = stop;
        }
        if (edges.Count > 0)
        {
            referenceEdges.Add(direction, edges);
            referenceDepartures.Add(direction, departures);
        }
        return firstLine;
    }

    private bool ReferenceContinues(string code, int direction)
    {
        HashSet<string> departures;
        return referenceDepartures.TryGetValue(direction, out departures) && departures.Contains(code);
    }

    private string[] PathFromSeed(string target, int direction, HashSet<string> excluded, int incoming, out int[] edges,
        string approach=null)
    {
        if (State.SearchMode == RouteSearchMode.ToDestination)
        {
            string[] today = VerifiedWaypoints(target, direction);
            int[] confirmedTracks;
            var confirmedPath = PathVia(target, today, excluded, incoming, out confirmedTracks,approach);
            var guide = ReferenceSide(direction).TakeWhile(code => code != target)
                .Where(graph.Positions.ContainsKey).ToArray();
            if (guide.Length > 0)
            {
                var historicalPath = PathVia(target, guide, excluded, incoming, out edges,approach);
                if (historicalPath != null && (confirmedPath == null ||
                    today.Where(confirmedPath.Contains).SequenceEqual(historicalPath.Where(today.Contains)))) return historicalPath;
            }
            if (confirmedPath != null) { edges = confirmedTracks; return confirmedPath; }
        }
        return graph.FindSegment(seed.StationCode, target, out edges, excluded, seed.Train, null, incoming,null,null,approach,ban:SeedBan);
    }

    private string[] VerifiedWaypoints(string target, int direction)
    {
        // Measure progress in minutes outward from the seed in either direction.
        bool backwards = direction < 0;
        int start = backwards ? Clock(seed.Arrival, seed.Departure) : Clock(seed.Departure, seed.Arrival);
        if (start < 0) return new string[0];
        List<RailRow> atTarget;
        int end = -1;
        if (verified.TryGetValue(target, out atTarget)) end = backwards
            ? Clock(atTarget[0].Departure, atTarget[0].Arrival) : Clock(atTarget[0].Arrival, atTarget[0].Departure);
        var candidates = verified.Values.Select(group => group[0])
            .Where(row => row.StationCode != target && graph.Positions.ContainsKey(row.StationCode) &&
                !string.IsNullOrEmpty(row.Arrival) && !string.IsNullOrEmpty(row.Departure) && InwardDirection(row) == 0)
            .Select(row => new { Code = row.StationCode, Arrival = Clock(row.Arrival, null), Departure = Clock(row.Departure, null) })
            .Where(stop => stop.Arrival >= 0 && stop.Departure >= stop.Arrival)
            .Select(stop => new { stop.Code, Near = backwards ? start - stop.Departure : stop.Arrival - start,
                Far = backwards ? start - stop.Arrival : stop.Departure - start })
            .Where(stop => stop.Near > 0 && (end < 0 || stop.Far <= direction * (end - start)))
            .OrderBy(stop => stop.Near).ThenBy(stop => stop.Far).ThenBy(stop => stop.Code, StringComparer.Ordinal);
        var result = new List<string>();
        int last = 0;
        foreach (var stop in candidates)
            if (stop.Near >= last) { result.Add(stop.Code); last = stop.Far; }
        return result.ToArray();
    }

    // At each waypoint, keep a legal tail to the target before committing the detour.
    private string[] PathVia(string target, string[] waypoints, HashSet<string> excluded, int incoming, out int[] edges,
        string approach)
    {
        edges = null;
        if (waypoints.Length == 0) return null;
        var remaining = new HashSet<string>(waypoints) { target };
        var path = new List<string> { seed.StationCode };
        var tracks = new List<int>();
        var visited = excluded == null ? new HashSet<string>() : new HashSet<string>(excluded);
        visited.Add(seed.StationCode);
        string[] lastTail = null;
        int[] lastTailTracks = null;
        foreach (string stop in waypoints)
        {
            remaining.Remove(stop);
            if (visited.Contains(stop)) continue;
            var avoid = new HashSet<string>(visited);
            avoid.UnionWith(remaining);
            int[] segmentTracks, tailTracks;
            var segment = graph.FindSegment(path[path.Count-1], stop, out segmentTracks, avoid, seed.Train, null, incoming,
                null,null,path.Count>1 ? path[path.Count-2] : approach,ban:SeedBan);
            if (segment == null) continue;
            var traversed = new HashSet<string>(visited);
            traversed.UnionWith(segment);
            int lastLine = segmentTracks[segmentTracks.Length-1];
            var tail = graph.FindSegment(stop, target, out tailTracks, traversed, seed.Train, null, lastLine,
                null,null,segment[segment.Length-2],ban:SeedBan);
            if (tail == null) continue;
            path.AddRange(segment.Skip(1));
            tracks.AddRange(segmentTracks);
            visited = traversed;
            incoming = lastLine;
            lastTail = tail;
            lastTailTracks = tailTracks;
        }
        if (lastTail == null) return null;
        path.AddRange(lastTail.Skip(1));
        tracks.AddRange(lastTailTracks);
        edges = tracks.ToArray();
        return path.ToArray();
    }

    private bool TryThroughRoute(string first, string second, int firstDirection)
    {
        int[] firstEdges, secondEdges;
        string[] a = PathFromSeed(first, firstDirection, null, -1, out firstEdges);
        if (a == null) return false;
        string[] b = PathFromSeed(second, -firstDirection, new HashSet<string>(a.Skip(1)), firstEdges[0], out secondEdges,a[1]);
        if (b == null || a.Skip(1).Intersect(b.Skip(1)).Any() ||
            graph.ConflictingTurn(a[1],seed.StationCode,b[1],firstEdges[0],secondEdges[0])) return false;
        SeedCorridor(a, firstEdges, firstDirection);
        SeedCorridor(b, secondEdges, -firstDirection);
        return true;
    }

    private void OpenSeed(int order, int otherLine, string otherNeighbor)
    {
        foreach (var pos in graph.Positions[seed.StationCode])
        {
            if (otherLine >= 0 && pos.Line != otherLine && !graph.CanChangeLine(seed.StationCode, otherLine, pos.Line)) continue;
            for (int step = -1; step <= 1; step += 2)
            {
                int next = pos.Index + step;
                if (next >= 0 && next < lines[pos.Line].Length && lines[pos.Line][next] != otherNeighbor &&
                    !graph.ConflictingTurn(otherNeighbor,seed.StationCode,lines[pos.Line][next],otherLine,pos.Line))
                    SeedLeg(pos.Line, next, step, order);
            }
        }
    }

    private void SeedLeg(int line, int index, int step, int order)
    {
        if (index < 0 || index >= lines[line].Length || closed.Contains(order)) return;
        if (HasConstraints && line < graph.Lines.Count && constraintStops.Contains(lines[line][index])) return;
        var leg = new Leg { Line = line, Index = index, Step = step, Order = order,
            Anchor = seed.StationCode, Earlier = Clock(seed.Arrival, seed.Departure), Later = Clock(seed.Departure, seed.Arrival) };
        leg.RootNeighbor = Code(leg);
        leg.RootLine = PhysicalLine(leg);
        Enqueue(leg);
    }

    private void Enqueue(Leg leg)
    {
        // Virtual corridors share the same restriction as open, station-by-station searches.
        if (graph.TrainForbids(seed.Train,PhysicalLine(leg),lines[leg.Line][leg.Index-leg.Step],Code(leg),SeedBan)) return;
        if (leg.Line >= graph.Lines.Count)
            leg.Priority = State.SearchMode == RouteSearchMode.ToDestination &&
                leg.Order == (State.DestinationCode == null ? -1 : 1) ? -1 : 0;
        else
        {
            // Probe nearby seed arms while their direction is unknown. A precise
            // hit puts the uninterrupted physical line ahead of any junction turns.
            int preference = trainParity * graph.AwayFromBeijing[leg.Line] * (leg.Order < 0 ? -1 : 1);
            int parityPenalty = preference != 0 && preference != leg.Step ? 1 : 0;
            leg.Priority = leg.Anchor == seed.StationCode ? 10 + parityPenalty : 2;
            // Until the first reliable hit, try a few stations on a line suited
            // to this service before spending requests on another seed arm.
            if (leg.Anchor == seed.StationCode && leg.Transfers == 0 &&
                !MileageRouting.MatchesTrainClass(graph.Names[leg.Line], seed.Train))
                leg.Priority += 4;
            // A legal turn at a recent junction must get a look before a long
            // run of unserved stations exhausts the whole main line. This is a
            // ranking cost; a train may still skip any number of stations.
            leg.Priority += leg.Transfers * 4;
            if (leg.Anchor == seed.StationCode && leg.Transfers == 0)
            {
                // Without a second known stop, try consecutive stations on one
                // arm before switching to an equally plausible arm at the seed.
                const int trialLength = 3;
                int withinTrial = leg.UnconfirmedStops % trialLength;
                leg.Priority += leg.UnconfirmedStops - withinTrial + (withinTrial == 0 ? 1 : 0);
            }
            else leg.Priority += leg.UnconfirmedStops;
            if (referenceEdges.Count > 0)
            {
                var edge = Tuple.Create(lines[leg.Line][leg.Index-leg.Step], leg.Line, Code(leg));
                if (referenceEdges.Any(arm => (leg.Order == 0 || leg.Order == arm.Key) && arm.Value.Contains(edge)))
                    leg.Priority = 0;
            }
        }
        // Alternative paths can converge before the next confirmed stop. Keep the
        // cheapest arrival on the same directed edge for this root and time anchor.
        leg.QueueKey = string.Join("|", new object[] { leg.Line, leg.Index, leg.Step, leg.Anchor, leg.Order,
            leg.RootLine, leg.RootNeighbor, leg.Earlier, leg.Later });
        int best;
        if (scheduled.TryGetValue(leg.QueueKey, out best) && best <= leg.Priority) return;
        scheduled[leg.QueueKey] = leg.Priority;
        frontier.Enqueue(leg);
    }

    private string Code(Leg leg) { return lines[leg.Line][leg.Index]; }

    private bool Active(Leg leg, bool assignDirection = true)
    {
        if (closed.Count == 2 || scheduled[leg.QueueKey] < leg.Priority) return false;
        int order = leg.Order;
        if (order == 0)
        {
            // Once one side is known, remaining seed arms can only represent
            // the opposite side, and cannot reverse over the confirmed track.
            foreach (var entry in roots)
            {
                if (entry.Value.RootNeighbor == leg.RootNeighbor ||
                    (entry.Value.RootLine != leg.RootLine &&
                     (!graph.CanChangeLine(seed.StationCode, entry.Value.RootLine, leg.RootLine) ||
                      graph.ConflictingTurn(entry.Value.RootNeighbor,seed.StationCode,leg.RootNeighbor,
                          entry.Value.RootLine,leg.RootLine)))) return false;
                order = -entry.Key;
                break;
            }
        }
        int fixedLine;
        if (assignDirection) leg.Order = order;
        return order == 0 || (!closed.Contains(order) && anchors[order] == leg.Anchor &&
            (!directedCorridors.TryGetValue(order, out fixedLine) || fixedLine == leg.Line));
    }

    private bool Retraces(Leg leg, string code)
    {
        if (code == seed.StationCode) return true;
        for (var prior = leg; prior != null; prior = prior.Parent)
            if (Code(prior) == code) return true;
        return false;
    }

    private void Continue(Leg leg, int line, int next, int step, int order, string anchor, int early, int late, int turns)
    {
        if (HasConstraints)
        {
            if (line == constraintLine && (next < 0 || next >= lines[line].Length))
            {
                ExtendConstraintRoute(leg, order, anchor, early, late, turns);
                return;
            }
            if (line < graph.Lines.Count && next >= 0 && next < lines[line].Length && constraintStops.Contains(lines[line][next]))
                return;
        }
        if (next < 0 || next >= lines[line].Length) return;
        string code = lines[line][next];
        if (code == seed.StationCode || code == anchor) return;
        if (line < graph.Lines.Count && Retraces(leg, code)) return;
        if (graph.HasTrackRestriction(Code(leg)))
        {
            string previous = lines[leg.Line][leg.Index-leg.Step];
            int departure = line < graph.Lines.Count ? line : pathEdges[line][step > 0 ? next-1 : next];
            if (graph.ConflictingTurn(previous,Code(leg),code,PhysicalLine(leg),departure)) return;
        }
        Enqueue(new Leg { Line = line, Index = next, Step = step, Order = order, Anchor = anchor,
            Earlier = early, Later = late, Transfers = turns, RootNeighbor = leg.RootNeighbor, RootLine = leg.RootLine,
            Parent = leg, UnconfirmedStops = anchor != leg.Anchor ? 0 : leg.UnconfirmedStops + (Code(leg).StartsWith("@", StringComparison.Ordinal) ? 0 : 1) });
    }

    private void Advance(Leg leg, string here, int order, string anchor, int early, int late, bool hit)
    {
        if (order != 0 && here == RequestedEnd(order)) return;
        if (hit && leg.Line >= graph.Lines.Count && !HasSettlementPath && !HasConstraints && verified.ContainsKey(here) &&
            leg.Index + leg.Step == lines[leg.Line].Length)
        {
            // A verified passenger stop can be in the middle of the service.
            // Leave a completed estimated segment on the physical arrival track.
            directedCorridors.Remove(order);
            int incoming = PhysicalLine(leg);
            string prior = lines[leg.Line][leg.Index - leg.Step];
            foreach (var pos in graph.Positions[here].Where(p => p.Line == incoming))
                for (int step = -1; step <= 1; step += 2)
                {
                    int from = pos.Index - step;
                    if (from < 0 || from >= lines[incoming].Length || lines[incoming][from] != prior) continue;
                    var arrival = new Leg { Line = incoming, Index = pos.Index, Step = step, Parent = leg.Parent,
                        Order = order, Anchor = leg.Anchor, RootNeighbor = leg.RootNeighbor, RootLine = leg.RootLine };
                    Advance(arrival, here, order, anchor, early, late, true);
                }
            return;
        }
        int turns = hit ? 0 : leg.Transfers;
        int straight = leg.Index + leg.Step;
        Continue(leg, leg.Line, straight, leg.Step, order, anchor, early, late, turns);
        if (leg.Line >= graph.Lines.Count) return;
        string previous = lines[leg.Line][leg.Index - leg.Step];
        foreach (var pos in graph.Positions[here])
        {
            if (pos.Line == leg.Line || !graph.CanChangeLine(here, leg.Line, pos.Line)) continue;
            for (int step = -1; step <= 1; step += 2)
            {
                int next = pos.Index + step;
                if (next >= 0 && next < lines[pos.Line].Length && lines[pos.Line][next] != previous && !Retraces(leg, lines[pos.Line][next]))
                    Continue(leg, pos.Line, next, step, order, anchor, early, late, turns + 1);
            }
        }
    }

    private bool PlanFromHit(Leg leg, string here, int order, int early, int late)
    {
        if (order == 0 || HasSettlementPath || HasConstraints || (State.SearchMode != RouteSearchMode.ToDestination && ReferenceContinues(here, order)) || (leg.Line >= graph.Lines.Count &&
            (leg.Index + leg.Step != lines[leg.Line].Length || !verified.ContainsKey(here)))) return false;
        string target = Target(here, order, early, late);
        if (target == null || target == here || !graph.Positions.ContainsKey(target)) return false;
        var behind = new HashSet<string> { seed.StationCode };
        for (var p = leg.Parent; p != null; p = p.Parent) behind.Add(Code(p));
        if (behind.Contains(target)) return false;
        int[] edges;
        int incoming = PhysicalLine(leg);
        var path = graph.FindSegment(here, target, out edges, behind, seed.Train, graph.Names[incoming], incoming,
            null,null,lines[leg.Line][leg.Index-leg.Step],ban:SeedBan);
        if (path == null) return false;
        int id = AddCorridor(path, edges);
        directedCorridors[order] = id;
        Continue(leg, id, 1, 1, order, here, early, late, 0);
        return true;
    }

    private void PlanOppositeFromSeed(Leg leg, int order)
    {
        if (HasSettlementPath || HasConstraints || order == 0 || (State.SearchMode != RouteSearchMode.ToDestination && ReferenceContinues(seed.StationCode, order)) ||
            closed.Contains(order) || anchors[order] != seed.StationCode ||
            directedCorridors.ContainsKey(order)) return;
        string target = Target(seed.StationCode, order, Clock(seed.Arrival, seed.Departure), Clock(seed.Departure, seed.Arrival));
        if (target == null || target == seed.StationCode || !graph.Positions.ContainsKey(target)) return;
        var occupied = new HashSet<string>();
        for (var p = leg; p != null; p = p.Parent) occupied.Add(Code(p));
        if (occupied.Contains(target)) return;
        int[] edges;
        var path = graph.FindSegment(seed.StationCode, target, out edges, occupied, seed.Train, null, leg.RootLine,
            null,null,leg.RootNeighbor,ban:SeedBan);
        if (path == null) return;
        int id = AddCorridor(path, edges);
        directedCorridors[order] = id;
        SeedLeg(id, 1, 1, order);
    }

    private void Drain()
    {
        DrainMainRoute();
        gapProbe = null;
        if (!HasSettlementPath &&
            (frontier.Count == 0 || NextIsExploratory || roots.Values.Any(leg => leg.UnconfirmedStops > 0)))
            CheckTimetableGaps();
    }

    private void DrainMainRoute()
    {
        while (frontier.Count > 0)
        {
            Leg leg = frontier.Peek();
            if (!Active(leg)) { frontier.Dequeue(); continue; }
            string code = Code(leg);
            List<RailRow> board = null;
            bool connector = code.StartsWith("@", StringComparison.Ordinal);
            if (deferred.Contains(code))
            {
                frontier.Dequeue();
                deferredLegs.Add(leg);
                if (code != origin && code != destination)
                    Advance(leg, code, leg.Order, leg.Anchor, leg.Earlier, leg.Later, false);
                continue;
            }
            if (!connector && !verified.TryGetValue(code, out board) && !boards.TryGetValue(code, out board)) return;
            frontier.Dequeue();
            if (code == seed.StationCode) continue;
            var matches = connector ? null : TrainContinuity.Select(seed, board, leg.Order, leg.Earlier, leg.Later, false);
            if (connector || matches.Count == 0)
            {
                if (code != origin && code != destination)
                    Advance(leg, code, leg.Order, leg.Anchor, leg.Earlier, leg.Later, false);
                continue;
            }
            bool usable = false;
            foreach (RailRow match in matches)
            {
                int arrival = Clock(match.Arrival, match.Departure), departure = Clock(match.Departure, match.Arrival);
                if (arrival < 0 && departure < 0)
                {
                    if (!match.InferredRenumbering) found[RowKey(match)] = match;
                    usable = true;
                    Continue(leg, leg.Line, leg.Index + leg.Step, leg.Step, leg.Order, leg.Anchor, leg.Earlier, leg.Later, leg.Transfers);
                    continue;
                }
                int inward = InwardDirection(match);
                bool later = leg.Order >= 0 && inward != 1 && arrival >= 0 && (leg.Later < 0 || arrival >= leg.Later);
                bool earlier = leg.Order <= 0 && inward != -1 && departure >= 0 && (leg.Earlier < 0 || departure <= leg.Earlier);
                if (!later && !earlier) continue;
                usable = true;
                found[RowKey(match)] = match;
                if (match.InferredRenumbering)
                {
                    if (code != origin && code != destination)
                        Continue(leg, leg.Line, leg.Index + leg.Step, leg.Step, leg.Order, leg.Anchor,
                            leg.Earlier, leg.Later, leg.Transfers);
                    continue;
                }
                int order = later && earlier ? leg.Order : later ? 1 : -1;
                if (origin == null) origin = ResolveEndpoint(match.Origin);
                if (destination == null) destination = ResolveEndpoint(match.Destination);
                bool atEndpoint = inward != 0 || (order != 0 && EqualTimes(match) && CouldBeEndpoint(match, order));
                if (order != 0)
                {
                    roots[order] = leg;
                    anchors[order] = code;
                    int seedInward = InwardDirection(seed);
                    if (seedInward != 0 && MatchesRequestedEnd(seed.StationCode, -seedInward)) closed.Add(-seedInward);
                    if (atEndpoint && MatchesRequestedEnd(code, order))
                    {
                        closed.Add(order);
                        if (!closed.Contains(-order) && MatchesRequestedEnd(seed.StationCode, -order) &&
                            SeedEndsOppositeArm(leg, match, -order)) closed.Add(-order);
                    }
                    PlanOppositeFromSeed(leg, -order);
                }
                if (atEndpoint) continue;
                if (!PlanFromHit(leg, code, order, arrival, departure))
                    Advance(leg, code, order, code, arrival, departure, true);
            }
            if (!usable)
            {
                if (code != origin && code != destination)
                    Advance(leg, code, leg.Order, leg.Anchor, leg.Earlier, leg.Later, false);
            }
        }
        if (HasSettlementPath) RefineSettlementMatches(lines[lines.Count - 1]);
        else
        {
            foreach (var arm in roots)
            {
                var corridor = new List<string>();
                for (var p = arm.Value; p != null; p = p.Parent) corridor.Add(Code(p));
                corridor.Add(seed.StationCode);
                if (arm.Key > 0) corridor.Reverse();
                RefineSettlementMatches(corridor.ToArray());
            }
        }
    }

    private void RefineSettlementMatches(string[] corridor)
    {
        var exact = found.Values.Where(r => !r.InferredRenumbering).GroupBy(r => r.StationCode)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
        var repeated = new HashSet<string>(corridor.GroupBy(s => s).Where(g => g.Count() > 1).Select(g => g.Key));
        int previous = -1;
        for (int i = 0; i < corridor.Length; i++)
        {
            RailRow last;
            if (!exact.TryGetValue(corridor[i], out last) || repeated.Contains(corridor[i])) continue;
            if (previous >= 0)
            {
                var first = exact[corridor[previous]];
                int after = Clock(first.Departure, first.Arrival), before = Clock(last.Arrival, last.Departure);
                if (after >= 0 && before > after)
                    for (int j = previous + 1; j < i; j++)
                    {
                        List<RailRow> board;
                        if (repeated.Contains(corridor[j]) || !boards.TryGetValue(corridor[j], out board) ||
                            board.Count == 0 || !board[0].InferredRenumbering) continue;
                        foreach (var row in board) found.Remove(RowKey(row));
                        foreach (var row in TrainContinuity.Select(seed, board, 1, after, before, true))
                            found[RowKey(row)] = row;
                    }
            }
            previous = i;
        }
    }

}
