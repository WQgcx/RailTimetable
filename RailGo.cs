using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// RailGo V2, https://api.railgo.dev/ . Only a user opening one train may call this.
// Station boards and whole-station maps are assembled locally.
internal static class RailGo
{
    private const string Endpoint = "https://rg-api.zenglingkun.cn/api/v2/getTrainMain";
    private const int MaxBytes = 512 * 1024;
    private const int TimeoutMs = 12000;
    private static readonly Regex Number = new Regex(@"\A[A-Z]{0,2}[0-9]{1,6}\z");
    private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
    private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>();
    private static DateTime nextRequest, cooldown;
    private static int backoffSeconds = 60;

    private sealed class Entry
    {
        internal DateTime Until;
        internal List<RailRow> Rows;
        internal List<RailRow> Read()
        {
            if (Rows == null) throw new InvalidOperationException("RailGo 暂无可核实的全程表，请稍后再试。");
            return Rows.Select(row => row.Copy()).ToList();
        }
    }

    internal static async Task<List<RailRow>> QueryAsync(string code, DateTime day, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PublicPeriod.Require(day);
        code = (code ?? "").Trim().ToUpperInvariant();
        if (!Number.IsMatch(code)) throw new ArgumentException("请输入单个车次号，如 Z164。");
        string prefix = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string key = prefix + "|" + code;
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try {
            PublicPeriod.Require(day);
            DateTime now = DateTime.UtcNow;
            foreach (var k in Cache.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                Cache.Remove(k);
            Entry cached;
            if (Cache.TryGetValue(key, out cached)) return cached.Read();
            if (now < cooldown) throw new InvalidOperationException("RailGo 正在限流，请稍后再试。");
            if (nextRequest > now)
                await Task.Delay(nextRequest - now, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            PublicPeriod.Require(day);
            nextRequest = DateTime.UtcNow.AddSeconds(2);
            List<RailRow> rows;
            try {
                rows = await Task.Run(() => Download(code, prefix, day, token), token).ConfigureAwait(false);
            } catch (Exception) {
                token.ThrowIfCancellationRequested();
                Cache[key] = new Entry { Until = DateTime.UtcNow.AddMinutes(2) };
                throw new InvalidOperationException("RailGo 暂未提供可用的全程表，请稍后再试。");
            }
            PublicPeriod.Require(day);
            backoffSeconds = 60;
            var result = new Entry { Until = DateTime.UtcNow.AddMinutes(30), Rows = rows };
            foreach (string alias in rows.Select(r => r.Train).Distinct().Concat(new[] { code }))
                Cache[prefix + "|" + alias] = result;
            token.ThrowIfCancellationRequested();
            return result.Read();
        } finally {
            Gate.Release();
        }
    }

    // Never retry automatically. On throttling, pause all new queries, including other trains.
    private static void BackOff(string retryAfter)
    {
        DateTime now = DateTime.UtcNow;
        cooldown = now.AddSeconds(backoffSeconds);
        backoffSeconds = Math.Min(3600, backoffSeconds * 2);
        int seconds;
        DateTime until;
        if (int.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            until = now.AddSeconds(seconds);
        else if (!DateTime.TryParse(retryAfter, CultureInfo.InvariantCulture,
                 DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out until)) return;
        if (until > cooldown) cooldown = until;
    }

    private static List<RailRow> Download(string code, string date, DateTime day, CancellationToken token)
    {
        if (ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = WebRequest.CreateHttp(Endpoint + "?trainNum=" + code + "&date=" + date);
        request.UserAgent = "RailTimetableOpen/1.0";
        request.Accept = "application/json";
        request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = TimeoutMs;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (deadline.Token.Register(request.Abort)) {
            deadline.CancelAfter(TimeoutMs);
            deadline.Token.ThrowIfCancellationRequested();
            PublicPeriod.Require(day);
            try {
                using (var reply = (HttpWebResponse)request.GetResponse()) {
                    if (reply.StatusCode != HttpStatusCode.OK || reply.ContentLength > MaxBytes)
                        throw new InvalidDataException();
                    using (var stream = reply.GetResponseStream())
                    using (var output = new MemoryStream()) {
                        byte[] buffer = new byte[8192];
                        int count;
                        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0) {
                            deadline.Token.ThrowIfCancellationRequested();
                            if (output.Length + count > MaxBytes) throw new InvalidDataException();
                            output.Write(buffer, 0, count);
                        }
                        string json = new UTF8Encoding(false, true).GetString(output.ToArray());
                        return Parse(json, code, day);
                    }
                }
            } catch (WebException e) {
                using (var response = e.Response as HttpWebResponse) {
                    if (response != null && ((int)response.StatusCode == 429 ||
                        response.StatusCode == HttpStatusCode.ServiceUnavailable ||
                        response.StatusCode == HttpStatusCode.Forbidden))
                        BackOff(response.Headers["Retry-After"]);
                }
                throw;
            }
        }
    }

    private sealed class Reply
    {
        public bool success { get; set; }
        public TrainData data { get; set; }
    }
    private sealed class TrainData
    {
        public string[] numberFull { get; set; }
        public string[] rundays { get; set; }
        public Stop[] timetable { get; set; }
    }
    private sealed class Stop
    {
        public string trainCode { get; set; }
        public string station { get; set; }
        public string stationTelecode { get; set; }
        public int? day { get; set; }
        public string arrive { get; set; }
        public string depart { get; set; }
    }

    private static int Minutes(string text)
    {
        DateTime value;
        if (!DateTime.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
            throw new InvalidDataException();
        return value.Hour * 60 + value.Minute;
    }

    internal static List<RailRow> Parse(string json, string code, DateTime day)
    {
        try {
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 12 };
            Reply reply = serializer.Deserialize<Reply>(json);
            TrainData data = reply == null || !reply.success ? null : reply.data;
            if (data == null || data.rundays == null ||
                !data.rundays.Contains(day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)) ||
                data.numberFull == null || !data.numberFull.Contains(code) || data.numberFull.Length > 16 ||
                data.numberFull.Any(n => n == null || !Number.IsMatch(n)) ||
                data.timetable == null || data.timetable.Length < 2 || data.timetable.Length > 512)
                throw new InvalidDataException();
            string id = "RG:" + string.Join("/", data.numberFull.Distinct());
            var rows = new List<RailRow>();
            int previous = -1;
            for (int i = 0; i < data.timetable.Length; ++i) {
                Stop stop = data.timetable[i];
                bool first = i == 0, last = i == data.timetable.Length - 1;
                if (stop == null || !data.numberFull.Contains(stop.trainCode) ||
                    !stop.day.HasValue || stop.day < 0 || stop.day > 14 || (first && stop.day != 0) ||
                    string.IsNullOrWhiteSpace(stop.station) || stop.station.Length > 64 ||
                    !char.IsLetterOrDigit(stop.station.Trim()[0]) || stop.station.Any(char.IsControl) ||
                    !Regex.IsMatch(stop.stationTelecode ?? "", @"\A(?:[A-Z]{3}|UUH/)\z"))
                    throw new InvalidDataException();
                int arrival = Minutes(first ? stop.depart : stop.arrive);
                int departure = last ? arrival : Minutes(stop.depart);
                int arrDay = stop.day.Value;
                int depDay = arrDay + (departure < arrival ? 1 : 0);
                if (arrDay * 1440 + arrival < previous) throw new InvalidDataException();
                previous = depDay * 1440 + departure;
                rows.Add(new RailRow {
                    IsRailGo = true, TrainNo = id, OriginDate = day.Date, Train = stop.trainCode,
                    Station = StationCatalog.PublishedName(stop.station),
                    StationCode = stop.stationTelecode.TrimEnd('/'),
                    ArrivalDay = arrDay, DepartureDay = depDay,
                    Arrival = first ? "" : TrainLookup.FormatClock(stop.arrive, arrDay),
                    Departure = last ? "" : TrainLookup.FormatClock(stop.depart, depDay)
                });
            }
            foreach (RailRow row in rows) {
                row.Origin = rows[0].Station;
                row.Destination = rows[rows.Count - 1].Station;
            }
            return rows;
        } catch (Exception) {
            throw new InvalidDataException("RailGo 车次、开行日期或时刻数据不完整。");
        }
    }
}
