using System;
using System.Collections.Generic;
using System.Linq;

// X/G/T/K depend on the class at origin. A Z/N/V service still
// running on changeover day keeps its conventional-train restriction.
[Flags]
internal enum TrunkBan { None=0, Longhai=1, Hukun=2, WanGan=4, XuanJi=8 }

internal static class TrunkRules
{
    internal static TrunkBan For(string train,DateTime? origin,int lastDay=0)
    {
        if(String.IsNullOrWhiteSpace(train))return TrunkBan.None;
        char prefix=Char.ToUpperInvariant(train.TrimStart()[0]);
        // The two Anhui bans also apply to undated searches and manual entries.
        switch(prefix)
        {
            case 'X':case 'G':case 'T':case 'K':
                var express=prefix=='X' ? TrunkBan.None : TrunkBan.WanGan;
                if(origin.HasValue && origin.Value.Date>=EmuCorridors.Renumbering)express|=TrunkBan.Longhai;
                return express;
            case 'Z':case 'N':case 'V':
                var conventional=TrunkBan.XuanJi;
                if(origin.HasValue && (EmuCorridors.Renumbering-origin.Value.Date).Days<=Math.Max(0,lastDay))
                    conventional|=TrunkBan.Hukun;
                return conventional;
            default:return TrunkBan.None;
        }
    }

    internal static TrunkBan For(RailRow row)
    {
        return For(row.Train,row.OriginDate,Math.Max(row.ArrivalDay,row.DepartureDay));
    }

    internal static TrunkBan For(ReachabilityService service,ReachabilitySection section=null)
    {
        var rule=For(service.Train,service.OriginDate,service.LastDay);
        return section==null ? rule : rule | For(section.Train,service.OriginDate,service.LastDay);
    }

    internal static TrunkBan For(MissingService m)
    {
        var origin=m.Calls.Select(r=>r.OriginDate).FirstOrDefault(d=>d.HasValue)??m.Day;
        int offset=Math.Max((m.Day.Date-origin.Date).Days,m.Calls.Max(r=>Math.Max(r.ArrivalDay,r.DepartureDay)));
        return For(m.Train,origin,offset);
    }

    // Only pairs on the same station approach qualify. A short
    // distance alone is insufficient, and no length resets at a booked stop.
    private static HashSet<string> Links(params string[] approaches)
    {
        var set=new HashSet<string>(StringComparer.Ordinal);
        foreach(var approach in approaches)
        {
            var nodes=approach.Split(' ');
            for(int j=1;j<nodes.Length;j++)
            {
                // Constraint entry can name a whole approach. Actual
                // searches and manual edits recheck each traversed edge.
                for(int i=0;i<j;i++)
                {
                    set.Add(nodes[i]+"\t"+nodes[j]);
                    set.Add(nodes[j]+"\t"+nodes[i]);
                }
            }
        }
        return set;
    }

    private static readonly HashSet<string> LonghaiLinks=Links(
        "新沂 新沂西","邳州东 邳州","大湖 徐州 铜山 夹河寨","圃田西 郑州 中原",
        "洛阳东 洛阳","孟塬 华山","新丰镇 临潼 窑村 灞桥 西安 三民村 三桥",
        "咸阳 咸阳西 茂陵","卧龙寺 宝鸡 福临堡","兰州东 兰州");
    private static readonly HashSet<string> HukunLinks=Links(
        "上海虹桥 春申所","塘雅所 东孝所 金华","京福所 上饶",
        "南店所 南昌西","贵阳东 贵阳北","小团山所 昆明南");

    internal static string Conflict(TrunkBan ban,string line,string a,string b)
    {
        if(ban==TrunkBan.None || line==null)return null;
        if((ban&TrunkBan.WanGan)!=0 && ParallelSection.LineFamily(line)=="皖赣线")
            return "G、T、K 字头列车不能走皖赣线。";
        if((ban&TrunkBan.XuanJi)!=0 && ParallelSection.LineFamily(line)=="宣绩高速线")
            return "Z、N、V 字头列车不能走宣绩高速线。";
        if(a==null || b==null || a==b)return null;
        bool longhai=(ban&TrunkBan.Longhai)!=0 && (line=="陇海线" || line=="陇海铁路" || line=="陇海");
        bool hukun=(ban&TrunkBan.Hukun)!=0 && (line=="沪昆高速线" || line=="沪昆高铁" ||
            line=="沪昆高速" || line=="沪昆高速铁路");
        if(!longhai && !hukun)return null;
        var links=longhai?LonghaiLinks:HukunLinks;
        if(links.Contains(a+"\t"+b))return null;
        return longhai ? "调图后 X、G、T、K 字头列车仅限在枢纽内借用陇海线接续。" :
            "调图后 Z、N、V 字头列车仅限在枢纽内借用沪昆高速线接续。";
    }
}

