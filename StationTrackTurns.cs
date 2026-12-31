using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// A shared mileage node is not a crossover. Apply the same rule to the
// settlement graph and to the seam between two independently planned calls.
// Drawing boundaries can themselves be shared calls with separate yards.
internal sealed class ParallelSection
{
    private readonly string main, express;
    private readonly HashSet<string> shared, mainOnly, expressOnly;
    private readonly string first, last;

    private ParallelSection(string main,string express,string first,string last,
        string[] shared,string[] mainOnly,string[] expressOnly)
    {
        this.main=main; this.express=express; this.first=first; this.last=last;
        this.shared=new HashSet<string>(shared,StringComparer.Ordinal);
        this.mainOnly=new HashSet<string>(mainOnly,StringComparer.Ordinal);
        this.expressOnly=new HashSet<string>(expressOnly,StringComparer.Ordinal);
    }

    // Three mileage rows form one passenger alignment. 瑞昌 and 瑞昌西
    // are distinct, as are 黄石 and 黄石北. Never merge those station names.
    internal static readonly ParallelSection Wujiu = new ParallelSection("武九线","武九客专线","鄂州","瑞昌西",
        new[]{"鄂州","阳新"},new[]{"铁山","黄石","瑞昌"},
        new[]{"鄂州东","花湖","黄石北","大冶北","白沙铺","枫林","瑞昌西"});

    // Only the two yards at 渭南北 are separate. The 西安北 interchange
    // and the connecting line between 湾李所 and 临潼东 stay available.
    internal static readonly ParallelSection Weinan = new ParallelSection("大西高速线","徐兰高速线","西安北","渭南北",
        new[]{"渭南北"},new[]{"湾李所"},new[]{"临潼东"});

    // Keep the 济南—大明湖 and 即墨—青岛 yard rules and the 高密
    // crossover. The intermediate yards cannot switch these two lines,
    // even where the track table reports a physical connection.
    internal static readonly ParallelSection Jiaoji = new ParallelSection("胶济线","胶济客专线","大明湖","高密",
        new[]{"淄博","昌乐","潍坊"},new[]{"黄台","金岭镇","东风","临淄"},
        new[]{"五里堂所","章丘","青州市"});

    private static readonly ParallelSection[] sections={
        Weinan,
        Wujiu,
        Jiaoji,
        new ParallelSection("京九线","昌九城际线","庐山","永修",
            new[]{"德安","共青城","永修"},new[]{"马回岭","杨家岭","新祺周"},new string[0]),
        new ParallelSection("合福高速线","杭昌高速线","绩溪北","黄山北",
            new[]{"歙县北","黄山北"},new[]{"婺源","德兴"},new string[0]),
        new ParallelSection("京沪线","沪宁高速线","镇江","苏州",
            new[]{"镇江","丹阳","常州","戚墅堰","无锡","苏州"},new string[0],new[]{"丹徒","惠山","无锡新区","苏州新区"}),
        // Kunshan South has two independent high-speed yards. A later call
        // at 苏州 or 苏州北 disambiguates the 50 km approaches from 虹桥.
        // Keep the actual 虹安 and 黄渡 connections on the Shanghai side.
        new ParallelSection("京沪高速线","沪宁高速线","上海虹桥","南京南",
            new[]{"昆山南"},new[]{"黄渡所","苏州北","无锡东","常州北","丹阳北","镇江南"},
            new[]{"安亭北","花桥","阳澄湖","苏州园区","苏州","苏州新区","无锡新区",
                  "无锡","惠山","戚墅堰","常州","丹阳","丹徒","镇江","宝华山","仙林","南京"})
    };

    internal static ParallelSection At(string station)
    {
        foreach(var section in sections)
            if(section.shared.Contains(station) || section.mainOnly.Contains(station) ||
               section.expressOnly.Contains(station))return section;
        return null;
    }

    // Both 青荣 and 潍荣 list 莱西 and 莱西东所. Only the latter is
    // the crossover, including when 莱西 is a scheduled stop.
    internal static bool SharedYardsLocked(string station)
    { return station=="上海松江" || station=="新乡东" || station=="莱西" || station=="德清" || station=="宁国南"; }

    private static bool NoCrossover(string station)
    { return station=="永修" || station=="歙县北" || SharedYardsLocked(station); }

