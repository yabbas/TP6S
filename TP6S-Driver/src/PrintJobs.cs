using System.Collections.Concurrent;
using TP6S.Imaging;
using TP6S.Protocol;
using TP6S.Transport;

namespace TP6S;

public enum JobState { Pending = 3, PendingHeld = 4, Processing = 5, ProcessingStopped = 6, Canceled = 7, Aborted = 8, Completed = 9 }

public sealed class PrintJob
{
    private static int _nextId = 1;
    public int Id { get; } = Interlocked.Increment(ref _nextId) - 1;
    public string Name { get; init; } = "Untitled";
    public string User { get; init; } = "anonymous";
    public string Format { get; set; } = "application/octet-stream";
    public byte[]? Document { get; set; }
    public int Copies { get; init; } = 1;
    public int? PrintQuality { get; init; }
    public JobState State { get; set; } = JobState.Pending;
    public string StateReason { get; set; } = "none";
    public string StateMessage { get; set; } = "";
    public int PagesPrinted { get; set; }
    public DateTimeOffset Created { get; } = DateTimeOffset.Now;
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? Finished { get; set; }
    public CancellationTokenSource Cancel { get; } = new();
    public bool IsDone => State is JobState.Canceled or JobState.Aborted or JobState.Completed;
}

/// <summary>Runs print jobs one at a time on a background STA thread.</summary>
public sealed class JobQueue
{
    private readonly Config _cfg;
    private readonly BlockingCollection<PrintJob> _queue = new();
    private readonly ConcurrentDictionary<int, PrintJob> _jobs = new();
    private readonly Thread _worker;

    public PrinterStatus? LastStatus { get; private set; }
    public string PrinterReason { get; private set; } = "none";
    public string PrinterMessage { get; private set; } = "Ready";
    public PrintJob? Current { get; private set; }

