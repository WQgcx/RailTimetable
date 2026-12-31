using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

internal static class StationCatalog
{
    private static readonly Dictionary<string, string> ByName =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ByCode =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> FormerNames =
        new Dictionary<string, string>(StringComparer.Ordinal);
    internal sealed class Entry
    {
        internal string Name, Code, Pinyin, Initials;
        internal string DisplayName { get { return Code.StartsWith("@",StringComparison.Ordinal) ? GraphLabel(Name) : Name; } }
        public override string ToString() { return Code.StartsWith("@", StringComparison.Ordinal) ? DisplayName : Name + "   " + Code; }
    }

    private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

    static StationCatalog()
    {
        using (var stream = typeof(StationCatalog).Assembly.GetManifestResourceStream("stations.tsv"))
        {
            if (stream == null)
                throw new InvalidDataException("程序缺少车站名录。");

            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length != 2 || parts[0].Length == 0 || !IsTelecode(parts[1]))
                        throw new InvalidDataException("车站名录格式错误。");
                    ByName.Add(parts[0], parts[1]);
                    ByCode.Add(parts[1], parts[0]);
                }
            }
        }
        using (var stream = typeof(StationCatalog).Assembly.GetManifestResourceStream("station-renames.tsv"))
        {
            if (stream == null) throw new InvalidDataException("程序缺少车站更名表。");
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var fields = line.Split('\t');
                    if (fields.Length != 2 || fields[0].Length == 0 || !ByCode.ContainsKey(fields[1]) || ByName.ContainsKey(fields[0]))
                        throw new InvalidDataException("车站更名表与办客站名录不符。");
                    FormerNames.Add(fields[0], fields[1]);
                }
            }
        }
        using (var stream = typeof(StationCatalog).Assembly.GetManifestResourceStream("station-pinyin.tsv"))
        {
            var keys = new Dictionary<string, string[]>();
            if (stream != null)
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var parts = line.Split('\t');
                        if (parts.Length == 3) keys.Add(parts[0], parts);
                    }
                }
            foreach (var station in ByName)
            {
                string[] key;
                keys.TryGetValue(station.Value, out key);
                Entries.Add(station.Value, new Entry { Name = station.Key, Code = station.Value,
                    Pinyin = key == null ? "" : key[1], Initials = key == null ? "" : key[2] });
            }
        }
    }

    internal static Entry[] FeedEntries = new Entry[0];
    internal static Entry[] Suggest(string input)
    {
        return MatchEntries(Entries.Values.Concat(FeedEntries), input);
    }

    internal static Entry ForGraphNode(string code)
    {
        Entry entry;
        if (Entries.TryGetValue(code, out entry)) return entry;
        return new Entry { Code = code, Name = code.StartsWith("@", StringComparison.Ordinal) ? code.Substring(1) : code,
            Pinyin = "", Initials = "" };
    }

    // Keep graph keys, stored constraints and track checks in their original
    // spelling. Only the displayed name expands the mileage-table abbreviation.
    internal static string GraphLabel(string name)
    {
        if(String.IsNullOrEmpty(name) || ByName.ContainsKey(name))return name;
        // The mileage list uses bare labels for these two verified junctions.
        if(name=="刘集" || name=="桥南")return name+"线路所";
        if(name=="夏官营客所")return "夏官营客车线路所";
        if(!name.EndsWith("所",StringComparison.Ordinal) || name.EndsWith("线路所",StringComparison.Ordinal))return name;
        return name.Substring(0,name.Length-1)+"线路所";
    }

    private static string MileageSpelling(string name)
    {
        if(name=="刘集线路所" || name=="桥南线路所")return name.Substring(0,name.Length-3);
        if(name=="夏官营客车线路所" || name=="夏官营客车所")return "夏官营客所";
        return name.EndsWith("线路所",StringComparison.Ordinal) ? name.Substring(0,name.Length-3)+"所" : name;
    }

    internal static string GraphInterval(string from,string to)
    { return GraphLabel(from)+" → "+GraphLabel(to); }

    internal static string GraphName(string input,Func<string,bool> exists)
    {
        string value=(input??"").Trim();
        if(exists(value))return value;
        value=value.Normalize(NormalizationForm.FormKC).Replace("(线路节点)","（线路节点）");
        if(exists(value))return value;
        if(value.EndsWith("所",StringComparison.Ordinal))
        {
            string shorter=MileageSpelling(value);
            if(exists(shorter))return shorter;
            string full=GraphLabel(shorter);
            if(exists(full))return full;
        }
        if(value.EndsWith("站",StringComparison.Ordinal))
        {
            string bare=value.Substring(0,value.Length-1).TrimEnd();
            if(exists(bare) && GraphLabel(bare)==bare)return bare;
        }
        return PublishedName(value);
    }

    internal static Entry GraphEntry(KeyValuePair<string,string> pair)
    {
        var e=ForGraphNode(pair.Value);
        return e.Name==pair.Key ? e : new Entry {Name=pair.Key,Code=e.Code,Pinyin=e.Pinyin,Initials=e.Initials};
    }

    internal static Entry[] MatchEntries(IEnumerable<Entry> entries, string input)
    {
        string key = (input ?? "").Trim().Normalize(NormalizationForm.FormKC)
            .Replace("(线路节点)","（线路节点）").ToLowerInvariant();
        if (key.Length == 0) return new Entry[0];
        if(key.EndsWith("站",StringComparison.Ordinal))
        {
            var exact=entries.Where(s=>s.Name==key).ToArray();
            if(exact.Length>0)return exact;
            string bare=PublishedName(key.Substring(0,key.Length-1));
            var station=entries.Where(s=>s.Name==bare && s.DisplayName==bare).ToArray();
            if(station.Length>0)return station;
        }
        key=PublishedName(key);
        string fullKey=GraphLabel(MileageSpelling(key));
        return entries.Select(s => new { Station = s, Rank = MatchRank(s, key, fullKey) })
            .Where(s => s.Rank >= 0).OrderBy(s => s.Rank).ThenBy(s => s.Station.Name.Length)
            .ThenBy(s => s.Station.Name, StringComparer.Ordinal).Select(s => s.Station).ToArray();
    }

    private static int MatchRank(Entry s, string key,string fullKey)
    {
        if (s.Name == key || s.Code.Equals(key, StringComparison.OrdinalIgnoreCase)) return 0;
        if(s.Code.StartsWith("@",StringComparison.Ordinal))
        {
            string full=s.DisplayName;
            if(full==key || full==fullKey)return 0;
            if(full.StartsWith(key,StringComparison.Ordinal))return 1;
            if(full.Contains(key))return 2;
        }
        if (s.Name.StartsWith(key, StringComparison.Ordinal) || s.Pinyin == key || s.Initials == key) return 1;
        if (s.Name.Contains(key)) return 2;
        if (s.Pinyin.StartsWith(key, StringComparison.Ordinal) || s.Initials.StartsWith(key, StringComparison.Ordinal)
            || s.Code.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return 3;
        return -1;
    }

    private static bool IsTelecode(string text)
    {
        if (text.Length != 3)
            return false;
        foreach (char c in text)
            if (!(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z'))
                return false;
        return true;
    }

    public static string Resolve(string input)
    {
        string station = PublishedName((input ?? "").Normalize(NormalizationForm.FormKC));
        if (station.Length == 0)
            throw new ArgumentException("请输入车站名称或三位电报码。");
        string code;
        if (ByName.TryGetValue(station, out code))
            return code;
        if (station.EndsWith("站", StringComparison.Ordinal))
            station = station.Substring(0, station.Length - 1).TrimEnd();
        if (ByName.TryGetValue(station, out code) || FormerNames.TryGetValue(station, out code))
            return code;
        if (IsTelecode(station))
            return station.ToUpperInvariant();
        throw new ArgumentException("车站名录中没有“" + input.Trim() + "”。请检查站名，或输入三位电报码。");
    }

    public static string NameFor(string code)
    {
        string name;
        return code != null && ByCode.TryGetValue(code.Trim(), out name) ? name : code;
    }

    internal static string CurrentName(string name)
    {
        string code;
        return FormerNames.TryGetValue(name, out code) ? ByCode[code] : name;
    }

    // Unknown mileage-only nodes keep their original identity. Only verified
    // former names can be promoted to a passenger telecode in a saved graph.
    internal static string CurrentNode(string node)
    {
        switch(node)
        {
            case "@杨家塝线路所": case "@呼家村线路所": case "@岳家村线路所":
            case "@杜家村线路所": case "@米宁庄线路所": case "@京福线路所":
            case "@上饶线路所": case "@清凉线路所": case "@曹坊线路所": case "@耿湾线路所":
            case "@牛王北线路所": case "@汪家庄线路所": case "@兰花坡线路所": case "@秦祺村线路所":
            case "@草金线路所": case "@小团山线路所": case "@苏家线路所":
                return node.Substring(0,node.Length-3)+"所";
        }
        string code;
        if (node == null || !node.StartsWith("@", StringComparison.Ordinal)) return node;
        string old = node.Substring(1);
        if (FormerNames.TryGetValue(old, out code)) return code;
        // A saved graph may already use the corrected spelling as a mileage-only node.
        if (ByName.TryGetValue(old, out code) && FormerNames.ContainsValue(code)) return code;
        return node;
    }

    // Some published timetables pad short Chinese names between characters.
    // Only collapse that padding if the result is an exact catalog station.
    internal static string PublishedName(string name)
    {
        string value = (name ?? "").Trim();
        if (ByName.ContainsKey(value)) return value;
        string compact = value.Any(char.IsWhiteSpace) ? new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray()) : value;
        string current = CurrentName(compact);
        if (ByName.ContainsKey(current)) return current;
        if (compact.EndsWith("站", StringComparison.Ordinal))
        {
            string bare = CurrentName(compact.Substring(0,compact.Length-1));
            if (ByName.ContainsKey(bare)) return bare;
        }
        return value;
    }

    internal static IEnumerable<string> Codes { get { return ByCode.Keys; } }
    internal static bool ContainsName(string name) { return ByName.ContainsKey(name); }
}
