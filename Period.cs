using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal static class PublicPeriod
{
    internal static DateTime Today { get { return DateTime.UtcNow.AddHours(8).Date; } }
    internal static bool Contains(DateTime value)
    {
        int offset = (value.Date - Today).Days;
        return offset >= 0 && offset < 15;
    }
    internal static void Require(DateTime value)
    {
        if (!Contains(value)) throw new ArgumentException("查询日期限北京时间今天起 15 天（含今天）。");
    }
    internal static void SetRange(DateTimePicker picker)
    {
        DateTime now = Today;
        if (picker.MinDate > now) picker.MinDate = now;
        picker.MaxDate = now.AddDays(14);
        picker.MinDate = now;
    }
    internal static void Bind(DateTimePicker picker)
    {
        SetRange(picker);
        picker.Value=Today;
        picker.DropDown += (s,e) => SetRange(picker);
    }
}

// Keep opened details and boards in memory, separate from the shared GTFS feed.
internal static class PublicSession
{
    private static readonly object Gate = new object();
    private static readonly Dictionary<DateTime,Dictionary<string,List<RailRow>>> Boards =
        new Dictionary<DateTime,Dictionary<string,List<RailRow>>>();
    private static readonly Dictionary<string,List<RailRow>> Runs = new Dictionary<string,List<RailRow>>();
    // Local summaries never displace a station table read from the feed.
    private static readonly Dictionary<DateTime,HashSet<string>> LocalStations = new Dictionary<DateTime,HashSet<string>>();
    private static int revision;
    internal static int Revision { get { lock(Gate) return revision; } }
    private static List<RailRow> Copy(IEnumerable<RailRow> rows)
    { return rows == null ? null : rows.Select(r=>r.Copy()).ToList(); }

    internal static List<List<RailRow>> ViewedRoutes()
    {
        lock(Gate) return Runs.Values.Where(rows=>PublicPeriod.Contains(rows[0].OriginDate.Value))
            .Select(rows=>Copy(rows)).ToList();
    }

    internal static void Reset()
    {
        lock (Gate) {
            Boards.Clear();
            LocalStations.Clear();
            Runs.Clear();
            revision++;
        }
    }

    internal static string[] BoardNames(DateTime day)
    {
        lock (Gate) {
            Dictionary<string,List<RailRow>> set;
            if (!PublicPeriod.Contains(day)) return new string[0];
            var names=new HashSet<string>(GtfsStore.Current.StationNames);
            if (Boards.TryGetValue(day.Date,out set)) names.UnionWith(set.Keys);
            HashSet<string> local;
            if (LocalStations.TryGetValue(day.Date,out local)) names.UnionWith(local.Where(n=>Summary(n,day).Count>0));
            return names.OrderBy(n=>n).ToArray();
        }
    }

    internal static List<RailRow> Board(string name, DateTime day)
    {
        lock (Gate) {
            Dictionary<string,List<RailRow>> set;
            List<RailRow> rows;
            if (!PublicPeriod.Contains(day)) return null;
            name=StationCatalog.PublishedName(name);
            if (Boards.TryGetValue(day.Date,out set) && set.TryGetValue(name,out rows)) return Copy(rows);
            HashSet<string> local;
            return LocalStations.TryGetValue(day.Date,out local) && local.Contains(name) ? Summary(name,day) : null;
        }
    }

    private static List<RailRow> Summary(string name,DateTime day)
    {
        var matches=new List<RailRow>();
        foreach (var run in Runs.Values) {
            if (!PublicPeriod.Contains(run[0].OriginDate.Value)) continue;
            foreach (var stop in run) {
                if (stop.Station!=name || TrainLookup.VisitDay(stop)!=day.Date) continue;
                var row=stop.Copy();
                row.Arrival=row.Arrival.Split(' ')[0];
                row.Departure=row.Departure.Split(' ')[0];
                matches.Add(row);
            }
        }
        return matches.OrderBy(r=>r.Departure.Length==0?r.Arrival:r.Departure).ToList();
    }

