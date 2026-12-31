using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

// Exercises the embedded feed, not the user's saved updates or the network.
internal static class CalendarChecks
{
    private sealed class Coverage
    {
        internal readonly bool[] Seen;
        internal int Expected;
        internal Coverage(List<RailRow> stops, DateTime day)
        {
            Seen = new bool[stops.Count];
            foreach (var stop in stops)
                if (TrainLookup.VisitDay(stop) == day) Expected++;
        }
    }

    private static bool SameClock(string clock, string full)
    {
        if (String.IsNullOrEmpty(clock)) return String.IsNullOrEmpty(full);
        return full == clock || (full != null && full.StartsWith(clock + " (+", StringComparison.Ordinal));
    }

    private static int Verify(GtfsData data, string[] stations, DateTime day)
    {
        // A trip can reach several stations today and can visit a station twice.
        // Track the dated run and stop index, never just the public number.
        var runs = new Dictionary<Tuple<DateTime,string>,Coverage>();
        int calls=0, matched=0, active=0, departures=0, prior=0, aliases=0, missing=0;
        foreach (string station in stations) {
            var board = data.Board(station, day);
            if (board.Count!=0) active++;
            foreach (var visit in board) {
                calls++;
                var full = data.Route(visit,day);
                int at = TrainLookup.FindMapVisit(visit,full,day);
                bool ok = full!=null && full.Count>=2 && visit.OriginDate.HasValue &&
                    visit.Station==station && TrainLookup.VisitDay(visit)==day && at>=0 &&
                    full[0].Station==visit.Origin && full[full.Count-1].Station==visit.Destination &&
                    full[at].TrainNo==visit.TrainNo && full[at].OriginDate==visit.OriginDate &&
                    full[at].Station==station && full[at].StationCode==visit.StationCode &&
                    full[at].ArrivalDay==visit.ArrivalDay && full[at].DepartureDay==visit.DepartureDay &&
                    SameClock(visit.Arrival,full[at].Arrival) && SameClock(visit.Departure,full[at].Departure);
                if (ok) {
                    var key=Tuple.Create(visit.OriginDate.Value.Date,visit.TrainNo);
                    Coverage run;
                    if (!runs.TryGetValue(key,out run)) {
                        runs.Add(key,run=new Coverage(full,day));
                        if (key.Item1==day) departures++;
                        if (visit.Train.Contains("/")) aliases++;
                    }
                    if (key.Item1<day) prior++;
                    if (run.Seen.Length!=full.Count || run.Seen[at]) ok=false;
                    else { run.Seen[at]=true; run.Expected--; matched++; }
                }
                if (!ok && calls-matched<=8)
                    Console.WriteLine("Mismatch {0:yyyyMMdd} {1} {2} {3} {4} {5}-{6} index={7}",
                        day,station,visit.Train,visit.Arrival,visit.Departure,visit.Origin,visit.Destination,at);
            }
        }
        foreach (var pair in runs)
            if (pair.Value.Expected!=0) {
                if (++missing<=4) Console.WriteLine("Incomplete dated run {0:yyyyMMdd} {1}, missing={2}",
                    pair.Key.Item1,pair.Key.Item2,pair.Value.Expected);
            }
        Console.WriteLine("{0} stations={1} runs={2} starts={3} multiCodeRuns={4} visits={5}/{6} earlierOriginVisits={7} incompleteRuns={8}",
            day.ToString("yyyyMMdd",CultureInfo.InvariantCulture),active,runs.Count,departures,aliases,matched,calls,prior,missing);
        return matched==calls && missing==0 && calls>0 ? calls : 0;
    }

    internal static void Run()
    {
        DateTime first=PublicPeriod.Today;
        GtfsData data;
        using (var stream=typeof(CalendarChecks).Assembly.GetManifestResourceStream("output_gtfs.zip")) {
            if (stream==null) throw new InvalidDataException("缺少内置时刻表。");
            data=GtfsData.Parse(stream);
        }
        string[] names=data.StationNames;
        int valid=0,total=0;
        Console.WriteLine("GTFS {0} stations={1}",data.Version,names.Length);
        for (int i=0;i<15;i++) {
            DateTime day=first.AddDays(i);
            if (!data.Covers(day)) {
                Console.WriteLine("Missing embedded date {0:yyyyMMdd}",day);
                continue;
            }
            int calls=Verify(data,names,day);
            if (calls>0) { valid++; total+=calls; }
        }
        Console.WriteLine("Valid days={0}/15 matched visits={1}",valid,total);
        if (valid!=15) throw new InvalidOperationException("内置时刻表未通过预售期全量站次验证，详见上方日期和样例。");
    }
}
