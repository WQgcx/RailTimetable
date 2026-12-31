using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

internal sealed class MapRouteIssue
{
    internal string Key, From, To, Reason, Context;
    internal string[] ViaStops=new string[0];
    internal int Minutes;
    internal bool ManualApplied, CanChoose, NeedsChoice, GeometryComplete;
    internal bool SingleCandidate;
    internal TrunkBan Ban;
    internal bool RequiresJinghu, ExcludeJingjin;
    internal bool PreferPassenger;
    internal ReachabilityLeg ManualAlternative;
    internal ReachabilityLeg[] FoldedOptions;
    internal IEnumerable<ReachabilityLeg> EditorCandidates
    {
        get
        {
            foreach(var leg in Candidates??new ReachabilityLeg[0])yield return leg;
            if(ManualAlternative!=null)yield return ManualAlternative;
            if(FoldedOptions!=null)
                foreach(var leg in FoldedOptions)
                    if(ReachabilityDrawing.FitsSection(leg,From,To,Minutes))yield return leg;
        }
    }
    internal Func<ReachabilityEdge,string> CheckDeparture;
    internal Func<ReachabilityLeg,string> CheckRoute;
    internal bool NeedsUserReview { get { return !ManualApplied && (NeedsChoice || (!GeometryComplete && !SingleCandidate)); } }
    internal ReachabilityLeg[] Candidates;
    internal ReachabilityLeg CurrentPath, AutomaticPath, PreviewPath, PeerPath;
    internal ReachabilityLeg DisplayedDefault { get { return AutomaticPath ?? PreviewPath; } }
    internal bool AllowPreview, CandidatesComplete, ConflictingEnds, TimeRejected, FareApplied;
    internal ReachabilityEdge Approach, Exit;
    internal bool StationTurnUnverified;
    internal bool DisplayOnly;
    internal ReachabilitySection ReviewNeighbor;
    internal ReachabilityService Service;
    internal ReachabilitySection Section;
    internal MapRouteChoices Planner(SmartRailGraph graph)
    {
        return new MapRouteChoices(graph,From,To,Minutes,ViaStops)
            {Approach=Approach,Exit=Exit,Ban=Ban,RequiresJinghu=RequiresJinghu,ExcludeJingjin=ExcludeJingjin,CheckDeparture=CheckDeparture,CheckRoute=CheckRoute,
                Train=Service==null ? null : Service.Train};
    }
    internal MapRouteIssue WithBoundaries(ReachabilityEdge approach,ReachabilityEdge exit)
    {
        var copy=(MapRouteIssue)MemberwiseClone();
        copy.Approach=Approach ?? approach;
        copy.Exit=Exit ?? exit;
        return copy;
    }
    internal MapRouteIssue ForSection(ReachabilityService service,ReachabilitySection section)
    {
        var result=(MapRouteIssue)MemberwiseClone();
        result.Service=service;
        result.Section=section;
        result.Key=section.Key;
        result.Minutes=section.Minutes;
        if(Candidates!=null && section.Minutes!=Minutes)
            result.Candidates=Candidates.Where(p=>ReachabilityDrawing.FitsSection(p,section.From,section.To,section.Minutes)).ToArray();
        result.Context=section.Train+"　始发站 "+service.Origin+"　终到站 "+service.Destination;
        return result;
    }
    public override string ToString() { return From+" → "+To; }
}

// A single geographical scene supplies the viewer and both image exports.
internal sealed partial class ReachabilityDrawing
{
    private const string Ink = "#173b45", Muted = "#49646b", Paper = "#faf9f2", Field = "#eceee4";
    private const string Both = "#007b72", Single = "#b45124";
    private const string SingleLabel = "仅查到单向";
    private const float RouteWidth=3.1f;
    private const string TitleRed = "#ba2429";
    private string TitleSuffix { get { return map.IsTrainMap ? "列车路径图" : "铁路可达图"; } }
    internal const string StationSeparator = " · ";
    private const int TitleSize = 40;
    private const float TitleGap = 18f;
    private const int StationTitleSize = 48;
    private const int Margin = 42, MapTop = 137;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly ReachabilityMap map;
    internal ReachabilityMap DisplayMap { get { return map; } }
    internal readonly Dictionary<string,ManualStopPlan> StopPlans=new Dictionary<string,ManualStopPlan>(StringComparer.Ordinal);
    private readonly HashSet<string> origins;
    private bool Combined { get { return origins.Count>1; } }
    private readonly string[] titleStations;
    private string Title { get { return String.Join(StationSeparator,titleStations) + " " + TitleSuffix; } }
    private readonly List<Stroke> network = new List<Stroke>(), tracks = new List<Stroke>();
    private readonly Dictionary<Point,List<Stroke>> hoverTracks = new Dictionary<Point,List<Stroke>>();
    private readonly List<string> addedDescriptions = new List<string>();
    private readonly HashSet<string> completeAdditions = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> appliedAdditions = new HashSet<string>(StringComparer.Ordinal);
    internal int AddedRouteCount { get { return addedDescriptions.Count; } }
    internal int IncompleteAddedRouteCount { get { return AddedRouteCount-completeAdditions.Count; } }
    internal bool IsAddedRouteComplete(string key) { return completeAdditions.Contains(key); }
    private readonly List<Pin> stations = new List<Pin>(), missing = new List<Pin>();
    private readonly List<Label> labels = new List<Label>();
    private readonly List<Label> exportLabels = new List<Label>();
    private Label elevationCredit;
    private float subtitleY;
    private readonly List<Stroke> lines = new List<Stroke>();
    private readonly LabelIndex occupied = new LabelIndex();
    private RectangleF field;
    private double west, north, scale;
    private byte[] relief;
    // Both approach edges matter when reusing candidates after an edit.
    // A null result means the bounded search left a branch unfinished.
    private readonly Dictionary<Tuple<string,string,int,string,string,bool,bool,Tuple<TrunkBan>>,ReachabilityLeg[]> shortlists;
    internal MapRouteIssue[] RouteIssues { get; private set; }
    internal string[] UnlocatedStations { get { return missing.Select(s=>s.Name).ToArray(); } }
    internal string[] ApproximateYards { get; private set; }
    internal bool UsesQinBridge { get; private set; }
    internal string[] RevisedClocks { get { return map.RevisedClocks; } }
    internal readonly List<string> IncompleteAdditions=new List<string>();
    private readonly Dictionary<string,MapRouteIssue> sectionIssues=new Dictionary<string,MapRouteIssue>(StringComparer.Ordinal);
    internal MapRouteIssue IssueFor(ReachabilitySection section) { return sectionIssues[section.Key]; }
    internal bool HasAppliedChoice(string key)
    {
        MapRouteIssue issue;
        return appliedAdditions.Contains(key) || (sectionIssues.TryGetValue(key,out issue) && issue.ManualApplied);
    }
    internal Size Size { get; private set; }
    internal Size ExportSize { get; private set; }
    internal RectangleF MapArea { get { return field; } }
    internal PointF GeoAt(double x,double y) { return Inverse(x,y); }
    internal bool FitsPng { get { return (long)ExportSize.Width * ExportSize.Height <= 32000000 && ExportSize.Height < 32000; } }

    private sealed class Pin
    {
        internal string Name, Kind, Hint, Color;
        internal PointF Geo, Pixel;
        internal RectangleF Tag;
        internal int Trains;
    }
    private sealed class Stroke
    {
        internal PointF[] Points;
        internal RectangleF Bounds;
        internal string Color;
        internal float Width;
        internal TrackTraffic Traffic;
    }

    private sealed class TrackTraffic
    {
        internal readonly SortedSet<string> Trains = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string> Added = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string> Preview = new SortedSet<string>(StringComparer.Ordinal);
        private string hint;

        private static string ListTrains(string title,SortedSet<string> trains)
        {
            if(trains.Count==0)return "";
            var text=new StringBuilder(title+"（"+trains.Count+"）");
            int width=0;
            foreach(string train in trains)
            {
                if(width==0 || width+train.Length>48) {text.Append('\n'); width=0;}
                else {text.Append('、'); width++;}
                text.Append(train); width+=train.Length;
            }
            return text.ToString();
        }

        internal string Hint
        {
            get
            {
                if(hint==null)hint=String.Join("\n",new[]{ListTrains("经由车次",Trains),
                    ListTrains("人工新增经由",Added),ListTrains("暂绘车次（经由待核）",Preview)}.Where(s=>s.Length>0));
                return hint;
            }
        }
    }