    internal static bool Forbids(string station,string a,string b)
    {
        if(a==b)return false;
        if(station=="秦皇岛" || station=="龙家营" || station=="龙家营所" ||
            station=="龙家营线路所" || station=="山海关")
        {
            a=LineFamily(a); b=LineFamily(b);
            if(a=="津秦高速线" || b=="津秦高速线")
                return a!=b && a!="京哈线" && b!="京哈线";
        }
        if(station=="水家湖")
        {
            a=ShangheLineFamily(a); b=ShangheLineFamily(b);
            return (a=="合蚌高速线" && b=="京港高速线商合段") ||
                   (b=="合蚌高速线" && a=="京港高速线商合段");
        }
        if(NoCrossover(station) || station=="黄山北")
        {
            a=LineFamily(a); b=LineFamily(b);
            if(a==b)return false;
            // 黄山北 is a possible interchange in the station index. Once
            // travelling, the approaches on BOTH sides must match as well.
            return station!="黄山北" || !((a=="合福高速线" && b=="杭昌高速线") ||
                                       (b=="合福高速线" && a=="杭昌高速线"));
        }
        // The mileage website and the track map sometimes use public names.
        // Enforce the veto even when a downloaded row uses those spellings.
        if(station=="城阳" && StationTrackTurns.SeparateYards(station,LineFamily(a),LineFamily(b)))return true;
        if(station=="昆山南")
            return (BeijingShanghai(a) && ShanghaiNanjing(b)) ||
                   (BeijingShanghai(b) && ShanghaiNanjing(a));
        if(station=="惠州北")
            return (Guanghui(a) && GanzhouShenzhen(b)) || (Guanghui(b) && GanzhouShenzhen(a));
        // An updated mileage table may add more common nodes. Only
        // these exchanges are exempt, still subject to the yard table.
        if(a!=null && b!=null && a.StartsWith("胶济",StringComparison.Ordinal) &&
            b.StartsWith("胶济",StringComparison.Ordinal))
        {
            a=LineFamily(a); b=LineFamily(b);
            if((a==Jiaoji.main && b==Jiaoji.express) || (a==Jiaoji.express && b==Jiaoji.main))
                return station!="济南" && station!=Jiaoji.first && station!=Jiaoji.last &&
                    station!="即墨" && station!="城阳" && station!="青岛北" && station!="四方" && station!="青岛";
        }
        var s=At(station);
        if(s==Weinan && !s.IsShared(station))return false;
        if(s==Wujiu || s==Weinan)
        {
            a=LineFamily(a); b=LineFamily(b);
            return (a==s.main && b==s.express) || (a==s.express && b==s.main);
        }
        if(s!=null && s.main=="京沪线" && s.IsShared(station))
            return (ConventionalBeijingShanghai(a) && ShanghaiNanjing(b)) ||
                   (ConventionalBeijingShanghai(b) && ShanghaiNanjing(a));
        return s!=null && ((a==s.main && b==s.express) || (a==s.express && b==s.main));
    }

    // At 水家湖 and 合肥北城 a row without a section suffix denotes 商合段.
    // Do not apply this alias to 京港高速线 outside this corridor.
    internal static string ShangheLineFamily(string name)
    {
        switch(name)
        {
            case "京港高速线": case "京港高铁": case "京港高速": case "京港高速铁路":
            case "京港高速线（商合段）": case "京港高速线(商合段)": return "京港高速线商合段";
            default: return LineFamily(name);
        }
    }

