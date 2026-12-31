using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// Costs use hundredths of an equivalent kilometre. Mileage is measured; the
// transfer and train-class preferences only affect which candidate path is tried.
internal sealed class MileageRouting
{
    private sealed class Line
    {
        internal string Name;
        internal int[] Km;
        internal bool PassengerDedicated;
    }

    private readonly List<Line> lines = new List<Line>();
    internal int TransferCost { get { return 800; } }

    internal static MileageRouting ForTopology(string topology)
    {
        using (var stream = typeof(MileageRouting).Assembly.GetManifestResourceStream("rail-mileage.tsv"))
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return Read(topology, reader);
        }
    }

    internal static MileageRouting Read(string topology, TextReader distances)
    {
        topology = topology.Replace("\r\n", "\n");
        string digest;
        using (var sha = SHA256.Create())
            digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(topology))).Replace("-", "");
        if (!string.Equals(distances.ReadLine(), "# topology-sha256 " + digest, StringComparison.OrdinalIgnoreCase))
            return null;

        var result = new MileageRouting();
        using (var reader = new StringReader(topology))
        {
            string row;
            while ((row = reader.ReadLine()) != null)
            {
                if (row.Length == 0 || row[0] == '#') continue;
                string[] stops = row.Split('\t');
                string data = distances.ReadLine();
                if (data == null) return null;
                string[] fields = data.Split('\t');
                if (fields.Length != stops.Length || fields[0] != stops[0] || fields.Length < 3) return null;
                int[] km = new int[fields.Length - 1];
                for (int i = 0; i < km.Length; ++i)
                    if (!int.TryParse(fields[i+1], NumberStyles.None, CultureInfo.InvariantCulture, out km[i])
                        || km[i] < 0 || (i > 0 && km[i] < km[i-1])) return null;
                string name = fields[0];
                result.lines.Add(new Line { Name = name, Km = km,
                    PassengerDedicated = IsPassengerDedicated(name) });
            }
        }
        return result.lines.Count > 0 && distances.ReadLine() == null ? result : null;
    }

    private static bool IsPassengerDedicated(string name)
    {
        // 虹安 is the direct passenger approach from 虹桥 to 沪宁 at 安亭北.
        return name=="虹安线" || name.Contains("客专") || name.Contains("高速") || name.Contains("高铁") || name.Contains("城际");
    }

    private static int ClassFactor(bool dedicated, string train)
    {
        char type = string.IsNullOrEmpty(train) ? '\0' : char.ToUpperInvariant(train[0]);
        if (!dedicated && type == 'G') return 115;
        if (!dedicated && (type == 'C' || type == 'D')) return 107;
        if (dedicated && (type == 'Z' || type == 'T' || type == 'K' || char.IsDigit(type))) return 125;
        return 100;
    }

    internal static bool MatchesTrainClass(string line, string train)
    {
        return ClassFactor(IsPassengerDedicated(line), train) == 100;
    }

    internal int StepCost(int lineIndex, int from, int to, string train, string preferredLine)
    {
        Line line = lines[lineIndex];
        int factor = ClassFactor(line.PassengerDedicated, train);
        if (line.Name == preferredLine) factor -= 18;
        // Distinct stations can have the same rounded kilometre. Keep that edge
        // traversable with a strictly positive cost.
        return Math.Max(1, Math.Abs(line.Km[to] - line.Km[from]) * factor);
    }

    internal int Distance(int lineIndex, int from, int to)
    {
        return Math.Abs(lines[lineIndex].Km[to] - lines[lineIndex].Km[from]);
    }

    // Only the two known bad spans together identify the old mileage.
    // Keep both outer stations fixed, including in reversed downloads.
    internal void CorrectInterval(int index,int mid,int step,int before,int after,int revised)
    {
        int[] km = lines[index].Km;
        if (Distance(index,mid-step,mid) == before && Distance(index,mid,mid+step) == after &&
            revised > 0 && revised < before+after)
            km[mid] = km[mid-step] + step*revised;
    }

    internal void RemovePoint(int index, int position)
    {
        var points = new List<int>(lines[index].Km);
        points.RemoveAt(position);
        lines[index].Km = points.ToArray();
    }

    internal void AlignInterval(int index,int start,int step,MileageRouting source,int row,int first)
    {
        int[] km = lines[index].Km;
        for (int j=1; j<=2; ++j)
            km[start+j*step] = km[start] + step*source.Distance(row,first,first+j);
    }

    internal void AppendLink(string name,int km)
    {
        lines.Add(new Line {Name=name,Km=new[]{0,km}});
    }

    internal void InsertJunction(int line,int start,int distance)
    {
        var km=new List<int>(lines[line].Km);
        km.Insert(start+1,km[start]+distance);
        lines[line].Km=km.ToArray();
    }

    internal void AppendFrom(MileageRouting source, int index)
    {
        Line line = source.lines[index];
        lines.Add(new Line { Name=line.Name, Km=(int[])line.Km.Clone(), PassengerDedicated=line.PassengerDedicated });
    }

    internal void ExtendEnd(int index,bool prepend,MileageRouting source,int row,int start,int end)
    {
        var old=lines[index].Km;
        int count=Math.Abs(end-start), step=Math.Sign(end-start);
        var result=new int[old.Length+count];
        int offset=prepend?count:0;
        int shift=prepend?Math.Max(0,source.Distance(row,start,end)-old[0]):0;
        for(int k=0;k<old.Length;k++)result[k+offset]=old[k]+shift;
        for(int n=1;n<=count;n++)
        {
            int amount=source.Distance(row,start,start+n*step);
            if(prepend)result[count-n]=result[count]-amount;
            else result[old.Length-1+n]=old[old.Length-1]+amount;
        }
        lines[index].Km=result;
    }

    // Keep every downloaded kilometre. Only interpolate the new intermediate
    // junctions within an existing, otherwise unbroken interval.
    internal void SplitInterval(int index, int at, MileageRouting source, int sourceIndex, int first, int last)
    {
        var km = new List<int>(lines[index].Km);
        int span = source.Distance(sourceIndex, first, last);
        int start = km[at], length = km[at+1] - start, step = Math.Sign(last-first);
        for (int i=first+step; i!=last; i+=step)
        {
            double fraction = (double)source.Distance(sourceIndex, first, i) / span;
            km.Insert(++at, start + (int)Math.Round(fraction * length));
        }
        lines[index].Km = km.ToArray();
    }
}
