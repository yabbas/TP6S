using System.Runtime.InteropServices;
using TP6S.Imaging;
using TP6S.Ipp;
using TP6S.Protocol;
using TP6S.Transport;

namespace TP6S;

public static class Program
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    private const string Usage = """
        tp6s - Windows printing bridge for the TP6-S Bluetooth thermal printer

          tp6s serve                 run the local IPP printer service (what the installed printer uses)
          tp6s status                connect to the printer and show its status
          tp6s test-page             print a test page directly
          tp6s print <file>          print a PNG/JPEG/BMP/GIF/TIFF image or a PWG raster file directly
               [--density light|normal|dark] [--dither auto|threshold|dither] [--preview out.png]
          tp6s selftest <vectors>    verify the encoder against vectors captured from the official app
          tp6s devices               list paired Bluetooth devices

        Settings: %LOCALAPPDATA%\TP6S\config.json     Log: %LOCALAPPDATA%\TP6S\tp6s.log
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "serve";
        if (cmd != "serve")
        {
            AttachConsole(-1);
            Log.ToConsole = true;
        }
        var cfg = Config.Load();
        try
        {
            return cmd switch
            {
                "serve" => Serve(cfg),
                "status" => Status(cfg),
                "test-page" => PrintGray(cfg, ImageFiles.RenderTestPage("Printed by the TP6-S Windows bridge"), args),
                "print" when args.Length > 1 => PrintFile(cfg, args[1], args),
                "selftest" when args.Length > 1 => SelfTest.Run(args[1]),
                "devices" => Devices(),
                _ => Help(),
            };
        }
        catch (Exception ex)
        {
            Log.Write($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Help() { Console.WriteLine(Usage); return 2; }

    private static int Serve(Config cfg)
    {
        using var single = new Mutex(true, @"Local\TP6S-printer-service", out bool first);
        if (!first) { Log.Write("Service already running; exiting."); return 0; }
        cfg.SaveIfMissing();
        var queue = new JobQueue(cfg);
        var server = new IppServer(cfg, queue);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        server.RunAsync(cts.Token).GetAwaiter().GetResult();
        return 0;
    }

    private static int Devices()
    {
        foreach (var (addr, name) in BluetoothRfcommTransport.PairedDevices())
            Console.WriteLine($"{BluetoothRfcommTransport.FormatAddress(addr)}  {name}");
        return 0;
    }

    private static int Status(Config cfg)
    {
        using var client = PrinterClient.Connect(cfg);
        var st = client.QueryStatus(TimeSpan.FromSeconds(4));
        Console.WriteLine(st == null ? "Connected, but the printer sent no status report." : $"TP6-S: {st.Describe()}");
        return st == null ? 1 : 0;
    }

    private static string? Opt(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int PrintFile(Config cfg, string path, string[] args)
    {
        if (!File.Exists(path)) { Console.Error.WriteLine($"File not found: {path}"); return 1; }
        var bytes = File.ReadAllBytes(path);
        if (PwgRaster.IsPwg(bytes))
        {
            var pages = PwgRaster.ReadPages(new MemoryStream(bytes)).Select(p => p.Image).ToList();
            int rc = 0;
            foreach (var p in pages) rc |= PrintGray(cfg, p, args);
            return rc;
        }
        return PrintGray(cfg, ImageFiles.LoadForPrinting(path), args);
    }

    private static int PrintGray(Config cfg, GrayImage img, string[] args)
    {
        string dither = Opt(args, "--dither") ?? cfg.Dithering;
        if (Opt(args, "--density") is { } d) cfg.Density = d;
        int keep = (int)Math.Round(cfg.TrimKeepMm / 25.4 * Tp6sProtocol.Dpi);
        var mono = img.FitToPrinter().Trim(cfg.TrimLeadingBlank, cfg.TrimTrailingBlank, keep).ToMono(dither);
        if (Opt(args, "--preview") is { } preview)
        {
            ImageFiles.SavePng(mono, preview);
            Console.WriteLine($"Preview written to {preview} ({mono.Height} lines); nothing was printed.");
            return 0;
        }
        using var client = PrinterClient.Connect(cfg);
        var st = client.QueryStatus(TimeSpan.FromSeconds(3));
        if (st != null) Console.WriteLine($"Printer: {st.Describe()}");
        if (st is { HasError: true }) { Console.Error.WriteLine("Printer is not ready."); return 1; }
        client.SendPage(mono, cfg.DensityValue(), (ushort)cfg.FeedDots, CancellationToken.None);
        var done = client.WaitUntilIdle(TimeSpan.FromMinutes(2), CancellationToken.None);
        Console.WriteLine($"Sent {mono.Height} lines ({mono.Height * 25.4 / Tp6sProtocol.Dpi:0.0} mm). " +
                          (done != null ? $"Printer: {done.Describe()}" : ""));
        return 0;
    }
}
