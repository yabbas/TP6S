using System.Text.Json;
using System.Text.Json.Serialization;

namespace TP6S;

public sealed class Config
{
    /// <summary>Paired Bluetooth device name to look for when BluetoothAddress is empty.</summary>
    public string DeviceName { get; set; } = "TP6-S";
    /// <summary>Optional fixed Bluetooth address, e.g. "00:11:22:33:44:55".</summary>
    public string? BluetoothAddress { get; set; }
    /// <summary>Optional COM port (e.g. "COM7"). When set, it is used instead of a direct Bluetooth socket.</summary>
    public string? ComPort { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = 15;

    /// <summary>TCP port of the local IPP printer service (127.0.0.1 only).</summary>
    public int IppPort { get; set; } = 8631;

    /// <summary>light | normal | dark. Overridden per job by the Windows "print quality" setting when it is sent.</summary>
    public string Density { get; set; } = "normal";
    /// <summary>auto | threshold | dither.  auto picks dithering for photos and sharp thresholding for text.</summary>
    public string Dithering { get; set; } = "auto";
    /// <summary>Remove blank paper at the end of each page (the paper is a continuous roll).</summary>
    public bool TrimTrailingBlank { get; set; } = true;
    /// <summary>Remove blank paper at the top of each page.</summary>
    public bool TrimLeadingBlank { get; set; } = false;
    /// <summary>Blank margin kept when trimming, in millimetres.</summary>
    public double TrimKeepMm { get; set; } = 2;
    /// <summary>Paper fed after each page in dots (172 = what the official app does, about 14.6 mm).</summary>
    public int FeedDots { get; set; } = 172;
    /// <summary>How long to wait for paper / cover problems to be fixed before failing the job.</summary>
    public int WaitForPrinterMinutes { get; set; } = 10;
    /// <summary>Save what is sent to the printer as PNG files in %LOCALAPPDATA%\TP6S\previews (for troubleshooting).</summary>
    public bool SavePreviews { get; set; } = false;

    [JsonIgnore] public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP6S");
    [JsonIgnore] public static string FilePath => Path.Combine(Dir, "config.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Json) ?? new Config();
        }
        catch (Exception ex) { Log.Write($"config.json unreadable, using defaults: {ex.Message}"); }
        return new Config();
    }

    public void SaveIfMissing()
    {
        if (File.Exists(FilePath)) return;
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    public byte DensityValue(int? ippPrintQuality = null) => ippPrintQuality switch
    {
        3 => Protocol.Tp6sProtocol.DensityLight,   // draft
        5 => Protocol.Tp6sProtocol.DensityDark,    // high
        4 => DensityFromName(Density),              // normal => user's default
        _ => DensityFromName(Density),
    };

    private static byte DensityFromName(string s) => s.Trim().ToLowerInvariant() switch
    {
        "light" => Protocol.Tp6sProtocol.DensityLight,
        "dark" => Protocol.Tp6sProtocol.DensityDark,
        _ => byte.TryParse(s, out var b) && b is >= 1 and <= 30 ? b : Protocol.Tp6sProtocol.DensityNormal,
    };
}

public static class Log
{
    private static readonly object Gate = new();
    public static bool ToConsole { get; set; }

    public static void Write(string msg)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}";
        lock (Gate)
        {
            if (ToConsole) Console.WriteLine(line);
            try
            {
                Directory.CreateDirectory(Config.Dir);
                var path = Path.Combine(Config.Dir, "tp6s.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* logging must never break printing */ }
        }
    }
}
