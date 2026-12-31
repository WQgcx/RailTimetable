using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

// Coordinates are WGS84 (longitude, latitude). Lines connect only at shared
// source vertices. A small display-only join inside one station never changes
// the graph, interchange permissions or mileage.
internal sealed class RailGeography
{
    internal const string SourceLabel = "HOT/HDX · Open CR Map Data / Geofabrik";
    internal const string SourceUrl = "https://data.humdata.org/dataset/hotosm_chn_railways";
    private static readonly Lazy<RailGeography> instance = new Lazy<RailGeography>(() => new RailGeography());
    internal static RailGeography Default { get { return instance.Value; } }
    private sealed class Station { internal PointF Point; internal int[] Anchors; }
    private sealed class Track {
        internal int A, B, Length, Line;
        internal PointF[] Geometry;
        internal RectangleF Bounds;
    }
    private static readonly PointF[][] NoTrace = new PointF[0][];
    private readonly Dictionary<string,Station> stations = new Dictionary<string,Station>(StringComparer.Ordinal);
    private readonly Dictionary<int,List<int>> cells = new Dictionary<int,List<int>>();
    private readonly Dictionary<string,PointF[][]> traces = new Dictionary<string,PointF[][]>(StringComparer.Ordinal);
    private readonly Dictionary<Tuple<int,int>,PointF[][]> yardLinks = new Dictionary<Tuple<int,int>,PointF[][]>();
    private readonly Dictionary<PointF[],string> yardSeams=new Dictionary<PointF[],string>();
    private readonly string[] lines;
    private readonly HashSet<string> knownLines;
    private readonly PointF[] points;
    private readonly Track[] tracks;
    private readonly List<int>[] adjacent;
    private readonly int[] components;

