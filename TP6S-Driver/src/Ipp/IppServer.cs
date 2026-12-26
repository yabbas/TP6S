using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TP6S.Ipp;

/// <summary>
/// Minimal IPP Everywhere printer on 127.0.0.1. Windows' built-in "Microsoft IPP Class Driver" talks to it,
/// renders documents to PWG raster at 300 dpi and posts them here.
/// </summary>
public sealed class IppServer
{
    private const ushort OpPrintJob = 0x0002, OpValidateJob = 0x0004, OpCreateJob = 0x0005, OpSendDocument = 0x0006,
                         OpCancelJob = 0x0008, OpGetJobAttributes = 0x0009, OpGetJobs = 0x000A, OpGetPrinterAttributes = 0x000B,
                         OpCloseJob = 0x003B, OpIdentifyPrinter = 0x003C;
    private static readonly int[] SupportedOps = [OpPrintJob, OpValidateJob, OpCreateJob, OpSendDocument, OpCancelJob,
                                                   OpGetJobAttributes, OpGetJobs, OpGetPrinterAttributes, OpCloseJob, OpIdentifyPrinter];

    private const ushort StatusOk = 0x0000, StatusOkIgnored = 0x0001, BadRequest = 0x0400, NotFound = 0x0406,
                         NotPossible = 0x0404, FormatNotSupported = 0x040A, OpNotSupported = 0x0501, InternalError = 0x0500;

    public const string ResourcePath = "/ipp/print";
    private static readonly Guid PrinterUuid = new("6f2a1d0e-7b4c-4c1e-9a55-54503653a001");

    private readonly Config _cfg;
    private readonly JobQueue _jobs;
    private readonly TcpListener _listener;
    private readonly DateTime _started = DateTime.UtcNow;

    public IppServer(Config cfg, JobQueue jobs)
    {
        _cfg = cfg; _jobs = jobs;
        _listener = new TcpListener(IPAddress.Loopback, cfg.IppPort);
    }

    public string Url => $"http://127.0.0.1:{_cfg.IppPort}{ResourcePath}";