    internal static string LineFamily(string name)
    {
        switch(name)
        {
            // Exact names keep separate access tracks such as 陇海西成联络线 usable.
            case "西成客专": case "西成客运专线": case "西成高铁":
            case "西成高速铁路": case "西成高速线": return "西成客专线";
            case "大西客专": case "大西客专线": case "大西客运专线": case "大西高铁":
            case "大西高速": case "大西高速铁路": return "大西高速线";
            case "徐兰高铁": case "徐兰高速": case "徐兰高速铁路": case "徐兰客专":
            case "徐兰客专线": case "徐兰客运专线": return "徐兰高速线";
            case "津秦高铁": case "津秦高速": case "津秦高速铁路": case "津秦客专":
            case "津秦客专线": case "津秦客运专线": return "津秦高速线";
            case "哈牡高铁": case "哈牡高速": case "哈牡高速线": case "哈牡高速铁路":
            case "哈牡客专": case "哈牡客运专线": return "哈牡客专线";
            case "哈齐高铁": case "哈齐高速": case "哈齐高速线": case "哈齐高速铁路":
            case "哈齐客专": case "哈齐客运专线": return "哈齐客专线";
            case "京哈铁路": case "京哈": return "京哈线";
            case "合蚌高铁": case "合蚌高速": case "合蚌高速铁路": case "合蚌客专":
            case "合蚌客专线": case "合蚌客运专线": return "合蚌高速线";
            case "商合高铁": case "商合高速线": case "商合杭高铁商合段":
            case "京港高铁商合段": return "京港高速线商合段";
            case "武九": case "武九铁路": case "武九普速线": case "武九普速铁路": return "武九线";
            case "武石城际": case "武石城际线": case "武石城际铁路":
            case "武九高铁": case "武九高速线": case "武九高速铁路": return "武九客专线";
            case "京九": case "京九铁路": return "京九线";
            case "胶济": case "胶济铁路": case "胶济普速线": return "胶济线";
            case "胶济客专": case "胶济客运专线": case "胶济高铁": return "胶济客专线";
            case "昌九城际": case "昌九城际铁路": return "昌九城际线";
            case "杭昌": case "杭昌高铁": case "杭昌高速": case "杭昌高速铁路":
            case "杭黄高铁": case "杭黄高速线": case "杭黄铁路":
            case "昌景黄高铁": case "昌景黄高速线": case "昌景黄铁路": return "杭昌高速线";
            case "合福": case "合福高铁": case "合福高速": case "合福高速铁路":
            case "合福客专": case "合福客专线": return "合福高速线";
            case "皖赣": case "皖赣铁路": return "皖赣线";
            case "宣绩高铁": case "宣绩高速": case "宣绩高速铁路": return "宣绩高速线";
            case "沪昆铁路": case "沪昆普速线": return "沪昆线";
            case "金山铁路": case "金山市域铁路": return "金山线";
            case "青荣城际": case "青荣城际铁路": return "青荣城际线";
            case "潍荣高铁": case "潍荣高速": case "潍荣高速铁路": return "潍荣高速线";
            case "沪昆高铁": case "沪昆高速": case "沪昆高速铁路": return "沪昆高速线";
            case "沪苏湖高铁": case "沪苏湖高速": case "沪苏湖高速铁路": return "沪苏湖高速线";
            case "京广高铁": case "京广高速": case "京广高速铁路": return "京广高速线";
            case "济郑高铁": case "济郑高速": case "济郑高速铁路": case "郑济高铁":
            case "郑济高速铁路": case "郑济高速线": return "济郑高速线";
            default:
                return name!=null && (name.StartsWith("武九客专",StringComparison.Ordinal) ||
                    name.StartsWith("武九客运专线",StringComparison.Ordinal)) ? "武九客专线" : name;
        }
    }

    // Evaluate the physical neighbouring mileage nodes, not the next
    // advertised stop. Skipping a call cannot change the allowed direction.
    internal static TrackTurn HuangshanTurn(string from,string to,string a,string b)
    {
        a=LineFamily(a); b=LineFamily(b);
        if(a==b)return TrackTurn.Unknown;
        if((from=="黟县东" && a=="杭昌高速线" && to=="歙县北" && b=="合福高速线") ||
           (from=="歙县北" && a=="合福高速线" && to=="黟县东" && b=="杭昌高速线"))
            return TrackTurn.Through;
        return TrackTurn.NoThrough;
    }

    internal static bool Directional(string station)
    { return station=="黄山北" || station=="绩溪北" || station=="乐化"; }

    // Break the equal-mileage tie only on the south side of 绩溪北.
    // The 合福 approach remains available when the train continues to 婺源.
    internal static bool SecondaryJixiTurn(string from,string to,string a,string b)
    {
        a=LineFamily(a); b=LineFamily(b);
        return (a=="宣绩高速线" && b=="合福高速线" && (to=="歙县北" || to=="黄山北")) ||
               (b=="宣绩高速线" && a=="合福高速线" && (from=="歙县北" || from=="黄山北"));
    }