    private static PointF ReadPoint(BinaryReader r) { return new PointF((float)(r.ReadInt32()/1e6), (float)(r.ReadInt32()/1e6)); }
    private static string ReadName(BinaryReader r) { return Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32())); }
    private static string LineKey(string line)
    {
        return (line ?? "").Replace("高速铁路","高速").Replace("高速线","高速").Replace("高铁","高速")
            .Replace("客运专线","客专").Replace("上行","").Replace("下行","").Replace("铁路","")
            .Replace("（","").Replace("）","").Replace("(", "").Replace(")","").Trim().TrimEnd('线');
    }

    // Mileage tables distinguish sections such as 京哈高速线沈哈段, while
    // mapped ways may carry only the parent line name 京哈高速线.
    internal string MappedParentLine(string line)
    {
        if (String.IsNullOrEmpty(line) || !line.EndsWith("段",StringComparison.Ordinal) ||
            knownLines.Contains(LineKey(line))) return null;
        int split = line.LastIndexOf('线');
        if (split <= 0 || split >= line.Length-2) return null;
        string parent = LineKey(line.Substring(0,split+1));
        return knownLines.Contains(parent) ? parent : null;
    }
    private static int Cell(int x, int y) { return x*512+y; }
    private int Root(int n)
    {
        while (components[n] != n) { components[n] = components[components[n]]; n = components[n]; }
        return n;
    }
    private RailGeography()
    {
        using (var stream = typeof(RailGeography).Assembly.GetManifestResourceStream("rail-geography.bin.gz"))
        {
            if (stream == null) throw new InvalidDataException("程序缺少铁路地理底图。");
            using (var r = new BinaryReader(new GZipStream(stream,CompressionMode.Decompress)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "RGL1") throw new InvalidDataException("铁路地理底图格式有误。");
                lines = new string[r.ReadInt32()]; int np=r.ReadInt32(), nt=r.ReadInt32(); points=new PointF[np+3]; tracks=new Track[nt+3];
                int stationCount = r.ReadInt32();
                for (int i=0;i<lines.Length;i++) lines[i]=LineKey(ReadName(r));
                knownLines=new HashSet<string>(lines,StringComparer.Ordinal);
                adjacent=new List<int>[points.Length];
                components=new int[points.Length];
                for(int i=0;i<np;i++) {points[i]=ReadPoint(r);components[i]=i;}
                for(int i=0;i<nt;i++)
                {
                    var t=new Track { A=r.ReadInt32(),B=r.ReadInt32(),Line=r.ReadInt32(),Length=r.ReadInt32() };
                    int count=r.ReadInt32();
                    var p=new PointF[count+2]; p[0]=points[t.A];p[p.Length-1]=points[t.B];
                    float x=p[0].X,y=p[0].Y,xx=x,yy=y;
                    for(int j=1;j<p.Length;j++)
                    {
                        if(j<=count)p[j]=ReadPoint(r);
                        x=Math.Min(x,p[j].X);y=Math.Min(y,p[j].Y);xx=Math.Max(xx,p[j].X);yy=Math.Max(yy,p[j].Y);
                    }
                    t.Bounds=RectangleF.FromLTRB(x-.00001f,y-.00001f,xx+.00001f,yy+.00001f);
                    t.Geometry=p; tracks[i]=t;
                    if(adjacent[t.A]==null)adjacent[t.A]=new List<int>(3);
                    if(adjacent[t.B]==null)adjacent[t.B]=new List<int>(3);
                    adjacent[t.A].Add(i);adjacent[t.B].Add(i);
                    components[Root(t.A)]=Root(t.B);
                    for(int cx=(int)x;cx<=(int)xx;cx++)
                    for(int cy=(int)y;cy<=(int)yy;cy++)
                    {
                        int key=Cell(cx,cy); List<int> group;
                        if(!cells.TryGetValue(key,out group))cells[key]=group=new List<int>();
                        group.Add(i);
                    }
                }
                for(int i=0;i<np;i++) components[i]=Root(i);
                for(int i=0;i<stationCount;i++)
                {
                    string name=ReadName(r);
                    var s=new Station { Point=ReadPoint(r), Anchors=new int[r.ReadInt32()] };
                    for(int j=0;j<s.Anchors.Length;j++)s.Anchors[j]=r.ReadInt32();
                    stations.Add(name,s);
                }
            }
            // Add missing platform anchors. Each split stays on the same
            // surveyed track. Never bridge the separate yards by proximity.
            {
                int n=points.Length-3, j=tracks.Length-3;
                AnchorPlatforms("城阳","青荣城际",35,2,ref n,ref j); // OSM 43261931, 583965631
                AnchorPlatforms("青岛北","胶济",210,1,ref n,ref j); // OSM 1348960756
                if(n<points.Length)
                {
                    Array.Resize(ref points,n); Array.Resize(ref adjacent,n);
                    Array.Resize(ref components,n); Array.Resize(ref tracks,j);
                }
            }
            // A station label can be shared by independent yards. Index a
            // surveyed turnout only if this map still has BOTH named ways
            // incident at that vertex. Never replace the passenger pin.
            // Shared main-line / 邢贡 vertices at switches 20 and 9.
            // Anchor both directions to the same continuous map alignment.
            RegisterJunction("贡家台","石德线","邢贡联络线","石德","邢贡联络",115.5569324f,37.7709988f);
            RegisterJunction("邢家村","京九线","邢贡联络线","京九","邢贡联络",115.6195097f,37.8029612f);
            RegisterJunction("梁家渡","沪昆线","向东D2线","沪昆","向东D2",116.005367f,28.404144f);
        RegisterJunction("田王","西康线","田灞联络线","西康","田灞联络",109.1039717f,34.302234f);
            RegisterJunction("阜阳北","京九线","阜阳西联络线","京九","阜阳西北联络",115.8617471f,32.9804882f);
            // The 苏家 map label is on the branch, almost 1 km from the
            // turnout. Through trains on 侯西 must stay on the main track.
            Station sujia;
            if(stations.TryGetValue("苏家",out sujia))stations["苏家所"]=sujia;
            RegisterJunction("苏家所","侯阎线","关惠联络线","侯西","关惠联络",109.357458f,34.748718f);
            RegisterJunction("关山","包西线","关惠联络线","包西","关惠联络",109.369080f,34.702950f);
            if(stations.TryGetValue("苏家所|侯阎线|关惠联络线",out sujia))stations["苏家所"]=sujia;
            Station spring;
            if(stations.TryGetValue("春申南所|沪春线|金山线",out spring))
                stations["春申南所|沪苏湖高速线|金山线"]=spring;
            // 七宝's station node is over the high-speed yard. The through
            // 沪昆 tracks (OSM 1098430480/1098430484) are indexed at the
            // adjacent southern throat. Keep 七宝线路所 independent.
            Station qibao,south;
            if(stations.TryGetValue("七宝",out qibao) && stations.TryGetValue("七宝南线路所",out south))
            {
                var through=south.Anchors.Where(a=>Distance(qibao.Point,points[a])<=YardRadius &&
                    adjacent[a].Any(i=>lines[tracks[i].Line]=="沪昆")).ToArray();
                if(through.Length>0)stations["七宝"]=new Station{Point=qibao.Point,Anchors=through};
            }
        }
    }

    private void RegisterJunction(string name,string lineA,string lineB,string wayA,string wayB,float lon,float lat)
    {
        Station site;
        var target=new PointF(lon,lat);
        if(!stations.TryGetValue(name,out site) || Distance(site.Point,target)>5000)return;
        List<int> near;
        if(!cells.TryGetValue(Cell((int)lon,(int)lat),out near))return;
        int match=-1;
        double best=12;
        foreach(int index in near)
        {
            var t=tracks[index];
            if(lines[t.Line]!=wayA)continue;
            for(int i=0;i<2;i++)
            {
                int n=i==0?t.A:t.B;
                var p=points[n];
                if(Math.Abs(p.X-lon)>.0002f || Math.Abs(p.Y-lat)>.0002f)continue;
                double d=Distance(p,target);
                if(d<best && adjacent[n].Any(k=>lines[tracks[k].Line]==wayB)){best=d;match=n;}
            }
        }
        if(match>=0)stations[name+"|"+lineA+"|"+lineB]=new Station{Point=points[match],Anchors=new[]{match}};
    }

    // Some settlement names cover multiple yards. Preserve the passenger
    // station for stops, and pin a change of line to its shared track vertex.
    internal const string LehuaJunction="乐化|昌九城际线|昌北联络线";
    internal string[] RouteAnchors(ReachabilityLeg leg)
    {
        string[] places=RouteStations(leg.Via,leg.Km);
        for(int i=1;i<leg.Lines.Length;i++)
        {
            string a=leg.Lines[i-1], b=leg.Lines[i];
            // 哈佳 / 哈牡 run beside the rebuilt 滨江 stub yard. The mileage
            // point is still valid for a stop or reversal at the yard itself.
            if(a==b && (a=="哈环线" || a=="滨北线") && leg.Via[i]=="滨江" &&
                !leg.IsReversal(i) && InSection(leg.Via[i-1],leg.Via[i+1],"哈尔滨","太平桥"))
                places[i]=null;
            // The mileage list serializes two stations on separate running
            // tracks. From 十堰 towards 安康 keep 白河东, in reverse 白河县.
            // A booked endpoint on the other track wins over the default
            // direction. Do not send it through the parallel station first.
            if(a=="襄渝线" && a==b && !leg.IsReversal(i) &&
               ((leg.Via[i]=="白河县" &&
                 ((leg.Via[i-1]=="白河东" && leg.Via[i+1]=="冷水") ||
                  (i+1==leg.Lines.Length && leg.Via[i+1]=="白河东" && leg.Via[i-1]=="冷水"))) ||
                (leg.Via[i]=="白河东" &&
                 ((leg.Via[i-1]=="白河县" && leg.Via[i+1]=="胡家营") ||
                  (i+1==leg.Lines.Length && leg.Via[i+1]=="白河县" && leg.Via[i-1]=="胡家营")))))
                places[i]=null;
            // Some mileage points have distant namesakes. The mapped
            // 楼子下线路所 lies on 赣韶线, away from the 京九 through tracks.
            if (a==b && ((a=="金城线" && leg.Via[i]=="清水河") ||
                         (a=="辽溪线" && leg.Via[i]=="高家堡") ||
                         (a=="滨北线" && leg.Via[i]=="新泉") ||
                         (a=="京九线" && SiteKey(leg.Via[i])=="楼子下所")))
                places[i]=null;
            // OSM relation 16662342 has two separate entrances. The
            // settlement sequence lists both even for a train using one.
            if(a==b && a=="南珠高速线南玉段")
            {
                if(leg.Via[i]=="新塘村所" && InSection(leg.Via[i-1],leg.Via[i+1],"杨屋所","那额所")
                    && leg.Via[i-1]!=leg.Via[i+1])places[i]=null;
                if(leg.Via[i]=="那额所")
                {
                    int step=leg.Via[i-1]=="新塘村所" ? -1 : leg.Via[i+1]=="新塘村所" ? 1 : 0;
                    int outer=i+2*step;
                    if(step!=0 && leg.Via[i-step]=="五合" &&
                       !(outer>=0 && outer<leg.Via.Length && leg.Via[outer]=="杨屋所" &&
                         leg.Lines[Math.Min(i+step,outer)]==a))places[i]=null;
                }
            }
            if(a==b)continue;
            // The 京九 / old 赣龙 interchange towards 赣州 is physically at
            // 赣州东. Keep the 赣县 anchors for 赣瑞龙 and the northern arm.
            if(leg.Via[i]=="赣县" &&
               ((a=="京九线" && b=="赣龙线" && leg.Via[i-1]=="赣州东" && leg.Via[i+1]=="于都") ||
                (b=="京九线" && a=="赣龙线" && leg.Via[i+1]=="赣州东" && leg.Via[i-1]=="于都")) &&
                stations.ContainsKey("赣州东|京九线|赣龙线"))
            {
                places[i]="赣州东|京九线|赣龙线";
                continue;
            }
            string site=leg.Via[i]+"|";
            string key=site+a+"|"+b;
            if(!stations.ContainsKey(key))key=site+b+"|"+a;
            // Switch 105 serves the southern approach. From the north,
            // keep the station anchor for reversal instead of running past it.
            if(key=="贲红|集二线|集通线" && (a=="集二线" ? leg.Via[i-1] : leg.Via[i+1])=="芦家村")continue;
            if(stations.ContainsKey(key))places[i]=key;
        }
        // 冷水 and 下冷水 are on the separate running tracks. Use the
        // matching through track only after selecting the 白河 approach.
        for(int i=1;i<leg.Lines.Length;i++)
        {
            if(leg.Via[i]!="冷水" || leg.IsReversal(i) || leg.Anchors.Contains("冷水") ||
                !stations.ContainsKey("下冷水"))continue;
            int d=leg.Via[i-1]=="蜀河"?1:leg.Via[i+1]=="蜀河"?-1:0;
            int at=i+2*d;
            if(d!=0 && at>=0 && at<places.Length && places[at]=="白河东" &&
                leg.Via[i+d]=="白河县" && places[i+d]==null &&
                leg.Lines.Skip(Math.Min(i-d,at)).Take(3).All(x=>x=="襄渝线"))
                places[i]="下冷水";
        }
        return places;
    }

    // The common Shanghai Songjiang label is over the high-speed yard.
    // Choose the closest drawn platform track. This neither joins the
    // yards nor changes the anchors used for routing.
    internal PointF DisplayStation(string name,PointF center,IEnumerable<PointF[]> drawn)
    {
        Station station;
        if(name!="上海松江" || !stations.TryGetValue(name,out station))return center;
        var anchors=new HashSet<PointF>(station.Anchors.Select(a=>points[a]));
        var pin=center;
        double best=YardRadius;
        foreach(var shape in drawn)
        {
            if(shape.Length<2)continue;
            for(int i=0;i<2;i++)
            {
                var p=i==0?shape[0]:shape[shape.Length-1];
                if(!anchors.Contains(p))continue;
                double d=Distance(center,p);
                if(d<best){best=d;pin=p;}
            }
        }
        return pin;
    }

    internal bool TryStation(string name, out PointF lonLat)
    {
        Station station;
        if(name != null && stations.TryGetValue(name,out station)) {lonLat=station.Point;return true;}
        lonLat=PointF.Empty;return false;
    }

    // A mileage junction and a passenger station in another province can have
    // the same short name. Check candidate locations against the whole leg.
    internal string[] RouteStations(string[] via,int km)
    {
        var result=new string[via.Length];
        int last=via.Length-1;
        if(last<1)return result;
        string a=SiteKey(via[0]),b=SiteKey(via[last]);
        Station origin=a==null?null:stations[a],destination=b==null?null:stations[b];
        if(km>0 && origin!=null && destination!=null && Distance(origin.Point,destination.Point)>RouteLimit(km))
            return result;
        result[0]=a;
        result[last]=b;
        for(int i=1;i<last;i++)
        {
            string key=SiteKey(via[i]);
            if(key==null)continue;
            var point=stations[key].Point;
            if(km<=0 || (origin==null?0:Distance(origin.Point,point))+
                (destination==null?0:Distance(point,destination.Point))<=RouteLimit(km))result[i]=key;
        }
        return result;
    }

    private string SiteKey(string name)
    {
        if(String.IsNullOrEmpty(name))return null;
        if(name=="新泉（高新线）" && stations.ContainsKey("新泉"))return "新泉";
        // A bare station must never acquire a second site by appending 线路所.
        // The builder provides @ overrides for verified mileage-only namesakes.
        if(!StationCatalog.ContainsName(name) && stations.ContainsKey("@"+name))return "@"+name;
        if(stations.ContainsKey(name))return name;
        if(!name.EndsWith("所",StringComparison.Ordinal) || StationCatalog.ContainsName(name))return null;
        string other=name.EndsWith("线路所",StringComparison.Ordinal) ?
            name.Substring(0,name.Length-3)+"所" : StationCatalog.GraphLabel(name);
        return stations.ContainsKey(other)?other:null;
    }

    // Allow differences between settlement mileage and the mapped track
    // centreline, including platform approaches at either end.
    private static double RouteLimit(int km) { return (km*1.35+6)*1000; }

    internal static bool FitsRouteMileage(PointF[][] pieces,int km)
    {
        if(km<=0)return true;
        double limit=RouteLimit(km), length=0;
        foreach(var piece in pieces)
            for(int i=1;i<piece.Length;i++)
            {
                length+=Distance(piece[i-1],piece[i]);
                if(length>limit)return false;
            }
        return true;
    }

    internal string ConnectionProblem(string from,string to)
    {
        string start=SiteKey(from),end=SiteKey(to);
        if(start==null || end==null)
            return "底图缺少"+String.Join("、",new[]{from,to}.Where(n=>SiteKey(n)==null))+"的站点坐标。";
        Station a=stations[start],b=stations[end];
        if (a.Anchors.Length==0 || b.Anchors.Length==0)
            return "底图中"+String.Join("、",new[]{from,to}.Where(n=>stations[SiteKey(n)].Anchors.Length==0))+"的站点尚未接入轨道。";
        if (!a.Anchors.Select(n=>components[n]).Intersect(b.Anchors.Select(n=>components[n])).Any())
            return "底图中两端站场的轨道尚未相连。";
        return "";
    }
    internal IEnumerable<PointF[]> Background(RectangleF bounds) { return Background(bounds,0); }
    internal IEnumerable<PointF[]> Background(RectangleF bounds, float resolutionDegrees)
    {
        float step=Math.Max(0,resolutionDegrees);
        var seen=new HashSet<int>();
        var coarse=new HashSet<long>();
        for(int x=Math.Max(60,(int)bounds.Left);x<=Math.Min(150,(int)bounds.Right);x++)
        for(int y=Math.Max(0,(int)bounds.Top);y<=Math.Min(60,(int)bounds.Bottom);y++)
        {
            List<int> indices;
            if(!cells.TryGetValue(Cell(x,y),out indices))continue;
            foreach(int i in indices)
            {
                if(!seen.Add(i))continue;
                var t=tracks[i]; if(!bounds.IntersectsWith(t.Bounds)) continue;
                if(step<=.0003f) {yield return t.Geometry;continue;}
                var result=new List<PointF>();
                int previous=-1;
                foreach(PointF p in t.Geometry)
                {
                    int qx=(int)((p.X-60)/step),qy=(int)(p.Y/step);
                    int bin=unchecked(qx*100003+qy);
                    if(bin==previous) continue;
                    if(previous>=0 && step>.003f)
                    {
                        long key=((long)Math.Min(previous,bin)<<32) | (uint)Math.Max(previous,bin);
                        if(!coarse.Add(key))
                        {
                            if(result.Count>1)yield return result.ToArray();
                            result.Clear();
                        }
                    }
                    result.Add(p);previous=bin;
                }
                if(result.Count>1)yield return result.ToArray();
            }
        }
    }
    private static double Distance(PointF a,PointF b)
    {
        double dy=(a.Y-b.Y)*111195, dx=(a.X-b.X)*111195*Math.Cos((a.Y+b.Y)*Math.PI/360);
        return Math.Sqrt(dx*dx+dy*dy);
    }

    internal PointF[][] Trace(string from,string to,string line)
    { return TraceCore(from,to,line,false); }

    internal PointF[][] TraceSelectedLine(string from,string to,string line)
    { return TraceCore(from,to,line,true); }

    // Displaying a shared track is not proof that two different settlement
    // routes are identical. Keep an exact-only query for comparing them.
    internal PointF[][] TraceIdentifiedLine(string from,string to,string line)
    { return TraceCore(from,to,line,true,false); }

    // The trace cache orders a pair by name rather than by train direction.
    // A multi-line run can therefore have its real endpoint in the middle
    // of the array. Look for an unmatched rail end on this station's anchors.
    private int YardEnd(Station site,List<PointF[]> run,int first,int end)
    {
        if(first>=end)return -1;
        var a=run[first][0];
        var b=run[end-1][run[end-1].Length-1];
        foreach(int n in site.Anchors)
            if((points[n]==a || points[n]==b) && Distance(site.Point,points[n])<=YardRadius)return n;
        var ends=new HashSet<PointF>();
        Action<PointF> toggle=p=>{if(!ends.Add(p))ends.Remove(p);};
        toggle(a);toggle(b);
        for(int i=first+1;i<end;i++)
        {
            PointF x=run[i-1][run[i-1].Length-1],y=run[i][0];
            if(x!=y){toggle(x);toggle(y);}
        }
        foreach(int n in site.Anchors)
            if(ends.Contains(points[n]) && Distance(site.Point,points[n])<=YardRadius)return n;
        return -1;
    }

    internal string[] ApproximateYards(IEnumerable<PointF[]> shapes)
    {
        lock(yardLinks)
            return shapes.Where(yardSeams.ContainsKey).Select(s=>yardSeams[s]).Distinct().ToArray();
    }

    // Both ends must already be anchors of the same station. This tolerance
    // is only for display and never creates an edge in the routing graph.
    private void AnchorPlatforms(string name,string line,int width,int count,ref int n,ref int j)
    {
        Station site;
        List<int> yard;
        if(!stations.TryGetValue(name,out site) || !cells.TryGetValue(Cell((int)site.Point.X,(int)site.Point.Y),out yard) ||
            site.Anchors.Any(k=>adjacent[k].Any(i=>lines[tracks[i].Line]==line)))return;
        foreach(int i in yard.ToArray())
        {
            if(count==0 || n>=points.Length)return;
            var t=tracks[i]; var path=t.Geometry;
            if(lines[t.Line]!=line || Distance(points[t.A],site.Point)>YardRadius ||
                Distance(points[t.B],site.Point)>YardRadius)continue;
            for(int k=1;k<path.Length;k++)
            {
                var a=path[k-1];var b=path[k];
                if((a.Y-site.Point.Y)*(b.Y-site.Point.Y)>=0)continue;
                float ratio=(site.Point.Y-a.Y)/(b.Y-a.Y);
                var p=new PointF(a.X+ratio*(b.X-a.X),site.Point.Y);
                if(Distance(p,site.Point)>width)continue;
                var left=path.Take(k).Concat(new[]{p}).ToArray();
                var right=new[]{p}.Concat(path.Skip(k)).ToArray();
                double length=0, prefix=0;
                for(int u=1;u<path.Length;u++)
                {
                    length+=Distance(path[u-1],path[u]);
                    if(u==k)prefix=length-Distance(p,b);
                }
                int first=(int)Math.Round(t.Length*prefix/length);
                if(first<=0 || first>=t.Length)continue;
                points[n]=p; components[n]=components[t.A]; adjacent[n]=new List<int>{i,j};
                adjacent[t.B].Remove(i); adjacent[t.B].Add(j);
                tracks[j]=new Track{A=n,B=t.B,Line=t.Line,Length=t.Length-first,
                    Geometry=right,Bounds=t.Bounds};
                t.B=n; t.Geometry=left; t.Length=first;
                site.Anchors=site.Anchors.Concat(new[]{n++}).ToArray();
                yard.Add(j++);count--;break;
            }
        }
    }

    private const int YardRadius=650;
    internal PointF[][] YardLink(string name,List<PointF[]> incoming,int start,int end,List<PointF[]> outgoing,int next)
    {
        Station site;
        if(name==null || !stations.TryGetValue(name,out site))return NoTrace;
        int a=YardEnd(site,incoming,start,end),b=YardEnd(site,outgoing,next,outgoing.Count);
        if(a<0 || b<0 || a==b)return NoTrace;
        double gap=Distance(points[a],points[b]);
        if(gap==0 || gap>YardRadius)return NoTrace;
        var key=Tuple.Create(Math.Min(a,b),Math.Max(a,b));
        PointF[][] path;
        lock(yardLinks)if(yardLinks.TryGetValue(key,out path))return path;
        // Prefer a short path on actual yard tracks. When the mapped switch
        // is missing or would require drawing a long detour, use a short seam
        // between the two known platform points for display only.
        path=Find(new Station{Point=points[key.Item1],Anchors=new[]{key.Item1}},
                  new Station{Point=points[key.Item2],Anchors=new[]{key.Item2}},"",false);
        double length=0;
        foreach(var p in path)for(int j=1;j<p.Length;j++)length+=Distance(p[j-1],p[j]);
        lock(yardLinks)
        {
            PointF[][] prior;
            if(yardLinks.TryGetValue(key,out prior))return prior;
            if(path.Length==0 || length>2*gap+50)
            {
                path=new[]{new[]{points[key.Item1],points[key.Item2]}};
                yardSeams.Add(path[0],MileageName(name));
            }
            yardLinks[key]=path;
        }
        return path;
    }

    // A missing yard link can mean either coincident ends or two distant
    // yards. Only prefer a tentative route when a short join is possible.
    internal bool CanMeetInYard(string name,List<PointF[]> incoming,List<PointF[]> outgoing)
    {
        Station site;
        if(name==null || !stations.TryGetValue(name,out site))return false;
        int a=YardEnd(site,incoming,0,incoming.Count), b=YardEnd(site,outgoing,0,outgoing.Count);
        return a>=0 && b>=0 && (a==b || Distance(points[a],points[b])<=YardRadius);
    }

    // Display fallback only. A break in an approach must not erase the working
    // part on either side or turn an inferred connection into routing evidence.
    internal PointF[][] TraceToGap(string from,string to,string line,int km)
    {
        Station a,b;
        if(from==null || to==null || from==to)return NoTrace;
        if(String.CompareOrdinal(from,to)>0){string tmp=from;from=to;to=tmp;}
        if(!stations.TryGetValue(from,out a) || !stations.TryGetValue(to,out b) ||
            (a.Anchors.Length==0 && b.Anchors.Length==0))return NoTrace;
        int local=AdjacentMileage(from,to,line);
        if(local>0 && (km<=0 || local<km))km=local;
        string key="gap\t"+from+"\t"+to+"\t"+line+"\t"+km;
        PointF[][] path;
        lock(traces)if(traces.TryGetValue(key,out path))return path;
        string preferred=MappedAlias(from,to,line) ?? MappedParentLine(line) ?? LineKey(line);
        // Only identify the surviving ring-line approach. The through
        // alignment via 福利区 is a different line, not a manual substitute.
        bool xigu=line=="西固城线" && InSection(MileageName(from),MileageName(to),"陈官营","西固城");
        if(xigu)preferred="兰枢环行";
        if(preferred.Length==0 || !knownLines.Contains(preferred))return NoTrace;
        double direct=Distance(a.Point,b.Point);
        double limit=Math.Min(direct*1.75+2000,km>0?RouteLimit(km):Double.MaxValue);
        if(direct>limit || direct<150)return NoTrace;
        var excluded=OppositeAlignment(line);
        string blocked=OtherAlignment(from,to,line);
        var left=Approach(a,b,preferred,direct,limit,excluded,blocked);
        var right=Approach(b,a,preferred,direct,limit,excluded,blocked);
        var pieces=new List<PointF[]>();
        if(xigu || (!FinishInYard(left,b,preferred,limit,pieces) && !FinishInYard(right,a,preferred,limit,pieces)))
        {
            // Never stretch a line across an inter-station hole. Both pieces
            // must make forward progress and fit the same distance budget.
            if(left!=null && right!=null &&
               (left.Length+right.Length+Distance(points[left.Node],points[right.Node])>limit ||
                Distance(points[left.Node],b.Point)+Distance(points[right.Node],a.Point)<direct-350))
            {
                if(left.Matched>=right.Matched)right=null;else left=null;
            }
            if(left!=null)pieces.AddRange(VisitPath(left));
            if(right!=null)pieces.AddRange(VisitPath(right));
        }
        path=pieces.ToArray();
        if(path.Length==0 && (a.Anchors.Length==0)!=(b.Anchors.Length==0) && excluded==null)
            path=a.Anchors.Length==0 ? TraceSingleApproach(b,a,preferred,km) : TraceSingleApproach(a,b,preferred,km);
        lock(traces)
        {
            if(traces.Count>=10000)traces.Clear();
            traces[key]=path;
        }
        return path;
    }

    // Search only the requested line outside the yard. A short approach on
    // a shared station track is allowed before joining it, never instead of it.
    private Visit Approach(Station start,Station goal,string preferred,double direct,double limit,HashSet<int> excluded,string blocked)
    {
        var queue=new SortedSet<Visit>();
        var seen=new HashSet<int>();
        int serial=0;
        foreach(int n in start.Anchors)
            if(adjacent[n]!=null && (excluded==null || !excluded.Contains(n)))
                queue.Add(new Visit{Node=n,Track=-1,Score=Distance(points[n],start.Point),Serial=serial++});
        Visit best=null;
        double score=Double.MaxValue;
        while(queue.Count>0 && seen.Count<6000)
        {
            var v=queue.Min;queue.Remove(v);
            if(!seen.Add(v.Node))continue;
            bool terminal=true;
            foreach(int index in adjacent[v.Node])
            {
                if(index==v.Track)continue;
                var t=tracks[index];
                int n=t.A==v.Node?t.B:t.A;
                if(lines[t.Line]==blocked || (excluded!=null && excluded.Contains(n)))continue;
                bool match=lines[t.Line]==preferred;
                double length=v.Length+t.Length;
                if(match)terminal=false;
                else if(v.Matched>0 || length>1250)continue;
                if(seen.Contains(n) || length+Distance(points[n],goal.Point)>limit)continue;
                queue.Add(new Visit {Node=n,Track=index,Serial=serial++,Previous=v,Length=length,
                    Matched=v.Matched+(match?t.Length:0),Score=v.Score+t.Length*(match?1:lines[t.Line].Length==0?1.2:3)});
            }
            if(!terminal || v.Matched<Math.Max(150,v.Length*.5))continue;
            double distance=Distance(points[v.Node],goal.Point);
            if(direct-distance<Math.Min(400,direct*.15))continue;
            double value=distance+v.Score*.15;
            if(value<score){best=v;score=value;}
        }
        return best;
    }

    private IEnumerable<PointF[]> VisitPath(Visit end)
    {
        var result=new List<PointF[]>();
        for(var v=end;v.Previous!=null;v=v.Previous)
        {
            var t=tracks[v.Track];
            result.Add(t.A==v.Previous.Node?t.Geometry:t.Geometry.Reverse().ToArray());
        }
        result.Reverse();
        return result;
    }

    // The station marker can be offset from a platform. Prefer the actual
    // unnamed platform tracks and minimise the uncharted part of the join.
    private bool FinishInYard(Visit tip,Station site,string preferred,double limit,List<PointF[]> pieces)
    {
        if(tip==null || site.Anchors.Length==0 || Distance(points[tip.Node],site.Point)>1150)return false;
        var queue=new SortedSet<Visit>();
        var seen=new HashSet<int>();
        int serial=0;
        foreach(int n in site.Anchors)
            if(adjacent[n]!=null && Distance(points[n],site.Point)<=500)
                queue.Add(new Visit{Node=n,Track=-1,Score=Distance(points[n],site.Point),Serial=serial++});
        Visit nearest=null;
        double gap=Double.MaxValue;
        while(queue.Count>0 && seen.Count<500)
        {
            var v=queue.Min;queue.Remove(v);
            if(!seen.Add(v.Node))continue;
            double d=Distance(points[tip.Node],points[v.Node]);
            if(d<gap && tip.Length+v.Length+d<=limit){gap=d;nearest=v;}
            foreach(int i in adjacent[v.Node])
            {
                var t=tracks[i];int n=t.A==v.Node?t.B:t.A;
                if(seen.Contains(n) || (lines[t.Line]!="" && lines[t.Line]!=preferred) ||
                   v.Length+t.Length>1200 || Distance(points[n],site.Point)>1200)continue;
                queue.Add(new Visit{Node=n,Track=i,Previous=v,Serial=serial++,Length=v.Length+t.Length,Score=v.Score+t.Length});
            }
        }
        if(nearest==null || gap>1500)return false;
        // A longer platform offset is plausible only at an actual cut in
        // the mapped line, never between nearby, continuing parallel lines.
        if(gap>350 && (adjacent[tip.Node].Count!=1 || tip.Matched<3*gap ||
            components[tip.Node]==components[nearest.Node] ||
            Distance(points[tip.Previous.Node],site.Point)<=Distance(points[tip.Node],site.Point)))return false;
        pieces.AddRange(VisitPath(tip));
        if(gap>0)pieces.Add(new[]{points[tip.Node],points[nearest.Node]});
        pieces.AddRange(VisitPath(nearest));
        return true;
    }

    private PointF[][] TraceSingleApproach(Station start,Station goal,string preferred,int km)
    {
        double direct=Distance(start.Point,goal.Point);
        double limit=km>0?RouteLimit(km):direct*1.6+3000;
        PointF[][] best=null;
        double bestLength=0;
        PointF terminal=PointF.Empty;
        var departures=new HashSet<int>();
        foreach(int anchor in start.Anchors.Where(n=>adjacent[n]!=null))
        foreach(int first in adjacent[anchor])
        {
            if(lines[tracks[first].Line]!=preferred)continue;
            int current=anchor, edge=first;
            double length=0;
            var chain=new List<PointF[]>();
            var visited=new HashSet<int> {anchor};
            while(edge>=0)
            {
                var track=tracks[edge];
                int next=track.A==current?track.B:track.A;
                length+=track.Length;
                if(length>limit || !visited.Add(next))break;
                chain.Add(track.A==current?track.Geometry:track.Geometry.Reverse().ToArray());
                current=next;
                int continuation=-1;
                foreach(int i in adjacent[current])
                    if(i!=edge && lines[tracks[i].Line]==preferred)
                    {
                        if(continuation>=0){continuation=-1;break;}
                        continuation=i;
                    }
                edge=continuation;
            }
            if(edge>=0 || chain.Count==0)continue;
            double remaining=Distance(points[current],goal.Point);
            if(direct-remaining<Math.Max(1000,direct*.08) || length+remaining>limit)continue;
            // Separate forward exits are ambiguous. Parallel running tracks
            // can end side by side at the cut in the source coverage.
            if(!departures.Add(anchor) || (best!=null && Distance(terminal,points[current])>350))return NoTrace;
            if(length>bestLength){best=chain.ToArray();bestLength=length;terminal=points[current];}
        }
        return best??NoTrace;
    }

    private static bool InSection(string from,string to,params string[] stops)
    {
        return Array.IndexOf(stops,from)>=0 && Array.IndexOf(stops,to)>=0;
    }

    // Some settlement lines use a different physical track name. In
    // particular, only the terminal 40 km of 达成线 share the 襄渝 alignment.
    private static string MileageName(string site)
    {
        int split=site.IndexOf('|');
        return (split<0?site:site.Substring(0,split)).TrimStart('@');
    }

    private static string MappedAlias(string from,string to,string line)
    {
        from=MileageName(from);
        to=MileageName(to);
        if(line=="石家庄西北联络线" && InSection(from,to,"柳辛庄","石家庄北"))return "石家庄西北环";
        switch(line)
        {
            // The settlement boundary and the mapped track-name change need
            // not be the same point. Keep these shared names local to the link.
            case "兰新线":
                if(InSection(from,to,"兰州","兰州西"))return "陇海";
                break;
            case "沪昆线":
                // In the Guiyang mileage sequence, these junctions are on
                // the passenger bypass. Keep the alias inside this segment.
                if(InSection(from,to,"上郭关所","秦祺村所","新寨所","贵阳"))return "贵阳客车外绕";
                break;
            case "襄渝渭井联络线":return "襄遂I联络";
            case "襄樊东线":return "襄阳汉丹客车联络";
            case "永亭线":return "永全";
            case "合宁联络线":return "合宁绕行";
            case "井西联络线":return "成渝高速井西联络";
            case "南疏线":return "南疏II";
            case "陶铜联络线":return "陶铜II联络";
            case "京西线":return "北京直通";
            case "抚江线":return "抚乐";
            case "南昌西环线":
                if(InSection(from,to,"乐化","向塘"))return "南昌枢纽西环";
                break;
            case "昆明南联络线":
                if(InSection(from,to,"昆明南","洛羊镇","昆明"))return "南昆客专";
                break;
            case "益永线":
                if(InSection(from,to,"益阳东","娄底"))return "益湛";
                break;
            case "阜阳西联络线":
                if(InSection(from,to,"颍泉","阜阳北"))return "阜阳西北联络";
                break;
            case "水蚌外绕线":
                if(InSection(from,to,"刘府","蚌埠东"))return "水蚌";
                break;
            case "水张线":
                if(InSection(from,to,"淮南","水家湖"))return "淮南";
                break;
            case "淮南线":
                if(InSection(from,to,"水家湖","炉桥","刘府"))return "水蚌";
                if(InSection(from,to,"合肥","三十里铺"))return "合肥新客";
                break;
            case "宁西线西合段":
                if(InSection(from,to,"长安集","桃花镇所"))return "合武绕行";
                break;
            case "合九线":
                if(InSection(from,to,"桃花店","合肥"))return "淮南绕行";
                break;
            case "宁蓉线":return "沪蓉";
            case "沪宁高速线":return "沪宁城际";
            case "合蚌高速线":return "合蚌客专";
            case "太新线":return "太焦";
            case "广九线":return "广深";
            case "宁启线(北京)":
            case "宁启线(南京)":return "宁启";
            case "宁铜线":
                if(InSection(from,to,"钟鸣所","钟鸣"))return "庐铜";
                if(InSection(from,to,"芜湖","钟鸣所","钟鸣","狮子山"))return "芜铜";
                return "宁芜";
            case "天涯联络线":
                if(InSection(from,to,"天涯","天涯所"))return "海南西环高速";
                break;
            case "焦柳线焦怀段":
                if(InSection(from,to,"宝丰所","宝丰"))return "孟宝";
                break;
            case "宁安城际线":return "宁安客专";
            // Secondary names from the OSM track labels. These only select
            // a strict track search, never a link between disconnected ways.
            case "京张高速线":return "京包客专";
            case "南乌线":return "汤林";
            case "喀和线":return "南疆";
            case "川藏线拉林段":return "拉林";
            case "抚顺线":
                if(InSection(from,to,"沈阳","浑河所"))return "沈大";
                if(InSection(from,to,"浑河所","榆树台"))return "浑榆";
                return "苏抚";
            case "夏官营客联线":return "夏官营客车联络";
            case "济南线":
                if(InSection(from,to,"桥南","济南"))return "京沪";
                break;
            case "红滠线":
                if(InSection(from,to,"滠口","红安西"))return "麻武";
                break;
            case "石获线":return "石太";
            case "艮山门联络线":return "宁杭艮山门联络";
            case "杭州线":
                if(InSection(from,to,"笕桥","艮山门","杭州"))return "笕杭";
                break;
            case "笕桥线":
                if(InSection(from,to,"笕桥","临平南"))return "沪昆高速";
                break;
            case "樟福线":return "福州联络";
            case "福连线":
                if(InSection(from,to,"樟林","福州"))return "福州联络";
                if(InSection(from,to,"樟林","连江"))return "杭深";
                break;
            case "滠武线(滠口)":
            case "滠武线(丹水池)":return "滠武";
            case "武石城际线":return "武九客专";
            case "海南环岛高速线东段":return "海南东环高速";
            case "海南环岛高速线西段":return "海南西环高速";
            case "海南西环货线":return "西环货";
            case "牡佳线":
            case "牡图线":return "图佳";
            case "京九线":
                if(InSection(from,to,"常平","樟木头","塘厦所","平湖","平湖南","深圳东","深圳"))return "广深";
                break;
            case "伊阿线":
                if(InSection(from,to,"阿尔山北","阿尔山"))return "白阿";
                break;
            case "侯阎线":
                if(InSection(from,to,"张桥","苏家所","苏家","阎良"))return "侯西";
                if(InSection(from,to,"侯马北","侯马","新绛","稷山","河津","禹门口","韩城"))return "侯西";
                if(InSection(from,to,"韩城","芝阳","合阳北"))return "黄韩侯北芝";
                break;
            case "沈丹线":
                if(InSection(from,to,"沈阳","浑河所","苏家屯"))return "沈大";
                break;
            case "钦北线":
                // Only the shared final approach, not the parallel line west of 合浦.
                if(InSection(from,to,"合浦","北海"))return "邕北";
                break;
            case "杭甬线":
                if(InSection(from,to,"杭州南","绍兴","上虞","余姚","庄桥","宁波"))return "萧甬";
                break;
            case "长株城际线":
                if(InSection(from,to,"长沙西","麓谷","尖山","谷山","八方山","观沙岭","开福寺","长沙"))return "长沙西城际";
                break;
            case "富西线":
                if(InSection(from,to,"富裕","二道湾","青水山","团结","拉哈","光明","六合镇","八方","讷河","恒地营","老莱","伊拉哈","九三","弯道","鹤山","新高峰","新彦","嫩江"))return "富嫩";
                if(InSection(from,to,"嫩江","哈达阳","哈力图","小黑山","红彦","达拉滨","大杨树东","大杨树","春亭阁","乌鲁布铁","朝阳村","讷尔克气","白桦排","加南","加格达奇","松树林","翠峰","小扬气","古源","大扬气","劲松","新天","太阳沟","塔源","林海","新林","大乌苏","碧州","翠岗","塔尔根","塔河","绣峰","瓦拉干","盘古","聂河","阿木尔","图强","漠河","古莲"))return "嫩林";
                break;
            case "林东线":
                if(InSection(from,to,"林口","杨木","奎山","西麻山","麻山","青龙","兰岭","滴道","鸡西","鸡东","东海","永安乡","黑台","连珠山","密山西","密山"))return "林密";
                if(InSection(from,to,"密山","裴德","兴凯","杨岗","凯北","卫星","虎林","迎春","东方红"))return "密东";
                break;
            case "新石线":
                if(InSection(from,to,"新乡","延津","封丘","滑县南","长垣","文庄村","东明县","算王庄","菏泽","巨野","嘉祥","济宁","兖州"))return "新兖";
                if(InSection(from,to,"兖州","曲阜","泗水","平邑","费县","朱保","临沂","莒南","坪上","日照西","张郭","日照"))return "兖石";
                break;
            case "漯宝线":
                return (from=="漯河" && to=="孟庙") || (to=="漯河" && from=="孟庙") ? "京广" : "孟宝";
            case "成昆西环联络线":return "西环成昆联络";
            case "成雅线":return "川藏";
            case "成昆线成攀段":
                // Only the mileage-table alignment through these two sites.
                if(((from=="思濛" || from=="马村") && to=="吴场") ||
                   ((to=="思濛" || to=="马村") && from=="吴场") ||
                   (from=="马村" && to=="夹江") || (to=="马村" && from=="夹江"))return "成昆思乐外绕";
                break;
            case "达成线":
                if((from=="达州" && to=="三汇镇") || (to=="达州" && from=="三汇镇"))return "襄渝";
                break;
        }
        return null;
    }

    // Reinterpret a name only between neighbouring mapped mileage nodes.
    // Skip an unlocated intermediate signal box, never a passenger station
    // or a mapped junction. AddLineRun splits longer selections into links.
    private int AdjacentMileage(string from,string to,string line)
    {
        var graph=SmartRailGraph.Embedded.Value;
        if(!graph.HasMileage)return -1;
        string a,b;
        if(!graph.NodeCodes.TryGetValue(MileageName(from),out a) ||
           !graph.NodeCodes.TryGetValue(MileageName(to),out b) || a==b)return -1;
        foreach(var p in graph.Positions[a])
        {
            if(graph.Names[p.Line]!=line)continue;
            var stops=graph.Lines[p.Line];
            for(int step=-1;step<=1;step+=2)
            for(int j=p.Index+step;j>=0 && j<stops.Length;j+=step)
            {
                if(stops[j]==b)return graph.EdgeDistance(p.Line,p.Index,j);
                string middle=graph.NodeName(stops[j]);
                if(StationCatalog.ContainsName(middle) || SiteKey(middle)!=null)break;
            }
        }
        return -1;
    }

    // Keep anonymous yard tracks available, but even a short fallback must
    // not borrow the named main track of the other line inside the corridor.
    private static string OtherAlignment(string from,string to,string line)
    {
        string other=ParallelSection.Opposite(MileageName(from),MileageName(to),line);
        return other==null ? null : MappedAlias(from,to,other) ?? LineKey(other);
    }

    private PointF[][] TraceSharedLink(string from,string to,string line,Station a,Station b,bool selected,HashSet<int> excluded,string blocked)
    {
        int km=AdjacentMileage(from,to,line);
        if(km<=0 || a.Anchors.Length==0 || b.Anchors.Length==0)return NoTrace;
        double budget=km*1000.0, tolerance=Math.Min(10000,2400+budget*.15);
        if(Distance(a.Point,b.Point)>budget+tolerance)return NoTrace;
        // Prefer the same alignment already used in automatic mode. A line
        // mismatch alone may be relaxed; a gap between actual rails may not.
        var path=selected ? TraceCore(from,to,line,false) : NoTrace;
        if(path.Length==0 && km<=30)path=Find(a,b,"",false,excluded,blocked:blocked);
        if(path.Length==0)return NoTrace;
        double length=0;
        foreach(var track in path)
            for(int i=1;i<track.Length;i++)length+=Distance(track[i-1],track[i]);
        return length>0 && Math.Abs(length-budget)<=tolerance ? path : NoTrace;
    }

    private HashSet<int> OppositeAlignment(string line)
    {
        // The two Fengsha alignments share a track name, and the separate
        // platforms can be within the normal station-yard tolerance. Avoid
        // the other alignment's vertices even for a through train with no stop.
        HashSet<int> excluded=null;
        if(line=="丰沙线雁沙下行段" || line=="丰沙线")
        {
            excluded=new HashSet<int>();
            string[] opposite=line=="丰沙线雁沙下行段"
                ? new[]{"珠窝","沿河城","旧庄窝","官厅"}
                : new[]{"珠窝东","沿河城西","旧庄窝东","官厅西"};
            foreach(string name in opposite)
            {
                Station other;
                if(stations.TryGetValue(name,out other))excluded.UnionWith(other.Anchors);
            }
        }
        return excluded;
    }

    // 钦州—钦州东 only. The operating connector was relocated for 平陆运河.
    // OSM construction:rail 839656074 / 1441691648 meet the existing tracks
    // 1501034276 and 1501002479. Display geometry only, never add a graph edge.
    private static readonly PointF[] QinBridge=new PointF[] {
            new PointF(108.620601f,21.990000f),new PointF(108.624099f,21.992118f),new PointF(108.624530f,21.992363f),
            new PointF(108.624923f,21.992550f),new PointF(108.625347f,21.992708f),new PointF(108.629701f,21.994010f),
            new PointF(108.630378f,21.994239f),new PointF(108.630873f,21.994430f),new PointF(108.631368f,21.994651f),
            new PointF(108.631844f,21.994889f),new PointF(108.632970f,21.995489f),new PointF(108.633234f,21.995607f),
            new PointF(108.633561f,21.995721f),new PointF(108.633836f,21.995803f),new PointF(108.634137f,21.995871f),
            new PointF(108.634483f,21.995918f),new PointF(108.634799f,21.995945f),new PointF(108.635105f,21.995941f),
            new PointF(108.635396f,21.995915f),new PointF(108.635709f,21.995855f),new PointF(108.636047f,21.995750f),
            new PointF(108.636367f,21.995616f),new PointF(108.636749f,21.995409f),new PointF(108.637124f,21.995165f),
            new PointF(108.638707f,21.993939f),new PointF(108.639231f,21.993596f),new PointF(108.639778f,21.993295f),
            new PointF(108.640291f,21.993081f),new PointF(108.640816f,21.992889f),new PointF(108.641420f,21.992723f),
            new PointF(108.642037f,21.992608f),new PointF(108.642664f,21.992524f),new PointF(108.643343f,21.992505f),
            new PointF(108.647047f,21.992787f),new PointF(108.647406f,21.992828f),
    };
    private static readonly PointF[] QinBridgeBack=QinBridge.Reverse().ToArray();
    internal static bool IsRebuiltBridge(PointF[] shape)
    { return shape==QinBridge || shape==QinBridgeBack; }

    private PointF[][] QinDongRebuild(Station start,Station end,bool reverse)
    {
        var bridge=reverse ? QinBridgeBack : QinBridge;
        const string key="钦东联络";
        int a=Array.IndexOf(points,bridge[0]),b=Array.IndexOf(points,bridge[bridge.Length-1]);
        if(a<0 || b<0 || !adjacent[a].Any(i=>lines[tracks[i].Line]==key) ||
            !adjacent[b].Any(i=>lines[tracks[i].Line]==key)) return NoTrace;
        var left=Find(start,new Station{Point=points[a],Anchors=new[]{a}},key,false);
        var right=Find(new Station{Point=points[b],Anchors=new[]{b}},end,key,false);
        if(left.Length==0 || right.Length==0) return NoTrace;
        var path=left.Concat(new[]{bridge}).Concat(right).ToArray();
        return FitsRouteMileage(path,6) ? path : NoTrace;
    }

    // OSM way 25172513 v22, railway=ferry. Keep the sailing outside the
    // rail graph. Only this mileage section may use the two rail ramps.
    private static readonly PointF[] YuehaiSailing = {
        new PointF(110.125194f,20.230011f),new PointF(110.125178f,20.229847f),new PointF(110.125176f,20.228899f),
        new PointF(110.125095f,20.227273f),new PointF(110.124921f,20.226385f),new PointF(110.124579f,20.225536f),
        new PointF(110.123972f,20.224486f),new PointF(110.122626f,20.223158f),new PointF(110.120187f,20.220975f),
        new PointF(110.119261f,20.219689f),new PointF(110.118797f,20.218126f),new PointF(110.118680f,20.216959f),
        new PointF(110.118712f,20.214119f),new PointF(110.124687f,20.075924f),new PointF(110.124814f,20.072200f),
        new PointF(110.125038f,20.068420f),new PointF(110.125306f,20.064558f),new PointF(110.125935f,20.057882f),
        new PointF(110.126363f,20.054253f),new PointF(110.126966f,20.049573f),new PointF(110.127588f,20.046505f),
        new PointF(110.128225f,20.044623f),new PointF(110.129318f,20.043137f),new PointF(110.130650f,20.042068f),
        new PointF(110.131991f,20.041431f),new PointF(110.133407f,20.041060f),new PointF(110.135230f,20.040942f),
        new PointF(110.136462f,20.041173f),new PointF(110.137483f,20.041543f),new PointF(110.138651f,20.042173f),
        new PointF(110.140008f,20.043002f),new PointF(110.141748f,20.043824f),new PointF(110.143283f,20.044364f),
        new PointF(110.144814f,20.044581f),new PointF(110.146484f,20.044511f),new PointF(110.147806f,20.044155f),
        new PointF(110.149032f,20.043519f),new PointF(110.150595f,20.042070f),
    };
    private static readonly PointF[] YuehaiReturn=YuehaiSailing.Reverse().ToArray();

    private PointF[][] FerryApproach(Station station,PointF pier,string line,bool toPier)
    {
        int node=Array.IndexOf(points,pier);
        if(node<0 || adjacent[node].Count!=1) return NoTrace;
        var anchors=station.Anchors.Where(a=>adjacent[a].Any(i=>lines[tracks[i].Line]==line)).ToArray();
        if(anchors.Length==0)return NoTrace;
        var land=new Station{Point=station.Point,Anchors=anchors};
        var ramp=new Station{Point=points[node],Anchors=new[]{node}};
        var path=toPier ? Find(land,ramp,line,true) : Find(ramp,land,line,true);
        return FitsRouteMileage(path,2) ? path : NoTrace;
    }

    private PointF[][] YuehaiFerry(Station start,Station end,bool reverse)
    {
        var sea=reverse ? YuehaiReturn : YuehaiSailing;
        var left=FerryApproach(start,sea[0],reverse ? "西环货" : "湛海",true);
        var right=FerryApproach(end,sea[sea.Length-1],reverse ? "湛海" : "西环货",false);
        if(left.Length==0 || right.Length==0)return NoTrace;
        return left.Concat(new[]{sea}).Concat(right).ToArray();
    }

    private PointF[][] TraceCore(string from,string to,string line,bool selected,bool allowShared=true)
    {
        Station start,end;
        if(from==null || to==null || from==to || !stations.TryGetValue(from,out start) || !stations.TryGetValue(to,out end)) return NoTrace;
        Station turn;
        if((line=="西康线" || line=="田灞联络线") && stations.TryGetValue("田王|西康线|田灞联络线",out turn))
        {
            if(from=="田王")start=turn;
            if(to=="田王")end=turn;
        }
        if(line=="阜阳西联络线" && stations.TryGetValue("阜阳北|京九线|阜阳西联络线",out turn))
        {
            if(from=="阜阳北")start=turn;
            if(to=="阜阳北")end=turn;
        }
        string preferred=LineKey(line);
        string parent=MappedParentLine(line);
        string alias=MappedAlias(from,to,line);
        bool mapped=preferred.Length>0 && knownLines.Contains(preferred);
        string key=from+"\t"+to+"\t"+line+"\t"+alias+(!allowShared?"\tidentified":selected?"\tselected":"");
        PointF[][] cached;
        lock(traces)if(traces.TryGetValue(key,out cached))return cached;
        if(line=="粤海轮渡线" && InSection(MileageName(from),MileageName(to),"海安南","海口"))
        {
            var ferry=YuehaiFerry(start,end,MileageName(from)=="海口");
            lock(traces)traces[key]=ferry;
            return ferry;
        }
        var excluded=OppositeAlignment(line);
        string blocked=OtherAlignment(from,to,line);
        // The mileage line and its approach have different physical names.
        // Restrict both names to the shared approach beyond Harbin station.
        var found=NoTrace;
        if(line=="哈环线" && (from=="哈尔滨" || to=="哈尔滨") &&
            InSection(from,to,"哈尔滨","太平桥","哈尔滨东"))
            found=Find(start,end,"滨江",true,excluded,"哈牡客专",blocked);
        else if(line=="滨北线" && (from=="哈尔滨" || to=="哈尔滨") &&
            InSection(from,to,"哈尔滨","太平桥","新松浦"))
            found=Find(start,end,"滨北",true,excluded,"哈佳",blocked);
        else if(line=="磁莱线" && InSection(from,to,"磁窑","莱芜东"))
            found=Find(start,end,"磁东",true,excluded,"东莱",blocked);
        // The 1 km mileage section is the connection itself. The approach
        // from 怀化 shares the 渝怀 track at OSM switch 1681825290.
        else if(line=="怀衡沪昆联络线" && InSection(MileageName(from),MileageName(to),"怀化","磨砂溪所"))
            found=Find(start,end,"怀衡沪昆联络",true,excluded,"渝怀",blocked);
        // The mileage name covers 黄封联络 and the 沪昆 tracks beyond
        // 封浜. An unnamed shortest path here can go via the Hongqiao depot.
        else if(line=="黄南线" && InSection(MileageName(from),MileageName(to),"黄渡","封浜","七宝","上海南"))
        {
            bool toSouth=MileageName(from)=="上海南" || MileageName(to)=="上海南";
            found=Find(start,end,"沪昆",true,excluded,toSouth?"沪春":"黄封联络",blocked);
        }
        else if(line=="沪昆线" && alias=="贵阳客车外绕")
            found=Find(start,end,alias,true,excluded,blocked:blocked);
        // Only these mileage pairs have a shared or differently tagged
        // approach. A forced route still has to follow connected tracks.
        else if(line=="乌西乌北上联线" && InSection(MileageName(from),MileageName(to),"乌西","乌北"))
            found=Find(start,end,"乌西乌北上联",true,excluded,"乌西乌北下联",blocked);
        else if(line=="太兴线" && InSection(MileageName(from),MileageName(to),"太原北","汾河"))
            found=Find(start,end,"太兴",true,excluded,"石太",blocked);
        else if(line=="广大线" && InSection(MileageName(from),MileageName(to),"广通","南华"))
            found=Find(start,end,"广大",true,excluded,"楚大",blocked);
        if(found.Length==0)
            found=parent!=null ? Find(start,end,parent,true,excluded,blocked:blocked) :
                mapped ? Find(start,end,preferred,selected,excluded,blocked:blocked) : NoTrace;
        if(found.Length==0 && line=="钦北线" && InSection(from,to,"钦州","钦州东"))
            found=QinDongRebuild(start,end,from=="钦州东");
        // The mileage section 红滠线 includes the 京广 freight connector at
        // 滠口. Penalising that part favours a detour through 武汉北 yard.
        if(found.Length==0 && alias!=null && knownLines.Contains(alias))
            found=Find(start,end,alias,true,null,line=="红滠线"?"京广货线联络":null,blocked);
        // 龙家营 and 龙家营所 are consecutive on 京哈线. The connecting
        // yard tracks lack a way name. Accept only a directly shared edge.
        if(found.Length==0 && line=="京哈线" && InSection(from,to,"龙家营","龙家营所"))
        {
            var link=(from node in start.Anchors
                      from index in adjacent[node]
                      let t=tracks[index]
                      where lines[t.Line].Length==0 && t.Length<=200 &&
                          end.Anchors.Contains(node==t.A?t.B:t.A)
                      orderby t.Length,index
                      select node==t.A?t.Geometry:t.Geometry.Reverse().ToArray()).FirstOrDefault();
            if(link!=null)found=new[]{link};
        }
        if(found.Length==0 && !mapped && !selected)found=Find(start,end,preferred,false,blocked:blocked);
        if(found.Length==0 && allowShared)found=TraceSharedLink(from,to,line,start,end,selected,excluded,blocked);
        lock(traces)
        {
            if(traces.Count>=10000)traces.Clear();
            traces[key]=found;
        }
        return found;
    }

    private sealed class Visit : IComparable<Visit>
    {
        internal int Node, Track, Serial;
        internal double Cost, Length, Score, Matched;
        internal Visit Previous;
        public int CompareTo(Visit other)
        {
            int diff=Score.CompareTo(other.Score);
            return diff!=0?diff:Serial.CompareTo(other.Serial);
        }
    }

    // Hongfeng branches off the shared approach at 虹桥北线路所 (OSM
    // switches 3652348936 and 4237006295). Validate the chosen geometry
    // without reducing the cost of the parallel through line in Find.
    private bool IsHongfengApproach(Visit arrival,Station start,Station end,string preferred)
    {
        Station hongqiao,fengbang,north;
        if(preferred!="虹封" || !stations.TryGetValue("上海虹桥",out hongqiao) ||
           !stations.TryGetValue("封浜",out fengbang) || !stations.TryGetValue("虹桥北线路所",out north))
            return false;
        bool forward=start==hongqiao && end==fengbang;
        if(!forward && !(start==fengbang && end==hongqiao))return false;
        if(arrival.Length>1.3*Distance(hongqiao.Point,fengbang.Point))return false;

        // Check the same order in both directions. The first 虹封 edge
        // must share its actual switch vertex with the inbound track.
        var steps=new List<Visit>();
        for(var w=arrival;w.Previous!=null;w=w.Previous)steps.Add(w);
        if(forward)steps.Reverse();
        const string approach="沪宁城际虹桥联络";
        string previous=null;
        int shared=0,branch=0,yard=0;
        foreach(var step in steps)
        {
            var t=tracks[step.Track];
            string line=lines[t.Line];
            if(line==approach && branch==0)shared+=t.Length;
            else if(line==preferred)
            {
                int entry=forward ? step.Previous.Node : step.Node;
                if(branch==0 && (previous!=approach || !north.Anchors.Contains(entry)))return false;
                branch+=t.Length;
            }
            else if(line.Length==0 || (line=="沪昆" && branch>0))yard+=t.Length;
            else return false;
            previous=line;
        }
        return yard<=1200 && shared>=.75*Distance(hongqiao.Point,north.Point) &&
            branch>=.65*Distance(north.Point,fengbang.Point);
    }

    private PointF[][] Find(Station start,Station end,string preferred,bool selected,HashSet<int> excluded=null,
        string connector=null,string blocked=null)
    {
        var reachable=new HashSet<int>(end.Anchors.Select(n=>components[n]));
        var goals=new HashSet<int>(end.Anchors);
        var best=new Dictionary<int,double>();
        var pending=new SortedSet<Visit>(); int serial=0;
        double direct=Distance(start.Point,end.Point);
        double limit=Math.Min(4000000,Math.Max(9000,direct*3.1+6000));
        bool filter=preferred.Length>0 && knownLines.Contains(preferred);
        foreach(int n in start.Anchors)
        {
            if(!reachable.Contains(components[n]) || (excluded!=null && excluded.Contains(n))) continue;
            double cost=Distance(start.Point,points[n]);
            best[n]=cost;
            pending.Add(new Visit {Node=n,Track=-1,Serial=serial++,Cost=cost,Score=cost+Distance(points[n],end.Point)});
        }
        while(pending.Count>0)
        {
            var v=pending.Min; pending.Remove(v);
            if(v.Cost!=best[v.Node])continue;
            if(goals.Contains(v.Node))
            {
                var path=new List<PointF[]>(); double matching=0,otherNamed=0;
                for(var w=v;w.Previous!=null;w=w.Previous)
                {
                    var track=tracks[w.Track];
                    if(lines[track.Line]==preferred || lines[track.Line]==connector)matching+=track.Length;
                    else if(lines[track.Line].Length>0)otherNamed+=track.Length;
                    path.Add(track.A==w.Previous.Node ? track.Geometry : track.Geometry.Reverse().ToArray());
                }
                if(filter && v.Length>15000 && matching<v.Length*.15)return NoTrace;
                if(selected && (matching==0 || matching<otherNamed) && !IsHongfengApproach(v,start,end,preferred))return NoTrace;
                path.Reverse();return path.ToArray();
            }
            foreach(int index in adjacent[v.Node])
            {
                Track t=tracks[index];int n=t.A==v.Node?t.B:t.A;
                if(lines[t.Line]==blocked || (excluded!=null && excluded.Contains(n)))continue;
                double length=v.Length+t.Length;
                double h=Distance(points[n],end.Point);
                if(length+h>limit)continue;
                double factor=!filter || lines[t.Line]==preferred || lines[t.Line]==connector?1:lines[t.Line].Length==0?1.15:2.5;
                double cost=v.Cost+t.Length*factor,old;
                if(best.TryGetValue(n,out old) && old<=cost)continue;
                best[n]=cost;
                pending.Add(new Visit {Node=n,Track=index,Serial=serial++,Cost=cost,Score=cost+h,Length=length,Previous=v});
            }
        }
        return NoTrace;
    }
}
