using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;

// Only part of the test executable. Feed synthetic observations into the same
// route builder as a station query without touching the user's timetable cache.
internal static partial class ReachabilityData
{
    internal static ReachabilityMap TestStationMap(TrainMapTrip[] trips, params string[] origins)
    {
        var graph = SettlementDataStore.Default.GraphFor(null);
        var map = new ReachabilityMap {
            Day = trips[0].Day, Station = origins[0], Stations = origins, RouteGraph = graph,
            Runs = trips.Select(t => new MapRun(t.Train, t.Rows)).ToArray(), DistinctServices = trips.Length
        };
        var builder = new RouteBuilder(graph, origins);
        foreach (var run in map.Runs)
        {
            foreach (string origin in origins)
            {
                int at = run.Calls.FindIndex(r => r.Station == origin);
                if (at < 0) continue;
                string train = run.Calls[at].Train;
                // Repeated visits to selected stations add directional evidence
                // but must not duplicate the route for the same service.
                builder.AddService(map, run.Calls, at, origin, train,
                    run.Visits.Count == 0 ? run.Key : null, CancellationToken.None);
                run.AddVisit(origin, train, at);
                map.Total++;
            }
        }
        map.Checked = map.Matched = map.Total;
        return map;
    }
}

internal sealed partial class ReachabilityDrawing
{
    internal string PreviewTextForChecks()
    {
        return String.Join("\n", labels.Select(l => l.Text));
    }
}

