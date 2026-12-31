using System;
using System.IO;
using System.IO.Compression;
using System.Text;

// Only the bundled topology is selectable. No external snapshots or update state.
internal sealed class SettlementDataStore
{
    internal static readonly SettlementDataStore Default = new SettlementDataStore();
    internal SmartRailGraph GraphFor(string version) { return SmartRailGraph.Embedded.Value; }
    private const string Separator = "\n# mileage\n";
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    internal const string FirstStationRevision = "+stations1";
    internal const string SecondStationRevision = "+stations2";
    internal const string ThirdStationRevision = "+stations3";
    internal static readonly Lazy<SmartRailGraph> NationalEmbedded =
        new Lazy<SmartRailGraph>(() => LoadEmbeddedCopy("rail-national.tsv.gz"));
    internal static readonly Lazy<SmartRailGraph> BeforeYixing =
        new Lazy<SmartRailGraph>(() => LoadEmbeddedCopy("rail-pre-yixing.tsv.gz"));
    internal static readonly Lazy<SmartRailGraph> BeforeReview =
        new Lazy<SmartRailGraph>(() => LoadEmbeddedCopy("rail-pre-review.tsv.gz"));

    private static SmartRailGraph LoadEmbeddedCopy(string filename)
    {
        using (var stream = typeof(SettlementDataStore).Assembly.GetManifestResourceStream(filename))
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(new GZipStream(stream, CompressionMode.Decompress), Utf8))
            {
                string text = reader.ReadToEnd();
                int split = text.IndexOf(Separator, StringComparison.Ordinal);
                if (split <= 0) return null;
                string topology = text.Substring(0, split);
                using (var km = new StringReader(text.Substring(split + Separator.Length)))
                {
                    var distances = MileageRouting.Read(topology, km);
                    return distances == null ? null : new SmartRailGraph(topology, distances, null);
                }
            }
        }
    }

}
