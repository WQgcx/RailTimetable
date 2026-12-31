using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

// The chinese-railway-gtfs feed publishes explicit service dates. A service
// date belongs to the first stop, even when the station board is days later.
internal sealed class GtfsData
{
    private sealed class Station
    {
        internal string Code, Name;
    }

    private sealed class Stop
    {
        internal Station At;
        internal int Seq, Arrival, Departure;
    }

    private sealed class Trip
    {
        internal string Id, Code;
        internal HashSet<DateTime> Days;
        internal readonly List<Stop> Stops = new List<Stop>();
        internal Trip Equivalent;

        internal bool SameSchedule(Trip other)
        {
            if (Code != other.Code || Stops.Count != other.Stops.Count) return false;
            for (int i = 0; i < Stops.Count; i++) {
                Stop a = Stops[i], b = other.Stops[i];
                if (a.At.Name != b.At.Name || a.Arrival != b.Arrival || a.Departure != b.Departure)
                    return false;
            }
            return true;
        }

        internal int Offset(int index)
        {
            Stop s = Stops[index];
            return (index == Stops.Count - 1 ? s.Arrival : s.Departure) / 1440;
        }

        private static string Clock(int minutes, bool full)
        {
            return (minutes / 60 % 24).ToString("00", CultureInfo.InvariantCulture) + ":" +
                (minutes % 60).ToString("00", CultureInfo.InvariantCulture) +
                (full && minutes >= 1440 ? " (+" + minutes / 1440 + "天)" : "");
        }

        internal RailRow Row(int index, DateTime originDay, bool full)
        {
            Stop s = Stops[index];
            return new RailRow {
                TrainNo = Id, Train = Code, OriginDate = originDay,
                StationCode = s.At.Code, Station = s.At.Name,
                Origin = Stops[0].At.Name, Destination = Stops[Stops.Count - 1].At.Name,
                Arrival = index == 0 ? "" : Clock(s.Arrival, full),
                Departure = index == Stops.Count - 1 ? "" : Clock(s.Departure, full),
                ArrivalDay = s.Arrival / 1440, DepartureDay = s.Departure / 1440
            };
        }

        internal List<RailRow> Full(DateTime originDay)
        {
            var result = new List<RailRow>(Stops.Count);
            for (int i = 0; i < Stops.Count; i++) result.Add(Row(i, originDay, true));
            return result;
        }
    }

    private readonly Dictionary<string, Trip> trips = new Dictionary<string, Trip>();
    private readonly Dictionary<string, List<Trip>> trains = new Dictionary<string, List<Trip>>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Tuple<Trip, int>>> boards = new Dictionary<string, List<Tuple<Trip, int>>>();
    private readonly Dictionary<string, string> telecodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<DateTime> coverage = new HashSet<DateTime>();
    internal bool Covers(DateTime day) { return coverage.Contains(day.Date); }
    internal string Version { get; private set; }
    internal DateTime LastDay { get; private set; }
    internal string[] StationNames { get { return boards.Keys.OrderBy(n => n).ToArray(); } }

    internal StationCatalog.Entry[] ExtraStations()
    {
        return boards.Where(p=>!StationCatalog.ContainsName(p.Key)).Select(p=>new StationCatalog.Entry {
            Name=p.Key, Code=p.Value[0].Item1.Stops[p.Value[0].Item2].At.Code, Pinyin="", Initials=""
        }).ToArray();
    }
    private GtfsData() {}

    internal string Resolve(string name)
    {
        string value = StationCatalog.PublishedName((name ?? "").Normalize(NormalizationForm.FormKC));
        if (boards.ContainsKey(value)) return value;
        string station;
        if (telecodes.TryGetValue(value, out station) && boards.ContainsKey(station)) return station;
        if (value.EndsWith("站", StringComparison.Ordinal)) {
            value = value.Substring(0, value.Length - 1).TrimEnd();
            if (boards.ContainsKey(value)) return value;
        }
        throw new ArgumentException("公开时刻表中没有该车站，请检查站名、电报码或更新时刻表。");
    }