    private static void RecordTraffic(Dictionary<PointF[],TrackTraffic> byShape,IEnumerable<PointF[]> shapes,
        IEnumerable<string> trains,bool added,bool preview=false)
    {
        var names=trains.Where(s=>!String.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToArray();
        if(names.Length==0)return;
        foreach(var shape in shapes)
        {
            TrackTraffic traffic;
            if(!byShape.TryGetValue(shape,out traffic))byShape.Add(shape,traffic=new TrackTraffic());
            (preview?traffic.Preview:added?traffic.Added:traffic.Trains).UnionWith(names);
        }
    }

    // Trace reverses coordinate arrays when a track is followed in the other direction.
    // Two named routes agree on a piece only when every stored coordinate agrees.
    private sealed class TrackComparer : IEqualityComparer<PointF[]>
    {
        internal static readonly TrackComparer Instance=new TrackComparer();
        public int GetHashCode(PointF[] p)
        {
            PointF a=p[0], b=p[p.Length-1];
            if(a.X>b.X || (a.X==b.X && a.Y>b.Y)){PointF t=a; a=b; b=t;}
            unchecked {return (((p.Length*31+a.X.GetHashCode())*31+a.Y.GetHashCode())*31+b.X.GetHashCode())*31+b.Y.GetHashCode();}
        }
        public bool Equals(PointF[] a,PointF[] b)
        {
            if(ReferenceEquals(a,b))return true;
            if(a.Length!=b.Length)return false;
            bool forward=a[0]==b[0], reverse=a[0]==b[b.Length-1];
            for(int i=1;i<a.Length && (forward || reverse);i++)
            {
                forward=forward && a[i]==b[i];
                reverse=reverse && a[i]==b[b.Length-1-i];
            }
            return forward || reverse;
        }
    }

    // Compare the rails actually inked on the map. A different mileage name,
    // segmentation or point order need not mean a different alignment. Index
    // each polyline separately: never draw a chord through a gap in the survey.
    internal sealed class TrackFootprint
    {
        private const double MaxOffset=450,Metres=111320;
        private struct Segment { internal PointF A,B; }
        private readonly HashSet<PointF[]> parts;
        private Dictionary<int,List<Segment>> bands;
        internal TrackFootprint(List<PointF[]> shapes)
        { parts=new HashSet<PointF[]>(shapes,TrackComparer.Instance); }

        private static int Band(double latitude) { return (int)Math.Floor(latitude*100); }
        private void Index()
        {
            bands=new Dictionary<int,List<Segment>>();
            foreach(var part in parts)
            for(int i=1;i<part.Length;i++)
            {
                var s=new Segment{A=part[i-1],B=part[i]};
                int last=Band(Math.Max(s.A.Y,s.B.Y)+MaxOffset/Metres);
                for(int j=Band(Math.Min(s.A.Y,s.B.Y)-MaxOffset/Metres);j<=last;j++)
                {
                    List<Segment> list;
                    if(!bands.TryGetValue(j,out list))bands[j]=list=new List<Segment>();
                    list.Add(s);
                }
            }
        }

        private bool Near(double x,double y)
        {
            if(bands==null)Index();
            List<Segment> list;
            if(!bands.TryGetValue(Band(y),out list))return false;
            double mx=Metres*Math.Cos(y*Math.PI/180);
            foreach(var s in list)
            {
                if(x<Math.Min(s.A.X,s.B.X)-MaxOffset/mx || x>Math.Max(s.A.X,s.B.X)+MaxOffset/mx)continue;
                double dx=(s.B.X-s.A.X)*mx,dy=(s.B.Y-s.A.Y)*Metres;
                double px=(x-s.A.X)*mx,py=(y-s.A.Y)*Metres;
                double length=dx*dx+dy*dy;
                double t=length==0 ? 0 : Math.Max(0,Math.Min(1,(px*dx+py*dy)/length));
                px-=t*dx;py-=t*dy;
                if(px*px+py*py<=MaxOffset*MaxOffset)return true;
            }
            return false;
        }

        private bool Covers(TrackFootprint other,CancellationToken token)
        {
            foreach(var part in other.parts)
            {
                if(parts.Contains(part))continue;
                token.ThrowIfCancellationRequested();
                if(!Near(part[0].X,part[0].Y))return false;
                for(int i=1;i<part.Length;i++)
                {
                    var a=part[i-1];var b=part[i];
                    double x=b.X-a.X,y=b.Y-a.Y;
                    int steps=Math.Max(1,(int)Math.Ceiling(Metres*Math.Sqrt(x*x+y*y)/100));
                    for(int j=1;j<=steps;j++)
                        if(!Near(a.X+x*j/steps,a.Y+y*j/steps))return false;
                }
            }
            return true;
        }

        internal bool SameMap(TrackFootprint other,CancellationToken token)
        { return parts.Count>0 && other.parts.Count>0 && Covers(other,token) && other.Covers(this,token); }
    }

    private sealed class Label
    {
        internal string Text, Color, Hint, Url;
        internal float X, Y, Size;
        internal bool Bold, Halo;
        internal PathData Outline;
    }

    // At national scale a busy hub can have many neighbouring labels. Only
    // search the small map squares actually touched by a candidate label.
    private sealed class LabelIndex
    {
        private readonly Dictionary<Point,List<RectangleF>> cells = new Dictionary<Point,List<RectangleF>>();

        private static IEnumerable<Point> Cells(RectangleF r)
        {
            for (int y=(int)Math.Floor(r.Top/64); y<=(int)Math.Floor(r.Bottom/64); y++)
                for (int x=(int)Math.Floor(r.Left/64); x<=(int)Math.Floor(r.Right/64); x++)
                    yield return new Point(x,y);
        }

        internal bool Overlaps(RectangleF r)
        {
            foreach (var key in Cells(r))
            {
                List<RectangleF> nearby;
                if (cells.TryGetValue(key,out nearby) && nearby.Any(box=>box.IntersectsWith(r))) return true;
            }
            return false;
        }

        internal void Add(RectangleF r)
        {
            foreach (var key in Cells(r))
            {
                List<RectangleF> nearby;
                if (!cells.TryGetValue(key,out nearby)) cells.Add(key,nearby=new List<RectangleF>());
                nearby.Add(r);
            }
        }
    }

    internal ReachabilityDrawing(ReachabilityMap map) : this(map,CancellationToken.None) { }

    internal ReachabilityDrawing(ReachabilityMap map,CancellationToken token) : this(map,token,null) { }

    internal ReachabilityDrawing(ReachabilityMap map,CancellationToken token,IDictionary<string,ReachabilityLeg> choices)
        : this(map,token,choices,null) { }

    internal ReachabilityDrawing(ReachabilityMap map,CancellationToken token,IDictionary<string,ReachabilityLeg> choices,
        ReachabilityDrawing previous)
        : this(map,token,choices,previous,null) { }

    internal ReachabilityDrawing(ReachabilityMap map,CancellationToken token,IDictionary<string,ReachabilityLeg> choices,
        ReachabilityDrawing previous,MapReview review)
    {
        this.map = map;
        shortlists=previous!=null && previous.map.RouteGraph==map.RouteGraph
            ? new Dictionary<Tuple<string,string,int,string,string,bool,bool,Tuple<TrunkBan>>,ReachabilityLeg[]>(previous.shortlists)
            : new Dictionary<Tuple<string,string,int,string,string,bool,bool,Tuple<TrunkBan>>,ReachabilityLeg[]>();
        origins = new HashSet<string>(map.OriginStations,StringComparer.Ordinal);
        // Keep the display suffixes out of train identifiers and route keys.
        titleStations = map.IsTrainMap ? map.Trips.Select(t=>t.Train+"次").ToArray() :
            map.OriginStations.Select(n => String.IsNullOrEmpty(n) || n.EndsWith("站",StringComparison.Ordinal)
            ? n : n+"站").ToArray();
        token.ThrowIfCancellationRequested();
        var geo = RailGeography.Default;
        var traced = new List<PointF[]>();
        var used = new HashSet<PointF[]>(TrackComparer.Instance);
        var byShape = new Dictionary<PointF[],TrackTraffic>(TrackComparer.Instance);
        var issues = new List<MapRouteIssue>();
        // A service may need a different approach to the next booked call than
        // other trains on the same corridor. Publish its tracks only after checking.
        var shapesByCall=new Dictionary<MapRouteIssue,List<PointF[]>>();
        var evidence=map.Legs.Where(l=>HasPath(l) && !l.Ambiguous && !l.TimeRejected).ToLookup(l=>StopPair(l.From,l.To));
        var graphStations=new HashSet<string>((map.RouteGraph??SmartRailGraph.Embedded.Value).NodeCodes.Keys,StringComparer.Ordinal);
        var automaticTrace=CanonicalTrace(geo.Trace,token);
        var selectedTrace=CanonicalTrace(geo.TraceSelectedLine,token);
        var owners=map.Services.SelectMany(service=>service.Sections.Select(section=>
            new {Service=service, Section=section})).ToLookup(p=>p.Section.CorridorKey,StringComparer.Ordinal);
        foreach (var source in map.Legs)
        {
            token.ThrowIfCancellationRequested();
            var grouped=owners[source.CorridorKey].GroupBy(p=>Tuple.Create(
                p.Section.Minutes,
                Chosen(choices,p.Section.Key,source,p.Section.Minutes),
                ParallelSection.RequiresJinghu(p.Section.Train) || ParallelSection.RequiresJinghu(p.Service.Train),
                EmuCorridors.PreferPassenger(p.Service.Train,p.Service.OriginDate),
                Jingjin.Exclude(map,p.Service,p.Section),TrunkRules.For(p.Service,p.Section)));
            // Legacy or standalone maps carry only a corridor, without dated train ownership.
            if(!owners.Contains(source.CorridorKey))
            {
                string key=source.From+"\t"+source.To+"\n"+String.Join("\t",source.Via)+"\n"+
                    String.Join("\t",source.Lines)+"\n"+source.Minutes.ToString(Inv)+"\t"+source.Ambiguous+"\t"+
                    source.TimeRejected+"\t"+source.ChoiceContext;
                var sections=new List<PointF[]>();
                var issue=ResolveCorridor(source,source.Minutes,Chosen(choices,key,source,source.Minutes),evidence,
                    graphStations,geo,automaticTrace,selectedTrace,sections,token,source.Trains.Any(ParallelSection.RequiresJinghu),
                    ban:source.Trains.Aggregate(TrunkBan.None,(b,n)=>b|TrunkRules.For(n,map.Day)));
                issue.Key=key;
                issue.Context=ChoiceDescription(source,map.RouteGraph);
                if (!issue.GeometryComplete || issue.ManualApplied) issues.Add(issue);
                RecordTraffic(byShape,sections,source.Trains,false);
                foreach (var shape in sections) if (used.Add(shape)) traced.Add(shape);
            }
            foreach(var group in grouped)
            {
                token.ThrowIfCancellationRequested();
                var sections=new List<PointF[]>();
                var issue=ResolveCorridor(source,group.Key.Item1,group.Key.Item2,evidence,
                    graphStations,geo,automaticTrace,selectedTrace,sections,token,group.Key.Item3,group.Key.Item4,group.Key.Item5,group.Key.Item6);
                foreach(var owner in group)
                {
                    var item=issue.ForSection(owner.Service,owner.Section);
                    sectionIssues.Add(item.Key,item);
                    shapesByCall.Add(item,sections);
                }
            }
        }
        CheckCallTurns(shapesByCall,geo,selectedTrace,token);
        // The size of the printed map is known only after the station pins,
        // additions and connecting tracks are in place. Delay the hover labels
        // for unresolved paths so one preview never hides another.
        var deferredJoins=new List<Tuple<MapRouteIssue,MapRouteIssue,PointF[][]>>();
        var previews=new List<MapRouteIssue>();
        // A shared corridor may carry many services; a join at its end
        // belongs only to the train that actually continues onto that line.
        foreach(var service in map.Services)
        for(int i=1;i<service.Sections.Length;i++)
        {
            MapRouteIssue a,b;
            if(!sectionIssues.TryGetValue(service.Sections[i-1].Key,out a) ||
               !sectionIssues.TryGetValue(service.Sections[i].Key,out b))continue;
            var link=JoinCalls(geo,a.CurrentPath??a.PreviewPath,shapesByCall[a],b.CurrentPath??b.PreviewPath,shapesByCall[b]);
            if(link.Length==0)continue;
            if(a.PreviewPath!=null || b.PreviewPath!=null)deferredJoins.Add(Tuple.Create(a,b,link));
            else RecordTraffic(byShape,link,new[]{a.Section.Train,b.Section.Train},false);
            foreach(var shape in link)if(used.Add(shape))traced.Add(shape);
        }
        foreach(var group in shapesByCall.GroupBy(p=>p.Value,p=>p.Key))
        {
            token.ThrowIfCancellationRequested();
            if(group.First().PreviewPath!=null)previews.AddRange(group);
            else
            {
                issues.AddRange(group.Where(i=>!i.GeometryComplete || i.ManualApplied || i.NeedsChoice));
                RecordTraffic(byShape,group.Key,group.Select(i=>i.Section.Train),false);
            }
            foreach(var shape in group.Key) if(used.Add(shape))traced.Add(shape);
        }
        foreach(var shape in TraceAdditions(choices,geo,selectedTrace,token,byShape))
            if(used.Add(shape)) traced.Add(shape);
        // The same stop evidence drives pins, hover, legend, status and PNG.
        this.map=map=ManualStopPlan.Apply(map,StopPlans.Values,review);
        foreach (var name in map.OriginStations.Concat(map.Stops).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var pin = MakePin(name);
            if (geo.TryStation(name, out pin.Geo)) stations.Add(pin);
            else missing.Add(pin);
        }
        ApproximateYards=geo.ApproximateYards(traced);
        UsesQinBridge=traced.Any(RailGeography.IsRebuiltBridge);
        foreach (var n in stations) n.Geo = geo.DisplayStation(n.Name,n.Geo,traced);
        SetExtent(traced,token);
        foreach (var n in stations) n.Pixel = Project(n.Geo);
        CompareVisibleRoutes(previews,shapesByCall,byShape,geo,selectedTrace,token);
        foreach(var item in previews)
        {
            if(item.NeedsUserReview)issues.Add(item);
            RecordTraffic(byShape,shapesByCall[item],new[]{item.Section.Train},false,item.PreviewPath!=null);
        }
        foreach(var join in deferredJoins)
            RecordTraffic(byShape,join.Item3,new[]{join.Item1.Section.Train,join.Item2.Section.Train},false,
                join.Item1.PreviewPath!=null || join.Item2.PreviewPath!=null);
        RouteIssues=issues.ToArray();
        float resolution = (float)(1.0 / scale);
        // The projected background is immutable. Most route edits only change
        // the coloured tracks, so the two scenes can share this larger layer.
        if (previous != null && previous.field == field && previous.west == west &&
            previous.north == north && previous.scale == scale)
        {
            network = previous.network;
            relief = previous.relief;
        }
        else
        {
            PointF tl = Inverse(field.Left,field.Top), br = Inverse(field.Right,field.Bottom);
            var bounds = RectangleF.FromLTRB(tl.X,br.Y,br.X,tl.Y);
            foreach (var points in geo.Background(bounds,resolution))
            {
                token.ThrowIfCancellationRequested();
                AddTrack(network,points,resolution * .65f);
            }
        }
        foreach (var points in traced)
        {
            token.ThrowIfCancellationRequested();
            AddTrack(tracks,points,resolution * .35f,byShape);
        }
        if (relief == null)
        {
            token.ThrowIfCancellationRequested();
            int rw = Math.Min(1450,(int)field.Width);
            int rh = Math.Max(1,(int)Math.Round(field.Height * rw / field.Width));
            // GDI+ may be unable to allocate or encode the optional relief
            // bitmap. The station and track layers also render on plain paper.
            try { relief = RailTerrain.Render(rw,rh,(x,y) => Inverse(field.Left + x * field.Width/rw,field.Top + y * field.Height/rh)); }
            catch (System.Runtime.InteropServices.ExternalException) { relief = null; }
            catch (OutOfMemoryException) { relief = null; }
        }
        FrameLabels();
        StationLabels(token);
        token.ThrowIfCancellationRequested();
        FinishLayout();
    }

    // A missing through track must not replace the only drawable option.
    private static ReachabilityLeg[] PreferThrough(ReachabilityLeg[] paths,CancellationToken token)
    {
        return RouteTurnbacks.PreferThrough(paths,RailGeography.Default,token,p=>CanDrawThrough(p,token));
    }

    internal static bool CanDrawThrough(ReachabilityLeg path,CancellationToken token)
    {
        var geo=RailGeography.Default;
        var shapes=new List<PointF[]>();
        return RenderPath(path,geo,CanonicalTrace(geo.TraceSelectedLine,token),shapes) && shapes.Count>0;
    }

    // Use the same entry and exit constraints as the editor. A bounded search
    // that did not finish is not evidence that a suggested route is unique.
    private ReachabilityLeg[] ConnectedOptions(MapRouteIssue issue,ReachabilityLeg before,ReachabilityLeg after,
        CancellationToken token)
    {
        var options=Shortlist(issue.From,issue.To,issue.Minutes,token,before,after,issue.RequiresJinghu,issue.ExcludeJingjin,issue.Ban);
        if(options==null)return null;
        var legal=issue.Candidates.Where(p=>FitsSection(p,issue.From,issue.To,issue.Minutes) &&
                !p.ForbiddenFor(issue.RequiresJinghu,issue.Ban) &&
                ReachabilityLeg.JoinConflict(before,p)==null && ReachabilityLeg.JoinConflict(p,after)==null)
            .Concat(options)
            .Where(p=>!issue.PreferPassenger || !(map.RouteGraph??SmartRailGraph.Embedded.Value).Emu.Conventional(p))
            .GroupBy(p=>PathKey(p,issue.From)).Select(g=>g.First()).ToArray();
        return PreferThrough(legal,token);
    }

    // Walk away from a broken join in either direction. A train may have used
    // parallel tracks over several calls. Extend only through uniquely forced
    // sections, never through an edit, and commit nothing if there is no way out.
    private List<ReachabilityLeg[]> ConnectionPlan(MapRouteIssue[] calls,int index,int step,CancellationToken token,
        out bool unfinished)
    {
        unfinished=false;
        var plan=new List<ReachabilityLeg[]>();
        var near=calls[index-step].CurrentPath;
        for(;index>=0 && index<calls.Length;index+=step)
        {
            var item=calls[index];
            if(item==null || item.ManualApplied || item.CurrentPath==null || !item.CanChoose)break;
            int j=index+step;
            var neighbor=j<0 || j>=calls.Length ? null : calls[j];
            var far=neighbor==null ? null : neighbor.CurrentPath;
            var options=ConnectedOptions(item,step<0?far:near,step<0?near:far,token);
            if(options==null) { unfinished=true; break; }
            if(options.Length>0) { plan.Add(options); return plan; }
            if(far==null || neighbor.ManualApplied)break;
            options=ConnectedOptions(item,step<0?null:near,step<0?near:null,token);
            if(options==null || options.Length>1) { unfinished=true; break; }
            if(options.Length==0)break;
            plan.Add(options);
            near=options[0];
        }
        return null;
    }

    private static void SetConnectedOptions(MapRouteIssue item,ReachabilityLeg[] options,string station,
        Dictionary<MapRouteIssue,List<PointF[]>> shapesByCall,RailGeography geo,
        Func<string,string,string,PointF[][]> trace)
    {
        // Replace rather than clear the shared list: other services may still
        // need the previous tracks and the hover index must reflect that.
        var shapes=shapesByCall[item]=new List<PointF[]>();
        item.Candidates=options;
        item.CandidatesComplete=true;
        item.PeerPath=null;
        item.SingleCandidate=options.Length==1;
        item.NeedsChoice=!item.SingleCandidate;
        item.AllowPreview=options.Length>1;
        item.StationTurnUnverified=false;
        item.DisplayOnly=false;
        item.ReviewNeighbor=null;
        item.CurrentPath=item.AutomaticPath=item.SingleCandidate ? options[0] : null;
        if(item.SingleCandidate)
        {
            item.GeometryComplete=RenderPath(item.CurrentPath,geo,trace,shapes);
            item.Reason="已结合停站和线路走向，自动选择经由。"+
                (item.GeometryComplete ? "" : TrackNote(item.CurrentPath)+"底图仅绘制有轨迹依据的部分。");
        }
        else
        {
            item.GeometryComplete=false;
            AddSharedCorridors(options,geo,trace,shapes);
            item.Reason=(station==null ? "" : "为使列车在"+station+"接续，")+"本区间有多条可用经由，请选择。"+
                (shapes.Count>0 ? "已绘制候选经由共有的轨迹。" : "");
        }
    }

    private void CheckCallTurns(Dictionary<MapRouteIssue,List<PointF[]>> shapesByCall,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        foreach(var service in map.Services)
        {
            token.ThrowIfCancellationRequested();
            var calls=service.Sections.Select(s=>{
                MapRouteIssue item;
                return sectionIssues.TryGetValue(s.Key,out item) ? item : null;
            }).ToArray();
            JinghaFares.Plan farePlan;
            if(map.FarePlans!=null && map.FarePlans.TryGetValue(service.Key,out farePlan) && farePlan.Matches(service))
                ApplyFarePlan(farePlan,calls,shapesByCall,geo,trace);
            // If neither alignment can connect both yards, this is a broken
            // join, not a preference. Keep the existing per-side geometry
            // and let the normal connection checks flag the affected call.
            for(int i=1;i+1<calls.Length;i++)
            {
                var call=calls[i];
                if(!MayPreview(call) || call.PeerPath==null || calls[i-1]==null || calls[i+1]==null)continue;
                var entry=calls[i-1].CurrentPath;
                var exit=calls[i+1].CurrentPath;
                if(entry==null || exit==null || call.Candidates.Any(p=>ReachabilityLeg.JoinConflict(entry,p)==null &&
                    ReachabilityLeg.JoinConflict(p,exit)==null))continue;
                var shapes=new List<PointF[]>();
                if(!RenderPath(call.PeerPath,geo,trace,shapes) || shapes.Count==0)continue;
                shapesByCall[call]=shapes;
                call.CurrentPath=call.AutomaticPath=call.PeerPath;
                call.GeometryComplete=true;
                call.NeedsChoice=call.AllowPreview=false;
                call.Reason="已参考其他车次的同区间经由，请核对相邻站区接续。";
            }
            for(int i=1;i<calls.Length;i++)
            {
                var before=calls[i-1];
                var issue=calls[i];
                if(before==null || issue==null)continue;
                var previous=before.CurrentPath;
                var next=issue.CurrentPath;
                string problem=ReachabilityLeg.JoinConflict(previous,next);
                if(problem==null)continue;
                // This rule has an identified approach, even when the train
                // stops in the junction. Repair the conventional side below.
                if(problem==JinqinConnection.Message)continue;
                bool parallel=ParallelSection.ForbidsTurn(previous.Via[previous.Lines.Length-1],next.From,
                    next.Via[1],previous.Lines.Last(),next.Lines[0]) ||
                    StationTrackTurns.SeparateYards(next.From,previous.Lines.Last(),next.Lines[0]);
                bool openLeft,openRight;
                var left=ConnectionPlan(calls,i-1,-1,token,out openLeft);
                var right=ConnectionPlan(calls,i,1,token,out openRight);
                if(parallel && (right!=null || left!=null) ||
                   (!openLeft && !openRight && ((left==null)!=(right==null))))
                {
                    // Evidence from different trains can resolve two ties to
                    // incompatible lines. Keep the approach when both repairs work.
                    bool forward=right!=null;
                    var plan=right??left;
                    for(int j=0;j<plan.Count;j++)
                        SetConnectedOptions(calls[forward ? i+j : i-1-j],plan[j],next.From,shapesByCall,geo,trace);
                    continue;
                }
                // Each timetable section remains valid in isolation; its inferred
                // station connection needs review for this specific service.
                if(issue.ManualApplied && !before.ManualApplied)issue=before;
                if(parallel)
                {
                    // A prohibited crossover is not an uncertain yard connection.
                    // Keep the call, but do not publish the conflicting inference.
                    shapesByCall[issue]=new List<PointF[]>();
                    issue.CurrentPath=issue.AutomaticPath=null;
                    issue.GeometryComplete=issue.SingleCandidate=issue.ManualApplied=false;
                }
                issue.StationTurnUnverified=true;
                issue.NeedsChoice=true;
                issue.ReviewNeighbor=left!=null && right!=null ? before.Section : null;
                issue.Reason=problem+(openLeft || openRight ?
                    "还有未核实的分支，请扩大区间核对前后线路。" : issue.ReviewNeighbor!=null ?
                    "进站段和出站段均有其他走法，可选择调整上一段或下一段。" :
                    "附近未找到相容的接续线路，可扩大区间核对，也可忽略此提醒。");
            }
            // A resolved leg can disambiguate its neighbours in either direction.
            // Revisit only those neighbours, and never suppress a two-sided conflict.
            var pending=new Queue<int>(Enumerable.Range(0,calls.Length).Where(i=>calls[i]!=null && calls[i].NeedsUserReview));
            while(pending.Count>0)
            {
                token.ThrowIfCancellationRequested();
                int i=pending.Dequeue();
                var item=calls[i];
                if(item==null || !item.NeedsUserReview || !item.CanChoose || item.StationTurnUnverified)continue;
                var a=i>0 && calls[i-1]!=null ? calls[i-1].CurrentPath : null;
                var b=i+1<calls.Length && calls[i+1]!=null ? calls[i+1].CurrentPath : null;
                // Only compare an isolated tie when its complete candidate
                // set is known. Unresolved neighbouring calls can still
                // require the folded path to make the connection.
                if(a==null && b==null)
                {
                    if(calls.Length!=1 || !MayPreview(item) || !item.CandidatesComplete)continue;
                    var preferred=PreferThrough(item.Candidates,token);
                    if(preferred.Length<item.Candidates.Length)
                        SetConnectedOptions(item,preferred,null,shapesByCall,geo,trace);
                    continue;
                }
                var options=ConnectedOptions(item,a,b,token);
                if(options==null || options.Length==0)continue;
                if(options.Length>1)
                {
                    if(MayPreview(item) && item.CandidatesComplete && item.Candidates.Length>options.Length &&
                       options.All(p=>item.Candidates.Any(c=>PathKey(c,item.From)==PathKey(p,item.From))))
                        SetConnectedOptions(item,options,null,shapesByCall,geo,trace);
                    continue;
                }
                SetConnectedOptions(item,options,null,shapesByCall,geo,trace);
                if(i>0)pending.Enqueue(i-1);
                if(i+1<calls.Length)pending.Enqueue(i+1);
            }
            SelectQianchang(calls,shapesByCall,geo,trace,token);
            ContinueParallelLines(calls,shapesByCall,geo,trace,token);
            PreviewUncertainCalls(calls,shapesByCall,geo,trace,token);
            CheckJinqin(calls,shapesByCall,geo,trace,token);
            if(calls.Length>1 && calls.All(c=>c!=null))
            {
                var trackGraph=map.RouteGraph??SmartRailGraph.Embedded.Value;
                if(trackGraph.HasMileage)
                    new CallBacktrack(trackGraph,service,calls,shapesByCall,geo,trace,token).Run();
            }
            CheckServiceCorridors(service,calls,shapesByCall,geo,trace,token);
        }
    }

    // Validate the entire alignment before replacing any strokes. A manual
    // selection, changed timetable or missing track keeps the normal result.
    private static void ApplyFarePlan(JinghaFares.Plan plan,MapRouteIssue[] calls,
        Dictionary<MapRouteIssue,List<PointF[]>> byCall,RailGeography geo,
        Func<string,string,string,PointF[][]> trace)
    {
        int start=plan.Start,end=start+plan.Paths.Length;
        if(end>calls.Length)return;
        var drawings=new List<PointF[]>[plan.Paths.Length];
        var before=start>0 && calls[start-1]!=null ? calls[start-1].CurrentPath : null;
        for(int i=start;i<end;i++)
        {
            var item=calls[i];
            var leg=plan.Paths[i-start];
            if(item==null || item.Key!=plan.Keys[i-start] || item.ManualApplied || !item.CanChoose ||
                !FitsSection(leg,item.From,item.To,item.Minutes) || leg.ForbiddenFor(item.RequiresJinghu,item.Ban) || !Jingjin.Fits(leg,item.ExcludeJingjin) ||
                ReachabilityLeg.JoinConflict(before,leg)!=null)return;
            var shapes=new List<PointF[]>();
            if(!RenderPath(leg,geo,trace,shapes) || shapes.Count==0)return;
            drawings[i-start]=shapes;
            before=leg;
        }
        if(end<calls.Length && calls[end]!=null && ReachabilityLeg.JoinConflict(before,calls[end].CurrentPath)!=null)return;
        for(int i=start;i<end;i++)
        {
            var item=calls[i];
            var leg=plan.Paths[i-start];
            byCall[item]=drawings[i-start];
            item.CurrentPath=item.AutomaticPath=leg;
            item.PreviewPath=item.PeerPath=null;
            item.SingleCandidate=item.NeedsChoice=item.AllowPreview=item.DisplayOnly=item.ConflictingEnds=false;
            item.GeometryComplete=true;
            item.Candidates=new[]{leg}.Concat(item.Candidates??new ReachabilityLeg[0])
                .GroupBy(p=>PathKey(p,item.From)).Select(g=>g.First()).ToArray();
            item.FareApplied=true;
            item.Reason=plan.Reason;
        }
    }

    // The local path search cannot see a manual choice or a tie resolved
    // several stops away. Recheck the actual per-service chain before drawing.
    private void CheckJinqin(MapRouteIssue[] calls,Dictionary<MapRouteIssue,List<PointF[]>> byCall,
        RailGeography geo,Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        if(!calls.Any(c=>c!=null && (JinqinConnection.IsNode(c.From) || JinqinConnection.IsNode(c.To))))return;
        var chain=calls.Select(c=>c==null ? null : c.CurrentPath??c.PreviewPath).ToArray();
        int i;
        while((i=JinqinConnection.ConflictIndex(chain))>=0)
        {
            token.ThrowIfCancellationRequested();
            var item=calls[i];
            var before=i==0 ? null : chain[i-1];
            var after=i+1==chain.Length ? null : chain[i+1];
            var previous=chain[i];
            chain[i]=null;
            if(!item.ManualApplied)
            {
                var options=ConnectedOptions(item,before,after,token) ?? item.Candidates ?? new ReachabilityLeg[0];
                foreach(var option in options)
                {
                    if(!FitsSection(option,item.From,item.To,item.Minutes) || option.ForbiddenFor(item.RequiresJinghu,item.Ban) ||
                        ReachabilityLeg.JoinConflict(before,option)!=null || ReachabilityLeg.JoinConflict(option,after)!=null ||
                        !option.Lines.Any(l=>ParallelSection.LineFamily(l)=="京哈线"))continue;
                    chain[i]=option;
                    var parts=new List<PointF[]>();
                    int conflict=JinqinConnection.ConflictIndex(chain);
                    if((conflict<0 || conflict>i) && RenderPath(option,geo,trace,parts) && parts.Count>0)
                    {
                        byCall[item]=parts;
                        item.CurrentPath=item.AutomaticPath=option;
                        item.PreviewPath=null;
                        item.NeedsChoice=item.AllowPreview=item.StationTurnUnverified=false;
                        item.GeometryComplete=true;
                        item.Reason="已按津秦高速线来向接续京哈线。";
                        break;
                    }
                    chain[i]=null;
                }
            }
            if(chain[i]!=null)continue;
            // Never replace a required stop with a detour or mark a missing
            // legal connection as equivalent just because the lines are close.
            byCall[item]=new List<PointF[]>();
            item.CurrentPath=item.AutomaticPath=item.PreviewPath=null;
            item.ManualApplied=item.SingleCandidate=item.GeometryComplete=item.AllowPreview=false;
            item.StationTurnUnverified=item.NeedsChoice=true;
            item.Reason=JinqinConnection.Message+"请核对"+previous.From+"至"+previous.To+"及相邻区间。";
        }
    }

    // Keep an illustration separate from both timetable evidence and manual
    // selections. Never publish a partial chain or change an adjacent fixed leg.
    private sealed class PreviewStep
    {
        internal ReachabilityLeg Path;
        internal List<PointF[]> Shapes;
        internal PreviewStep Previous;
        internal long Score;
        internal int BrokenJoins, Reversals, Changes, XinfengChanges;
    }

    private static bool MayPreview(MapRouteIssue item)
    {
        return item!=null && item.AllowPreview && item.NeedsChoice && item.CanChoose &&
            !item.StationTurnUnverified && !item.ManualApplied && item.CurrentPath==null;
    }

    // Read through actual calls, never another train's preview. Both 漳州
    // and 角美 can split off the approach from the parallel mileage edge.
    private static bool FollowsEdges(MapRouteIssue[] calls,int index,ReachabilityLeg path,int node,
        int step,params string[] lineAndStation)
    {
        for(int i=0;i<lineAndStation.Length;i+=2)
        {
            if(node+step<0 || node+step>=path.Via.Length)
            {
                index+=step;
                if(index<0 || index>=calls.Length || calls[index]==null)return false;
                var next=calls[index].CurrentPath;
                if(next==null || next.Lines.Length==0)return false;
                int start=step>0 ? 0 : next.Lines.Length;
                if(next.Via[start]!=path.Via[node])return false;
                node=start;
                path=next;
            }
            if(path.Lines[step>0 ? node : node-1]!=lineAndStation[i])return false;
            node+=step;
            if(lineAndStation[i+1]!=null && path.Via[node]!=lineAndStation[i+1])return false;
        }
        return true;
    }

    private static void SelectQianchang(MapRouteIssue[] calls,Dictionary<MapRouteIssue,List<PointF[]>> byCall,
        RailGeography geo,Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        for(int i=0;i<calls.Length;i++)
        {
            var call=calls[i];
            if(call==null || call.ManualApplied || call.StationTurnUnverified || !call.CanChoose ||
                !call.CandidatesComplete || call.Candidates.Length!=2)continue;
            var options=ParallelChoice.Compare(call.Candidates);
            if(options==null || !options.Routes.ContainsKey("鹰厦线") || !options.Routes.ContainsKey("杭深线"))continue;
            int step=options.From=="角美" && options.To=="前场" ? 1 :
                options.From=="前场" && options.To=="角美" ? -1 : 0;
            if(step==0)continue;
            token.ThrowIfCancellationRequested();
            var path=options.Routes["杭深线"];
            int j=Array.IndexOf(path.Via,"角美");
            if(j<0 || j+step<0 || j+step>=path.Via.Length || path.Via[j+step]!="前场")continue;
            bool north=FollowsEdges(calls,i,path,j+step,step,"杭深线","厦门北");
            if(north)
            {
                if(!FollowsEdges(calls,i,path,j,-step,"杭深线","漳州"))continue;
            }
            else
            {
                if(!FollowsEdges(calls,i,path,j+step,step,"鹰厦线","杏林","鹰厦线","厦门高崎","鹰厦线","厦门"))continue;
                bool coast=FollowsEdges(calls,i,path,j,-step,"杭深线","漳州","杭深线","漳浦");
                bool longzhang=FollowsEdges(calls,i,path,j,-step,"杭深线","漳州","龙漳线","草坂");
                if(!coast && !longzhang)continue;
            }
            var before=i==0 || calls[i-1]==null ? null : calls[i-1].CurrentPath;
            var after=i+1==calls.Length || calls[i+1]==null ? null : calls[i+1].CurrentPath;
            var shapes=new List<PointF[]>();
            if(!FitsSection(path,call.From,call.To,call.Minutes) || path.ForbiddenFor(call.RequiresJinghu,call.Ban) ||
                ReachabilityLeg.JoinConflict(before,path)!=null || ReachabilityLeg.JoinConflict(path,after)!=null ||
                !RenderPath(path,geo,trace,shapes) || shapes.Count==0)continue;
            call.CurrentPath=call.AutomaticPath=path;
            call.GeometryComplete=true;
            call.NeedsChoice=call.AllowPreview=false;
            call.Reason=north ? "漳州至厦门北沿杭深线行驶，可手动改选。" :
                "角美至前场走杭深线，在前场与鹰厦线接续，可手动改选。";
            byCall[call]=shapes;
        }
    }

    // Infer only from this train's known tracks outside a parallel stretch.
    // Resolve adjacent undecided calls together, so iteration order cannot
    // settle a disagreement between the two ends of the stretch.
    private static void ContinueParallelLines(MapRouteIssue[] calls,
        Dictionary<MapRouteIssue,List<PointF[]>> byCall,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        var choices=calls.Select(c=>MayPreview(c) && c.CandidatesComplete ? ParallelChoice.Compare(c.Candidates) : null).ToArray();
        for(int start=0,end;start<calls.Length;start=end+1)
        {
            end=start;
            var first=choices[start];
            if(first==null)continue;
            while(end+1<calls.Length && choices[end].Exit==null && choices[end+1]!=null &&
                choices[end+1].Entry==null && choices[end].To==choices[end+1].From &&
                first.Routes.Count==choices[end+1].Routes.Count &&
                first.Routes.Keys.All(choices[end+1].Routes.ContainsKey))end++;
            var before=start>0 && calls[start-1]!=null ? calls[start-1].CurrentPath : null;
            var after=end+1<calls.Length && calls[end+1]!=null ? calls[end+1].CurrentPath : null;
            string left=first.Entry ?? (before==null ? null : ParallelSection.LineFamily(before.Lines.Last()));
            string right=choices[end].Exit ?? (after==null ? null : ParallelSection.LineFamily(after.Lines[0]));
            if(left!=null && !first.Routes.ContainsKey(left))left=null;
            if(right!=null && !first.Routes.ContainsKey(right))right=null;
            if(left!=null && right!=null && left!=right)
            {
                for(int i=start;i<=end;i++)calls[i].ConflictingEnds=true;
                continue;
            }
            string line=left??right;
            // Evidence from another service may fill a gap, never break
            // a conflict or override this train's own approach/departure.
            if(line==null && start==end && calls[start].PeerPath!=null)
                line=first.Routes.FirstOrDefault(p=>p.Value==calls[start].PeerPath).Key;
            if(line==null)continue;

            var previous=before;
            var drawings=new List<List<PointF[]>>();
            for(int i=start;i<=end;i++)
            {
                token.ThrowIfCancellationRequested();
                var call=calls[i];
                var path=choices[i].Routes[line];
                var shapes=new List<PointF[]>();
                // Retracing an approach is possible, but is not evidence
                // of a through line. Keep the options open in that case.
                if(!FitsSection(path,call.From,call.To,call.Minutes) || path.ForbiddenFor(call.RequiresJinghu,call.Ban) ||
                    ReachabilityLeg.JoinConflict(previous,path)!=null ||
                    (previous!=null && previous.Via[previous.Via.Length-2]==path.Via[1]) ||
                    (i==end && after!=null && (ReachabilityLeg.JoinConflict(path,after)!=null ||
                        path.Via[path.Via.Length-2]==after.Via[1])) ||
                    !RenderPath(path,geo,trace,shapes) || shapes.Count==0)break;
                drawings.Add(shapes);
                previous=path;
            }
            if(drawings.Count!=end-start+1)continue;
            for(int i=start;i<=end;i++)
            {
                var call=calls[i];
                call.CurrentPath=call.AutomaticPath=choices[i].Routes[line];
                call.NeedsChoice=call.AllowPreview=false;
                call.GeometryComplete=true;
                call.Reason=left==null && right==null ? "已参考其他车次的同区间经由，可手动改选。" :
                    "已按相邻区间接续"+line+"，可手动改选。";
                byCall[call]=drawings[i-start];
            }
        }
    }

    private static bool AtXinfeng(ReachabilityLeg path)
    {
        return path.Via.Contains("新丰镇") && (path.Via.Contains("西安") || path.Via.Contains("零口"));
    }

    // Include both adjacent stops in the comparison. A change at 零口 and
    // a change at 新丰镇 may cost the same. In that case run through 新丰镇.
    private static PreviewStep BestJoin(RailGeography geo,List<PreviewStep> prior,ReachabilityLeg right,
        List<PointF[]> nextShapes,bool through)
    {
        var choices=prior.Where(p=>ReachabilityLeg.JoinConflict(p.Path,right)==null).Select(p=>{
            var step=new PreviewStep{Previous=p,Path=right,Shapes=nextShapes,Score=p.Score,
                BrokenJoins=p.BrokenJoins,Reversals=p.Reversals,Changes=p.Changes,XinfengChanges=p.XinfengChanges};
            var left=p.Path;
            if(left==null || right==null)return step;
            bool gap=!geo.CanMeetInYard(right.From,p.Shapes,nextShapes);
            bool reverse=left.Via[left.Via.Length-2]==right.Via[1];
            string incoming=left.Lines.Last(),outgoing=right.Lines[0];
            step.Score+=gap ? 10000 : reverse ? 80 : incoming==outgoing ? 0 : 20;
            if(through)
            {
                if(gap)step.BrokenJoins++;
                if(reverse)step.Reversals++;
                CountChange(step,right.From,incoming,outgoing);
            }
            return step;
        });
        if(!through)return choices.OrderBy(p=>p.Score).FirstOrDefault();
        return choices.OrderBy(p=>p.BrokenJoins).ThenBy(p=>p.Reversals).ThenBy(p=>p.Changes)
            .ThenBy(p=>p.XinfengChanges).ThenBy(p=>p.Score).FirstOrDefault();
    }

    private static void CountChange(PreviewStep step,string station,string incoming,string outgoing)
    {
        if(ParallelSection.LineFamily(incoming)==ParallelSection.LineFamily(outgoing))return;
        step.Changes++;
        if(station=="新丰镇")step.XinfengChanges++;
    }

    private void PreviewUncertainCalls(MapRouteIssue[] calls,Dictionary<MapRouteIssue,List<PointF[]>> byCall,
        RailGeography geo,Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        for(int start=0;start<calls.Length;start++)
        {
            if(!MayPreview(calls[start]))continue;
            int end=start;
            while(end+1<calls.Length && MayPreview(calls[end+1]))end++;
            bool through=false;
            for(int j=start;j<=end;j++)
                if(calls[j].Candidates!=null && calls[j].Candidates.Any(p=>p.Via.Contains("新丰镇")))through=true;
            var before=start>0 && calls[start-1]!=null ? calls[start-1].CurrentPath : null;
            var after=end+1<calls.Length && calls[end+1]!=null ? calls[end+1].CurrentPath : null;
            var prior=new List<PreviewStep>{new PreviewStep{Path=before,Shapes=before==null ? null : byCall[calls[start-1]]}};
            for(int i=start;i<=end && prior.Count>0;i++)
            {
                var call=calls[i];
                var next=new List<PreviewStep>();
                var paths=(call.Candidates??new ReachabilityLeg[0]).Select(p=>InTrainOrder(p,call.From))
                    .Where(p=>FitsSection(p,call.From,call.To,call.Minutes) && !p.ForbiddenFor(call.RequiresJinghu,call.Ban));
                var additional=Shortlist(call.From,call.To,call.Minutes,token,i==start?before:null,i==end?after:null,call.RequiresJinghu,call.ExcludeJingjin,call.Ban);
                // Include continuous-line options even if a shorter route via
                // several junctions won the original mileage search.
                if(additional!=null)paths=paths.Concat(additional.Where(p=>p.Lines.All(l=>l==p.Lines[0])));
                foreach(var path in paths.GroupBy(p=>PathKey(p,call.From)).Select(g=>g.First()))
                {
                    token.ThrowIfCancellationRequested();
                    if(path.ForbiddenFor(call.RequiresJinghu,call.Ban) || (i==end && ReachabilityLeg.JoinConflict(path,after)!=null))continue;
                    var shapes=new List<PointF[]>();
                    if(!RenderPath(path,geo,trace,shapes) || shapes.Count==0)continue;
                    var best=BestJoin(geo,prior,path,shapes,through);
                    if(best==null)continue;
                    best.Score+=Math.Max(0,path.Km);
                    for(int j=1;j<path.Lines.Length;j++)
                    {
                        bool reverse=path.IsReversal(j);
                        best.Score+=reverse?80:path.Lines[j-1]!=path.Lines[j]?20:0;
                        if(!through)continue;
                        if(reverse)best.Reversals++;
                        CountChange(best,path.Via[j],path.Lines[j-1],path.Lines[j]);
                    }
                    next.Add(best);
                }
                prior=next;
            }
            var following=after==null ? null : byCall[calls[end+1]];
            var last=BestJoin(geo,prior,after,following,through);
            var chosen=last==null ? null : last.Previous;
            var successor=after;
            for(int i=end;i>=start && chosen!=null;i--,chosen=chosen.Previous)
            {
                var item=calls[i];
                byCall[item]=chosen.Shapes;
                if(EquivalentChoices(item,chosen,successor,geo,trace,token))
                {
                    AcceptEquivalent(item,chosen.Path,"候选在底图上的轨迹相同或接近");
                    successor=chosen.Path;
                    continue;
                }
                item.PreviewPath=successor=chosen.Path;
                item.Reason=(item.ConflictingEnds ? "两端接续的线路不同，" : "有多条可用经由，")+
                    "图中暂绘 "+MapRouteChoices.Describe(chosen.Path)+"。可在此确认或改选。";
            }
            start=end;
        }
    }

    private static void AcceptEquivalent(MapRouteIssue item,ReachabilityLeg path,string reason)
    {
        item.CurrentPath=item.AutomaticPath=path;
        item.PreviewPath=null;
        item.GeometryComplete=true;
        item.NeedsChoice=item.AllowPreview=item.ConflictingEnds=false;
        item.Reason=reason+"，已自动选取，可手动改选。";
    }

    private static bool CompareAtMapScale(ReachabilityLeg path)
    {
        return (path.Via.Contains("上海虹桥") && path.Via.Contains("黄渡")) ||
            AtXinfeng(path) ||
            (path.Via.Contains("窑村") && path.Via.Contains("西安"));
    }

    // Cover only the areas requested for map-scale comparison. Do not promote
    // an unlisted preview (e.g. D126 along 陇海 vs candidates via 徐兰).
    private void CompareVisibleRoutes(List<MapRouteIssue> previews,Dictionary<MapRouteIssue,List<PointF[]>> byCall,
        Dictionary<PointF[],TrackTraffic> confirmed,RailGeography geo,Func<string,string,string,PointF[][]> trace,
        CancellationToken token)
    {
        List<Stroke> background=null;
        foreach(var item in previews)
        {
            token.ThrowIfCancellationRequested();
            if(!MayPreview(item) || item.PreviewPath==null || !item.CandidatesComplete ||
                item.Candidates==null || item.Candidates.Length<2 ||
                !item.Candidates.All(CompareAtMapScale))continue;
            var options=item.Candidates.Select(p=>InTrainOrder(p,item.From)).ToArray();
            string key=PathKey(item.PreviewPath,item.From);
            bool includesPreview=false;
            var sections=item.Service.Sections;
            int i=item.Section.Index;
            MapRouteIssue left=null,right=null;
            if(i>0 && !sectionIssues.TryGetValue(sections[i-1].Key,out left))continue;
            if(i+1<sections.Length && !sectionIssues.TryGetValue(sections[i+1].Key,out right))continue;
            var before=left==null ? null : left.CurrentPath??left.PreviewPath;
            var after=right==null ? null : right.CurrentPath??right.PreviewPath;
            var layers=new List<HashSet<PointF[]>>();
            foreach(var path in options)
            {
                if(!FitsSection(path,item.From,item.To,item.Minutes) || path.ForbiddenFor(item.RequiresJinghu,item.Ban) ||
                    ReachabilityLeg.JoinConflict(before,path)!=null || ReachabilityLeg.JoinConflict(path,after)!=null)continue;
                var parts=new List<PointF[]>();
                if(!RenderPath(path,geo,trace,parts) || parts.Count==0){layers.Clear();break;}
                var layer=new HashSet<PointF[]>(parts,TrackComparer.Instance);
                if(before!=null)layer.UnionWith(JoinCalls(geo,before,byCall[left],path,parts));
                if(after!=null)layer.UnionWith(JoinCalls(geo,path,parts,after,byCall[right]));
                layers.Add(layer);
                if(PathKey(path,item.From)==key)includesPreview=true;
            }
            if(!includesPreview || layers.Count<2)continue;
            float tolerance=(float)(.35/scale);
            if(background==null)
            {
                background=new List<Stroke>();
                foreach(var shape in confirmed.Keys)AddTrack(background,shape,tolerance);
            }
            if(SamePrintedRoutes(layers,background,tolerance,token))
                AcceptEquivalent(item,item.PreviewPath,AtXinfeng(item.PreviewPath) ?
                    "按当前整图比例，各候选绘制效果接近，已优先考虑前后接续和减少跨线" :
                    "按当前整图比例，各候选绘制效果接近");
        }
    }

    // Compare the visible ink, including existing tracks and opaque station
    // symbols. The view zoom and display DPI never affect this decision.
    private bool SamePrintedRoutes(List<HashSet<PointF[]>> layers,List<Stroke> background,float tolerance,CancellationToken token)
    {
        var common=new HashSet<PointF[]>(layers[0],TrackComparer.Instance);
        foreach(var layer in layers)common.IntersectWith(layer);
        var variants=new List<List<Stroke>>();
        foreach(var layer in layers)
        {
            var strokes=new List<Stroke>();
            foreach(var shape in layer)if(!common.Contains(shape))AddTrack(strokes,shape,tolerance);
            variants.Add(strokes);
        }
        var bounds=variants.SelectMany(v=>v).Select(s=>s.Bounds).ToArray();
        if(bounds.Length==0)return true;
        var area=bounds.Aggregate(RectangleF.Union);
        // Distant diversions and close-up maps should remain reviewable.
        if(area.Width>192 || area.Height>192 || !field.Contains(area))return false;
        var backdrop=background.Where(s=>s.Bounds.IntersectsWith(area)).ToList();
        foreach(var shape in common)AddTrack(backdrop,shape,tolerance);
        // A failed offscreen comparison must not prevent drawing the map.
        try { return InkMatches(area,backdrop,variants,token); }
        catch(System.Runtime.InteropServices.ExternalException) { return false; }
        catch(OutOfMemoryException) { return false; }
    }

    private bool InkMatches(RectangleF area,List<Stroke> backdrop,List<List<Stroke>> variants,CancellationToken token)
    {
        const int factor=2;
        var clip=Rectangle.FromLTRB((int)Math.Floor(area.Left),(int)Math.Floor(area.Top),
            (int)Math.Ceiling(area.Right),(int)Math.Ceiling(area.Bottom));
        using(var image=new Bitmap(factor*clip.Width,factor*clip.Height,PixelFormat.Format32bppArgb))
        {
            var low=new byte[image.Width*image.Height];
            var high=new byte[low.Length];
            var pixels=new int[low.Length];
            for(int i=0;i<variants.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                using(var g=Graphics.FromImage(image))
                {
                    g.Clear(Color.Black);
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    g.ScaleTransform(factor,factor);
                    g.TranslateTransform(-clip.X,-clip.Y);
                    Strokes(g,backdrop,clip,"#ffffff",RouteWidth);
                    Strokes(g,variants[i],clip,"#ffffff",RouteWidth);
                    foreach(var n in stations)
                    {
                        if(n.Kind=="本站")g.FillPolygon(Brushes.White,OriginDiamond(n,11));
                        else g.FillEllipse(Brushes.White,n.Pixel.X-7.5f,n.Pixel.Y-7.5f,15,15);
                    }
                }
                var data=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,image.PixelFormat);
                try { System.Runtime.InteropServices.Marshal.Copy(data.Scan0,pixels,0,pixels.Length); }
                finally { image.UnlockBits(data); }
                // Use the range over ALL choices. Allow at most one stroke-width
                // square of visible difference, including anti-aliased edges.
                int variation=0;
                for(int j=0;j<pixels.Length;j++)
                {
                    byte ink=(byte)(pixels[j]&255);
                    if(i==0 || ink<low[j])low[j]=ink;
                    if(ink>high[j])high[j]=ink;
                    variation+=high[j]-low[j];
                }
                if(variation>255*factor*factor*RouteWidth*RouteWidth)return false;
            }
        }
        return true;
    }