    // The full mileage row reaches 旌德 first. Shorter rows may omit
    // intermediate stations. Keep the 三阳 and 宣绩 approaches available.
    private static bool JixiBlocked(string hangchang,string hefu)
    {
        if(hangchang!="歙县北" && hangchang!="黄山北")return false;
        switch(hefu)
        {
            case "旌德": case "泾县": case "南陵": case "铜陵北": case "无为":
            case "巢湖东": case "长临河": case "合肥南": case "蜀山东":
            case "合肥西": case "四里河所": case "合肥北城": return true;
            default: return false;
        }
    }

    internal static bool ForbidsTurn(string from,string station,string to,string a,string b)
    {
        // Only the two south-facing branches conflict. The approach from
        // 永修 / 新祺周 can still use the west ring or reach either city station.
        if(station=="乐化")
            return ((from=="南昌北" || from=="南昌") && (to=="南昌西" || b=="南昌西环线")) ||
                   ((to=="南昌北" || to=="南昌") && (from=="南昌西" || a=="南昌西环线"));
        if(station=="绩溪北")
        {
            a=LineFamily(a); b=LineFamily(b);
            return (a=="杭昌高速线" && b=="合福高速线" && JixiBlocked(from,to)) ||
                   (b=="杭昌高速线" && a=="合福高速线" && JixiBlocked(to,from));
        }
        return station=="黄山北" ? HuangshanTurn(from,to,a,b)==TrackTurn.NoThrough : Forbids(station,a,b);
    }

    private static bool ConventionalBeijingShanghai(string s)
    { return s=="京沪线" || s=="京沪铁路" || s=="京沪" || s=="京沪普速线"; }
    private static bool BeijingShanghai(string s)
    { return s=="京沪高速线" || s=="京沪高铁" || s=="京沪高速铁路"; }
    internal static bool ShanghaiNanjing(string s)
    { return s=="沪宁高速线" || s=="沪宁高速" || s=="沪宁高铁" || s=="沪宁城际" || s=="沪宁城际线" || s=="沪宁城际铁路" || s=="沪宁高速铁路"; }
    internal static bool RequiresJinghu(string train)
    {
        if(String.IsNullOrEmpty(train))return false;
        int i=0;
        while(i<train.Length && Char.IsWhiteSpace(train[i]))i++;
        if(i==train.Length)return false;
        char prefix=Char.ToUpperInvariant(train[i]);
        return prefix=='Z' || prefix=='N' || prefix=='V';
    }
    // Use consecutive mileage nodes, including non-stops. An edge entering
    // or leaving a boundary station counts, but the rest of the line does not.
    internal static string RestrictedLineMessage(string line,string from,string to)
    {
        if(ShanghaiNanjing(line))return JinghuMessage;
        string family=LineFamily(line);
        if(family=="津秦高速线")return JinqinMessage;
        if(family=="哈牡客专线")return HamuMessage;
        if(family=="哈齐客专线")return HaqiMessage;
        if(family=="西成客专线" || family=="徐兰高速线")
            return family=="西成客专线" ? XichengMessage : XulanMessage;
        if(family==Wujiu.express && (Wujiu.Contains(from) || Wujiu.Contains(to)))return WujiuMessage;
        return null;
    }
    internal static bool TrainForbids(string train,string line,string from,string to)
    {
        return TrunkRules.Conflict(TrunkRules.For(train,null),line,from,to)!=null ||
            RequiresJinghu(train) && RestrictedLineMessage(line,from,to)!=null;
    }
    internal const string JinqinMessage="Z、N、V 字头列车不能走津秦高速线。";
    internal const string HamuMessage="Z、N、V 字头列车不能走哈牡客专线。";
    internal const string HaqiMessage="Z、N、V 字头列车不能走哈齐客专线。";
    internal const string XichengMessage="Z、N、V 字头列车不能走西成客专线。";
    internal const string XulanMessage="Z、N、V 字头列车不能走徐兰高速线。";
    internal const string WujiuMessage="Z、N、V 字头列车在瑞昌西至鄂州（含两端站）不能走武九客专线，包括武石城际线的相应区段。";
    internal const string JinghuMessage="Z、N、V 字头列车在沪宁区间须走京沪线，不能选沪宁高速线。";
    private static bool Guanghui(string s)
    { return s=="广惠城际线" || s=="广惠城际" || s=="莞惠城际线"; }
    private static bool GanzhouShenzhen(string s)
    { return s=="京港高速线赣深段" || s=="赣深高速线" || s=="赣深高铁" || s=="惠罗联络线"; }

