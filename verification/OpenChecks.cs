using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Globalization;
using System.Collections.Generic;

// No network. Verify the calendar rules with a rolling, synthetic fixture as
// well as testing the bundled feed when it covers today's dates.
internal static class OpenChecks
{
    private static int checks;
    private static void Check(bool ok,string name)
    {
        if (!ok) throw new Exception("检查失败 · "+name);
        checks++;
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { checks++; return; }
        catch (InvalidDataException) { checks++; return; }
        throw new Exception("应拒绝无效输入。");
    }

    private static void Write(ZipArchive z,string name,string text)
    {
        using (var stream=z.CreateEntry(name+".txt").Open())
        using (var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(text);
    }

    private static string Date(DateTime day)
    { return day.ToString("yyyyMMdd",CultureInfo.InvariantCulture); }

    private static GtfsData Sample(DateTime day,bool shared=false)
    {
        using (var stream=new MemoryStream()) {
            using (var z=new ZipArchive(stream,ZipArchiveMode.Create,true)) {
                Write(z,"feed_info","feed_version\n"+Date(day));
                Write(z,"calendar_dates","service_id,date,exception_type\nS,"+Date(day.AddDays(-1))+",1\nS,"+Date(day)+",1\nS,"+Date(day.AddDays(1))+",1");
                Write(z,"stops","stop_id,stop_name\nSHH,上海\nWXH,无锡\nNJH,南京");
                Write(z,"trips","trip_id,route_id,service_id\nA,Z9000/Z9001,S\nB,Z9000/Z9001,S"+(shared?"\nC,Z9000/Z9002,S":""));
                string times="trip_id,stop_id,stop_sequence,arrival_time,departure_time\n";
                foreach (string id in new[]{"A","B"})
                    times+=id+",SHH,1,22:30:00,22:30:00\n"+id+",WXH,2,47:56:00,24:01:00\n"+id+",NJH,3,25:10:00,25:10:00\n";
                if(shared)times+="C,NJH,1,09:00:00,09:00:00\nC,SHH,2,12:35:00,12:35:00\n";
                Write(z,"stop_times",times);
            }
            stream.Position=0;
            return GtfsData.Parse(stream);
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        var day=PublicPeriod.Today;
        var token=CancellationToken.None;
        Check(PublicPeriod.Contains(day) && PublicPeriod.Contains(day.AddDays(14)), "15 天");
        foreach (var outside in new[] {day.AddDays(-1),day.AddDays(15)}) {
            Reject(()=>TrainLookup.QueryAsync("G1",outside,token).GetAwaiter().GetResult());
            Reject(()=>TrainLookup.BoardAsync("无锡",outside,token).GetAwaiter().GetResult());
            Reject(()=>RailGo.QueryAsync("G1",outside,token).GetAwaiter().GetResult());
            Reject(()=>ReachabilityData.BuildMergedAsync(new[]{"无锡"},outside,token,null).GetAwaiter().GetResult());
        }
        Reject(()=>TrainLookup.QueryAsync("G1&date=",day,token).GetAwaiter().GetResult());
        var many=Sample(day,true);
        var options=many.MatchingSchedules("Z9000",day);
        Check(options.Count==2 && many.Query("Z9000",day)==null,"同号先选车");
        Check(many.ExclusiveNumber("Z9000",options[0][0])=="Z9002" &&
              many.ExclusiveNumber("Z9000",options[1][0])=="Z9001","独占复号");
        var fixture=Sample(day);
        var visit=fixture.Board("wxh",day).Single();
        Check(visit.OriginDate==day.AddDays(-1) && visit.Station=="无锡" && visit.Arrival=="23:56" && visit.Departure=="00:01","跨午夜与去重");
        var full=fixture.Route(visit,day);
        Check(full.Count==3 && full[0].Arrival=="" && full[2].Departure=="" && full[1].Departure=="00:01 (+1天)","全程时刻");
        Check(fixture.Route(visit,day.AddDays(1))==null && fixture.Query("Z9001",day).Count==3,"服务日与别名");
        Reject(()=>fixture.Query("Z9000",day.AddDays(-1)));
        string json=@"{""success"":true,""data"":{""numberFull"":[""Z9000"",""Z9001""],""rundays"":[""DATE""],""timetable"":[
          {""trainCode"":""Z9000"",""station"":""上海"",""stationTelecode"":""SHH"",""depart"":""22:30"",""day"":0},
          {""trainCode"":""Z9000"",""station"":""无锡"",""stationTelecode"":""WXH"",""arrive"":""23:56"",""depart"":""00:01"",""day"":0},
          {""trainCode"":""Z9001"",""station"":""南京"",""stationTelecode"":""NJH"",""arrive"":""01:10"",""day"":1}]}}".Replace("DATE",Date(day));
        var parsed=RailGo.Parse(json,"Z9001",day);
        Check(parsed.Count==3 && parsed[1].IsRailGo && parsed[1].DepartureDay==1 && parsed[2].Train=="Z9001","变号");
        var row=fixture.Board("无锡站",day.AddDays(1)).Single();
        foreach (var stop in parsed) stop.TrainNo=row.TrainNo;
        row.Departure="00:18";
        Check(TrainLookup.FindMapVisit(row,parsed,day.AddDays(1))==1,"时刻修订");
        Reject(()=>RailGo.Parse(json,"Z9001",day.AddDays(1)));
        Reject(()=>RailGo.Parse(json,"Z9900",day));
        Reject(()=>RailGo.Parse(json.Replace("23:56","23:75"),"Z9000",day));
        PublicSession.Remember(null,day,parsed);
        parsed[0].Station="修改";
        Check(PublicSession.Route(row,day.AddDays(1))[0].Station=="上海","会话复制");
        PublicSession.Reset();
        Check(PublicSession.Route(row,day.AddDays(1))==null,"更新重置");
        Check(TimetableCsv.Source(parsed[1]).Contains("https://railgo.dev") && TimetableCsv.Source(visit).Contains("CC BY"),"表格来源");
        using (var stream=typeof(OpenChecks).Assembly.GetManifestResourceStream("output_gtfs.zip")) {
            var data=GtfsData.Parse(stream);
            Check(data.StationNames.Length>2000,"内置车站");
            for (int i=0;i<15;i++) {
                var date=day.AddDays(i);
                if (!data.Covers(date)) continue;
                var board=data.Board("无锡",date);
                int matched=board.Count(v=>TrainLookup.FindMapVisit(v,data.Route(v,date),date)>=0);
                Check(matched==board.Count && matched>0,"站表匹配");
                Console.WriteLine("{0} WXH {1}/{2}",Date(date),matched,board.Count);
            }
        }
        if (args.Contains("calendar")) CalendarChecks.Run();
        if (args.Contains("map")) { MapChecks.Run(); Console.WriteLine("Map tests OK"); }
        Console.WriteLine("OK "+checks);
    }
}