    // Compare after the train's legal through path has been chosen. A visually
    // similar line must not supply evidence for a different train or force a
    // new turn in a neighbouring section. Keep every candidate for the editor.
    private static bool EquivalentChoices(MapRouteIssue item,PreviewStep chosen,ReachabilityLeg after,
        RailGeography geo,Func<string,string,string,PointF[][]> trace,CancellationToken token)
    {
        if(!item.CandidatesComplete || item.Candidates==null || item.Candidates.Length<2)return false;
        var options=item.Candidates.Select(p=>InTrainOrder(p,item.From)).ToArray();
        var parallel=ParallelChoice.Compare(options);
        bool xiangtang=parallel!=null && parallel.Routes.Count==2 && parallel.Routes.ContainsKey("京九线") &&
            parallel.Routes.ContainsKey("向潭线") && ((parallel.From=="向塘" && parallel.To=="向塘西") ||
            (parallel.To=="向塘" && parallel.From=="向塘西"));
        var footprints=new List<TrackFootprint>{new TrackFootprint(chosen.Shapes)};
        string key=PathKey(chosen.Path,item.From);
        bool listed=false;
        foreach(var p in options)
        {
            if(PathKey(p,item.From)==key){listed=true;continue;}
            if(p.ForbiddenFor(item.RequiresJinghu,item.Ban) || !FitsSection(p,item.From,item.To,item.Minutes) ||
                ReachabilityLeg.JoinConflict(chosen.Previous.Path,p)!=null || ReachabilityLeg.JoinConflict(p,after)!=null)continue;
            var shapes=new List<PointF[]>();
            if(!RenderPath(p,geo,trace,shapes) || shapes.Count==0)return false;
            var footprint=new TrackFootprint(shapes);
            if(!xiangtang && footprints.Any(f=>!f.SameMap(footprint,token)))return false;
            footprints.Add(footprint);
        }
        return listed && footprints.Count>1;
    }