    internal const string NingguoMessage="宁国南站禁止换线，请沿同一条线路通过。";
    internal static string Conflict(string station,string a,string b)
    {
        if(station=="宁国南")return NingguoMessage;
        if(station=="乐化")return "南昌方向不能在乐化折返至南昌西或南昌西环线，反向同样适用。";
        if(LineFamily(a)=="津秦高速线" || LineFamily(b)=="津秦高速线")
            return station+"站区的津秦高速线只能接京哈线。";
        if(station=="黄山北")return "黄山北仅允许黟县东（杭昌高速线）黄山北（合福高速线）歙县北及其反向换线。";
        if(station=="绩溪北")return "绩溪北禁止在歙县北方向的杭昌高速线与铜陵北方向的合福高速线之间换线。";
        if(station=="水家湖")return "合蚌高速线与京港高速线商合段不能在水家湖互换，请在合肥北城换线。";
        if(station=="莱西")return "莱西站禁止换线。青荣城际线与潍荣高速线请在莱西东线路所换线。";
        if(NoCrossover(station))return station+"站禁止换线，"+a+"与"+b+"按未连通处理。";
        return station+"处于并行区间内，不能从"+a+"换到"+b+"。";
    }

    internal bool IsShared(string station) { return shared.Contains(station); }
    internal string ExclusiveLine(string station)
    {
        // Beyond either endpoint, look as far as the next common station.
        // These are hints only: 昆山南 still belongs to its own pair of yards.
        if(this==Weinan)
        {
            switch(station)
            {
                case "大荔": case "永济北": case "运城北": case "闻喜西": case "侯马西":
                case "襄汾西": case "临汾西": case "洪洞西": case "霍州东": case "灵石东":
                case "介休东": case "平遥古城": case "祁县东": case "太谷西": case "晋中": case "太原南": return main;
                case "华山北": case "灵宝西": case "三门峡南": case "渑池南": case "洛阳龙门":
                case "巩义南": case "郑州西": case "郑州东": return express;
            }
        }
        if(this==Wujiu)
        {
            if(station=="华容" || station=="武昌")return main;
            if(station=="华容南" || station=="葛店南" || station=="左岭" || station=="花山南")return express;
        }
        if(main=="京沪线")
        {
            switch(station)
            {
                case "昆山": case "黄渡": return main;
                case "仙林": case "宝华山": case "苏州园区": case "阳澄湖":
                case "昆山南": case "花桥": case "安亭北": case "南翔北": return express;
            }
        }
        return mainOnly.Contains(station) ? main : expressOnly.Contains(station) ? express : null;
    }

    internal static bool IsBoundary(string station,string line)
    {
        if(station==Wujiu.first || station==Wujiu.last || station==Weinan.first || station==Weinan.last ||
            station==Jiaoji.first || station==Jiaoji.last)line=LineFamily(line);
        foreach(var s in sections)
            if((station==s.first || station==s.last) && (line==s.main || line==s.express))return true;
        return false;
    }

    private bool Contains(string station)
    {
        // The 沪宁 calls west of 苏州 are shared with the conventional
        // 京沪 corridor but still distinguish it from the 京沪 high-speed line.
        return station==first || station==last || shared.Contains(station) ||
               mainOnly.Contains(station) || expressOnly.Contains(station);
    }

    internal static string Opposite(string from,string to,string line)
    {
        // The base map has one label for all three passenger rows.
        // Exclude the other alignment even on long runs skipping both ends.
        string family=LineFamily(line);
        if(Weinan.Contains(from) && Weinan.Contains(to))line=family;
        if(family==Jiaoji.main || family==Jiaoji.express)
        {
            // The western approach shares mapped tracks at 大明湖.
            if(from==Jiaoji.first || to==Jiaoji.first)return null;
            line=family;
        }
        if(family==Wujiu.main)return Wujiu.express;
        if(family==Wujiu.express)return Wujiu.main;
        foreach(var s in sections)
            if((line==s.main || line==s.express) && s.Contains(from) && s.Contains(to))
                return line==s.main ? s.express : s.main;
        return null;
    }
}