    internal static List<RailRow> Reopen(string name,DateTime day,out bool partial)
    {
        PublicPeriod.Require(day);
        name=StationCatalog.PublishedName(name);
        lock(Gate) {
            Dictionary<string,List<RailRow>> set;
            partial=!Boards.TryGetValue(day.Date,out set) || !set.ContainsKey(name);
            if (!partial) return Copy(set[name]);
            var summary=Summary(name,day);
            if (summary.Count==0)
                throw new ArgumentException("本次还没有这一天的本站记录。请先按车次查看经停本站的全程表，或按车站查看站表。");
            if (!LocalStations.ContainsKey(day.Date)) LocalStations[day.Date]=new HashSet<string>();
            if (LocalStations[day.Date].Add(name)) revision++;
            return summary;
        }
    }

    internal static List<RailRow> Route(RailRow visit, DateTime day)
    {
        if (!PublicPeriod.Contains(day)) return null;
        lock (Gate) {
            List<RailRow> rowsById;
            if (visit.OriginDate.HasValue && !String.IsNullOrEmpty(visit.TrainNo)) {
                if (!Runs.TryGetValue(visit.OriginDate.Value.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"|"+visit.TrainNo,out rowsById)) return null;
                return TrainLookup.FindMapVisit(visit,rowsById,day)>=0 ? Copy(rowsById) : null;
            }
            var matches = Runs.Values.Where(rows=>PublicPeriod.Contains(rows[0].OriginDate.Value)
                && TrainLookup.FindMapVisitOrRevision(visit,rows,day)>=0).Take(2).ToArray();
            return matches.Length == 1 ? Copy(matches[0]) : null;
        }
    }
    // Freeze the feed and the already opened runs together for each drawing.
    // Updating the data or opening another train cannot change a map in progress.
    internal sealed class MapTables
    {
        private readonly GtfsData data;
        private readonly Dictionary<string,List<RailRow>> runs;
        private readonly DateTime day;
        private readonly Dictionary<string,List<RailRow>> boards = new Dictionary<string,List<RailRow>>();
        internal MapTables(string[] stations,DateTime date)
        {
            PublicPeriod.Require(date);
            day=date.Date;
            data=GtfsStore.Current;
            lock (Gate) {
                runs=new Dictionary<string,List<RailRow>>(Runs);
                // A partial "already viewed" summary must never replace a complete
                // station when the user asks for a merged map.
                foreach(var name in stations) boards[name]=stations.Length==1 ? PublicSession.Board(name,day) : null;
            }
        }

        internal List<RailRow> Board(string name)
        { return boards[name] ?? data.Board(name,day); }

        internal List<RailRow> Route(RailRow visit)
        {
            if (!visit.OriginDate.HasValue) return null;
            string key=visit.OriginDate.Value.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"|"+visit.TrainNo;
            List<RailRow> rows;
            if (runs.TryGetValue(key,out rows) && TrainLookup.FindMapVisit(visit,rows,day)>=0) return Copy(rows);
            return data.Route(visit,day);
        }
    }

    internal static void Remember(string station,DateTime day,List<RailRow> rows)
    {
        PublicPeriod.Require(day);
        lock (Gate) {
            if (station == null) {
                if (rows.Count < 2 || rows.Any(r=>r.OriginDate!=day.Date || r.TrainNo!=rows[0].TrainNo))
                    throw new ArgumentException("全程表不完整。");
                Runs[day.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"|"+rows[0].TrainNo]=Copy(rows);
            } else {
                if (!Boards.ContainsKey(day.Date)) Boards[day.Date] = new Dictionary<string,List<RailRow>>();
                Boards[day.Date][StationCatalog.PublishedName(station)] = Copy(rows);
            }
            revision++;
        }
    }
}