    internal List<RailRow> Board(string name, DateTime day)
    {
        PublicPeriod.Require(day);
        day = day.Date;
        if (!coverage.Contains(day))
            throw new ArgumentException("本地公开时刻表未覆盖所选日期，请先更新时刻表。");
        var result = new List<RailRow>();
        var seen = new HashSet<Tuple<Trip, int>>();
        foreach (var visit in boards[Resolve(name)]) {
            Trip trip = visit.Item1;
            int i = visit.Item2;
            DateTime origin = day.AddDays(-trip.Offset(i));
            if (trip.Days.Contains(origin) && seen.Add(Tuple.Create(trip.Equivalent, i)))
                result.Add(trip.Row(i, origin, false));
        }
        return result.OrderBy(r => r.Departure.Length == 0 ? r.Arrival : r.Departure, StringComparer.Ordinal)
            .ThenBy(r => r.Train, StringComparer.Ordinal).ToList();
    }

    internal List<RailRow> Route(RailRow visit, DateTime day)
    {
        PublicPeriod.Require(day);
        Trip trip;
        if (!coverage.Contains(day.Date) || visit == null || !visit.OriginDate.HasValue ||
            !trips.TryGetValue(visit.TrainNo ?? "", out trip)) return null;
        DateTime origin = visit.OriginDate.Value.Date;
        if (!trip.Days.Contains(origin) || (trip.Code != visit.Train && !trip.Code.Split('/').Contains(visit.Train)))
            return null;
        string station = StationCatalog.PublishedName(visit.Station);
        for (int i = 0; i < trip.Stops.Count; i++)
            if (trip.Stops[i].At.Name == station && origin.AddDays(trip.Offset(i)) == day.Date)
                return trip.Full(origin);
        return null;
    }

    private IEnumerable<Trip> Active(string code, DateTime originDay)
    {
        PublicPeriod.Require(originDay);
        List<Trip> matches;
        if (!trains.TryGetValue((code ?? "").Trim(), out matches)) yield break;
        var seen = new HashSet<Trip>();
        foreach (Trip trip in matches) {
            if (trip.Days.Contains(originDay.Date) && seen.Add(trip.Equivalent)) yield return trip;
        }
    }

    internal List<RailRow> Query(string code, DateTime originDay)
    {
        var active=Active(code,originDay).Take(2).ToArray();
        return active.Length==1 ? active[0].Full(originDay.Date) : null;
    }

    internal List<List<RailRow>> MatchingSchedules(string code, DateTime day)
    {
        return Active(code,day).Select(t=>t.Full(day.Date)).OrderBy(rows=>rows[0].Departure)
            .ThenBy(rows=>rows[0].Station).ToList();
    }

    internal bool AmbiguousNumber(string code, DateTime day)
    { return Active(code,day).Skip(1).Any(); }

    // Sharing a number does not make two published trips the same train.
    // Only send a number if it uniquely identifies the chosen run that day.
    internal string ExclusiveNumber(string preferred, RailRow selected)
    {
        Trip trip;
        if (selected==null || !selected.OriginDate.HasValue ||
            !trips.TryGetValue(selected.TrainNo??"",out trip)) return null;
        var day=selected.OriginDate.Value.Date;
        PublicPeriod.Require(day);
        if (!trip.Days.Contains(day)) return null;
        foreach (var code in trip.Code.Split('/').OrderByDescending(c=>c==preferred)) {
            var matches=Active(code,day).Take(2).ToArray();
            if (matches.Length==1 && matches[0].Equivalent==trip.Equivalent) return code;
        }
        return null;
    }