    private static PointF[][] JoinCalls(RailGeography geo,ReachabilityLeg before,List<PointF[]> left,
        ReachabilityLeg after,List<PointF[]> right)
    {
        if(before==null || after==null || before.To!=after.From || !HasPath(before) || !HasPath(after) ||
           ReachabilityLeg.JoinConflict(before,after)!=null)return new PointF[0][];
        return geo.YardLink(before.To,left,0,left.Count,right,0);
    }

    private HashSet<PointF[]> TraceAdditions(IDictionary<string,ReachabilityLeg> choices,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,CancellationToken token,Dictionary<PointF[],TrackTraffic> byShape)
    {
        var paths=new HashSet<PointF[]>(TrackComparer.Instance);
        if(choices==null || choices.Count==0)return paths;
        foreach(var service in map.MissingServices)
        {
            token.ThrowIfCancellationRequested();
            var serviceChoices=choices.Where(p=>service.Owns(p.Key) && p.Value!=null).ToArray();
            var routes=new Dictionary<ReachabilityLeg,List<PointF[]>>();
            foreach(var pair in serviceChoices)
            {
                var leg=pair.Value;
                if(!FitsAddition(service,pair.Key,leg))continue;
                var rest=serviceChoices.Where(p=>p.Key!=pair.Key).Select(p=>p.Value).ToArray();
                string conflict=MissingService.AdditionJoinConflict(leg,rest);
                if(conflict==JinqinConnection.Message || conflict==ParallelSection.NingguoMessage ||
                    MapCorridors.AdditionConflict(
                    map.RouteGraph??SmartRailGraph.Embedded.Value,service.Train,leg,rest)!=null)continue;
                var pieces=new List<PointF[]>();
                bool complete=RenderPath(leg,geo,trace,pieces);
                routes[leg]=pieces;
                paths.UnionWith(pieces);
                RecordTraffic(byShape,pieces,new[]{service.Train},true);
                appliedAdditions.Add(pair.Key);
                string text=service.Train+" "+leg.From+" → "+leg.To+ReversalNote(leg);
                if(complete && conflict==null)completeAdditions.Add(pair.Key);
                else IncompleteAdditions.Add(text+"　"+TrackNote(leg));
                addedDescriptions.Add(text);
            }
            if(routes.Count>0)StopPlans[service.Key]=new ManualStopPlan(service,routes.Keys,origins);
            foreach(var before in routes)
            foreach(var after in routes)
            {
                if(before.Key.To!=after.Key.From)continue;
                var link=JoinCalls(geo,before.Key,before.Value,after.Key,after.Value);
                paths.UnionWith(link);
                RecordTraffic(byShape,link,new[]{service.Train},true);
            }
        }
        return paths;
    }

    private static ReachabilityLeg Chosen(IDictionary<string,ReachabilityLeg> choices,string key,ReachabilityLeg source,int minutes)
    {
        ReachabilityLeg choice;
        if(choices!=null && choices.TryGetValue(key,out choice) && FitsSection(choice,source.From,source.To,minutes))return choice;
        return null;
    }

    internal static bool FitsSection(ReachabilityLeg choice,string from,string to,int minutes)
    {
        return MatchesInterval(choice,from,to,minutes) && choice.TrackConflict()==null;
    }

    private static bool MatchesInterval(ReachabilityLeg choice,string from,string to,int minutes)
    {
        return choice!=null && choice.From==from && choice.To==to && HasPath(choice) &&
            choice.Via[0]==from && choice.Via[choice.Via.Length-1]==to && FitsMinutes(choice,minutes);
    }

