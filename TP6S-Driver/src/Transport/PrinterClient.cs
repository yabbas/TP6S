using TP6S.Protocol;

namespace TP6S.Transport;

public sealed class PrinterException : Exception
{
    public PrinterStatus? Status { get; }
    public PrinterException(string msg, PrinterStatus? status = null) : base(msg) { Status = status; }
}

/// <summary>One connection to the printer: sends frames and tracks the status reports it sends back.</summary>
public sealed class PrinterClient : IDisposable
{
    private readonly IPrinterTransport _transport;
    private readonly FrameWriter _writer = new(1);
    private readonly FrameReader _reader = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _readLoop;
    private readonly object _gate = new();
    private PrinterStatus? _status;
    private int _statusCount;

    public string Description => _transport.Description;

    public PrinterStatus? LastStatus { get { lock (_gate) return _status; } }

    /// <summary>Raised whenever the printer reports its status.</summary>
    public event Action<PrinterStatus>? StatusChanged;

    private PrinterClient(IPrinterTransport transport)
    {
        _transport = transport;
        _readLoop = Task.Run(ReadLoop);
    }

    public static PrinterClient Connect(Config cfg)
    {
        var t = TransportFactory.Open(cfg);
        Log.Write($"Connected to printer via {t.Description}");
        return new PrinterClient(t);
    }

    private async Task ReadLoop()
    {
        var buf = new byte[1024];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await _transport.Stream.ReadAsync(buf, _cts.Token);
                if (n <= 0) break;
                foreach (var (cmd, _, payload) in _reader.Feed(buf.AsSpan(0, n)))
                {
                    var st = FrameReader.ParseStatus(cmd, payload);
                    if (st == null) continue;
                    lock (_gate) { _status = st; _statusCount++; Monitor.PulseAll(_gate); }
                    StatusChanged?.Invoke(st);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException) { }
    }

    /// <summary>Ask for a status report and wait for the answer.</summary>
    public PrinterStatus? QueryStatus(TimeSpan timeout)
    {
        int before;
        lock (_gate) before = _statusCount;
        lock (_transport) _writer.Write(_transport.Stream, Tp6sProtocol.CmdGetStatus, ReadOnlySpan<byte>.Empty);
        _transport.Stream.Flush();
        var deadline = DateTime.UtcNow + timeout;
        lock (_gate)
        {
            while (_statusCount == before)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return _status;
                Monitor.Wait(_gate, left);
            }
            return _status;
        }
    }

    /// <summary>Encode and send one page (speed, density, raster, feed).</summary>
    public void SendPage(MonoBitmap page, byte density, ushort feedDots, CancellationToken ct)
    {
        using var ms = new MemoryStream(page.Data.Length + page.Height * 3 + 64);
        lock (_transport) JobEncoder.EncodePage(ms, _writer, page, density, Tp6sProtocol.DefaultSpeed, feedDots);
        var bytes = ms.GetBuffer().AsSpan(0, (int)ms.Length);
        // Write in slices so a cancel or a printer error can stop a long page part-way.
        const int slice = 16 * 1024;
        for (int off = 0; off < bytes.Length; off += slice)
        {
            ct.ThrowIfCancellationRequested();
            var st = LastStatus;
            if (st is { HasError: true } && st.ReceivedUtc > DateTime.UtcNow.AddSeconds(-3))
                throw new PrinterException($"Printer reported: {st.Describe()}", st);
            _transport.Stream.Write(bytes.Slice(off, Math.Min(slice, bytes.Length - off)));
        }
        _transport.Stream.Flush();
    }

    /// <summary>Wait until the printer stops reporting "printing" (or the timeout passes).</summary>
    public PrinterStatus? WaitUntilIdle(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        var quietSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var st = QueryStatus(TimeSpan.FromSeconds(2));
            if (st == null) return null;                       // printer does not answer: assume done
            if (st.HasError) throw new PrinterException($"Printer reported: {st.Describe()}", st);
            if (!st.Printing) return st;
            Thread.Sleep(700);
        }
        return LastStatus;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _transport.Dispose(); } catch { }
        try { _readLoop.Wait(1000); } catch { }
    }
}