internal static class MapChecks
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("离线绘图测试失败 · " + detail);
    }

    private static TrainMapTrip Trip(DateTime day, bool inbound)
    {
        string train = inbound ? "G9102" : "G9101";
        string start = inbound ? "上饶" : "景德镇北";
        string end = inbound ? "景德镇北" : "上饶";
        Func<string, string, string, RailRow> stop = (name, arrival, departure) => new RailRow {
            TrainNo = "sample-" + train, Train = train, OriginDate = day, Origin = start,
            Destination = end, Station = name, Arrival = arrival, Departure = departure
        };
        var rows = inbound
            ? new[] { stop(start,"","09:00"), stop(end,"09:46","") }
            : new[] { stop(start,"","08:00"), stop("婺源","08:25","08:27"), stop(end,"08:50","") };
        return new TrainMapTrip(train, day, rows, true);
    }

    private static void Verify(ReachabilityMap map, bool png, params string[] expected)
    {
        var drawing = new ReachabilityDrawing(map);
        Check(map.Services.Length == map.DistinctServices && drawing.UnlocatedStations.Length == 0, "车次和车站");
        string preview = drawing.PreviewTextForChecks();
        Check(preview.Contains("标绘 ") && (map.IsTrainMap || preview.Contains("已核对")), "预览统计");
        Check(drawing.Size.Height > drawing.ExportSize.Height, "导出后应收起说明区");
        string prefix = Path.Combine(Path.GetTempPath(), "RailMap-" + Guid.NewGuid().ToString("N"));
        string svgPath = prefix + ".svg", pngPath = prefix + ".png";
        try
        {
            drawing.SaveSvg(svgPath);
            var svg = new XmlDocument { XmlResolver = null };
            svg.Load(svgPath);
            var ns = new XmlNamespaceManager(svg.NameTable);
            ns.AddNamespace("s", "http://www.w3.org/2000/svg");
            ns.AddNamespace("x", "http://www.w3.org/1999/xlink");
            Check(svg.SelectSingleNode("//s:g[@id='route']//s:polyline", ns) != null, "列车轨迹");
            string text = String.Join("\n", svg.SelectNodes("//s:text", ns).Cast<XmlNode>().Select(n => n.InnerText));
            Check(!text.Contains("标绘 ") && !text.Contains("已核对") && !text.Contains("青蓝色实线"), "导出说明");
            foreach (string caption in expected) Check(text.Contains(caption), caption);
            foreach (string url in new[] { "https://railgo.dev", "https://github.com/wensimehrp/chinese-railway-gtfs",
                                          "https://creativecommons.org/licenses/by/4.0/" })
            {
                var anchor = svg.SelectSingleNode("//s:a[@x:href='" + url + "']/s:text", ns);
                Check(preview.Contains(url) && anchor != null && anchor.InnerText.Contains(url), "来源 " + url);
            }
            Check(text.Contains("RailGo") && text.Contains("CC BY 4.0") && text.Contains("OpenStreetMap"), "署名");
            if (png)
            {
                drawing.SavePng(pngPath);
                using (var image = Image.FromFile(pngPath))
                {
                    int scale = image.Width / drawing.ExportSize.Width;
                    Check(scale >= 1 && image.Width == drawing.ExportSize.Width * scale &&
                        image.Height == drawing.ExportSize.Height * scale, "PNG 图幅");
                }
            }
            Check(drawing.PreviewTextForChecks() == preview, "导出不应改变预览");
        }
        finally
        {
            File.Delete(svgPath);
            if (png) File.Delete(pngPath);
        }
    }

    private static ReachabilityMap RouteSample(string train,string[] stops,string[] clocks)
    {
        DateTime day=PublicPeriod.Today.AddDays(1);
        var rows=stops.Select((stop,i)=>new RailRow {
            Train=train,TrainNo="check"+train,Station=stop,OriginDate=day,
            Origin=stops.First(),Destination=stops.Last(),
            Arrival=i==0?"":clocks[i],Departure=i==stops.Length-1?"":clocks[i]
        }).ToList();
        return ReachabilityData.BuildTrainMap(new[]{new TrainMapTrip(train,day,rows,true)},
            SettlementDataStore.Default.GraphFor(null),CancellationToken.None);
    }

    private static void Quote(ReachabilityMap map,int amount,string expected)
    {
        var answers=new System.Collections.Generic.Dictionary<string,int>();
        var prompts=new RouteFares(answers);
        var token=CancellationToken.None;
        Check(JinghaFares.Evaluate(map,prompts,token).FarePlans==null,"空白票价不能推断");
        var ask=prompts.Questions.Single();
        answers.Add(ask.Key,amount-1);
        Check(JinghaFares.Evaluate(map,new RouteFares(answers),token).FarePlans==null,"非公布票价不能推断");
        answers[ask.Key]=amount;
        var quoted=JinghaFares.Evaluate(map,new RouteFares(answers),token);
        Check(quoted.FarePlans!=null && quoted.FarePlans.Values.First().Paths.Any(p=>p.Lines.Contains(expected)),"公布票价 "+expected);
        var drawing=new ReachabilityDrawing(quoted);
        var plan=quoted.FarePlans.Values.First();
        var section=quoted.Services.Single().Sections[plan.Start];
        var issue=drawing.IssueFor(section);
        Check(issue.CurrentPath!=null && issue.CurrentPath.Lines.Contains(expected) && issue.Reason==plan.Reason,"核价轨迹 "+expected);
        Check(map.FarePlans==null && JinghaFares.Evaluate(quoted,new RouteFares(new System.Collections.Generic.Dictionary<string,int>()),token).FarePlans==null,"取消票价依据");
    }

    private static void FareChecks()
    {
        Check(Jingjin.FitsTime(false,0,27) && Jingjin.FitsTime(false,0,41) &&
            !Jingjin.FitsTime(false,0,26) && !Jingjin.FitsTime(false,0,42),"京津时分边界");
        Quote(RouteSample("G9011",new[]{"北京南","天津","秦皇岛"},new[]{"09:00","09:37","10:48"}),545,"京津城际线");
        Quote(RouteSample("G9012",new[]{"秦皇岛","天津","北京南"},new[]{"11:00","12:11","12:48"}),545,"京津城际线");
        Quote(RouteSample("Z911",new[]{"天津","山海关"},new[]{"07:00","10:00"}),465,"京哈线");
        Quote(RouteSample("Z912",new[]{"山海关","天津"},new[]{"07:00","10:00"}),435,"津山线");
        Quote(RouteSample("Z913",new[]{"山海关","沈阳北"},new[]{"07:00","11:27"}),625,"沈山线");
    }

    // Only these two restrictions depend on the December timetable change.
    private const TrunkBan Dec28Bans=TrunkBan.Longhai|TrunkBan.Hukun;

    private static void CheckHengshui()
    {
        var day=new DateTime(2026,12,27);
        foreach(char prefix in "ZNV")
        {
            string train=prefix+"9901";
            Check((TrunkRules.For(train,day,0)&Dec28Bans)==TrunkBan.None &&
                  (TrunkRules.For(train,day,1)&Dec28Bans)==TrunkBan.Hukun &&
                  (TrunkRules.For(train,day.AddDays(-1),2)&Dec28Bans)==TrunkBan.Hukun,
                  "跨调图运行 "+train);
        }
        Check((TrunkRules.For("K9901",day,1)&Dec28Bans)==TrunkBan.None,"跨日保留原车次分类");
        var rows=new[]{
            new RailRow{Train="V848",Station="宜春",Departure="22:36",OriginDate=day,TrainNo="overnight"},
            new RailRow{Train="V848",Station="怀化",Arrival="06:23",ArrivalDay=1,OriginDate=day,TrainNo="overnight"}
        };
        var map=ReachabilityData.BuildTrainMap(new[]{new TrainMapTrip("V848",PublicPeriod.Today,rows,true)},
            SettlementDataStore.Default.GraphFor(null),CancellationToken.None);
        var service=map.Services.Single();
        var drawing=new ReachabilityDrawing(map);
        var section=drawing.IssueFor(service.Sections.Single());
        var batch=new MapBatchTarget{Service=service};
        Check(service.LastDay==1 && (section.Ban&Dec28Bans)==TrunkBan.Hukun && batch.Ban==section.Ban &&
            section.GeometryComplete && section.CurrentPath!=null && section.CurrentPath.Lines.All(l=>l=="沪昆线"),
            "跨夜行程自动选路和批量调整");
        var geo=RailGeography.Default;
        foreach(bool reverse in new[]{false,true})
        {
            string a=reverse?"深州":"辛集", b=reverse?"辛集":"深州";
            var direct=RouteSample("V1571",new[]{a,b},new[]{"08:00","09:00"});
            var item=new ReachabilityDrawing(direct).IssueFor(direct.Services.Single().Sections.Single());
            var path=item.CurrentPath;
            Check(item.GeometryComplete && !item.NeedsUserReview && path!=null &&
                path.Via.SequenceEqual(new[]{a,reverse?"邢家村":"贡家台",reverse?"贡家台":"邢家村",b}) &&
                path.Lines[1]=="邢贡联络线" && RouteTurnbacks.FindFold(path,geo)==RouteTurnbacks.Through,
                "邢贡联络线 "+a+"—"+b);
            var anchors=geo.RouteAnchors(path);
            var lines=path.Lines.Select((l,i)=>geo.TraceIdentifiedLine(anchors[i],anchors[i+1],l)).ToArray();
            Check(lines.All(x=>x.Length>0) && lines[0].Last().Last()==lines[1].First().First() &&
                lines[1].Last().Last()==lines[2].First().First(),"石德、邢贡和京九共用实际道岔");
            var stop=RouteSample("V1571",new[]{a,"衡水",b},new[]{"08:00","08:48","09:36"});
            var plot=new ReachabilityDrawing(stop);
            var legs=stop.Services.Single().Sections.Select(c=>plot.IssueFor(c).CurrentPath).ToArray();
            Check(legs.Length==2 && legs.All(p=>p!=null && !p.Lines.Contains("邢贡联络线")) &&
                legs[0].To=="衡水" && legs[1].From=="衡水","保留衡水停站 "+a+"—"+b);
        }
    }

    private static void CheckDec28Routes()
    {
        var day=new DateTime(2026,12,28);
        foreach(char prefix in "XGTKZNVCD")
        {
            string train=prefix+"9876";
            var rule="XGTK".Contains(prefix) ? TrunkBan.Longhai :
                     "ZNV".Contains(prefix) ? TrunkBan.Hukun : TrunkBan.None;
            Check((TrunkRules.For(train,day.AddDays(-1))&Dec28Bans)==TrunkBan.None &&
                  (TrunkRules.For(train,day)&Dec28Bans)==rule && (TrunkRules.For(train,day.AddDays(1))&Dec28Bans)==rule,
                  "按始发日判断 "+train);
        }
        foreach(bool reverse in new[]{false,true})
        {
            foreach(var pair in new[]{
                new[]{"陇海线","郑州","圃田西","1"},new[]{"陇海线","圃田西","商丘","0"},
                new[]{"沪昆高速线","南店所","南昌西","1"},new[]{"沪昆高速线","娄底南","怀化南","0"},
                new[]{"沪昆线","娄底","怀化","1"},new[]{"陇海西成联络线","西安","西安北","1"}})
            {
                string a=reverse?pair[2]:pair[1],b=reverse?pair[1]:pair[2];
                Check((TrunkRules.Conflict(TrunkBan.Longhai|TrunkBan.Hukun,pair[0],a,b)==null)==(pair[3]=="1"),
                    "接续范围 "+a+"—"+b);
            }
            foreach(var pair in new[]{
                new[]{"T7977","商丘","郑州东","08:49","徐兰高速线","陇海线"},
                new[]{"V845","宜春","怀化","15:47","沪昆线","沪昆高速线"},
                new[]{"V403","丰城","吉安","10:53","向潭线","向东D2线"},
                new[]{"K7000","胶州北","即墨北","08:45","胶荣联络线","青岛北"}})
            {
                string a=reverse?pair[2]:pair[1],b=reverse?pair[1]:pair[2];
                var map=RouteSample(pair[0],new[]{a,b},new[]{"08:00",pair[3]});
                var x=new ReachabilityDrawing(map).IssueFor(map.Services.Single().Sections.Single());
                var path=x.CurrentPath;
                Check(x.GeometryComplete && path!=null && path.Lines.Contains(pair[4]) &&
                    !path.Lines.Contains(pair[5]) && !path.Via.Contains(pair[5]) &&
                    (pair[0]!="V403" || (path.Via.Contains("向塘西") &&
                     RouteTurnbacks.FindFold(path,RailGeography.Default)==RouteTurnbacks.Through)),
                     "调图后 "+a+"—"+b);
            }
            foreach(var pair in new[]{
                new[]{"K2874","青岛西","城阳","即墨北","刘家村联络线","青荣城际线"},
                new[]{"T6936","青岛北","城阳","即墨北","青荣城际线","青荣城际线"},
                new[]{"V4266","青岛北","城阳","蓝村","胶济线","胶济线"}})
            {
                var stops=pair.Skip(1).Take(3).ToArray();
                if(reverse)Array.Reverse(stops);
                var map=RouteSample(pair[0],stops,new[]{"08:00","08:36","09:12"});
                var drawing=new ReachabilityDrawing(map);
                var calls=map.Services.Single().Sections.Select(c=>drawing.IssueFor(c)).ToArray();
                if(reverse)Array.Reverse(calls);
                Check(calls.Length==2 && calls.All(c=>c.CurrentPath!=null && c.GeometryComplete) &&
                    calls[0].CurrentPath.Lines.Contains(pair[4]) && calls[1].CurrentPath.Lines.Contains(pair[5]) &&
                    (pair[3]!="即墨北" || calls.All(c=>!c.CurrentPath.Via.Contains("即墨"))),
                    "城阳接续 "+stops.First()+"—"+stops.Last());
            }
        }
    }

    private static void CheckThroughLinks()
    {
        foreach(bool reverse in new[]{false,true})
        {
            foreach(var pair in new[]{
                new[]{"D15","保定","石家庄北","石家庄西北联络线","石家庄","09:26"},
                new[]{"V325","鹰潭","吉安","向东D2线","向塘","11:02"}})
            {
                string start=reverse?pair[2]:pair[1], end=reverse?pair[1]:pair[2];
                var map=RouteSample(pair[0],new[]{start,end},new[]{"08:00",pair[5]});
                var result=new ReachabilityDrawing(map).IssueFor(map.Services.Single().Sections.Single());
                Check(result.GeometryComplete && result.CurrentPath!=null && result.CurrentPath.Lines.Contains(pair[3]) &&
                    !result.CurrentPath.Via.Contains(pair[4]),"双向接轨 "+start+"—"+end);
                var forced=RouteSample(pair[0],new[]{start,pair[4],end},new[]{"08:00","10:10","12:30"});
                var drawing=new ReachabilityDrawing(forced);
                var paths=forced.Services.Single().Sections.Select(c=>drawing.IssueFor(c).CurrentPath).ToArray();
                Check(paths.Length==2 && paths.All(p=>p!=null && !p.Lines.Contains(pair[3])) &&
                    paths[0].To==pair[4] && paths[1].From==pair[4],"保留图定停站 "+pair[4]);
            }
        }
        var ji=RouteSample("T2709",new[]{"南昌西","峡江","吉安西"},new[]{"08:00","08:41","08:59"});
        var route=new ReachabilityDrawing(ji);
        var parts=ji.Services.Single().Sections.Select(c=>route.IssueFor(c).CurrentPath).ToArray();
        Check(parts[0]!=null && parts[0].Lines.Contains("朴树联络线") && parts[1]!=null &&
            parts[1].Lines.All(l=>l=="京港高速线昌赣段"),"经短联络线回溯前序");
        Check(StationTrackTurns.Check("石家庄","柳辛庄","石家庄北","京广线","石家庄西北联络线")==TrackTurn.NoThrough &&
            StationTrackTurns.Check("梁家渡","向塘西","向塘","向东D2线","京九线")==TrackTurn.NoThrough,
            "不能从背侧利用联络线调头");
    }

    private static void CheckNingguo()
    {
        const string station="宁国南",wan="皖赣线",xuan="宣绩高速线";
        Check(ParallelSection.SharedYardsLocked(station),"宁国南禁止跨线");
        Check(ParallelSection.TrainForbids(" t1770","皖赣铁路",station,null) &&
            ParallelSection.TrainForbids("V3381","宣绩高铁",station,null) &&
            !ParallelSection.TrainForbids("X1234",wan,station,null),"无日期的线路选择与别名");
        var combined=TrunkRules.For("K5511",null)|TrunkRules.For("V3381",null);
        Check(TrunkRules.Conflict(combined,wan,station,station)!=null &&
            TrunkRules.Conflict(combined,xuan,station,station)!=null,"批量混合车次限制");
        foreach(bool reverse in new[]{false,true})
        {
            string a=reverse?station:"宣城",b=reverse?"宣城":station;
            var oldLine=new ReachabilityLeg(a,b,new[]{new ReachabilityEdge(a,b,wan)});
            var fastLine=new ReachabilityLeg(a,b,new[]{new ReachabilityEdge(a,b,xuan)});
            foreach(var day in new[]{new DateTime(2026,12,27),new DateTime(2026,12,28)})
            foreach(char prefix in "GTKZNVXCD")
            {
                var ban=TrunkRules.For(prefix+"9876",day);
                Check(oldLine.ForbiddenFor(false,ban)=="GTK".Contains(prefix) &&
                    fastLine.ForbiddenFor(false,ban)=="ZNV".Contains(prefix),
                    "线路限制 "+prefix+" "+a+"—"+b+" "+day.ToString("yyyy-MM-dd"));
            }
            // The same switch is forbidden both between booked calls and inside one leg.
            foreach(string north in new[]{wan,xuan})
            foreach(string south in new[]{wan,xuan})
            {
                string next=south==wan?"绩溪县":"十里岩所";
                var enter=new ReachabilityEdge(reverse?next:"宣城",station,reverse?south:north);
                var leave=new ReachabilityEdge(station,reverse?"宣城":next,reverse?north:south);
                var before=new ReachabilityLeg(enter.From,station,new[]{enter});
                var after=new ReachabilityLeg(station,leave.To,new[]{leave});
                var through=new ReachabilityLeg(enter.From,leave.To,new[]{enter,leave});
                Check(through.HasForbiddenTurn()==(north!=south) &&
                    (ReachabilityLeg.JoinConflict(before,after)!=null)==(north!=south),
                    "宁国南停站和通过 "+enter.Line+"—"+leave.Line);
            }
            foreach(string train in new[]{"Z3381","N3381","V3381"})
            {
                var calls=new[]{"宣城",station,"绩溪县"};
                if(reverse)Array.Reverse(calls);
                var map=RouteSample(train,calls,new[]{"08:00",reverse?"10:07":"09:01","11:08"});
                var plot=new ReachabilityDrawing(map);
                var legs=map.Services.Single().Sections.Select(c=>plot.IssueFor(c)).ToArray();
                Check(legs.Length==2 && legs.All(p=>p.GeometryComplete && p.CurrentPath!=null &&
                    p.CurrentPath.Lines.All(l=>l==wan)) && legs.Sum(p=>p.CurrentPath.Km)==132,
                    train+" 全程皖赣线 "+calls.First()+"—"+calls.Last());
            }
            foreach(string train in new[]{"G7632","T1770","K5511"})
            {
                bool skipXuancheng=train=="T1770";
                var calls=new[]{skipXuancheng?"湾沚南":"宣城",station,"黄山北"};
                if(reverse)Array.Reverse(calls);
                var map=RouteSample(train,calls,new[]{"08:00",reverse?"08:33":skipXuancheng?"08:26":"08:16",
                    skipXuancheng?"08:59":"08:49"});
                var plot=new ReachabilityDrawing(map);
                var legs=map.Services.Single().Sections.Select(c=>plot.IssueFor(c)).ToArray();
                Check(legs.Length==2 && legs.All(p=>p.GeometryComplete && p.CurrentPath!=null &&
                    p.CurrentPath.Lines.Contains(xuan) && !p.CurrentPath.Lines.Contains(wan)) &&
                    legs.Any(p=>p.CurrentPath.Via.Contains("绩溪北")),
                    train+" 经宣绩高速线 "+calls.First()+"—"+calls.Last());
            }
        }
    }

    private static void CheckDirectionPreference()
    {
        CheckThroughLinks();
        CheckNingguo();
        CheckDec28Routes();
        CheckHengshui();
        foreach(string train in new[]{"C330","C336","C9100"})
        {
            string[] calls=train=="C330" ? new[]{"南通","常熟"} :
                new[]{train=="C336" ? "常熟" : "张家港","南通"};
            var map=RouteSample(train,calls,train=="C330" ? new[]{"05:53","06:24"} : new[]{"22:27","23:00"});
            var section=map.Services.Single().Sections.Single();
            var issue=new ReachabilityDrawing(map).IssueFor(section);
            var path=issue.CurrentPath;
            Check(!issue.NeedsUserReview && issue.GeometryComplete && path!=null &&
                path.Km==(train=="C9100"?49:67) && path.Lines.Contains("赵甸联络线") &&
                !path.Via.Contains("赵甸"),"顺向优先 "+train);
            var folded=issue.EditorCandidates.First(p=>p.Via.Contains("赵甸"));
            var edits=new System.Collections.Generic.Dictionary<string,ReachabilityLeg>{{section.Key,folded}};
            var manual=new ReachabilityDrawing(map,CancellationToken.None,edits).IssueFor(section);
            Check(manual.ManualApplied && manual.CurrentPath.Via.Contains("赵甸"),"允许手动调向 "+train);
        }
        // Force a booked call at the junction in an otherwise identical journey.
        var required=RouteSample("C330",new[]{"南通","赵甸","常熟"},new[]{"05:53","06:15","06:55"});
        var drawing=new ReachabilityDrawing(required);
        var parts=required.Services.Single().Sections.Select(p=>drawing.IssueFor(p)).ToArray();
        Check(parts.Length==2 && parts.All(p=>p.GeometryComplete && p.CurrentPath!=null) &&
            parts[0].CurrentPath.To=="赵甸" && parts[1].CurrentPath.From=="赵甸" &&
            parts[0].CurrentPath.Km+parts[1].CurrentPath.Km==72,"保留要求调向的停站");
        var straight=RouteSample("C9100",new[]{"如皋","南通西"},new[]{"05:53","06:24"});
        var normal=new ReachabilityDrawing(straight).IssueFor(straight.Services.Single().Sections.Single());
        Check(normal.GeometryComplete && normal.CurrentPath.Via.Contains("赵甸") &&
            normal.CurrentPath.Km==37,"保留同一节点的顺向通行");
    }

    internal static void Run()
    {
        CheckDirectionPreference();
        FareChecks();
        // Tomorrow remains in range if the checks straddle midnight in China.
        DateTime day = PublicPeriod.Today.AddDays(1);
        var trips = new[] { Trip(day, false), Trip(day, true) };
        var graph = SettlementDataStore.Default.GraphFor(null);
        Verify(ReachabilityData.BuildTrainMap(new[] { trips[0] }, graph, CancellationToken.None), false, "停靠 3");
        Verify(ReachabilityData.BuildTrainMap(trips, graph, CancellationToken.None), true, "往返都停 2", "单停 1");
        Verify(ReachabilityData.TestStationMap(trips, "景德镇北"), false, "双向 1", "单向 1");
        Verify(ReachabilityData.TestStationMap(trips, "景德镇北", "上饶"), false, "所选站 2", "双向 1", "单向 0");
    }
}