// Physical track connectivity in the station area. A movement may reverse
// anywhere. A positive entry is not a signalling or operating permission.
internal enum TrackTurn { Unknown, Through, NoThrough }

internal static class StationTrackTurns
{
    private struct Key : IEquatable<Key>
    {
        internal string A, LineA, B, LineB;
        public bool Equals(Key other) { return A==other.A && LineA==other.LineA && B==other.B && LineB==other.LineB; }
        public override bool Equals(object obj) { return obj is Key && Equals((Key)obj); }
        public override int GetHashCode()
        {
            unchecked { return ((A.GetHashCode()*31+LineA.GetHashCode())*31+B.GetHashCode())*31+LineB.GetHashCode(); }
        }
    }

    private static readonly Dictionary<string,Dictionary<Key,TrackTurn>> stations =
        new Dictionary<string,Dictionary<Key,TrackTurn>>(StringComparer.Ordinal);
    private static readonly HashSet<string> restricted = new HashSet<string>(StringComparer.Ordinal);

    private static Key MakeKey(string a,string lineA,string b,string lineB)
    {
        // Keep the actual feeder tracks at each end. Exchanging the two ends of
        // the connectivity test gives the same answer.
        int cmp=String.CompareOrdinal(a,b);
        if(cmp>0 || (cmp==0 && String.CompareOrdinal(lineA,lineB)>0))
            return new Key {A=b,LineA=lineB,B=a,LineB=lineA};
        return new Key {A=a,LineA=lineA,B=b,LineB=lineB};
    }

    static StationTrackTurns()
    {
        using(var stream=typeof(StationTrackTurns).Assembly.GetManifestResourceStream("station-track-turns.tsv"))
        {
            if(stream==null)return;
            using(var reader=new StreamReader(stream,Encoding.UTF8,true))
            {
                string text;
                while((text=reader.ReadLine())!=null)
                {
                    if(text.Length==0 || text[0]=='#')continue;
                    var fields=text.Split('\t');
                    if(fields.Length!=6 || (fields[5]!="through" && fields[5]!="no-through"))
                        throw new InvalidDataException("站场股道接续表格式有误。");
                    string station=fields[0];
                    Dictionary<Key,TrackTurn> turns;
                    if(!stations.TryGetValue(station,out turns))
                        stations.Add(station,turns=new Dictionary<Key,TrackTurn>());
                    TrackTurn result=fields[5]=="through"?TrackTurn.Through:TrackTurn.NoThrough;
                    turns.Add(MakeKey(fields[1],fields[2],fields[3],fields[4]),result);
                    if(result==TrackTurn.NoThrough)restricted.Add(station);
                }
            }
        }
    }

    internal static bool HasRestrictionAt(string station)
    { return station!=null && (station=="广州北" || station=="惠州北" || station=="水家湖" ||
        station=="贡家台" || station=="邢家村" ||
            station=="柳辛庄" || station=="石家庄北" || station=="梁家渡" || station=="向塘西" ||
        ParallelSection.Directional(station) || ParallelSection.SharedYardsLocked(station) || JinqinConnection.IsNode(station) ||
        restricted.Contains(station) || ParallelSection.At(station)!=null); }

    internal static bool SeparateYards(string station,string a,string b)
    {
        // The 青荣 platforms at 城阳 have their own approach from 刘家所.
        // Leave the existing 胶济 / 胶济客专 exchange policy unchanged.
        if(station=="城阳")
            return (a=="青荣城际线" && (b=="胶济线" || b=="胶济客专线")) ||
                   (b=="青荣城际线" && (a=="胶济线" || a=="胶济客专线"));
        // 广石 connects to the conventional yard, 花广 to the high-speed
        // yard. Each pair remains traversable in either direction.
        if(station!="广州北")return false;
        return ((a=="京广线" || a=="广石线") && (b=="京广高速线" || b=="花广联络线")) ||
               ((b=="京广线" || b=="广石线") && (a=="京广高速线" || a=="花广联络线"));
    }

