using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class TrainLookup
{
    internal static DateTime VisitDay(RailRow stop)
    {
        return stop.OriginDate.Value.Date.AddDays(String.IsNullOrEmpty(stop.Departure) ?
            stop.ArrivalDay : stop.DepartureDay);
    }

    internal static string FormatClock(string text,int day)
    { return String.IsNullOrEmpty(text) ? "" : text + (day>0 ? " (+"+day+"天)" : ""); }

    private static bool SameStation(string a, string b)
    { return StationCatalog.PublishedName(a) == StationCatalog.PublishedName(b); }

    // Exact times only disambiguate a repeated visit. They are never a cutoff.
    internal static int FindMapVisit(RailRow board, List<RailRow> stops,DateTime day)
    {
        if (stops == null || board == null) return -1;
        int found = -1, count = 0, timed = -1, timedCount = 0;
        for (int i=0;i<stops.Count;i++) {
            RailRow stop=stops[i];
            if (!stop.OriginDate.HasValue || (board.OriginDate.HasValue && board.OriginDate!=stop.OriginDate)
                || VisitDay(stop)!=day.Date || !SameStation(board.Station,stop.Station)
                || (!String.IsNullOrEmpty(board.TrainNo) && board.TrainNo!=stop.TrainNo)
                || (board.Train!=stop.Train && !(board.Train??"").Split('/').Intersect((stop.Train??"").Split('/')).Any())
                || (!String.IsNullOrEmpty(board.Origin) && !SameStation(board.Origin,stop.Origin))
                || (!String.IsNullOrEmpty(board.Destination) && !SameStation(board.Destination,stop.Destination))) continue;
            count++;
            found=i;
            if ((stop.Arrival??"").Split(' ')[0]==(board.Arrival??"").Split(' ')[0] &&
                (stop.Departure??"").Split(' ')[0]==(board.Departure??"").Split(' ')[0]) {
                timed=i;
                timedCount++;
            }
        }
        return count==1 ? found : timedCount==1 ? timed : -1;
    }

    internal static int FindMapVisitOrRevision(RailRow board,List<RailRow> stops,DateTime day)
    { return FindMapVisit(board,stops,day); }

    internal static Task<List<RailRow>> BoardAsync(string name,DateTime day,CancellationToken token)
    {
        PublicPeriod.Require(day);
        return Task.Run(() => {
            var data=GtfsStore.Current;
            token.ThrowIfCancellationRequested();
            string station=data.Resolve(name);
            var results=data.Board(station,day);
            token.ThrowIfCancellationRequested();
            PublicSession.Remember(station,day,results);
            return results;
        },token);
    }

    internal static Task<List<RailRow>> QueryAsync(string input, DateTime day, CancellationToken token)
    { return QueryForUserAsync(null,input,day,token); }

    internal static async Task<List<RailRow>> QueryForUserAsync(Form owner, string input, DateTime day, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PublicPeriod.Require(day);
        string code=(input??"").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
        if (!Regex.IsMatch(code,@"\A[A-Z]{0,2}[0-9]{1,6}\z"))
            throw new ArgumentException("请输入单个车次号，如 Z164。复车次可输入其中一个车次号。");
        var data=await Task.Run(()=>GtfsStore.Current,token).ConfigureAwait(owner!=null);
        token.ThrowIfCancellationRequested();
        var matches=data.MatchingSchedules(code,day);
        if (matches.Count<2)
            return await Lookup(code,day,day,null,matches.FirstOrDefault(),data,token).ConfigureAwait(false);

        if (owner==null)
            throw new InvalidOperationException(code+" 当日有多份不同的时刻表，请按车站查询后选择具体车次。");
        if (owner.IsDisposed || owner.Disposing) throw new OperationCanceledException();
        var selected=ScheduleChoice.Pick(owner,code,day,matches);
        if (selected==null) throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        // Keep the selected origin, destination and dated run as evidence.
        // Another service with the same number must never replace it.
        string unique=data.ExclusiveNumber(code,selected[0]);
        return await Lookup(unique,day,day,selected[0],selected,data,token).ConfigureAwait(false);
    }

    internal static async Task<List<RailRow>> FromStationAsync(RailRow visit, DateTime date, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PublicPeriod.Require(date);
        if (visit==null || !visit.OriginDate.HasValue || VisitDay(visit)!=date.Date)
            throw new ArgumentException("请选择当日车次。");
        var data=await Task.Run(()=>GtfsStore.Current,token).ConfigureAwait(false);
        var local=data.Route(visit,date);
        var origin=visit.OriginDate.Value.Date;
        // A service already under way today can be drawn from the published
        // station schedule, but never triggers a request for a past date.
        if (!PublicPeriod.Contains(origin)) {
            if (local==null) throw new ArgumentException("该车已于预售期前始发，本地未收录全程时刻。");
            return local;
        }
        string code=visit.Train.Split('/')[0];
        if (local!=null) code=data.ExclusiveNumber(code,local[0]);
        else if (data.AmbiguousNumber(code,origin)) {
            code=null;
            local=PublicSession.Route(visit,date);
        }
        return await Lookup(code,origin,date,visit,local,data,token).ConfigureAwait(false);
    }

    private static async Task<List<RailRow>> Lookup(string code,DateTime day,DateTime date,RailRow visit,
        List<RailRow> local,GtfsData data,CancellationToken token)
    {
        List<RailRow> result = null;
        if (code!=null) {
            try {
                var live=await RailGo.QueryAsync(code,day,token).ConfigureAwait(false);
                if (local!=null && SameStation(local[0].Station,live[0].Station) &&
                    SameStation(local.Last().Station,live.Last().Station)) {
                    foreach (var row in live) row.TrainNo=local[0].TrainNo;
                }
                if (visit==null || FindMapVisit(visit,live,date)>=0) result=live;
            } catch (InvalidOperationException) {
                if (local==null) throw;
            }
        }
        token.ThrowIfCancellationRequested();
        PublicPeriod.Require(day);
        PublicPeriod.Require(date);
        if (result==null) result=local;
        if (result==null) throw new InvalidOperationException("未找到可确认的当日全程表，请核对车次或更新时刻表。");
        if (data==GtfsStore.Current) PublicSession.Remember(null,day,result);
        return result;
    }
}
