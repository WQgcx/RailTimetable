using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

// Keep a snapshot in actual call order. A search window may continue adding
// rows, or be closed, while an existing drawing is being reviewed.
internal sealed class TrainMapTrip
{
    internal readonly string Train;
    internal readonly DateTime Day, QueryDay;
    internal readonly List<RailRow> Rows;
    internal readonly bool Complete;

    internal static bool CanDraw(IEnumerable<RailRow> rows)
    {
        return rows!=null && rows.Where(Usable).Select(r=>StationCatalog.PublishedName(r.Station))
            .Distinct(StringComparer.Ordinal).Take(2).Count()==2;
    }

    private static bool Usable(RailRow row)
    {
        return row!=null && !String.IsNullOrWhiteSpace(row.Station) && ReachabilityData.IsMapCall(row);
    }

    internal TrainMapTrip(string train,DateTime day,IEnumerable<RailRow> rows,bool complete)
    {
        Train=(train??"").Trim().ToUpperInvariant();
        if(Train.Length==0 || rows==null)throw new ArgumentException("请选择有停站记录的车次。");
        Complete=complete;
        Rows=rows.Where(Usable).Select(r=>r.Copy()).ToList();
        if(!CanDraw(Rows))throw new ArgumentException(Train+" 至少需要两个不同的停站才能绘图。");
        QueryDay=day.Date;
        Day=(complete ? Rows[0].OriginDate??day : day).Date;
        foreach(var row in Rows)
        {
            row.Station=StationCatalog.PublishedName(row.Station);
            row.OriginDate=Day;
            if(String.IsNullOrEmpty(row.Train))row.Train=Train;
        }
    }

    internal string Description
    {
        get {return Train+"  "+Rows[0].Station+" → "+Rows[Rows.Count-1].Station+"   ·   "+
            Day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+(Complete?"":"   ·   已查区间");}
    }

    internal bool SameService(TrainMapTrip other)
    {
        if(other==null)return false;
        if(Complete!=other.Complete)
        {
            // Partial rows are dated at the station. A full table can start on
            // the preceding day and even change its public number overnight.
            var full=Complete?this:other;
            var partial=Complete?other:this;
            foreach(var stop in partial.Rows)
            {
                if(!String.IsNullOrEmpty(stop.TrainNo) && !String.IsNullOrEmpty(full.Rows[0].TrainNo) &&
                    stop.TrainNo!=full.Rows[0].TrainNo)continue;
                var board=stop.Copy();
                board.OriginDate=null;
                if(TrainLookup.FindMapVisitOrRevision(board,full.Rows,partial.Day)>=0)return true;
            }
        }
        if(Day!=other.Day)return false;
        string id=Rows[0].TrainNo, second=other.Rows[0].TrainNo;
        if(!String.IsNullOrWhiteSpace(id) && !String.IsNullOrWhiteSpace(second))
            return String.Equals(id,second,StringComparison.OrdinalIgnoreCase);
        // A train can change its public number mid-run. In the absence of an
        // internal ID, compare the code and a common timed visit.
        if(Train==other.Train)return true;
        return Rows.Any(a=>other.Rows.Any(b=>a.Station==b.Station && a.Train==b.Train &&
            a.Departure==b.Departure && a.Arrival==b.Arrival && a.ArrivalDay==b.ArrivalDay));
    }

    internal bool SameSnapshot(TrainMapTrip other)
    {
        if(ReferenceEquals(this,other))return true;
        if(other==null || Train!=other.Train || Day!=other.Day || Complete!=other.Complete ||
            Rows.Count!=other.Rows.Count)return false;
        for(int i=0;i<Rows.Count;i++)
        {
            var a=Rows[i];var b=other.Rows[i];
            if(a.Station!=b.Station || a.Train!=b.Train || a.TrainNo!=b.TrainNo ||
                a.Arrival!=b.Arrival || a.Departure!=b.Departure ||
                a.ArrivalDay!=b.ArrivalDay || a.DepartureDay!=b.DepartureDay)return false;
        }
        return true;
    }
}

internal static partial class ReachabilityData
{
    internal static ReachabilityMap BuildTrainMap(TrainMapTrip[] trips,SmartRailGraph graph,CancellationToken token)
    {
        if(trips==null || trips.Length<1 || trips.Length>2 || trips.Any(t=>t==null))
            throw new ArgumentException("请选择一趟或两趟车。");
        // A pair may have different departure dates. Recheck both at draw time
        // in case a detail window stayed open past midnight in Beijing.
        foreach (var trip in trips) PublicPeriod.Require(trip.QueryDay);
        if(trips.Length==2 && trips[0].SameService(trips[1]))throw new ArgumentException("请选另一趟车进行合并。");
        var map=new ReachabilityMap {Day=trips[0].Day,RouteGraph=graph,Total=trips.Length,
            Matched=trips.Length,Checked=trips.Length,DistinctServices=trips.Length,
            Trips=(TrainMapTrip[])trips.Clone(),
            Runs=trips.Select((t,i)=>new MapRun("trip/"+i,t.Rows)).ToArray()};
        BuildTrainRuns(map,null,token);
        return map;
    }

    // One run per timetable, never one per station or per public train number.
    // Start fresh at each first stop so no line joins unrelated termini.
    private static void BuildTrainRuns(ReachabilityMap map,MapReview review,CancellationToken token)
    {
        var builder=new RouteBuilder(map.RouteGraph,new string[0]);
        var trips=(TrainMapTrip[])map.Trips.Clone();
        for(int i=0;i<trips.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var run=map.Runs[i];
            var trip=trips[i];
            int offset=0;
            var correction=review==null ? null : review.Get(run.Key);
            if(correction!=null)
            {
                int shift;
                var rows=run.Correct(correction,out shift,out offset);
                var date=rows.Select(r=>r.OriginDate).FirstOrDefault(d=>d.HasValue)??trip.Day;
                // The corrected first stop can be after midnight. Keep displayed clocks
                // and the day offsets used for travel times relative to the same date.
                if(!String.IsNullOrEmpty(rows[0].Departure))rows[0].Arrival="";
                if(!String.IsNullOrEmpty(rows.Last().Arrival))rows.Last().Departure="";
                if(date!=trip.Day)
                    foreach(var row in rows)
                    {
                        if(!String.IsNullOrEmpty(row.Arrival))
                            row.Arrival=TrainLookup.FormatClock(row.Arrival.Split(' ')[0],row.ArrivalDay);
                        if(!String.IsNullOrEmpty(row.Departure))
                            row.Departure=TrainLookup.FormatClock(row.Departure.Split(' ')[0],row.DepartureDay);
                    }
                trip=trips[i]=new TrainMapTrip(trip.Train,date,rows,trip.Complete);
            }
            builder.AddRun(map,trip.Rows,0,trip.Rows[0].Station,trip.Train,run.Key,token,offset);
        }
        map.Trips=trips;
        map.Day=trips[0].Day;
        map.Stops=map.Services.SelectMany(s=>s.Stops).Distinct(StringComparer.Ordinal).ToArray();
    }
}