    internal static GtfsData Parse(Stream input)
    {
        var data = new GtfsData();
        using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true)) {
            if (zip.Entries.Count > 64 || zip.GetEntry("calendar.txt") != null)
                throw Invalid("不支持此数据包格式");
            data.Load(zip);
        }
        return data;
    }

    private void Load(ZipArchive zip)
    {
        Version = Rows(zip, "feed_info", 1, "feed_version").Select(r => r[0]).SingleOrDefault();
        ParseDate(Version);
        var services = new Dictionary<string, HashSet<DateTime>>();
        foreach (var row in Rows(zip, "calendar_dates", 500000, "service_id", "date", "exception_type")) {
            var day = ParseDate(row[1]);
            HashSet<DateTime> days;
            if (!services.TryGetValue(row[0], out days)) services.Add(row[0], days = new HashSet<DateTime>());
            if (row[2] == "1") {
                days.Add(day);
                coverage.Add(day);
            } else if (row[2] != "2") throw Invalid("开行日期标记无效");
        }
        if (coverage.Count == 0) throw Invalid("缺少开行日期");
        LastDay = coverage.Max();
        var stops = new Dictionary<string, Station>();
        foreach (var row in Rows(zip, "stops", 30000, "stop_id", "stop_name")) {
            string name = StationCatalog.PublishedName(row[1]);
            // Some physical stations have multiple IDs, or a trailing slash in the feed.
            string code = StationCatalog.ContainsName(name) ? StationCatalog.Resolve(name) : row[0].TrimEnd('/');
            if (name.Length == 0 || name.Length > 64 || !char.IsLetterOrDigit(name[0]) ||
                name.Any(char.IsControl) || stops.ContainsKey(row[0])) throw Invalid("车站数据无效");
            stops.Add(row[0], new Station { Code = code, Name = name });
            telecodes[row[0]] = telecodes[code] = name;
        }
        foreach (var row in Rows(zip, "trips", 80000, "trip_id", "route_id", "service_id")) {
            HashSet<DateTime> days;
            if (trips.ContainsKey(row[0]) || !services.TryGetValue(row[2], out days) ||
                row[1].Length > 80 || row[1].Split('/').Any(c => c.Length == 0 || !c.All(char.IsLetterOrDigit)))
                throw Invalid("车次数据无效");
            trips.Add(row[0], new Trip { Id = row[0], Code = row[1], Days = days });
        }
        foreach (var row in Rows(zip, "stop_times", 700000, "trip_id", "stop_id", "stop_sequence", "arrival_time", "departure_time")) {
            Trip trip;
            Station station;
            int seq;
            if (!trips.TryGetValue(row[0], out trip) || !stops.TryGetValue(row[1], out station) ||
                !int.TryParse(row[2], NumberStyles.None, CultureInfo.InvariantCulture, out seq) ||
                trip.Stops.Count >= 512) throw Invalid("停站数据无效");
            trip.Stops.Add(new Stop { Seq = seq, At = station, Arrival = Minutes(row[3]), Departure = Minutes(row[4]) });
        }
        if (trips.Count == 0) throw Invalid("缺少车次");
        foreach (Trip trip in trips.Values) Index(trip);
    }

    private void Index(Trip trip)
    {
        var stops = trip.Stops;
        if (stops.Count < 2) throw Invalid("车次停站不完整");
        stops.Sort((x,y) => x.Seq.CompareTo(y.Seq));
        stops[0].Arrival = stops[0].Departure;
        stops[stops.Count - 1].Departure = stops[stops.Count - 1].Arrival;
        for (int i = 0; i < stops.Count; i++) {
            Stop s = stops[i];
            // A midnight stop can be encoded as 47:56 arrival, 24:21 departure.
            // Accept the prior-day correction only if the previous stop still precedes it.
            if (s.Arrival > s.Departure && i > 0 && s.Arrival - 1440 >= stops[i - 1].Departure)
                s.Arrival -= 1440;
            if (s.Arrival > s.Departure || (i == 0 && s.Departure >= 1440) ||
                (i > 0 && (s.Seq == stops[i - 1].Seq || s.Arrival < stops[i - 1].Departure)))
                throw Invalid("停站顺序或跨日时刻无效");
            List<Tuple<Trip, int>> visits;
            if (!boards.TryGetValue(s.At.Name, out visits))
                boards.Add(s.At.Name, visits = new List<Tuple<Trip, int>>());
            visits.Add(Tuple.Create(trip, i));
        }
        // Keep the active trip ID for each day, even for duplicate published runs.
        List<Trip> similar;
        trip.Equivalent = trains.TryGetValue(trip.Code, out similar) ? similar.FirstOrDefault(trip.SameSchedule) ?? trip : trip;
        foreach (string alias in trip.Code.Split('/').Concat(new[] { trip.Code }).Distinct()) {
            List<Trip> group;
            if (!trains.TryGetValue(alias, out group)) trains.Add(alias, group = new List<Trip>());
            if (group.Count >= 256) throw Invalid("同号车次过多");
            group.Add(trip);
        }
    }

    private static DateTime ParseDate(string text)
    {
        DateTime day;
        if (!DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            throw Invalid("日期格式无效");
        return day;
    }

    private static int Minutes(string text)
    {
        var parts = text.Split(':');
        int h, m, s;
        if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out h) || h >= 24 * 15 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m) || m > 59 ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out s) || s > 59)
            throw Invalid("到发时刻格式无效");
        return h * 60 + m;
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException("公开时刻表数据包无效，" + reason + "。");
    }

    // Load only named entries. Bound both advertised and actual expanded bytes.
    private static IEnumerable<string[]> Rows(ZipArchive archive, string table, int maxRows, params string[] fields)
    {
        string file = table + ".txt";
        var entry = archive.GetEntry(file);
        if (entry == null || entry.Length <= 0 || entry.Length > 32 * 1024 * 1024 ||
            archive.Entries.Count(e => e.FullName == file) != 1) throw Invalid(file + " 缺失、重复或过大");
        var bytes = new byte[(int)entry.Length];
        using (var stream = entry.Open()) {
            for (int i = 0; i < bytes.Length; ) {
                int n = stream.Read(bytes, i, bytes.Length - i);
                if (n == 0) throw Invalid(file + " 不完整");
                i += n;
            }
            if (stream.ReadByte() != -1) throw Invalid(file + " 长度异常");
        }
        using (var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true))) {
            string[] header = Csv(reader.ReadLine());
            int[] columns = fields.Select(f => Array.IndexOf(header, f)).ToArray();
            if (columns.Contains(-1)) throw Invalid(file + " 缺少必需字段");
            string line;
            while ((line = reader.ReadLine()) != null) {
                if (line.Length == 0) continue;
                string[] cells = Csv(line);
                if (--maxRows < 0 || cells.Length != header.Length) throw Invalid(file + " 行列数异常");
                var result = new string[fields.Length];
                for (int i = 0; i < result.Length; i++) {
                    string value = cells[columns[i]].Trim();
                    if (value.Length == 0 || value.Length > 128) throw Invalid(file + " 字段长度异常");
                    result[i] = value;
                }
                yield return result;
            }
        }
    }

    private static string[] Csv(string line)
    {
        if (line == null || line.Length > 4096) throw Invalid("数据行长度异常");
        if (line.IndexOf('"') < 0) return line.Split(',');
        var cells = new List<string>();
        var text = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++) {
            char ch = line[i];
            if (ch == '"') {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { text.Append('"'); i++; }
                else quoted = !quoted;
            } else if (!quoted && ch == ',') {
                cells.Add(text.ToString());
                text.Clear();
            } else text.Append(ch);
        }
        if (quoted) throw Invalid("数据行引号不完整");
        cells.Add(text.ToString());
        return cells.ToArray();
    }
}