    internal static bool FitsAddition(MissingService service,string key,ReachabilityLeg choice)
    {
        return choice!=null && !String.IsNullOrEmpty(choice.From) && !String.IsNullOrEmpty(choice.To) &&
            MatchesInterval(choice,choice.From,choice.To,-1) && key==service.SectionKey(choice.From,choice.To) &&
            !choice.ForbiddenFor(ParallelSection.RequiresJinghu(service.Train),TrunkRules.For(service)) && Jingjin.Fits(choice,!Jingjin.Local(service)) &&
            choice.TrackConflict()==null && service.MissedCall(choice)==null;
    }

    private ReachabilityLeg[] Shortlist(string from,string to,int minutes,CancellationToken token,
        ReachabilityLeg before=null,ReachabilityLeg after=null,bool requiresJinghu=false,bool excludeJingjin=false,TrunkBan ban=TrunkBan.None)
    {
        var key=Tuple.Create(from,to,minutes,
            before==null ? null : before.Via[before.Lines.Length-1]+"\t"+before.Lines.Last(),
            after==null ? null : after.Via[1]+"\t"+after.Lines[0],requiresJinghu,excludeJingjin,ban);
        ReachabilityLeg[] result;
        if(shortlists.TryGetValue(key,out result))return result;
        var planner=new MapRouteChoices(map.RouteGraph??SmartRailGraph.Embedded.Value,from,to,minutes)
            { RequiresJinghu=requiresJinghu, ExcludeJingjin=excludeJingjin, Ban=ban };
        if(before!=null)planner.Approach=new ReachabilityEdge(before.Via[before.Lines.Length-1],before.To,before.Lines.Last());
        if(after!=null)planner.Exit=new ReachabilityEdge(after.From,after.Via[1],after.Lines[0]);
        var options=planner.BuildOptions(planner.Start,token,true,new MapRouteChoices.SearchNote());
        // An unfinished branch can still supply an alternative. Leave it for review.
        if(options.All(c=>c.Suggested!=null))
            result=planner.DirectPaths().Concat(options.Select(c=>c.Suggested.ToLeg())).Where(p=>FitsSection(p,from,to,minutes))
                .GroupBy(p=>PathKey(p,from)).Select(g=>g.First()).ToArray();
        shortlists.Add(key,result);
        return result;
    }

    // These describe the locked OSM extract, not real-time dispatch status.
    // Keep the text out of the drawing labels and export metadata.
    internal static string TrackNote(ReachabilityLeg leg)
    {
        if(leg==null)return "";
        for(int i=0;i<leg.Lines.Length;i++)
        {
            string a=leg.Via[i], b=leg.Via[i+1], line=leg.Lines[i];
            if(line=="钦北线" && (a=="钦州东" || b=="钦州东"))
                return "钦北旧线部分轨道标为停用或废弃，邕北线另有轨迹。";
            if(line=="西固城线" && ((a=="陈官营" && b=="西固城") || (a=="西固城" && b=="陈官营")))
                return "兰枢环行线靠陈官营一侧的部分旧轨道在底图中标为废弃。";
            if(line=="陇海线" && ((a=="桑园子" && b=="兰州东") || (a=="兰州东" && b=="桑园子")))
                return "桑园子至兰州东的部分陇海旧线在底图中标为废弃。";
        }
        return "";
    }

    private MapRouteIssue ResolveCorridor(ReachabilityLeg source,int minutes,ReachabilityLeg choice,
        ILookup<Tuple<string,string>,ReachabilityLeg> evidence,HashSet<string> graphStations,RailGeography geo,
        Func<string,string,string,PointF[][]> automaticTrace,Func<string,string,string,PointF[][]> selectedTrace,List<PointF[]> sections,CancellationToken token,bool requiresJinghu,
        bool preferPassenger=false,bool excludeJingjin=false,TrunkBan ban=TrunkBan.None)
    {
        var emu=(map.RouteGraph??SmartRailGraph.Embedded.Value).Emu;
        // The same stop pair can also carry regular trains. A peer service
        // or a cached shortlist must not restore its conventional route.
        Func<ReachabilityLeg,bool> allowed=p=>!p.ForbiddenFor(requiresJinghu,ban) && Jingjin.Fits(p,excludeJingjin) && (!preferPassenger || !emu.Conventional(p));
        if(choice!=null && (choice.ForbiddenFor(requiresJinghu,ban) || !Jingjin.Fits(choice,excludeJingjin)))choice=null;
        bool manual=choice!=null;
        var alternatives=source.EqualPaths==null ? new ReachabilityLeg[0] :
            source.EqualPaths.Where(p=>allowed(p) && FitsMinutes(p,minutes) && p.TrackConflict()==null).ToArray();
        ReachabilityLeg leg=source;
        string blocked=source.TrainConflict(requiresJinghu,ban) ?? source.TrackConflictReason ?? source.TrackConflict();
        if(blocked==null && !Jingjin.Fits(source,excludeJingjin))blocked=Jingjin.Message;
        if(blocked==null && preferPassenger && emu.Conventional(source))
            blocked="客专或城际经由未能满足本段的停站、时分或接续条件。";
        bool uncertain=source.Ambiguous || source.TimeRejected || !HasPath(source) || blocked!=null;
        if(uncertain && source.EqualPathsComplete && alternatives.Length==1)
        {
            leg=alternatives[0]; uncertain=false;
        }
        ReachabilityLeg peer=null;
        if (uncertain)
        {
            var other=UniqueCorridor(evidence[StopPair(source.From,source.To)].Where(allowed),source,minutes);
            if(other!=null)
            {
                var match=alternatives.FirstOrDefault(p=>PathKey(p,source.From)==PathKey(other,source.From));
                if(match!=null && source.Ambiguous && source.EqualPathsComplete && !manual &&
                    blocked==null && !source.TimeRejected && ParallelChoice.Compare(alternatives)!=null)
                    peer=match;
                else if(!source.Ambiguous || match!=null){leg=other; uncertain=false;}
            }
        }
        ReachabilityLeg automatic=uncertain ? null : InTrainOrder(leg,source.From);
        if(manual) {leg=choice; uncertain=false;}
        ReachabilityLeg current=manual ? choice : automatic;
        bool complete;
        if (!uncertain)
            complete=RenderWithPassageEdits(current,geo,manual?selectedTrace:automaticTrace,automaticTrace,sections);
        else
        {
            complete=false;
            if(source.Ambiguous && source.EqualPathsComplete && alternatives.Length>=2)
            {
                HashSet<PointF[]> common=null;
                bool same=true;
                foreach(var alternative in alternatives)
                {
                    var pieces=new List<PointF[]>();
                    if(!RenderPath(alternative,geo,selectedTrace,pieces))same=false;
                    if(common==null)common=new HashSet<PointF[]>(pieces,TrackComparer.Instance);
                    else
                    {
                        if(!common.SetEquals(pieces))same=false;
                        common.IntersectWith(pieces);
                    }
                }
                sections.AddRange(common);
                complete=same && common.Count>0;
                if(complete)
                {
                    // Only use fully identified matches as evidence here.
                    // Approximate alignments are compared per service below.
                    var exact=CanonicalTrace(geo.TraceIdentifiedLine,token);
                    complete=alternatives.All(p=>RenderPath(p,geo,exact,new List<PointF[]>()));
                }
                if(complete)
                {
                    uncertain=false;
                    // Give identical rails a stable, editable representation.
                    // CheckCallTurns still validates both ends for each service,
                    // and can repair the previous leg if it used the wrong yard.
                    if(peer!=null)automatic=current=peer;
                    else
                    {
                        string start=StopPair(source.From,source.To).Item1;
                        var representative=alternatives.OrderBy(p=>PathKey(p,start),StringComparer.Ordinal).First();
                        automatic=current=InTrainOrder(representative,source.From);
                    }
                }
                else AddSharedCorridors(alternatives,geo,automaticTrace,sections);
            }
        }
        var absent=new[]{source.From,source.To}.Where(n=>!graphStations.Contains(n)).ToArray();
        bool single=false;
        if(!manual && !complete && absent.Length==0)
        {
            var known=alternatives.Concat(current==null ? new ReachabilityLeg[0] : new[]{current})
                .Select(p=>InTrainOrder(p,source.From)).Where(p=>FitsSection(p,source.From,source.To,minutes))
                .GroupBy(p=>PathKey(p,source.From)).Select(g=>g.First()).Take(2).ToArray();
            var shortlist=known.Length>1 ? null : Shortlist(source.From,source.To,minutes,token,requiresJinghu:requiresJinghu,excludeJingjin:excludeJingjin,ban:ban);
            var paths=shortlist==null ? new ReachabilityLeg[0] : known.Concat(shortlist.Where(allowed))
                .GroupBy(p=>PathKey(p,source.From)).Select(g=>g.First()).Take(2).ToArray();
            if(paths.Length==1)
            {
                single=true;
                if(current==null)
                {
                    automatic=current=paths[0];
                    sections.Clear();
                    complete=RenderPath(current,geo,selectedTrace,sections);
                }
                uncertain=false;
            }
        }
        // The mileage route for an unverified station turn is only a drawing
        // hint. Never publish it in CurrentPath, the shortlist or route evidence.
        var hint=source.DisplayPath ?? (blocked!=null && HasPath(source) ? source : null);
        bool displayOnly=uncertain && !source.TimeRejected && !source.Ambiguous &&
            hint!=null && Jingjin.Fits(hint,excludeJingjin) && !hint.ForbiddenFor(requiresJinghu,ban) && !hint.HasForbiddenTurn() && FitsMinutes(hint,minutes) && sections.Count==0;
        if(displayOnly)
            RenderRuns(hint,geo,automaticTrace,automaticTrace,sections,true);
        var reason=new List<string>();
        if (absent.Length>0) reason.Add("当前客里表没有"+String.Join("、",absent)+"的线路节点。");
        else if (uncertain && blocked!=null) reason.Add(blocked+"请核对其他经由。");
        else if (uncertain) reason.Add(source.Ambiguous && source.EqualPathsComplete && alternatives.Length==0 ?
            "已知同分经由未通过站内接续或运行时分核对。" : source.Ambiguous ? "有多条同等匹配的经由，现有停站证据不足以区分。" :
            source.TimeRejected ? "推算经由与两站间的运行时分不匹配。" : "现有客里表和停站证据未能确定连续经由。");
        if(uncertain && sections.Count>0)reason.Add(displayOnly ?
            "已分段绘制站区两侧可匹配的轨迹。" : "已绘制候选经由共有的轨迹。");
        if (manual) reason.Add("已采用所选经由"+ReversalNote(leg)+"。");
        else if(single)reason.Add("已自动采用唯一候选经由，可手动更改。");
        else if(complete)reason.Add(source.ManualAlternative!=null ?
            "已按动车组默认经由绘制，动集等特殊情况可手动改选普线。" : "此区间已自动绘制，可重新选择经由。");
        if (!complete)
        {
            reason.Add(TrackNote(current));
            string geoProblem=geo.ConnectionProblem(source.From,source.To);
            if (geoProblem.Length>0) reason.Add(geoProblem);
            else if (!uncertain) reason.Add("底图轨迹不全，已保留可匹配的区段。");
        }
        bool canChoose=manual || absent.Length==0;
        if(current!=null && !alternatives.Any(p=>PathKey(p,source.From)==PathKey(current,source.From)))
            alternatives=(new[]{current}).Concat(alternatives).ToArray();
        return new MapRouteIssue { From=source.From, To=source.To, Reason=String.Join("",reason),
            RequiresJinghu=requiresJinghu,ExcludeJingjin=excludeJingjin,Ban=ban,
            TimeRejected=source.TimeRejected, FoldedOptions=source.FoldedOptions, PreferPassenger=preferPassenger, ManualAlternative=source.ManualAlternative ??
                (preferPassenger && HasPath(source) && emu.Conventional(source) ? source : null),
            Minutes=minutes, CanChoose=canChoose, NeedsChoice=uncertain && canChoose, ManualApplied=manual,
            GeometryComplete=complete, DisplayOnly=displayOnly, SingleCandidate=single, Candidates=alternatives, CurrentPath=current, AutomaticPath=automatic,
            PeerPath=peer, CandidatesComplete=source.EqualPathsComplete,
            AllowPreview=source.Ambiguous && !source.TimeRejected && blocked==null };
    }

    private static ReachabilityLeg InTrainOrder(ReachabilityLeg leg,string from)
    {
        if(leg.From==from)return leg;
        var edges=Enumerable.Range(0,leg.Lines.Length).Reverse()
            .Select(i=>new ReachabilityEdge(leg.Via[i+1],leg.Via[i],leg.Lines[i])).ToArray();
        var reversed=new ReachabilityLeg(leg.To,leg.From,edges){ Km=leg.Km, Minutes=leg.Minutes };
        return new ReachabilityLeg(reversed,leg.Anchors.Reverse().ToArray());
    }

    private static Func<string,string,string,PointF[][]> CanonicalTrace(Func<string,string,string,PointF[][]> trace,
        CancellationToken token)
    {
        var paths=new Dictionary<Tuple<string,string,string>,PointF[][]>();
        return (a,b,line)=>{
            token.ThrowIfCancellationRequested();
            var key=String.CompareOrdinal(a,b)<=0 ? Tuple.Create(a,b,line) : Tuple.Create(b,a,line);
            PointF[][] parts;
            if(!paths.TryGetValue(key,out parts))paths.Add(key,parts=trace(key.Item1,key.Item2,line));
            return parts;
        };
    }

    private static bool HasPath(ReachabilityLeg leg) { return leg.Lines.Length>0 && leg.Via.Length==leg.Lines.Length+1; }
    private static bool FitsMinutes(ReachabilityLeg leg,int minutes)
    { return minutes<0 || leg.Km<=0 || GapRoutes.FitsTime(leg.Km,minutes); }
    private static Tuple<string,string> StopPair(string a,string b)
    { return String.CompareOrdinal(a,b)<=0 ? Tuple.Create(a,b) : Tuple.Create(b,a); }

    private static string PathKey(ReachabilityLeg leg,string from)
    {
        bool reverse=leg.From!=from;
        return String.Join("\t",reverse?leg.Via.Reverse():leg.Via)+"\n"+
            String.Join("\t",reverse?leg.Lines.Reverse():leg.Lines);
    }

    private static string ReversalNote(ReachabilityLeg leg)
    {
        string stops=String.Join("、",Enumerable.Range(0,leg.Lines.Length).Where(leg.IsReversal).Select(i=>leg.Via[i]));
        return stops.Length==0 ? "" : "（在"+stops+"换向）";
    }

    private static string ChoiceDescription(ReachabilityLeg leg,SmartRailGraph graph)
    {
        var trains=leg.Trains??new string[0];
        string service=String.Join("、",trains.Take(3))+(trains.Length>3?"等"+trains.Length+"趟":"");
        if(String.IsNullOrEmpty(leg.ChoiceContext))return service;
        var parts=leg.ChoiceContext.Split('/');
        int line;
        if(parts.Length!=2 || !Int32.TryParse(parts[1],out line))return service;
        if(service.Length==0)service=parts[0]+"字头";
        return graph!=null && line>=0 && line<graph.Names.Count ? service+" · 从"+graph.Names[line]+"进入" : service;
    }

    private static ReachabilityLeg UniqueCorridor(IEnumerable<ReachabilityLeg> candidates,ReachabilityLeg source,int minutes)
    {
        ReachabilityLeg result=null;
        string agreed=null;
        foreach(var leg in candidates)
        {
            if(!FitsMinutes(leg,minutes) || leg.TrackConflict()!=null)continue;
            string corridor=PathKey(leg,source.From);
            if(agreed!=null && agreed!=corridor)return null;
            agreed=corridor;
            if(result==null || result.Anchors.Length<leg.Anchors.Length)result=leg;
        }
        return result;
    }

    private static bool RenderPath(ReachabilityLeg leg,RailGeography geo,Func<string,string,string,PointF[][]> trace,
        List<PointF[]> sections)
    { return RenderWithPassageEdits(leg,geo,trace,trace,sections); }

    // Both spans have already been traced independently. Join only the two
    // ends in this station and return the new starting index of the last span.
    private static int JoinRuns(RailGeography geo,string station,List<PointF[]> pieces,int prior,int split)
    {
        if(prior>=split || split>=pieces.Count)return split;
        var link=geo.YardLink(station,pieces,prior,split,pieces,split);
        if(link.Length>0)pieces.InsertRange(split,link);
        return split+link.Length;
    }