// Timetables identify a service, not its trainset. This is a default for
// automatic maps only. The mileage graph and explicit edits stay available.
internal sealed class EmuCorridors
{
    internal static readonly DateTime Renumbering=new DateTime(2026,12,28);
    internal static bool PreferPassenger(string train,DateTime departure)
    {
        if(String.IsNullOrWhiteSpace(train))return false;
        char prefix=Char.ToUpperInvariant(train.TrimStart()[0]);
        // D includes power-concentrated EMUs. Apply the same preference
        // even after renumbering, without inferring the actual equipment.
        return prefix=='D' || prefix=='G' || prefix=='C' ||
            (departure>=Renumbering && (prefix=='K' || prefix=='T' || prefix=='X'));
    }

    // Read the boundaries from the active table, so a newly added
    // intermediate node or a reversed mileage row cannot bypass the rule.
    private readonly HashSet<string> jiujiang=new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> jinan=new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string>[] restricted;

    internal EmuCorridors(SmartRailGraph graph)
    {
        restricted=new HashSet<string>[graph.Names.Count];
        for(int i=0;i<graph.Names.Count;i++)
        {
            var stations=Range(graph.Names[i]);
            if(stations==null)continue;
            var nodes=graph.Lines[i].Select(graph.NodeName).ToArray();
            int a=Array.IndexOf(nodes,stations==jiujiang ? "九江" : "济南");
            int b=Array.IndexOf(nodes,stations==jiujiang ? "乐化" : "青岛");
            if(a<0 || b<0)continue;
            for(int j=Math.Min(a,b);j<=Math.Max(a,b);j++)stations.Add(nodes[j]);
            restricted[i]=stations;
        }
    }

    private HashSet<string> Range(string line)
    {
        switch(line)
        {
            case "京九线": case "京九铁路": case "京九": return jiujiang;
            case "胶济线": case "胶济铁路": case "胶济": return jinan;
            default: return null;
        }
    }

    internal bool Avoid(SmartRailGraph graph,int line,string from,string to)
    {
        var stations=restricted[line];
        return stations!=null && stations.Contains(graph.NodeName(from)) && stations.Contains(graph.NodeName(to));
    }

    // Preserve the short approach to the connecting line. In particular
    // 九江—九江西—庐山 via the zero-km 武九 edge is NOT a 武九 approach.
    private static bool LeadsTo(ReachabilityLeg leg,int edge,string junction,string branch,string line)
    {
        if(leg.Via[edge]==junction && edge>0)
            return leg.Via[edge-1]==branch && leg.Lines[edge-1]==line;
        if(leg.Via[edge+1]==junction && edge+1<leg.Lines.Length)
            return leg.Via[edge+2]==branch && leg.Lines[edge+1]==line;
        return false;
    }

    internal bool Conventional(ReachabilityLeg leg)
    {
        if(leg==null)return false;
        for(int i=0;i<leg.Lines.Length;i++)
        {
            var stations=Range(leg.Lines[i]);
            string a=leg.Via[i], b=leg.Via[i+1];
            if(stations==null || !stations.Contains(a) || !stations.Contains(b))continue;
            if(stations==jiujiang && (a=="九江" || b=="九江") &&
                LeadsTo(leg,i,"九江西","九里垄","武九线"))continue;
            if(stations==jinan)
            {
                if(LeadsTo(leg,i,"黄台","济南东","黄东联络线"))continue;
                if(a=="济南" && b=="大明湖" && i+1<leg.Lines.Length &&
                    LeadsTo(leg,i+1,"黄台","济南东","黄东联络线"))continue;
                if(b=="济南" && a=="大明湖" && i>0 &&
                    LeadsTo(leg,i-1,"黄台","济南东","黄东联络线"))continue;
            }
            return true;
        }
        return false;
    }
}
