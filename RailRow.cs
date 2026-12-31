using System;
using System.Linq;
using System.Globalization;

public sealed class RailRow
{
    internal bool IsRailGo { get; set; }
    public string TrainNo { get; set; }
    public bool InferredRenumbering { get; set; }
    public string StationCode { get; set; }
    internal RailRow Copy() { return (RailRow)MemberwiseClone(); }
    internal DateTime? OriginDate { get; set; }
    internal int ArrivalDay { get; set; }
    internal int DepartureDay { get; set; }
    internal bool TrainCodeFromRequest { get; set; }
    internal bool FromStopList { get; set; }
    internal bool ManualMapEndpoint { get; set; }
    public string Train { get; set; }
    public string Station { get; set; }
    public string Arrival { get; set; }
    public string Departure { get; set; }
    private string origin = "";
    private string destination = "";
    public string Origin { get { return origin; } set { origin = EndpointName(value); } }
    public string Destination { get { return destination; } set { destination = EndpointName(value); } }

    private static string EndpointName(string name)
    {
        string value = (name ?? "").Trim();
        return value.All(c => char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation)
            ? "" : value;
    }
}