    private static bool RenderWithPassageEdits(ReachabilityLeg leg,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,Func<string,string,string,PointF[][]> automatic,List<PointF[]> sections)
    { return RenderRuns(leg,geo,trace,automatic,sections,false); }

    private static bool RenderRuns(ReachabilityLeg leg,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,Func<string,string,string,PointF[][]> automatic,List<PointF[]> sections,
        bool splitConflicts)
    {
        if(!HasPath(leg))return false;
        string[] places=geo.RouteAnchors(leg);
        bool complete=true;
        int previous=sections.Count;
        for(int i=0;i<leg.Lines.Length;)
        {
            int end=i+1;
            // A direct trace between the outer endpoints would bypass the turnback.
            while(end<leg.Lines.Length && leg.Lines[end]==leg.Lines[i] && !leg.IsReversal(end) &&
                  !ParallelSection.IsBoundary(leg.Via[end],leg.Lines[i]) &&
                  (!splitConflicts || StationTrackTurns.Check(leg.Via[end-1],leg.Via[end],leg.Via[end+1],
                      leg.Lines[end-1],leg.Lines[end])!=TrackTurn.NoThrough) &&
                  (leg.ManualEdges==null || leg.ManualEdges[end]==leg.ManualEdges[i]))end++;
            var selected=leg.ManualEdges==null || leg.ManualEdges[i] ? trace : automatic;
            int split=sections.Count;
            if(!AddAnchoredLine(leg,places,i,end,geo,selected,sections))complete=false;
            previous=i>0 && StationTrackTurns.Check(leg.Via[i-1],leg.Via[i],leg.Via[i+1],
                leg.Lines[i-1],leg.Lines[i])!=TrackTurn.NoThrough ?
                JoinRuns(geo,places[i],sections,previous,split) : split;
            i=end;
        }
        return complete;
    }

    // A branch near the end of a run does not invalidate the common approach.
    // Compare the actual junction-to-junction line names rather than just the stops.
    private static void AddSharedCorridors(ReachabilityLeg[] routes,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,List<PointF[]> sections)
    {
        HashSet<Tuple<string,string,string>> shared=null;
        foreach(var route in routes)
        {
            if(!HasPath(route))return;
            var edges=Enumerable.Range(0,route.Lines.Length)
                .Select(i=>Tuple.Create(route.Via[i],route.Lines[i],route.Via[i+1]));
            if(shared==null)shared=new HashSet<Tuple<string,string,string>>(edges); else shared.IntersectWith(edges);
        }
        var first=routes[0];
        string[] places=geo.RouteAnchors(first);
        for(int i=0;i<first.Lines.Length;)
        {
            int end=i;
            while(end<first.Lines.Length && first.Lines[end]==first.Lines[i] &&
                  (end==i || (!first.IsReversal(end) && !ParallelSection.IsBoundary(first.Via[end],first.Lines[i]))) &&
                  shared.Contains(Tuple.Create(first.Via[end],first.Lines[end],first.Via[end+1])))end++;
            if(end>i)AddAnchoredLine(first,places,i,end,geo,trace,sections);
            i=Math.Max(i+1,end);
        }
    }

    private static PointF[][] TraceInLeg(string a,string b,string line,int km,Func<string,string,string,PointF[][]> trace)
    {
        if(a==null || b==null)return new PointF[0][];
        var path=trace(a,b,line);
        return RailGeography.FitsRouteMileage(path,km) ? path : new PointF[0][];
    }

    private static bool AddAnchoredLine(ReachabilityLeg leg,string[] places,int start,int end,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,List<PointF[]> sections)
    {
        // A parent name alone cannot distinguish different branches. Keep the
        // mapped intermediate mileage nodes on the section the train uses.
        bool parentName = geo.MappedParentLine(leg.Lines[start]) != null;
        int[] anchors=Enumerable.Range(start+1,end-start-1).Where(i=>{
            // RouteAnchors has already selected the through track in these yards.
            if(leg.Lines[i]=="襄渝线" && (leg.Via[i]=="白河东" || leg.Via[i]=="白河县"))
                return places[i]!=null;
            if(leg.Via[i]=="滨江" && places[i]==null)return false;
            return leg.Anchors.Contains(leg.Via[i]) || (parentName && places[i]!=null);
        }).ToArray();
        if (anchors.Length==0) return AddLineRun(leg,places,start,end,geo,trace,sections);
        var whole=TraceInLeg(places[start],places[end],leg.Lines[start],leg.Km,trace);
        var locations=new List<PointF>();
        foreach (int i in anchors)
        {
            PointF point;
            if (geo.TryStation(places[i],out point)) locations.Add(point);
        }
        // The platforms can belong to a different mapped track in the same station.
        // Keep a continuous route if its geometry already passes all called stations.
        if (whole.Length>0 && locations.Count==anchors.Length)
        {
            // trace caches geometry from the ordinally first endpoint in each pair.
            if (String.CompareOrdinal(places[start],places[end])>0) locations.Reverse();
            if (PassesInOrder(whole,locations)) { sections.AddRange(whole); return true; }
        }
        bool complete=true;
        int previous=start,prior=sections.Count;
        foreach (int i in anchors.Concat(new[]{end}))
        {
            int split=sections.Count;
            if (!AddLineRun(leg,places,previous,i,geo,trace,sections)) complete=false;
            prior=JoinRuns(geo,places[previous],sections,prior,split);
            previous=i;
        }
        return complete;
    }

    private static bool PassesInOrder(PointF[][] pieces,List<PointF> stations)
    {
        int next=0;
        foreach (var piece in pieces)
            for (int i=1;i<piece.Length;i++)
            {
                var p=stations[next];
                // Local tangent plane in kilometres, with a station-yard tolerance.
                double sx=111.32*Math.Cos(p.Y*Math.PI/180);
                double ax=(piece[i-1].X-p.X)*sx, ay=(piece[i-1].Y-p.Y)*111.2;
                double dx=(piece[i].X-piece[i-1].X)*sx, dy=(piece[i].Y-piece[i-1].Y)*111.2;
                double length=dx*dx+dy*dy;
                double t=length==0 ? 0 : Math.Max(0,Math.Min(1,-(ax*dx+ay*dy)/length));
                double x=ax+t*dx, y=ay+t*dy;
                if (x*x+y*y<=.35*.35 && ++next==stations.Count) return true;
            }
        return false;
    }

    private static bool AddLineRun(ReachabilityLeg leg,string[] places,int start,int end,RailGeography geo,
        Func<string,string,string,PointF[][]> trace,List<PointF[]> sections)
    {
        string line=leg.Lines[start];
        var whole=TraceInLeg(places[start],places[end],line,leg.Km,trace);
        if (whole.Length>0) { sections.AddRange(whole); return true; }
        // Some settlement junctions have no mapped coordinates. On one line we
        // can still follow real rails between the identified stations either side.
        int previous=-1,prior=sections.Count;
        bool complete=true;
        for (int i=start;i<=end;i++)
        {
            if (places[i]==null) continue;
            if (previous<0 && i!=start) complete=false;
            if (previous>=0)
            {
                var part=TraceInLeg(places[previous],places[i],line,leg.Km,trace);
                if (part.Length==0)
                {
                    complete=false;
                    int split=sections.Count;
                    sections.AddRange(geo.TraceToGap(places[previous],places[i],line,leg.Km));
                    prior=JoinRuns(geo,places[previous],sections,prior,split);
                }
                else
                {
                    int split=sections.Count;
                    sections.AddRange(part);
                    prior=JoinRuns(geo,places[previous],sections,prior,split);
                }
            }
            previous=i;
        }
        return complete && previous==end;
    }

    private Pin MakePin(string name)
    {
        if(map.IsTrainMap)return TrainPin(name);
        string[] from, to;
        if (!map.TrainsByStop.TryGetValue(name,out from)) from = new string[0];
        if (!map.InboundTrainsByStop.TryGetValue(name,out to)) to = new string[0];
        var p = new Pin { Name = name, Trains = from.Length + to.Length };
        if (origins.Contains(name)) { p.Kind="本站"; p.Color=Ink; }
        else if (from.Length>0 && to.Length>0) { p.Kind="双向"; p.Color=Both; }
        else if (from.Length>0 || to.Length>0) { p.Kind=SingleLabel; p.Color=Single; }
        else { p.Kind="方向待核"; p.Color=Muted; }
        p.Hint = name + " · " + p.Kind;
        foreach (var group in map.EvidenceFor(name,false))
            p.Hint += "\n" + group.Key + "出发：" + String.Join("、",group.Value);
        foreach (var group in map.EvidenceFor(name,true))
            p.Hint += "\n到达" + group.Key + "：" + String.Join("、",group.Value);
        return p;
    }

    private Pin TrainPin(string name)
    {
        // A loop may call twice and a train number may change en route.
        // Membership is by selected timetable, never by number of calls.
        var served=map.Trips.Where(t=>t.Rows.Any(r=>r.Station==name)).ToArray();
        string kind=map.Trips.Length==1 ? "停靠" : served.Length==2 ? "往返都停" : "单停";
        var hint=new StringBuilder(name+" · "+kind);
        foreach(var trip in served)
        {
            foreach(var row in trip.Rows.Where(r=>r.Station==name))
            {
                hint.Append("\n").Append(trip.Train);
                if(row.Train!=trip.Train)hint.Append("（本站 ").Append(row.Train).Append("）");
                if(map.Trips.Length==2 && map.Trips[0].Day!=map.Trips[1].Day)
                    hint.Append("  ").Append(trip.Day.ToString("yyyy-MM-dd",Inv)).Append(trip.Complete?" 始发":" 查询");
                if(!String.IsNullOrEmpty(row.Arrival))hint.Append("  到 ").Append(row.Arrival);
                if(!String.IsNullOrEmpty(row.Departure))hint.Append("  开 ").Append(row.Departure);
            }
        }
        return new Pin { Name=name,Kind=kind,Trains=served.Length,Color=kind=="单停"?Single:Both,Hint=hint.ToString() };
    }

    private static double Merc(double lat)
    {
        lat = Math.Min(82,Math.Max(-82,lat));
        return Math.Log(Math.Tan(Math.PI/4 + lat*Math.PI/360))*180/Math.PI;
    }
    private PointF Project(PointF coord)
    {
        return new PointF((float)(field.Left + (coord.X-west)*scale),(float)(field.Top + (north-Merc(coord.Y))*scale));
    }
    private PointF Inverse(double x,double y)
    {
        double mercY = north - (y-field.Top)/scale;
        return new PointF((float)(west+(x-field.Left)/scale),
            (float)((2*Math.Atan(Math.Exp(mercY*Math.PI/180))-Math.PI/2)*180/Math.PI));
    }