    public async Task RunAsync(CancellationToken ct)
    {
        _listener.Start();
        Log.Write($"IPP printer listening on {Url}");
        using var reg = ct.Register(() => _listener.Stop());
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            _ = Task.Run(() => HandleConnection(client, ct));
        }
    }

    // ------------------------------------------------------------------ HTTP

    private async Task HandleConnection(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 60000;
            var stream = client.GetStream();
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var req = await HttpRequest.ReadAsync(stream, ct);
                    if (req == null) return;
                    if (req.Method == "POST")
                    {
                        byte[] resp;
                        try { resp = HandleIpp(req.Body); }
                        catch (Exception ex)
                        {
                            Log.Write($"IPP request failed: {ex}");
                            resp = new IppMessage { Code = InternalError, RequestId = 0 }.ToBytes();
                        }
                        await WriteResponse(stream, 200, "OK", "application/ipp", resp, ct);
                    }
                    else if (req.Method is "GET" or "HEAD")
                    {
                        var html = Encoding.UTF8.GetBytes(StatusPage());
                        await WriteResponse(stream, 200, "OK", "text/html; charset=utf-8", req.Method == "HEAD" ? [] : html, ct);
                    }
                    else await WriteResponse(stream, 405, "Method Not Allowed", "text/plain", "405"u8.ToArray(), ct);
                    if (!req.KeepAlive) return;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception ex) { Log.Write($"HTTP connection error: {ex.Message}"); }
        }
    }

    private static async Task WriteResponse(Stream s, int code, string reason, string type, byte[] body, CancellationToken ct)
    {
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nServer: TP6S/1.0\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        if (body.Length > 0) await s.WriteAsync(body, ct);
        await s.FlushAsync(ct);
    }

    // ------------------------------------------------------------------ IPP

    private byte[] HandleIpp(byte[] body)
    {
        using var ms = new MemoryStream(body);
        IppMessage req;
        try { req = IppMessage.Parse(ms); }
        catch (Exception ex)
        {
            Log.Write($"Malformed IPP request: {ex.Message}");
            return Response(new IppMessage { RequestId = 0 }, BadRequest).ToBytes();
        }
        var data = body.AsSpan((int)ms.Position).ToArray();
        var resp = Response(req, StatusOk);
        switch (req.Code)
        {
            case OpGetPrinterAttributes: GetPrinterAttributes(req, resp); break;
            case OpValidateJob: ValidateJob(req, resp); break;
            case OpPrintJob: PrintJob(req, resp, data, createOnly: false); break;
            case OpCreateJob: PrintJob(req, resp, data, createOnly: true); break;
            case OpSendDocument: SendDocument(req, resp, data); break;
            case OpCloseJob: break;
            case OpIdentifyPrinter: break;
            case OpCancelJob:
            {
                var job = FindJob(req, resp);
                if (job != null && !_jobs.CancelJob(job.Id)) resp.Code = NotPossible;
                break;
            }
            case OpGetJobAttributes:
            {
                var job = FindJob(req, resp);
                if (job != null) AddJobAttributes(resp.AddGroup(Tag.JobAttributes), job, Requested(req));
                break;
            }
            case OpGetJobs:
            {
                string which = req.Find(Tag.OperationAttributes, "which-jobs")?.AsString ?? "not-completed";
                int limit = req.Find(Tag.OperationAttributes, "limit")?.AsInt ?? int.MaxValue;
                var req2 = Requested(req) ?? new HashSet<string> { "job-id", "job-uri" };
                foreach (var job in _jobs.Jobs.Where(j => which == "completed" ? j.IsDone : which == "all" || !j.IsDone).Take(limit))
                    AddJobAttributes(resp.AddGroup(Tag.JobAttributes), job, req2);
                break;
            }
            default:
                resp.Code = OpNotSupported;
                break;
        }
        return resp.ToBytes();
    }

    private static IppMessage Response(IppMessage req, ushort status)
    {
        var resp = new IppMessage
        {
            VersionMajor = req.VersionMajor == 1 ? (byte)1 : (byte)2,
            VersionMinor = req.VersionMajor == 1 ? (byte)1 : (byte)0,
            Code = status, RequestId = req.RequestId,
        };
        resp.AddGroup(Tag.OperationAttributes)
            .Add(Tag.Charset, "attributes-charset", "utf-8")
            .Add(Tag.NaturalLanguage, "attributes-natural-language", "en");
        return resp;
    }

    private static HashSet<string>? Requested(IppMessage req)
    {
        var a = req.Find(Tag.OperationAttributes, "requested-attributes");
        if (a == null) return null;
        var set = a.Values.OfType<string>().ToHashSet();
        return set.Contains("all") ? null : set;
    }

    private PrintJob? FindJob(IppMessage req, IppMessage resp)
    {
        int? id = req.Find(Tag.OperationAttributes, "job-id")?.AsInt;
        if (id == null)
        {
            var uri = req.Find(Tag.OperationAttributes, "job-uri")?.AsString;
            if (uri != null && int.TryParse(uri[(uri.LastIndexOf('/') + 1)..], out var parsed)) id = parsed;
        }
        var job = id is int j ? _jobs.Get(j) : null;
        if (job == null) resp.Code = NotFound;
        return job;
    }

    private static readonly string[] AcceptedFormats = ["image/pwg-raster", "application/octet-stream", "image/png", "image/jpeg"];

    private bool CheckFormat(IppMessage req, IppMessage resp)
    {
        var fmt = req.Find(Tag.OperationAttributes, "document-format")?.AsString;
        if (fmt == null || AcceptedFormats.Contains(fmt)) return true;
        resp.Code = FormatNotSupported;
        resp.AddGroup(Tag.UnsupportedAttributes).Add(Tag.MimeMediaType, "document-format", fmt);
        return false;
    }

    private void ValidateJob(IppMessage req, IppMessage resp) => CheckFormat(req, resp);

    private void PrintJob(IppMessage req, IppMessage resp, byte[] data, bool createOnly)
    {
        if (!CheckFormat(req, resp)) return;
        var op = req.Group(Tag.OperationAttributes);
        var jobAttrs = req.Group(Tag.JobAttributes);
        var job = new PrintJob
        {
            Name = op?["job-name"]?.AsString ?? op?["document-name"]?.AsString ?? "Document",
            User = op?["requesting-user-name"]?.AsString ?? "user",
            Copies = Math.Clamp(jobAttrs?["copies"]?.AsInt ?? 1, 1, 99),
            PrintQuality = jobAttrs?["print-quality"]?.AsInt,
            Format = op?["document-format"]?.AsString ?? "application/octet-stream",
        };
        if (createOnly)
        {
            _jobs.Add(job);
            job.State = JobState.PendingHeld; job.StateReason = "job-incoming";
        }
        else
        {
            job.Document = data;
            _jobs.Submit(job);
        }
        AddJobAttributes(resp.AddGroup(Tag.JobAttributes), job, new HashSet<string>
            { "job-id", "job-uri", "job-state", "job-state-reasons", "job-state-message" });
    }

    private void SendDocument(IppMessage req, IppMessage resp, byte[] data)
    {
        var job = FindJob(req, resp);
        if (job == null) return;
        if (job.State != JobState.PendingHeld || job.Document != null) { resp.Code = NotPossible; return; }
        if (!CheckFormat(req, resp)) return;
        job.Format = req.Find(Tag.OperationAttributes, "document-format")?.AsString ?? job.Format;
        job.Document = data;
        job.State = JobState.Pending; job.StateReason = "none";
        _jobs.Submit(job);
        AddJobAttributes(resp.AddGroup(Tag.JobAttributes), job, new HashSet<string> { "job-id", "job-uri", "job-state", "job-state-reasons" });
    }

    private string PrinterUri => $"ipp://127.0.0.1:{_cfg.IppPort}{ResourcePath}";

    private void AddJobAttributes(IppGroup g, PrintJob job, HashSet<string>? want)
    {
        bool W(string n) => want == null || want.Contains(n) || want.Contains("job-description") || want.Contains("job-status");
        if (W("job-id")) g.Add(Tag.Integer, "job-id", job.Id);
        if (W("job-uri")) g.Add(Tag.Uri, "job-uri", $"{PrinterUri}/{job.Id}");
        if (W("job-printer-uri")) g.Add(Tag.Uri, "job-printer-uri", PrinterUri);
        if (W("job-name")) g.Add(Tag.Name, "job-name", job.Name);
        if (W("job-originating-user-name")) g.Add(Tag.Name, "job-originating-user-name", job.User);
        if (W("job-state")) g.Add(Tag.Enum, "job-state", (int)job.State);
        if (W("job-state-reasons")) g.Add(Tag.Keyword, "job-state-reasons", job.StateReason);
        if (W("job-state-message")) g.Add(Tag.Text, "job-state-message", job.StateMessage);
        if (W("job-impressions-completed")) g.Add(Tag.Integer, "job-impressions-completed", job.PagesPrinted);
        if (W("job-media-sheets-completed")) g.Add(Tag.Integer, "job-media-sheets-completed", job.PagesPrinted);
        if (W("job-printer-up-time")) g.Add(Tag.Integer, "job-printer-up-time", UpTime);
        if (W("time-at-creation")) g.Add(Tag.Integer, "time-at-creation", Seconds(job.Created));
        if (W("time-at-processing"))
            g.Add(job.Started is { } s ? new IppAttribute(Tag.Integer, "time-at-processing", Seconds(s)) : new IppAttribute(Tag.NoValue, "time-at-processing"));
        if (W("time-at-completed"))
            g.Add(job.Finished is { } f ? new IppAttribute(Tag.Integer, "time-at-completed", Seconds(f)) : new IppAttribute(Tag.NoValue, "time-at-completed"));
    }

    private int UpTime => (int)(DateTime.UtcNow - _started).TotalSeconds + 1;
    private int Seconds(DateTimeOffset t) => Math.Max(1, (int)(t.UtcDateTime - _started).TotalSeconds + 1);

    // ------------------------------------------------------------------ printer description

    /// <summary>Paper sizes offered to Windows, in hundredths of a millimetre.</summary>
    private static readonly (string Name, int X, int Y, int Side)[] Media =
    [
        ("om_tp6s-57x100_57x100mm", 5700, 10000, 410),
        ("om_tp6s-57x40_57x40mm", 5700, 4000, 410),
        ("om_tp6s-57x60_57x60mm", 5700, 6000, 410),
        ("om_tp6s-57x80_57x80mm", 5700, 8000, 410),
        ("om_tp6s-57x150_57x150mm", 5700, 15000, 410),
        ("om_tp6s-57x200_57x200mm", 5700, 20000, 410),
        ("om_tp6s-57x300_57x300mm", 5700, 30000, 410),
        ("om_tp6s-57x500_57x500mm", 5700, 50000, 410),
        ("na_index-4x6_4x6in", 10160, 15240, 0),      // photos: scaled to the 48 mm width
        ("iso_a4_210x297mm", 21000, 29700, 0),        // documents: scaled to the 48 mm width
        ("na_letter_8.5x11in", 21590, 27940, 0),
    ];

    private static IppCollection MediaSize(int x, int y) =>
        new([new IppAttribute(Tag.Integer, "x-dimension", x), new IppAttribute(Tag.Integer, "y-dimension", y)]);

    private static IppCollection MediaCol((string Name, int X, int Y, int Side) m) => new(
    [
        new IppAttribute(Tag.Keyword, "media-key", m.Name),
        new IppAttribute(Tag.BegCollection, "media-size", MediaSize(m.X, m.Y)),
        new IppAttribute(Tag.Name, "media-size-name", m.Name),
        new IppAttribute(Tag.Integer, "media-top-margin", 0),
        new IppAttribute(Tag.Integer, "media-bottom-margin", 0),
        new IppAttribute(Tag.Integer, "media-left-margin", m.Side),
        new IppAttribute(Tag.Integer, "media-right-margin", m.Side),
        new IppAttribute(Tag.Keyword, "media-source", "main"),
        new IppAttribute(Tag.Keyword, "media-type", "stationery"),
    ]);

    private void GetPrinterAttributes(IppMessage req, IppMessage resp)
    {
        var want = Requested(req);
        var g = new IppGroup(Tag.PrinterAttributes);
        var status = _jobs.LastStatus;
        bool busy = _jobs.Current != null;

        g.Add(Tag.Uri, "printer-uri-supported", PrinterUri);
        g.Add(Tag.Keyword, "uri-security-supported", "none");
        g.Add(Tag.Keyword, "uri-authentication-supported", "none");
        g.Add(Tag.Name, "printer-name", "TP6-S");
        g.Add(Tag.Text, "printer-info", "TP6-S Bluetooth thermal printer");
        g.Add(Tag.Text, "printer-location", "Bluetooth");
        g.Add(Tag.Text, "printer-make-and-model", "TP6-S Thermal Printer");
        g.Add(Tag.Text, "printer-device-id", "MFG:Generic;MDL:TP6-S Thermal Printer;CMD:PWGRaster;CLS:PRINTER;DES:TP6-S;");
        g.Add(Tag.Uri, "printer-more-info", $"http://127.0.0.1:{_cfg.IppPort}/");
        g.Add(Tag.Uri, "printer-supply-info-uri", $"http://127.0.0.1:{_cfg.IppPort}/");
        g.Add(Tag.Uri, "printer-uuid", $"urn:uuid:{PrinterUuid}");
        g.Add(Tag.Enum, "printer-state", busy ? 4 : 3);
        g.Add(Tag.Keyword, "printer-state-reasons", _jobs.PrinterReason);
        g.Add(Tag.Text, "printer-state-message", status != null ? $"{_jobs.PrinterMessage}" : _jobs.PrinterMessage);
        g.Add(Tag.Boolean, "printer-is-accepting-jobs", true);
        g.Add(Tag.Integer, "queued-job-count", _jobs.QueuedCount);
        g.Add(Tag.Integer, "printer-up-time", UpTime);
        g.Add(Tag.DateTime, "printer-current-time", DateTimeOffset.Now);
        g.Add(Tag.Keyword, "ipp-versions-supported", "1.0", "1.1", "2.0");
        g.Add(Tag.Keyword, "ipp-features-supported", "ipp-everywhere");
        g.Add(Tag.Enum, "operations-supported", SupportedOps.Cast<object>().ToArray());
        g.Add(Tag.Boolean, "multiple-document-jobs-supported", false);
        g.Add(Tag.Boolean, "multiple-operation-time-out-action", false);
        g.Add(Tag.Charset, "charset-configured", "utf-8");
        g.Add(Tag.Charset, "charset-supported", "utf-8");
        g.Add(Tag.NaturalLanguage, "natural-language-configured", "en");
        g.Add(Tag.NaturalLanguage, "generated-natural-language-supported", "en");
        g.Add(Tag.MimeMediaType, "document-format-default", "image/pwg-raster");
        g.Add(Tag.MimeMediaType, "document-format-supported", "image/pwg-raster", "application/octet-stream", "image/png", "image/jpeg");
        g.Add(Tag.MimeMediaType, "document-format-preferred", "image/pwg-raster");
        g.Add(Tag.Keyword, "pdl-override-supported", "attempted");
        g.Add(Tag.Keyword, "compression-supported", "none");
        g.Add(Tag.Boolean, "color-supported", false);
        g.Add(Tag.Keyword, "printer-kind", "document", "photo", "receipt");
        g.Add(Tag.Keyword, "which-jobs-supported", "completed", "not-completed", "all");
        g.Add(Tag.Keyword, "job-creation-attributes-supported",
              "copies", "media", "media-col", "orientation-requested", "print-color-mode", "print-quality", "printer-resolution", "sides");
        g.Add(Tag.Integer, "copies-default", 1);
        g.Add(Tag.RangeOfInteger, "copies-supported", new IppRange(1, 99));
        g.Add(Tag.Enum, "finishings-default", 3);
        g.Add(Tag.Enum, "finishings-supported", 3);
        g.Add(Tag.Enum, "orientation-requested-default", 3);
        g.Add(Tag.Enum, "orientation-requested-supported", 3, 4, 5, 6);
        g.Add(Tag.Keyword, "output-bin-default", "face-up");
        g.Add(Tag.Keyword, "output-bin-supported", "face-up");
        g.Add(Tag.Keyword, "print-color-mode-default", "monochrome");
        g.Add(Tag.Keyword, "print-color-mode-supported", "monochrome");
        g.Add(Tag.Enum, "print-quality-default", 4);
        g.Add(Tag.Enum, "print-quality-supported", 3, 4, 5);
        g.Add(Tag.Keyword, "print-content-optimize-default", "auto");
        g.Add(Tag.Keyword, "print-content-optimize-supported", "auto");
        g.Add(Tag.Resolution, "printer-resolution-default", new IppResolution(300, 300));
        g.Add(Tag.Resolution, "printer-resolution-supported", new IppResolution(300, 300));
        g.Add(Tag.Resolution, "pwg-raster-document-resolution-supported", new IppResolution(300, 300));
        g.Add(Tag.Keyword, "pwg-raster-document-type-supported", "black_1", "sgray_8", "srgb_8");
        g.Add(Tag.Keyword, "pwg-raster-document-sheet-back", "normal");
        g.Add(Tag.Keyword, "sides-default", "one-sided");
        g.Add(Tag.Keyword, "sides-supported", "one-sided");
        g.Add(Tag.Keyword, "media-default", Media[0].Name);
        g.Add(Tag.Keyword, "media-supported", Media.Select(m => (object)m.Name).ToArray());
        g.Add(Tag.Keyword, "media-ready", Media[0].Name);
        g.Add(Tag.BegCollection, "media-col-default", MediaCol(Media[0]));
        g.Add(Tag.BegCollection, "media-col-ready", MediaCol(Media[0]));
        g.Add(Tag.BegCollection, "media-col-database", Media.Select(m => (object)MediaCol(m)).ToArray());
        g.Add(Tag.BegCollection, "media-size-supported", Media.Select(m => (object)MediaSize(m.X, m.Y)).ToArray());
        g.Add(Tag.Keyword, "media-col-supported", "media-key", "media-size", "media-size-name", "media-top-margin", "media-bottom-margin",
              "media-left-margin", "media-right-margin", "media-source", "media-type");
        g.Add(Tag.Integer, "media-top-margin-supported", 0);
        g.Add(Tag.Integer, "media-bottom-margin-supported", 0);
        g.Add(Tag.Integer, "media-left-margin-supported", 0, 410);
        g.Add(Tag.Integer, "media-right-margin-supported", 0, 410);
        g.Add(Tag.Keyword, "media-source-supported", "main");
        g.Add(Tag.Keyword, "media-type-supported", "stationery");

        if (want != null)
        {
            bool all = want.Contains("printer-description") || want.Contains("job-template");
            if (!all)
            {
                var filtered = new IppGroup(Tag.PrinterAttributes);
                foreach (var a in g.Attributes.Where(a => want.Contains(a.Name))) filtered.Add(a);
                g = filtered;
            }
        }
        resp.Groups.Add(g);
    }

    private string StatusPage()
    {
        var st = _jobs.LastStatus;
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset=utf-8><meta http-equiv=refresh content=5><title>TP6-S</title>");
        sb.Append("<style>body{font:15px system-ui,sans-serif;margin:2em;max-width:46em;color:#222}td,th{padding:.25em .8em;text-align:left;border-bottom:1px solid #ddd}table{border-collapse:collapse}</style></head><body>");
        sb.Append("<h1>TP6-S printer service</h1>");
        sb.Append($"<p>Status: <b>{WebUtility.HtmlEncode(_jobs.PrinterMessage)}</b></p>");
        if (st != null)
            sb.Append($"<p>Last report from the printer ({st.ReceivedUtc.ToLocalTime():HH:mm:ss}): {WebUtility.HtmlEncode(st.Describe())}</p>");
        sb.Append($"<p>IPP address: <code>{WebUtility.HtmlEncode(Url)}</code><br>Settings: <code>{WebUtility.HtmlEncode(Config.FilePath)}</code></p>");
        sb.Append("<h2>Recent jobs</h2><table><tr><th>#</th><th>Name</th><th>State</th><th>Pages</th><th>Message</th></tr>");
        foreach (var j in _jobs.Jobs.Reverse().Take(20))
            sb.Append($"<tr><td>{j.Id}</td><td>{WebUtility.HtmlEncode(j.Name)}</td><td>{j.State}</td><td>{j.PagesPrinted}</td><td>{WebUtility.HtmlEncode(j.StateMessage)}</td></tr>");
        sb.Append("</table></body></html>");
        return sb.ToString();
    }
}