    public JobQueue(Config cfg)
    {
        _cfg = cfg;
        _worker = new Thread(Run) { IsBackground = true, Name = "TP6S print worker" };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    public IEnumerable<PrintJob> Jobs => _jobs.Values.OrderBy(j => j.Id);
    public PrintJob? Get(int id) => _jobs.TryGetValue(id, out var j) ? j : null;
    public int QueuedCount => _jobs.Values.Count(j => !j.IsDone);

    public PrintJob Add(PrintJob job)
    {
        _jobs[job.Id] = job;
        // keep the history short
        foreach (var old in _jobs.Values.Where(j => j.IsDone).OrderByDescending(j => j.Id).Skip(50).ToList())
            _jobs.TryRemove(old.Id, out _);
        return job;
    }

    public void Submit(PrintJob job)
    {
        Add(job);
        Log.Write($"Job {job.Id} '{job.Name}' queued ({job.Format}, {job.Document?.Length ?? 0} bytes, copies {job.Copies})");
        _queue.Add(job);
    }

    public bool CancelJob(int id)
    {
        var job = Get(id);
        if (job == null || job.IsDone) return false;
        job.Cancel.Cancel();
        if (job.State is JobState.Pending or JobState.PendingHeld) Finish(job, JobState.Canceled, "job-canceled-by-user", "Canceled");
        return true;
    }

    private void Run()
    {
        foreach (var job in _queue.GetConsumingEnumerable())
        {
            if (job.IsDone) continue;
            Current = job;
            try { Process(job); }
            catch (OperationCanceledException) { Finish(job, JobState.Canceled, "job-canceled-by-user", "Canceled"); }
            catch (Exception ex)
            {
                Log.Write($"Job {job.Id} failed: {ex.Message}");
                Finish(job, JobState.Aborted, "aborted-by-system", ex.Message);
            }
            finally
            {
                job.Document = null;
                Current = null;
                PrinterReason = "none";
                PrinterMessage = LastStatus != null ? LastStatus.Describe() : "Ready";
            }
        }
    }

    private void Finish(PrintJob job, JobState state, string reason, string message)
    {
        job.State = state; job.StateReason = reason; job.StateMessage = message; job.Finished = DateTimeOffset.Now;
        Log.Write($"Job {job.Id} {state}: {message}");
    }

    private void Process(PrintJob job)
    {
        var ct = job.Cancel.Token;
        job.State = JobState.Processing; job.Started = DateTimeOffset.Now; job.StateReason = "job-printing";
        var pages = DecodeDocument(job).ToList();
        if (pages.Count == 0) throw new InvalidDataException("Document contained no pages");
        if (_cfg.SavePreviews)
        {
            var dir = Path.Combine(Config.Dir, "previews");
            Directory.CreateDirectory(dir);
            for (int i = 0; i < pages.Count; i++)
                ImageFiles.SavePng(pages[i], Path.Combine(dir, $"job{job.Id}-page{i + 1}.png"));
        }
        byte density = _cfg.DensityValue(job.PrintQuality);
        Log.Write($"Job {job.Id}: {pages.Count} page(s), density {density}");

        using var client = ConnectWithRetry(job, ct);
        client.StatusChanged += st => { LastStatus = st; };
        WaitForReadyPrinter(client, job, ct);

        for (int copy = 0; copy < Math.Max(1, job.Copies); copy++)
        {
            foreach (var page in pages)
            {
                ct.ThrowIfCancellationRequested();
                client.SendPage(page, density, (ushort)Math.Clamp(_cfg.FeedDots, 0, 2000), ct);
                job.PagesPrinted++;
            }
        }
        var final = client.WaitUntilIdle(TimeSpan.FromMinutes(3), ct);
        if (final != null) LastStatus = final;
        Finish(job, JobState.Completed, "job-completed-successfully", $"Printed {job.PagesPrinted} page(s)");
    }

    private PrinterClient ConnectWithRetry(PrintJob job, CancellationToken ct)
    {
        Exception? last = null;
        var deadline = DateTime.UtcNow.AddMinutes(Math.Max(1, _cfg.WaitForPrinterMinutes));
        for (int attempt = 1; DateTime.UtcNow < deadline; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var c = PrinterClient.Connect(_cfg);
                PrinterReason = "none"; PrinterMessage = $"Printing job {job.Id}";
                job.State = JobState.Processing; job.StateReason = "job-printing";
                return c;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                Log.Write($"Job {job.Id}: connect attempt {attempt} failed: {ex.Message}");
                if (ex is InvalidOperationException) throw;   // not paired / misconfigured: retrying will not help
                PrinterReason = "offline-report"; PrinterMessage = "Cannot reach the TP6-S. Switch it on and keep it near the PC.";
                job.State = JobState.ProcessingStopped; job.StateReason = "printer-stopped"; job.StateMessage = PrinterMessage;
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(attempt < 3 ? 2 : 8));
            }
        }
        throw new PrinterException($"Could not connect to the printer: {last?.Message}");
    }

    private void WaitForReadyPrinter(PrinterClient client, PrintJob job, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(Math.Max(1, _cfg.WaitForPrinterMinutes));
        while (true)
        {
            var st = client.QueryStatus(TimeSpan.FromSeconds(2));
            if (st == null) { Log.Write($"Job {job.Id}: printer gave no status reply, sending anyway"); return; }
            LastStatus = st;
            if (!st.HasError) { job.State = JobState.Processing; job.StateReason = "job-printing"; PrinterReason = "none"; return; }
            PrinterReason = st.PaperOut ? "media-empty-error" : st.CoverOpen ? "door-open-error" : "other-error";
            PrinterMessage = $"TP6-S: {st.Describe()}";
            job.State = JobState.ProcessingStopped; job.StateReason = "printer-stopped"; job.StateMessage = PrinterMessage;
            if (DateTime.UtcNow > deadline) throw new PrinterException(PrinterMessage, st);
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
            ct.ThrowIfCancellationRequested();
        }
    }

    private IEnumerable<MonoBitmap> DecodeDocument(PrintJob job)
    {
        var doc = job.Document ?? Array.Empty<byte>();
        int keep = (int)Math.Round(_cfg.TrimKeepMm / 25.4 * Tp6sProtocol.Dpi);
        if (PwgRaster.IsPwg(doc))
        {
            using var ms = new MemoryStream(doc);
            foreach (var (info, raw) in PwgRaster.ReadPages(ms))
            {
                var img = raw;
                if (info.DpiX > 0 && info.DpiX != Tp6sProtocol.Dpi)
                    img = img.ScaleToWidth(Math.Max(1, img.Width * Tp6sProtocol.Dpi / info.DpiX));
                img = img.FitToPrinter().Trim(_cfg.TrimLeadingBlank, _cfg.TrimTrailingBlank, keep);
                Log.Write($"Job {job.Id}: page {info.Width}x{info.Height} @{info.DpiX}dpi bpp={info.BitsPerPixel} cs={info.ColorSpace} -> {img.Height} lines");
                yield return img.ToMono(_cfg.Dithering);
            }
            yield break;
        }
        if (LooksLikeImage(doc))
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"tp6s-job-{job.Id}.img");
            File.WriteAllBytes(tmp, doc);
            try
            {
                var img = ImageFiles.LoadForPrinting(tmp).Trim(_cfg.TrimLeadingBlank, _cfg.TrimTrailingBlank, keep);
                yield return img.ToMono(_cfg.Dithering);
            }
            finally { try { File.Delete(tmp); } catch { } }
            yield break;
        }
        throw new InvalidDataException($"Unsupported document format '{job.Format}'");
    }

    private static bool LooksLikeImage(byte[] d) =>
        d.Length > 8 && (
            (d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G') ||
            (d[0] == 0xFF && d[1] == 0xD8) ||
            (d[0] == 'B' && d[1] == 'M') ||
            (d[0] == 'G' && d[1] == 'I' && d[2] == 'F') ||
            (d[0] == 'I' && d[1] == 'I' && d[2] == 42) || (d[0] == 'M' && d[1] == 'M' && d[3] == 42));
}