    private void SetExtent(IEnumerable<PointF[]> paths,CancellationToken token)
    {
        double minX=180,maxX=-180,minY=90,maxY=-90;
        Action<PointF> add = p => { minX=Math.Min(minX,p.X); maxX=Math.Max(maxX,p.X);
            minY=Math.Min(minY,p.Y); maxY=Math.Max(maxY,p.Y); };
        foreach(var n in stations) add(n.Geo);
        foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            foreach(var p in path) add(p);
        }
        if (maxX < minX) { minX=73; maxX=135; minY=18; maxY=54; }
        double centerX=(minX+maxX)/2, y1=Merc(minY), y2=Merc(maxY), centerY=(y1+y2)/2;
        double spanX=Math.Max(.18,maxX-minX), spanY=Math.Max(.16,y2-y1);
        int longest=stations.Count>350 ? 2800 : stations.Count>85 ? 2050 : 1510;
        double aspect=Math.Max(.83,Math.Min(1.85,spanX/spanY));
        int width=(int)Math.Round(longest*Math.Min(1,aspect));
        int height=(int)Math.Round(width/aspect);
        field=new RectangleF(Margin,AddHeader(width),width,height);
        scale=Math.Min(width/(spanX*1.17+.012),height/(spanY*1.20+.012));
        west=centerX-width/(2*scale); north=centerY+height/(2*scale);
    }

    private static IEnumerable<Point> TrackCells(RectangleF bounds)
    {
        const int cellSize=64;
        for(int y=(int)Math.Floor(bounds.Top/cellSize);y<=(int)Math.Floor(bounds.Bottom/cellSize);y++)
            for(int x=(int)Math.Floor(bounds.Left/cellSize);x<=(int)Math.Floor(bounds.Right/cellSize);x++)
                yield return new Point(x,y);
    }

    private void AddTrack(List<Stroke> target,PointF[] coords,float tol,Dictionary<PointF[],TrackTraffic> byShape=null)
    {
        if (coords==null || coords.Length<2) return;
        var points = new List<PointF>();
        PointF last=coords[0];
        for(int i=0;i<coords.Length;i++)
        {
            PointF p=coords[i];
            if (i!=0 && i+1!=coords.Length && Math.Abs(p.X-last.X)<tol && Math.Abs(p.Y-last.Y)<tol) continue;
            points.Add(Project(p)); last=p;
        }
        if(points.Count<2)return;
        var stroke=MakeStroke(points.ToArray(),null,0);
        target.Add(stroke);
        if(byShape==null || !byShape.TryGetValue(coords,out stroke.Traffic))return;
        foreach(var cell in TrackCells(stroke.Bounds))
        {
            List<Stroke> group;
            if(!hoverTracks.TryGetValue(cell,out group))hoverTracks.Add(cell,group=new List<Stroke>());
            group.Add(stroke);
        }
    }
    private static Stroke MakeStroke(PointF[] points,string color,float width)
    {
        float minX=points[0].X,maxX=minX,minY=points[0].Y,maxY=minY;
        foreach(var p in points) { minX=Math.Min(minX,p.X);maxX=Math.Max(maxX,p.X);minY=Math.Min(minY,p.Y);maxY=Math.Max(maxY,p.Y); }
        return new Stroke { Points=points, Bounds=RectangleF.FromLTRB(minX-5,minY-5,maxX+5,maxY+5),Color=color,Width=width };
    }
    private void Line(float x,float y,float endX,float endY,string color,float width)
    {
        lines.Add(MakeStroke(new[]{new PointF(x,y),new PointF(endX,endY)},color,width));
    }
    private void Text(float x,float y,string value,float size,string color,bool bold=false,bool halo=false,string hint=null)
    {
        labels.Add(new Label { X=x,Y=y,Text=value,Size=size,Color=color,Bold=bold,Halo=halo,Hint=hint });
    }

    private float StationList(float top,float width,string heading,string[] names)
    {
        const int size=17, rowHeight=27;
        float y=top;
        string row=heading;
        foreach(string name in names)
        {
            string next=row==heading || row.Length==0 ? row+name : row+"、"+name;
            if (row!=heading && Estimate(next,size)>width)
            {
                Text(Margin,y,row,size,Muted);
                y+=rowHeight;
                next=name;
            }
            row=next;
        }
        Text(Margin,y,row,size,Muted);
        return y+rowHeight-top;
    }
    private static double Nice(double v)
    {
        double p=Math.Pow(10, Math.Floor(Math.Log10(v))), n=v/p;
        return (n>=5 ? 5 : n>=2 ? 2 : 1)*p;
    }
    private static FontFamily StationTitleFamily()
    {
        foreach (string name in new[]{"LiSu","隶书","STLiti","华文隶书","Microsoft YaHei UI"})
        {
            try { return new FontFamily(name); }
            catch (ArgumentException) { } // Optional Chinese fonts vary by Windows installation.
        }
        return FontFamily.GenericSansSerif;
    }

    private void AddTitleRow(List<string> names,GraphicsPath path,List<float> dots,float y,float width,
        bool last,GraphicsPath suffix)
    {
        var suffixBounds=suffix.GetBounds();
        RectangleF ink=path.GetBounds();
        // Reserve the same clear distance between the two glyph outlines,
        // independent of font bearings, station count or title wrapping.
        float scale=Math.Min(1,Math.Max(1,width-(last ? TitleGap : 0))/
            Math.Max(1,ink.Width+(last ? suffixBounds.Width : 0)));
        if(path.PointCount>0)
        {
            // LiSu's middle-dot glyph is oversized. Center a small round mark
            // on the ink, independent of the installed Chinese font.
            const float dot=StationTitleSize*.14f;
            foreach(float center in dots)
                path.AddEllipse(center-dot/2,ink.Y+(ink.Height-dot)/2,dot,dot);
            float dy=map.IsTrainMap ? 0 : suffixBounds.Y+(suffixBounds.Height-ink.Height)/2-ink.Top;
            using(var position=new Matrix(scale,0,0,scale,Margin-scale*ink.X,y+scale*dy))
                path.Transform(position);
            labels.Add(new Label { X=Margin,Y=y,Size=StationTitleSize*scale,Text=String.Join(StationSeparator,names),
                Color=TitleRed,Outline=path.PathData });
        }
        if(last)
        {
            float x=Margin+ink.Width*scale+TitleGap;
            using(var right=(GraphicsPath)suffix.Clone())
            using(var position=new Matrix(scale,0,0,scale,x-suffixBounds.Left*scale,y))
            {
                right.Transform(position);
                labels.Add(new Label { X=x,Y=y,Size=TitleSize*scale,Text=TitleSuffix,
                    Color=Ink,Bold=true,Outline=right.PathData });
            }
        }
    }

    private static float TrainSuffixX(string code,FontFamily family,StringFormat format,float inkRight)
    {
        // A narrow final digit such as 1 has a large right side bearing. Keep
        // part of it in addition to the minimum gap before the Chinese glyph.
        using(var font=new Font(family,StationTitleSize,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var bitmap=new Bitmap(1,1))
        using(var metrics=Graphics.FromImage(bitmap))
        {
            metrics.PageUnit=GraphicsUnit.Pixel;
            metrics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAlias;
            float advance=metrics.MeasureString(code,font,PointF.Empty,format).Width;
            return inkRight+TitleSize*.1f+Math.Max(0,advance-inkRight)/3f;
        }
    }

    private float AddHeader(int width)
    {
        var counts=stations.Concat(missing).GroupBy(p=>p.Kind).ToDictionary(g=>g.Key,g=>g.Count());
        int both, single;
        counts.TryGetValue("双向",out both);
        counts.TryGetValue(SingleLabel,out single);
        var entries=new List<Tuple<string,string,string>>();
        if(map.IsTrainMap)
        {
            if(map.Trips.Length==1)entries.Add(Tuple.Create("停靠",Both,"停靠 "+map.Stops.Length));
            else
            {
                counts.TryGetValue("往返都停",out both);
                counts.TryGetValue("单停",out single);
                entries.Add(Tuple.Create("往返都停",Both,"往返都停 "+both));
                entries.Add(Tuple.Create("单停",Single,"单停 "+single));
            }
        }
        else
        {
            entries.Add(Tuple.Create("本站",Ink,Combined ? "所选站 "+origins.Count : "本站"));
            entries.Add(Tuple.Create("双向",Both,"双向 "+both));
            entries.Add(Tuple.Create(SingleLabel,Single,"单向 "+single));
        }
        float legendWidth=entries.Sum(s=>Estimate(s.Item3,21)+22)+(entries.Count-1)*32;
        float x=Margin+width-legendWidth+11;
        float available=x-Margin-40, extra=0;
        var row=new List<string>();
        var dots=new List<float>();
        const float spacing=StationTitleSize*.75f;
        var names=titleStations;
        using (var family=StationTitleFamily())
        using (var suffixFont=new Font("Microsoft YaHei UI",TitleSize,FontStyle.Bold,GraphicsUnit.Pixel))
        using (var suffixFamily=suffixFont.FontFamily)
        using (var suffix=new GraphicsPath())
        using (var path=new GraphicsPath())
        using (var format=StringFormat.GenericTypographic)
        {
            suffix.AddString(TitleSuffix,suffixFamily,(int)suffixFont.Style,TitleSize,PointF.Empty,format);
            var suffixBounds=suffix.GetBounds();
            for(int i=0;i<names.Length;i++)
            using(var name=new GraphicsPath())
            {
                if(map.IsTrainMap)
                {
                    // Keep the larger number centered, but set 次 on the same baseline
                    // and in the same type as 列车路径图. TitleGap follows the red 次.
                    string code=map.Trips[i].Train;
                    name.AddString(code,suffixFamily,(int)suffixFont.Style,StationTitleSize,PointF.Empty,format);
                    var number=name.GetBounds();
                    float dy=suffixBounds.Y+(suffixBounds.Height-number.Height)/2-number.Top;
                    using(var center=new Matrix(1,0,0,1,0,dy))name.Transform(center);
                    float suffixX=TrainSuffixX(code,suffixFamily,format,number.Right);
                    name.AddString("次",suffixFamily,(int)suffixFont.Style,TitleSize,new PointF(suffixX,0),format);
                }
                else name.AddString(names[i],family,(int)FontStyle.Regular,StationTitleSize,PointF.Empty,format);
                RectangleF bounds=name.GetBounds();
                float trailing=i==names.Length-1 ? suffixBounds.Width+TitleGap : 0;
                var existing=path.GetBounds();
                if(row.Count>0 && existing.Width+spacing+bounds.Width+trailing>available)
                {
                    AddTitleRow(row,path,dots,22+extra,available,false,suffix);
                    extra+=56;
                    available=width;
                    row.Clear();
                    dots.Clear();
                    path.Reset();
                }
                if(row.Count>0)
                {
                    dots.Add(existing.Right+spacing/2);
                    using(var move=new Matrix(1,0,0,1,existing.Right+spacing-bounds.Left,0))
                        name.Transform(move);
                }
                path.AddPath(name,false);
                row.Add(names[i]);
            }
            AddTitleRow(row,path,dots,22+extra,available,true,suffix);
        }
        subtitleY=83+extra;
        if(map.IsTrainMap)
        {
            string[] captions=map.Trips.Select(t=>(map.Trips.Length==2 ? t.Train+"   " : "")+
                t.Rows[0].Station+" → "+t.Rows[t.Rows.Count-1].Station+"   ·   "+
                t.Day.ToString("yyyy-MM-dd",Inv)+(t.Complete ? " 始发" : " 已查区间")).ToArray();
            string line=String.Join("       |       ",captions);
            if(captions.Length==2 && Estimate(line,19)>width)
            {
                Text(Margin,subtitleY,captions[0],19,Muted);
                extra+=30;
                subtitleY+=30;
                line=captions[1];
            }
            Text(Margin,subtitleY,line,19,Muted);
        }
        foreach(var item in entries)
        {
            // The identical marker geometry is used in the map and its key.
            legend.Add(new Pin { Kind=item.Item1,Color=item.Item2,Pixel=new PointF(x,63) });
            Text(x+17,47,item.Item3,21,Ink,true);
            x+=Estimate(item.Item3,21)+54;
        }
        return MapTop+extra;
    }

    private void FrameLabels()
    {
        double step=Nice(Math.Max(.02,field.Width/scale/3.5));
        PointF upper=Inverse(field.Left,field.Top), lower=Inverse(field.Right,field.Bottom);
        for(double lon=Math.Ceiling(upper.X/step)*step;lon<lower.X;lon+=step)
        {
            float px=Project(new PointF((float)lon,lower.Y)).X;
            if (px<field.Left+15 || px>field.Right-80) continue;
            Line(px,field.Top,px,field.Bottom,"#c6cec3",.65f);
            Text(px+4,field.Top+5,lon.ToString("0.##",Inv)+"°E",13,Muted,false,true);
        }
        for(double lat=Math.Ceiling(lower.Y/step)*step;lat<upper.Y;lat+=step)
        {
            float py=Project(new PointF(upper.X,(float)lat)).Y;
            if(py<field.Top+33 || py>field.Bottom-50) continue;
            Line(field.Left,py,field.Right,py,"#c6cec3",.65f);
            Text(field.Left+6,py+3,lat.ToString("0.##",Inv)+"°N",13,Muted,false,true);
        }
        float nx=field.Right-32, ny=field.Top+48;
        Line(nx,ny+23,nx,ny-8,Ink,2);
        Line(nx,ny-8,nx-5,ny+3,Ink,2); Line(nx,ny-8,nx+5,ny+3,Ink,2);
        Text(nx-7,ny-32,"N",17,Ink,true,true);
        float lx=field.Left+22, ly=field.Bottom-19;
        double kmPerPx=111.32*Math.Cos(Inverse(lx,ly).Y*Math.PI/180)/scale;
        double km=Nice(kmPerPx*Math.Min(190,field.Width*.15f)); float length=(float)(km/kmPerPx);
        Line(lx,ly,lx+length,ly,Ink,3); Line(lx,ly-6,lx,ly+2,Ink,2); Line(lx+length,ly-6,lx+length,ly+2,Ink,2);
        Text(lx,ly-29,km<1 ? (km*1000).ToString("0",Inv)+" m" : km.ToString("0.#",Inv)+" km",16,Ink,true,true);
        occupied.Add(new RectangleF(lx-5,ly-32,length+15,42));
        occupied.Add(new RectangleF(nx-16,ny-33,35,62));
    }

    private readonly List<Pin> legend=new List<Pin>();
    private void StationLabels(CancellationToken token)
    {
        foreach(var n in stations)
            occupied.Add(new RectangleF(n.Pixel.X-7,n.Pixel.Y-7,14,14));
        foreach(var n in stations.OrderByDescending(p=>p.Kind=="本站").ThenByDescending(p=>p.Trains))
        {
            token.ThrowIfCancellationRequested();
            bool origin=n.Kind=="本站";
            int fs=origin ? 27 : 21;
            float w=Estimate(n.Name,fs)+10, h=fs+8, x=n.Pixel.X, y=n.Pixel.Y;
            float gap=origin ? 15 : 10;
            RectangleF[] places = {
                new RectangleF(x+gap,y-h/2,w,h),new RectangleF(x-gap-w,y-h/2,w,h),
                new RectangleF(x-w/2,y-h-gap,w,h),new RectangleF(x-w/2,y+gap,w,h),
                new RectangleF(x+gap,y-h-gap,w,h),new RectangleF(x-gap-w,y+gap,w,h),
                new RectangleF(x-gap-w,y-gap-h,w,h),new RectangleF(x+gap,y+gap,w,h)};
            foreach(var box in places)
            {
                if (!field.Contains(box) || occupied.Overlaps(box)) continue;
                n.Tag=box; occupied.Add(box);
                Text(box.X+4,box.Y+1,n.Name,fs,origin ? Ink : "#264047",origin,true,n.Hint);
                break;
            }
            if(origin && n.Tag.IsEmpty)
            {
                RectangleF box=RectangleF.Empty;
                for(int offset=2;offset<=10 && box.IsEmpty;offset++)
                    foreach(int dirY in new[]{-1,1})
                    {
                        foreach(int dirX in new[]{1,-1})
                        {
                            var candidate=new RectangleF(Math.Min(field.Right-w-5,Math.Max(field.Left+5,dirX>0?x+20:x-w-20)),
                                Math.Min(field.Bottom-h-5,Math.Max(field.Top+32,y+dirY*offset*h)),w,h);
                            if(!occupied.Overlaps(candidate)) {box=candidate; break;}
                        }
                        if(!box.IsEmpty) break;
                    }
                if(box.IsEmpty) continue;
                Line(x,y,box.Left+5,box.Bottom-3,Ink,1.3f);
                n.Tag=box; occupied.Add(box);
                Text(box.X+4,box.Y+1,n.Name,fs,Ink,true,true,n.Hint);
            }
        }
    }

    private static float Estimate(string s,int size)
    { return s.Sum(c=>c<128 ? size*.65f : size); }

    private void FinishLayout()
    {
        // Share the map, legend and title. A background save must never change
        // the labels or scroll extent of the live preview, even temporarily.
        exportLabels.AddRange(labels);
        if(!map.IsTrainMap)
        {
            string date=map.Day.ToString("yyyy 年 MM 月 dd 日",Inv);
            exportLabels.Add(new Label { X=Margin,Y=subtitleY,Text=date,Size=19,Color=Muted });
            Text(Margin,subtitleY,date + "     ·     已核对 " + map.Checked + " / " + map.Total
                + (Combined ? " 条车站记录     ·     取得 " + map.DistinctServices : " 趟     ·     取得 " + map.Matched)
                + " 份全程表" + (map.Stopped || map.Checked<map.Total || map.BoardFailures.Length>0 ? "     ·     部分结果" : ""),19,Muted);
        }
        float top=field.Bottom+20;
        ExportSize=AddCredits(exportLabels,top,false);
        Size=AddCredits(labels,PreviewNotes(top),true);
    }

    private float PreviewNotes(float y)
    {
        string key=map.Trips.Length==2 ? "实心圆表示往返都停，空心圆表示仅一趟停靠。" :
            map.IsTrainMap ? "圆点表示列车停靠站。" : "单向表示当日仅查到一个方向的直达车次。";
        Text(Margin,y,"青蓝色实线表示列车经由，灰线为铁路底图。"+key,17,Ink);
        y+=33;
        if(map.Trips.Any(t=>!t.Complete))
        {
            Text(Margin,y,"仅按已查到的停站绘制，未查到的停站可能影响图中统计。",17,Muted);
            y+=28;
        }
        if(AddedRouteCount>0)
        {
            Text(Margin,y,"补录车次按已接通的始发站、终到站和手动勾选的中间停站统计。",17,Muted);
            y+=28;
            y+=StationList(y,field.Width,"人工新增 "+AddedRouteCount+" 段　",addedDescriptions.ToArray());
        }
        if(Combined)
        {
            Text(Margin,y,"双向按所选车站合并统计，去程与回程可在不同的所选车站上下车。",17,Ink);
            y+=31;
            if(map.Checked>map.Matched)
            {
                Text(Margin,y,"已核对的记录中，"+(map.Checked-map.Matched)+" 条未取得可核实的全程表。",17,Muted);
                y+=27;
            }
        }
        if(map.BoardFailures.Length>0) y+=StationList(y,field.Width,"未取得车站时刻表  ",map.BoardFailures);
        string status="标绘 " + stations.Count(n=>n.Kind!="本站") + " 站";
        if(map.CorrectedServices>0)status+="    ·    "+map.CorrectedServices+" 趟车已人工修正起讫站";
        int selected=RouteIssues.Count(i=>i.ManualApplied);
        if(selected>0) status+="    ·    "+selected+" 段采用人工选择的经由";
        int hidden=stations.Count(n=>n.Tag.IsEmpty);
        if(hidden>0) status+="    ·    "+hidden+" 个密集点可悬停查看站名";
        Text(Margin,y,status,16,Muted);
        return y+31;
    }

    private const string RailGoUrl="https://railgo.dev";
    private const string GtfsUrl="https://github.com/wensimehrp/chinese-railway-gtfs";
    private const string AttributionUrl="https://creativecommons.org/licenses/by/4.0/";

    private Size AddCredits(List<Label> target,float y,bool preview)
    {
        // Keep links visible in raster images as well as clickable in SVG.
        target.Add(new Label { X=Margin,Y=y,Size=18,Bold=true,Color=Ink,
            Text="时刻表来源  RailGo  "+RailGoUrl,Url=RailGoUrl });
        y+=30;
        target.Add(new Label { X=Margin,Y=y,Size=16,Color=Ink,
            Text="时刻表与补充站点整理自 "+GtfsUrl,Url=GtfsUrl });
        target.Add(new Label { X=Margin+640,Y=y,Size=16,Color=Muted,
            Text="CC BY 4.0  "+AttributionUrl,Url=AttributionUrl });
        y+=27;
        // The narrowest map has a 1,253 px field, including room for the 3D credit.
        target.Add(new Label { X=Margin,Y=y,Size=15,Color=Muted,
            Text="铁路 © OpenStreetMap contributors · ODbL 1.0",Url="https://www.openstreetmap.org/copyright" });
        target.Add(new Label { X=Margin+375,Y=y,Size=15,Color=Muted,
            Text="底图来源 "+RailGeography.SourceLabel,Url=RailGeography.SourceUrl });
        if(relief!=null)target.Add(new Label { X=Margin+782,Y=y,Size=15,Color=Muted,
            Text="地形 Natural Earth",Url="https://www.naturalearthdata.com/" });
        else if(preview)target.Add(new Label { X=Margin+782,Y=y,Size=15,Color=Muted,Text="本图使用平面底色" });
        if(!preview)elevationCredit=new Label { X=Margin+945,Y=y,Size=15,Color=Muted,
            Text="高程 GMT / SRTM15+ V2.7（Tozer 等）" };
        return new Size((int)field.Right+Margin,(int)y+46);
    }

    internal string Describe(Point point) {return DescribeAt(point,1);}

    internal string DescribeAt(PointF point,float viewScale)
    {
        var named=stations.FirstOrDefault(n=>!n.Tag.IsEmpty && n.Tag.Contains(point));
        if(named!=null) return named.Hint;
        var pins=String.Join("\n\n",stations.Where(n=>Math.Abs(n.Pixel.X-point.X)<10 && Math.Abs(n.Pixel.Y-point.Y)<10)
            .OrderBy(n=>Math.Abs(n.Pixel.X-point.X)+Math.Abs(n.Pixel.Y-point.Y)).Take(4).Select(n=>n.Hint));
        if(pins.Length>0 || !field.Contains(point))return pins;

        // Keep a few screen pixels of pick tolerance around the painted stroke.
        // Highlighted lines may share a track, or run side by side below pixel resolution.
        float radius=1.6f+Math.Min(40f,3.5f/viewScale);
        var area=new RectangleF(point.X-radius,point.Y-radius,2*radius,2*radius);
        var seen=new HashSet<Stroke>();
        var hits=new List<KeyValuePair<float,TrackTraffic>>();
        float nearest=radius;
        foreach(var cell in TrackCells(area))
        {
            List<Stroke> group;
            if(!hoverTracks.TryGetValue(cell,out group))continue;
            foreach(var stroke in group)
            {
                if(!seen.Add(stroke) || !stroke.Bounds.IntersectsWith(area))continue;
                float distance=DistanceToTrack(stroke.Points,point);
                if(distance>radius)continue;
                nearest=Math.Min(nearest,distance);
                hits.Add(new KeyValuePair<float,TrackTraffic>(distance,stroke.Traffic));
            }
        }
        if(hits.Count==0)return "";
        var matches=hits.Where(h=>h.Key<=nearest+Math.Min(1f,0.5f/viewScale)).Select(h=>h.Value).Distinct().ToArray();
        if(matches.Length==1)return matches[0].Hint;
        var shared=new TrackTraffic();
        foreach(var match in matches)
        {
            shared.Trains.UnionWith(match.Trains);
            shared.Added.UnionWith(match.Added);
            shared.Preview.UnionWith(match.Preview);
        }
        shared.Preview.ExceptWith(shared.Trains);
        return shared.Hint;
    }

    private static float DistanceToTrack(PointF[] path,PointF point)
    {
        float best=float.MaxValue;
        for(int i=1;i<path.Length;i++)
        {
            var start=path[i-1];
            float dx=path[i].X-start.X,dy=path[i].Y-start.Y;
            float px=point.X-start.X,py=point.Y-start.Y;
            float length=dx*dx+dy*dy;
            float t=length>0 ? Math.Max(0,Math.Min(1,(px*dx+py*dy)/length)) : 0;
            px-=t*dx; py-=t*dy;
            best=Math.Min(best,px*px+py*py);
        }
        return (float)Math.Sqrt(best);
    }
    private static Color C(string value) { return ColorTranslator.FromHtml(value); }

    private static PointF[] OriginDiamond(Pin n,float r)
    {
        float x=n.Pixel.X,y=n.Pixel.Y;
        return new[]{ new PointF(x,y-r),new PointF(x+r,y),new PointF(x,y+r),new PointF(x-r,y) };
    }

    private static float WhiteCenter(Pin n)
    { return n.Kind==SingleLabel || n.Kind=="单停" ? 3.8f : n.Kind=="本站" ? 2.2f : 0; }

    private static void DrawPin(Graphics g,Pin n)
    {
        float r=n.Kind=="本站" ? 11 : 7.5f;
        RectangleF box=new RectangleF(n.Pixel.X-r,n.Pixel.Y-r,2*r,2*r);
        using(var fill=new SolidBrush(C(n.Color)))
        using(var shadow=new SolidBrush(Color.FromArgb(78,39,50,45)))
        using(var edge=new Pen(Color.White,2.1f))
        {
            g.FillEllipse(shadow,box.X+1.6f,box.Y+3.1f,box.Width,box.Height);
            if(n.Kind=="本站") {var shape=OriginDiamond(n,r);g.FillPolygon(fill,shape);g.DrawPolygon(edge,shape);}
            else {g.FillEllipse(fill,box);g.DrawEllipse(edge,box.X,box.Y,box.Width,box.Height);}
            float center=WhiteCenter(n);
            if(center>0) g.FillEllipse(Brushes.White,n.Pixel.X-center,n.Pixel.Y-center,center*2,center*2);
        }
    }

    private static void Strokes(Graphics g,IEnumerable<Stroke> set,RectangleF visible,string color,float width)
    {
        using(var pen=new Pen(C(color),width){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
        {
            foreach(var stroke in set)
                if(visible.IntersectsWith(stroke.Bounds)) g.DrawLines(pen,stroke.Points);
        }
    }

    internal void Draw(Graphics g,Rectangle clip)
    {
        DrawLayout(g,Rectangle.Intersect(clip,new Rectangle(Point.Empty,Size)),labels);
    }

    internal void DrawExport(Graphics g,bool perspective=false)
    {
        IEnumerable<Label> captions=exportLabels;
        if(perspective)captions=captions.Concat(new[]{ elevationCredit });
        DrawLayout(g,new Rectangle(Point.Empty,ExportSize),captions);
    }

    private void DrawLayout(Graphics g,Rectangle clip,IEnumerable<Label> captions)
    {
        if(clip.Width<=0 || clip.Height<=0) return;
        var state=g.Save();
        var fonts=new Dictionary<int,Font>();
        try
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.SetClip(clip,CombineMode.Intersect);
            using(var paper=new SolidBrush(C(Paper))) g.FillRectangle(paper,clip);
            if(field.IntersectsWith(clip))
            {
                var inside=g.Save();
                try
                {
                    g.SetClip(field,CombineMode.Intersect);
                    using(var paper=new SolidBrush(C(Field))) g.FillRectangle(paper,field);
                    if(relief!=null)
                        using(var bytes=new MemoryStream(relief,false))
                        using(var img=Image.FromStream(bytes)) g.DrawImage(img,field);
                    foreach(var l in lines.Where(l=>l.Width<1)) Strokes(g,new[]{l},clip,l.Color,l.Width);
                    Strokes(g,network,clip,"#a4afa8",1.05f);
                    var shade=g.Save();
                    g.TranslateTransform(1,2.1f);
                    Strokes(g,tracks,clip,"#8d9f96",5.2f);
                    g.Restore(shade);
                    Strokes(g,tracks,clip,"#fff9e9",5.6f);
                Strokes(g,tracks,clip,"#186275",RouteWidth);
                    foreach(var l in lines.Where(l=>l.Width>=1)) Strokes(g,new[]{l},clip,l.Color,l.Width);
                    foreach(var n in stations.OrderBy(p=>p.Kind=="本站"))
                        if(n.Pixel.X>=clip.Left-12 && n.Pixel.X<=clip.Right+12 && n.Pixel.Y>=clip.Top-12 && n.Pixel.Y<=clip.Bottom+12)
                            DrawPin(g,n);
                }
                finally{g.Restore(inside);}
                using(var border=new Pen(C("#aab7aa"),1)) g.DrawRectangle(border,field.X,field.Y,field.Width,field.Height);
            }
            if(clip.Top<MapTop) foreach(var n in legend) DrawPin(g,n);
            using(var format=StringFormat.GenericTypographic)
            using(var halo=new Pen(C("#fbfaf3"),4.3f){LineJoin=LineJoin.Round})
            foreach(var label in captions)
            {
                if(label.Y>clip.Bottom || label.Y+label.Size*2<clip.Top ||
                    label.X>clip.Right || label.X+label.Text.Length*label.Size+20<clip.Left) continue;
                if(label.Outline!=null)
                {
                    using(var path=new GraphicsPath(label.Outline.Points,label.Outline.Types))
                    using(var brush=new SolidBrush(C(label.Color)))g.FillPath(brush,path);
                    continue;
                }
                int key=(int)(label.Bold ? -label.Size : label.Size);
                Font font;
                if(!fonts.TryGetValue(key,out font))
                    fonts[key]=font=new Font("Microsoft YaHei UI",label.Size,label.Bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
                using(var brush=new SolidBrush(C(label.Color)))
                {
                    if(label.Halo)
                    {
                        using(var p=new GraphicsPath())
                        {
                            p.AddString(label.Text,font.FontFamily,(int)font.Style,label.Size,new PointF(label.X,label.Y),format);
                            g.DrawPath(halo,p); g.FillPath(brush,p);
                        }
                    }
                    else g.DrawString(label.Text,font,brush,new PointF(label.X,label.Y),format);
                }
            }
        }
        finally {foreach(var font in fonts.Values) font.Dispose();g.Restore(state);}
    }

    internal void SavePng(string path)
    {
        if(!FitsPng) throw new InvalidOperationException("图幅较大，请选择 SVG 格式保存完整地图。");
        int mult=(long)ExportSize.Width*ExportSize.Height*4<=24000000 && ExportSize.Height<=14000 ? 2 : 1;
        WriteFile(path,stream=>{
            using(var img=new Bitmap(ExportSize.Width*mult,ExportSize.Height*mult,PixelFormat.Format24bppRgb))
            {
                img.SetResolution(96*mult,96*mult);
                using(var g=Graphics.FromImage(img))
                { g.ScaleTransform(mult,mult); DrawExport(g); }
                img.Save(stream,ImageFormat.Png);
            }
        });
    }

    private static string F(double value){return value.ToString("0.#",Inv);}
    private static string Esc(string value){return SecurityElement.Escape(value);}
    // Export the title's visible glyphs so its typeface survives opening the SVG on another device.
    private static string SvgGlyphs(PathData data)
    {
        var d=new StringBuilder();
        for(int i=0;i<data.Types.Length;i++)
        {
            int kind=data.Types[i] & (int)PathPointType.PathTypeMask;
            bool curve=kind==(int)PathPointType.Bezier3;
            d.Append(kind==(int)PathPointType.Start ? 'M' : curve ? 'C' : 'L');
            int end=curve ? i+2 : i;
            for(int j=i;j<=end;j++)
                d.Append(F(data.Points[j].X)).Append(',').Append(F(data.Points[j].Y)).Append(' ');
            i=end;
            if((data.Types[i] & (int)PathPointType.CloseSubpath)!=0)d.Append('Z');
        }
        return d.ToString();
    }
    private static string Points(PointF[] points)
    {
        var str=new StringBuilder(points.Length*12);
        foreach(var p in points) str.Append(F(p.X)).Append(',').Append(F(p.Y)).Append(' ');
        return str.ToString();
    }
    private static void SvgTrack(StreamWriter w,Stroke stroke)
    {
        w.WriteLine("<polyline points=\"{0}\"/>",Points(stroke.Points));
    }
    private static void SvgPin(StreamWriter w,Pin n)
    {
        float r=n.Kind=="本站"?11:7.5f;
        w.WriteLine("<g><title>{0}</title>",Esc(n.Hint??n.Kind));
        w.WriteLine("<ellipse cx=\"{0}\" cy=\"{1}\" rx=\"{2}\" ry=\"{2}\" fill=\"#27322d\" opacity=\".30\"/>",F(n.Pixel.X+1.6),F(n.Pixel.Y+3.1),F(r));
        if(n.Kind=="本站") w.WriteLine("<polygon points=\"{0}\" fill=\"{1}\" stroke=\"white\" stroke-width=\"2.1\"/>",Points(OriginDiamond(n,r)),n.Color);
        else w.WriteLine("<circle cx=\"{0}\" cy=\"{1}\" r=\"{2}\" fill=\"{3}\" stroke=\"white\" stroke-width=\"2.1\"/>",F(n.Pixel.X),F(n.Pixel.Y),F(r),n.Color);
        float center=WhiteCenter(n);
        if(center>0) w.WriteLine("<circle cx=\"{0}\" cy=\"{1}\" r=\"{2}\" fill=\"white\"/>",F(n.Pixel.X),F(n.Pixel.Y),F(center));
        w.WriteLine("</g>");
    }
    private static void SvgLine(StreamWriter w,Stroke l)
    {
        w.WriteLine("<polyline points=\"{0}\" fill=\"none\" stroke=\"{1}\" stroke-width=\"{2}\"/>",Points(l.Points),l.Color,F(l.Width));
    }

    internal void SaveSvg(string path)
    {
        WriteFile(path,stream=>{
            using(var w=new StreamWriter(stream,new UTF8Encoding(false),65536,true))
            {
                w.WriteLine("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{0}\" height=\"{1}\" viewBox=\"0 0 {0} {1}\" font-family=\"Microsoft YaHei UI,Microsoft YaHei,sans-serif\">",ExportSize.Width,ExportSize.Height);
                w.WriteLine("<title>{0}</title>",Esc(Title));
                w.WriteLine("<metadata>Railway geometries © OpenStreetMap contributors (ODbL 1.0), {0}: {1} . Timetables: RailGo {2} . Timetables and additional station coordinates adapted from {3} (CC BY 4.0, {4}). Terrain: https://www.naturalearthdata.com/ .</metadata>",
                    Esc(RailGeography.SourceLabel),Esc(RailGeography.SourceUrl),RailGoUrl,GtfsUrl,AttributionUrl);
                w.WriteLine("<rect width=\"100%\" height=\"100%\" fill=\"{0}\"/>",Paper);
                string box=" x=\""+F(field.X)+"\" y=\""+F(field.Y)+"\" width=\""+F(field.Width)+"\" height=\""+F(field.Height)+"\"";
                w.WriteLine("<defs><clipPath id=\"map\"><rect"+box+"/></clipPath><g id=\"route\">");
                // Thousands of short track pieces can share the same service list.
                // One reusable SVG group per list keeps large exports interactive.
                var trafficGroups=tracks.GroupBy(t=>t.Traffic==null ? "" : t.Traffic.Hint,StringComparer.Ordinal).ToArray();
                for(int i=0;i<trafficGroups.Length;i++)
                {
                    w.WriteLine("<g id=\"track{0}\">",i);
                    foreach(var track in trafficGroups[i])SvgTrack(w,track);
                    w.WriteLine("</g>");
                }
                w.WriteLine("</g></defs><g clip-path=\"url(#map)\"><rect"+box+" fill=\""+Field+"\"/>");
                if(relief!=null) w.WriteLine("<image"+box+" preserveAspectRatio=\"none\" xlink:href=\"data:image/jpeg;base64,"+Convert.ToBase64String(relief)+"\"/>");
                foreach(var l in lines.Where(l=>l.Width<1)) SvgLine(w,l);
                w.WriteLine("<g fill=\"none\" stroke=\"#a4afa8\" stroke-width=\"1.05\" stroke-linejoin=\"round\">");
                foreach(var t in network) SvgTrack(w,t);
                w.WriteLine("</g><g fill=\"none\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><use xlink:href=\"#route\" transform=\"translate(1 2.1)\" stroke=\"#8d9f96\" stroke-width=\"5.2\"/><use xlink:href=\"#route\" stroke=\"#fff9e9\" stroke-width=\"5.6\"/><g stroke=\"#186275\" stroke-width=\"3.1\">");
                for(int i=0;i<trafficGroups.Length;i++)
                {
                    string hint=trafficGroups[i].Key;
                    w.WriteLine("<use xlink:href=\"#track{0}\">{1}</use>",i,hint.Length==0 ? "" : "<title>"+Esc(hint)+"</title>");
                }
                w.WriteLine("</g></g>");
                foreach(var l in lines.Where(l=>l.Width>=1)) SvgLine(w,l);
                foreach(var pin in stations.OrderBy(p=>p.Kind=="本站")) SvgPin(w,pin);
                w.WriteLine("</g><rect"+box+" fill=\"none\" stroke=\"#aab7aa\"/>");
                foreach(var pin in legend) SvgPin(w,pin);
                foreach(var l in exportLabels)
                {
                    if(l.Outline!=null)
                    {
                        w.WriteLine("<path fill=\"{0}\" fill-rule=\"evenodd\" d=\"{1}\"><title>{2}</title></path>",
                            l.Color,SvgGlyphs(l.Outline),Esc(l.Text));
                        continue;
                    }
                    string halo=l.Halo?" paint-order=\"stroke\" stroke=\"#fbfaf3\" stroke-width=\"4.3\" stroke-linejoin=\"round\"":"";
                    if(l.Url!=null) w.WriteLine("<a xlink:href=\"{0}\">",Esc(l.Url));
                    w.WriteLine("<text x=\"{0}\" y=\"{1}\" fill=\"{2}\" font-size=\"{3}\" font-weight=\"{4}\"{5}>{6}{7}</text>",
                        F(l.X),F(l.Y+l.Size*1.03),l.Color,F(l.Size),l.Bold?"bold":"normal",halo,
                        l.Hint==null?"":"<title>"+Esc(l.Hint)+"</title>",Esc(l.Text));
                    if(l.Url!=null) w.WriteLine("</a>");
                }
                w.WriteLine("</svg>");
            }
        });
    }

    private static void WriteFile(string path,Action<Stream> write)
    {
        string target=Path.GetFullPath(path);
        string temporary=Path.Combine(Path.GetDirectoryName(target),Path.GetRandomFileName());
        try
        {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) write(stream);
            if(File.Exists(target)) File.Replace(temporary,target,null);
            else File.Move(temporary,target);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}
