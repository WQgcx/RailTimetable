using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

// 京津联络线 (京津所—天津西) belongs to the 廊坊 approach, not the intercity.
internal static class Jingjin
{
    internal const string Main="京津城际线", Link="南仓城际高速联络线";
    internal const string Message="本车超出京津城际运行范围，且此段没有相符的公布票价和时分依据。";
    private static readonly string[] Coast={"北京南","亦庄","武清","南仓所","天津","军粮城北","塘沽","滨海"};
    private static readonly string[] West={"北京南","亦庄","武清","南仓所","天津西"};

    internal static bool IsLine(string line)
    { return line==Main || line==Link || line=="京津城际" || line=="京津城际铁路"; }

    private static bool Ordered(string[] nodes,IEnumerable<string> names)
    {
        int last=-1,step=0;
        foreach(string station in names)
        {
            int i=Array.IndexOf(nodes,station);
            if(i<0)return false;
            if(last>=0)
            {
                if(i==last || (step!=0 && Math.Sign(i-last)!=step))return false;
                step=Math.Sign(i-last);
            }
            last=i;
        }
        return true;
    }

    // Include published ends even when only an intermediate part of a run
    // was opened. 天津—滨海 and express runs skipping stops are legitimate.
    internal static bool Local(string origin,string destination,IEnumerable<string> calls)
    {
        var names=calls.ToList();
        if(names.Count==0)return false;
        if(!String.IsNullOrEmpty(origin) && names[0]!=origin)names.Insert(0,origin);
        if(!String.IsNullOrEmpty(destination) && names.Last()!=destination)names.Add(destination);
        return names.Count>=2 && (Ordered(Coast,names) || Ordered(West,names));
    }

    internal static bool Local(MissingService m)
    { return Local(m.Origin,m.Destination,m.Calls.Select(c=>c.Station)); }

    internal static bool Fits(ReachabilityLeg leg,bool exclude)
    {
        if(leg==null || !leg.Lines.Any(IsLine))return true;
        return !exclude && leg.Lines.All(IsLine) && (Ordered(Coast,leg.Via) || Ordered(West,leg.Via));
    }

    // Only the quoted, dated interval may override the through-service
    // restriction. Correcting a terminus must invalidate stale evidence.
    internal static bool Exclude(ReachabilityMap map,ReachabilityService service,ReachabilitySection section)
    {
        if(!service.ExcludeJingjin)return false;
        JinghaFares.Plan plan;
        return map.FarePlans==null || !map.FarePlans.TryGetValue(service.Key,out plan) ||
            !plan.Intercity || !plan.Matches(service) || !plan.Keys.Contains(section.Key);
    }

    private static bool Terminal(string name) { return name=="天津" || name=="天津西"; }

    internal static bool Relevant(MapRun run)
    {
        return run.Calls.Any(c=>c.Station=="北京南") && run.Calls.Any(c=>Terminal(c.Station));
    }

    // Apply the allowance once to the whole interval, including dwell.
    // Each terminal and stop count retains its own observed time range.
    internal static bool FitsTime(bool west,int stops,int minutes)
    {
        const int margin=3;
        int min,max;
        switch(stops)
        {
            case 0: min=west?32:30; max=west?37:38; break;
            case 1: min=west?39:37; max=west?49:44; break;
            case 2: min=west?46:44; max=west?46:47; break;
            default: return false;
        }
        return minutes>=min-margin && minutes<=max+margin;
    }

    private static int Clock(string time,int day)
    {
        DateTime value;
        if(time==null || time.Length<5 || day<0 || day>30 || !DateTime.TryParseExact(time.Substring(0,5),
            "HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out value))return -1;
        return day*1440+value.Hour*60+value.Minute;
    }

    internal static JinghaFares.Plan Resolve(SmartRailGraph graph,RouteFares fares,
        ReachabilityService service,RailRow[] rows,CancellationToken token)
    {
        int bj=Array.FindIndex(rows,c=>c.Station=="北京南");
        if(bj<0 || rows.Count(c=>c.Station=="北京南")!=1)return null;
        // A through service can call at both terminals. Only the nearer
        // one in timetable order can bound the intercity leg.
        int left=Array.FindLastIndex(rows,bj,c=>Terminal(c.Station));
        int right=Array.FindIndex(rows,bj,c=>Terminal(c.Station));
        if((left<0)==(right<0))return null;
        int tj=left>=0 ? left : right;
        int start=Math.Min(bj,tj),end=Math.Max(bj,tj);
        bool west=rows[tj].Station=="天津西";
        if(!Ordered(west?West:Coast,rows.Skip(start).Take(end-start+1).Select(c=>c.Station)))return null;
        // A booked stop on the intercity already identifies a local train.
        if(!service.ExcludeJingjin && end-start>1)return null;
        int leave=Clock(rows[start].Departure,rows[start].DepartureDay);
        int arrive=Clock(rows[end].Arrival,rows[end].ArrivalDay);
        if(leave<0 || arrive<=leave)return null;
        int elapsed=arrive-leave;
        bool timeFits=FitsTime(west,end-start-1,elapsed);
        if(service.ExcludeJingjin && !timeFits)return null;
        int amount=fares.JingjinSecondSeat(rows[start],rows[end],timeFits,token);
        if(amount==0)return null;
        bool intercity=amount==RouteFares.IntercitySecond;
        var route=new JinghaFares.Corridor(graph,"北京南");
        if(intercity)
        {
            if(!timeFits || !route.Append(Main,west?"南仓所":"天津") ||
                (west && !route.Append(Link,"天津西")))return null;
        }
        else
        {
            if(service.ExcludeJingjin || end-start!=1 || !route.Append("京沪高速线","京津所") ||
                !route.Append("京津联络线","天津西") || (!west && !route.Append("津秦高速线","天津")))return null;
        }
        string price="二等座 "+(amount/10m).ToString("0.#",CultureInfo.InvariantCulture)+" 元";
        if(intercity)price+="、一等座 "+(RouteFares.IntercityFirst/10m).ToString("0.#",CultureInfo.InvariantCulture)+" 元";
        var plan=route.Split(service,start,end-start,bj>tj,
            "按手动核对的公布票价（"+price+"）和区间用时 "+elapsed+
            " 分钟，推断经"+(intercity?"京津城际线":"廊坊走京沪高速线")+"。");
        if(plan!=null){plan.Intercity=intercity;plan.QuotedService=service;}
        return plan;
    }
}