    internal static TrackTurn Check(string from,string station,string to,string incomingLine,string outgoingLine)
    {
        // A short chord has only one through direction at each end. The
        // opposite moves via 石家庄 or 向塘 keep their original tracks.
        if(from!=null && to!=null && incomingLine!=outgoingLine)
        {
            if(incomingLine=="邢贡联络线" || outgoingLine=="邢贡联络线")
            {
                string adjacent=incomingLine=="邢贡联络线" ? to : from;
                if(station=="贡家台" || station=="邢家村")
                    return adjacent=="衡水" ? TrackTurn.NoThrough : TrackTurn.Through;
            }
            // The original station turnout table names the previous main
            // line neighbour, not the new through nodes on the same rails.
            if(station=="衡水")
            {
                if(from=="贡家台" && incomingLine=="石德线")from="辛集";
                if(to=="贡家台" && outgoingLine=="石德线")to="辛集";
                if(from=="邢家村" && incomingLine=="京九线")from="深州";
                if(to=="邢家村" && outgoingLine=="京九线")to="深州";
            }
            if(incomingLine=="石家庄西北联络线" || outgoingLine=="石家庄西北联络线")
            {
                string adjacent=incomingLine=="石家庄西北联络线"?to:from;
                if(station=="柳辛庄")return adjacent=="正定"?TrackTurn.Through:TrackTurn.NoThrough;
                if(station=="石家庄北")return adjacent=="获鹿"?TrackTurn.Through:TrackTurn.NoThrough;
            }
            if(incomingLine=="向东D2线" || outgoingLine=="向东D2线")
            {
                string adjacent=incomingLine=="向东D2线"?to:from;
                if(station=="梁家渡")return adjacent=="温家圳"?TrackTurn.Through:TrackTurn.NoThrough;
                if(station=="向塘西")return adjacent=="三江镇"?TrackTurn.Through:TrackTurn.NoThrough;
            }
            if(station=="石家庄")
            {
                if(from=="柳辛庄" && incomingLine=="京广线")from="正定";
                if(to=="柳辛庄" && outgoingLine=="京广线")to="正定";
            }
        }
        if(station=="黄山北")return ParallelSection.HuangshanTurn(from,to,incomingLine,outgoingLine);
        if(ParallelSection.ForbidsTurn(from,station,to,incomingLine,outgoingLine) ||
           SeparateYards(station,incomingLine,outgoingLine))return TrackTurn.NoThrough;
        Dictionary<Key,TrackTurn> turns;
        TrackTurn result;
        if(from==null || to==null || station==null || incomingLine==null || outgoingLine==null ||
            incomingLine==outgoingLine || !stations.TryGetValue(station,out turns))return TrackTurn.Unknown;
        return turns.TryGetValue(MakeKey(from,incomingLine,to,outgoingLine),out result)?result:TrackTurn.Unknown;
    }
}

// A 京哈 edge inside the junction does not cancel the approach from 津秦.
// Carry it across scheduled calls too, without locking unrelated 京哈 trains.
internal static partial class JinqinConnection
{
    internal const string Message="津秦高速线来车在秦皇岛至山海关一带只能接京哈线，不能接津山线或沈山线（含反向）。";
    private static int Rank(string station)
    {
        switch(station)
        {
            case "北戴河":return 1;
            case "秦皇岛":return 2;
            case "龙家营":return 3;
            case "龙家营所":case "龙家营线路所":return 4;
            case "山海关":return 5;
            default:return 0;
        }
    }

    internal static bool IsNode(string station) { return Rank(station)!=0; }

    // 1 eastbound from 津秦, -1 westbound from a conventional branch,
    // 0 outside the junction, 2 prohibited. A short reversal at 龙家营所
    // must not erase the approach before the train leaves the junction.
    internal static int Advance(int state,string from,string to,string line)
    {
        int a=Rank(from),b=Rank(to);
        if(a==0 && b==0)return 0;
        string family=ParallelSection.LineFamily(line);
        bool high=family=="津秦高速线",main=family=="京哈线";
        if(state==1 && a>0 && !high && !main)return 2;
        if(state==-1 && a>0 && high)return 2;
        if(b==0)return 0;
        if(high && a<b)return 1;
        if(!high && !main && b>=2 && (a==0 || a>b))return -1;
        if(main)return state;
        return 0;
    }

}
