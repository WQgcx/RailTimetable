using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

// Loading a timetable never initiates a request. Updates replace a whole validated
// snapshot; a query already using the previous immutable index can finish on it.
internal static class GtfsStore
{
    private const string FileName = "output_gtfs.zip";
    private const string Release = "https://github.com/wensimehrp/chinese-railway-gtfs/releases/latest/download/" + FileName;
    private const int MaxBytes = 12 * 1024 * 1024;
    private static readonly object Gate = new object();
    private static GtfsData current;
    private static int updating;

    private static string CacheFile
    {
        get {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) throw new IOException("无法定位用户数据目录。");
            return Path.Combine(root, "列车时刻表查询-公开数据版", FileName);
        }
    }

    internal static GtfsData Current
    {
        get {
            lock (Gate) {
                if (current == null) current = Load();
                return current;
            }
        }
    }

    private static GtfsData Load()
    {
        GtfsData embedded;
        using (var stream = typeof(GtfsStore).Assembly.GetManifestResourceStream(FileName)) {
            if (stream == null) throw new InvalidDataException("程序缺少内置公开时刻表。");
            embedded = GtfsData.Parse(stream);
        }
        try {
            string path = CacheFile;
            if (File.Exists(path)) {
                var cached = Parse(ReadFile(path, CancellationToken.None));
                if (string.CompareOrdinal(cached.Version, embedded.Version) >= 0 &&
                    ValidToday(cached)) return cached;
            }
        } catch (Exception ex) {
            // Corrupt or inaccessible local data must not prevent an offline start.
            if (ex is OutOfMemoryException) throw;
        }
        return embedded;
    }

    private static bool ValidToday(GtfsData data)
    {
        var today = PublicPeriod.Today;
        return data.Covers(today) &&
            string.CompareOrdinal(data.Version, today.ToString("yyyyMMdd", CultureInfo.InvariantCulture)) <= 0;
    }

    private static GtfsData Parse(byte[] bytes)
    {
        using (var stream = new MemoryStream(bytes, false)) return GtfsData.Parse(stream);
    }

    internal static Task<GtfsData> UpdateAsync(string localPath, CancellationToken token)
    {
        return Task.Run(() => {
            if (Interlocked.Exchange(ref updating, 1) != 0)
                throw new InvalidOperationException("时刻表正在更新，请稍候。");
            try {
                byte[] bytes;
                GtfsData next;
                try {
                    bytes = localPath == null ? Download(token) : ReadFile(localPath, token);
                    token.ThrowIfCancellationRequested();
                    next = Parse(bytes);
                } catch (Exception ex) {
                    token.ThrowIfCancellationRequested();
                    if (ex is OutOfMemoryException) throw;
                    throw new InvalidDataException(localPath == null
                        ? "未能从 GitHub 取得有效时刻表。请稍后再试，或手动下载并导入 output_gtfs.zip。"
                        : "无法读取或校验所选文件，请使用项目发布的完整 output_gtfs.zip。");
                }
                token.ThrowIfCancellationRequested();
                var previous = Current;
                if (string.CompareOrdinal(next.Version, previous.Version) < 0)
                    throw new InvalidDataException("所选时刻表早于当前版本，已保留原数据。");
                if (!ValidToday(next))
                    throw new InvalidDataException("时刻表版本日期异常或未覆盖北京时间今天，请导入最新发布包。");
                try {
                    Save(bytes, next, token);
                } catch (Exception ex) {
                    if (ex is OperationCanceledException || ex is OutOfMemoryException) throw;
                    throw new IOException("无法保存公开时刻表，请检查用户数据目录的写入权限和磁盘空间。");
                }
                return next;
            } finally {
                Interlocked.Exchange(ref updating, 0);
            }
        }, token);
    }

    private static void Save(byte[] bytes, GtfsData next, CancellationToken token)
    {
        string target = CacheFile;
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        string pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try {
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                created = true;
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            lock (Gate) {
                token.ThrowIfCancellationRequested();
                if (File.Exists(target)) File.Replace(pending, target, null);
                else File.Move(pending, target);
                current = next;
                created = false;
            }
        } finally {
            if (created) {
                try { File.Delete(pending); }
                catch (IOException) {}
                catch (UnauthorizedAccessException) {}
            }
        }
    }

    private static byte[] ReadFile(string path, CancellationToken token)
    {
        using (var input = File.OpenRead(path)) {
            if (input.Length > MaxBytes) throw new InvalidDataException();
            return Read(input, token);
        }
    }

    private static byte[] Read(Stream input, CancellationToken token)
    {
        using (var bytes = new MemoryStream()) {
            var buffer = new byte[32768];
            for (;;) {
                token.ThrowIfCancellationRequested();
                int n = input.Read(buffer, 0, buffer.Length);
                if (n == 0) return bytes.ToArray();
                if (bytes.Length + n > MaxBytes) throw new InvalidDataException();
                bytes.Write(buffer, 0, n);
            }
        }
    }

    private static bool Allowed(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        switch (uri.Host) {
            case "github.com":
                return uri.AbsolutePath.StartsWith("/wensimehrp/chinese-railway-gtfs/releases/", StringComparison.Ordinal)
                    && uri.AbsolutePath.EndsWith("/" + FileName, StringComparison.Ordinal);
            case "release-assets.githubusercontent.com":
            case "objects.githubusercontent.com":
                return true;
            default:
                return false;
        }
    }

    private static byte[] Download(CancellationToken token)
    {
        if (ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var url = new Uri(Release);
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token)) {
            deadline.CancelAfter(60000);
            for (int hop = 0; hop <= 4 && Allowed(url); hop++) {
                deadline.Token.ThrowIfCancellationRequested();
                var request = WebRequest.CreateHttp(url);
                request.AllowAutoRedirect = false;
                request.UserAgent = "RailTimetableOpen/1.0";
                request.Timeout = request.ReadWriteTimeout = 20000;
                using (deadline.Token.Register(request.Abort)) {
                    try {
                        using (var reply = (HttpWebResponse)request.GetResponse()) {
                            int status = (int)reply.StatusCode;
                            if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                                url = new Uri(url, reply.Headers["Location"]);
                                continue;
                            }
                            if (status != 200 || reply.ContentLength > MaxBytes) throw new InvalidDataException();
                            using (var stream = reply.GetResponseStream()) return Read(stream, deadline.Token);
                        }
                    } catch (WebException ex) {
                        if (ex.Response != null) ex.Response.Close();
                        throw;
                    }
                }
            }
        }
        throw new InvalidDataException();
    }
}