/// <summary>Just enough HTTP/1.1 for IPP: Content-Length or chunked bodies, Expect: 100-continue, keep-alive.</summary>
internal sealed class HttpRequest
{
    public string Method { get; private init; } = "";
    public string Path { get; private init; } = "";
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; private set; } = [];
    public bool KeepAlive { get; private set; } = true;

    private const int MaxBody = 256 * 1024 * 1024;

    public static async Task<HttpRequest?> ReadAsync(Stream s, CancellationToken ct)
    {
        var requestLine = await ReadLineAsync(s, ct);
        while (requestLine == "") requestLine = await ReadLineAsync(s, ct);
        if (requestLine == null) return null;
        var parts = requestLine.Split(' ');
        if (parts.Length < 3) return null;
        var req = new HttpRequest { Method = parts[0].ToUpperInvariant(), Path = parts[1] };
        while (true)
        {
            var line = await ReadLineAsync(s, ct);
            if (line == null) return null;
            if (line.Length == 0) break;
            int colon = line.IndexOf(':');
            if (colon > 0) req.Headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        req.KeepAlive = !(req.Headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase))
                        && parts[2] != "HTTP/1.0";
        if (req.Headers.TryGetValue("Expect", out var expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
            await s.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct);

        var body = new MemoryStream();
        if (req.Headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            while (true)
            {
                var sizeLine = await ReadLineAsync(s, ct) ?? throw new EndOfStreamException();
                int semi = sizeLine.IndexOf(';');
                int size = Convert.ToInt32((semi >= 0 ? sizeLine[..semi] : sizeLine).Trim(), 16);
                if (size == 0)
                {
                    while (!string.IsNullOrEmpty(await ReadLineAsync(s, ct))) { }   // trailers
                    break;
                }
                if (body.Length + size > MaxBody) throw new IOException("request too large");
                await CopyExact(s, body, size, ct);
                await ReadLineAsync(s, ct);
            }
        }
        else if (req.Headers.TryGetValue("Content-Length", out var cl) && long.TryParse(cl, out var len) && len > 0)
        {
            if (len > MaxBody) throw new IOException("request too large");
            await CopyExact(s, body, (int)len, ct);
        }
        req.Body = body.ToArray();
        return req;
    }

    private static async Task CopyExact(Stream s, Stream dst, int n, CancellationToken ct)
    {
        var buf = new byte[Math.Min(n, 65536)];
        while (n > 0)
        {
            int r = await s.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, n)), ct);
            if (r <= 0) throw new EndOfStreamException();
            dst.Write(buf, 0, r); n -= r;
        }
    }

    private static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            int r = await s.ReadAsync(one, ct);
            if (r <= 0) return sb.Length == 0 ? null : sb.ToString();
            if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length > 16384) throw new IOException("header line too long");
            sb.Append((char)one[0]);
        }
    }
}
