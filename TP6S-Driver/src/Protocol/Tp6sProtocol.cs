namespace TP6S.Protocol;

/// <summary>
/// TP6-S wire protocol, reverse engineered from libykDataPacket.so (XLife Pro 3.19.1,
/// printer profile "EM_300DPI_2INCH") and verified byte-for-byte against the native code.
///
/// Every frame:  0x64 | cmd | seq | len (u16 LE) | payload[len] | checksum (u32 LE) | 0x9B
///   * seq is a per-connection 6-bit counter starting at 1, incremented per frame, wrapping 63 -> 0.
///   * host-to-printer frames carry a zero checksum (that is what the official app sends).
///   * printer-to-host frames carry checksum = 0x12345678 + sum of every other byte of the frame.
/// </summary>
public static class Tp6sProtocol
{
    public const byte FrameStart = 0x64;
    public const byte FrameEnd = 0x9B;
    public const int FrameOverhead = 10;

    public const int DotsPerLine = 576;            // 48 mm at 300 dpi
    public const int BytesPerLine = DotsPerLine / 8;
    public const int Dpi = 300;
    public const int MaxRowsPerPacket = 4;

    // Commands (host -> printer)
    public const byte CmdRaster = 0x00;
    public const byte CmdFeed = 0x02;
    public const byte CmdSetDensity = 0x09;
    public const byte CmdSetSpeed = 0x0A;
    public const byte CmdGetStatus = 0x10;
    public const byte CmdGetFirmwareVersion = 0x11;
    public const byte CmdGetPaperType = 0x72;
    // Printer -> host
    public const byte MsgStatus = 0xFF;

    /// <summary>Speed byte the official app always sends for the TP6/TP6-S.</summary>
    public const byte DefaultSpeed = 85;
    /// <summary>Paper feed (in dots) the official app appends after every page.</summary>
    public const ushort DefaultFeedDots = 172;

    /// <summary>App density presets for the TP6-S: light / normal / dark.</summary>
    public const byte DensityLight = 7, DensityNormal = 12, DensityDark = 15;
}

/// <summary>Builds host-to-printer frames with a running sequence counter (one instance per connection).</summary>
public sealed class FrameWriter
{
    private byte _seq;

    public FrameWriter(byte firstSeq = 1) { _seq = firstSeq; }

    public byte NextSeq => _seq;

    public void Write(Stream output, byte cmd, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ushort.MaxValue) throw new ArgumentException("payload too large");
        Span<byte> head = stackalloc byte[5];
        head[0] = Tp6sProtocol.FrameStart;
        head[1] = cmd;
        head[2] = _seq;
        _seq = (byte)((_seq + 1) & 0x3F);   // the native counter is 6 bits: ..., 62, 63, 0, 1, ...
        head[3] = (byte)payload.Length;
        head[4] = (byte)(payload.Length >> 8);
        output.Write(head);
        output.Write(payload);
        Span<byte> tail = stackalloc byte[5];   // zero checksum + end marker
        tail[4] = Tp6sProtocol.FrameEnd;
        output.Write(tail);
    }

    public byte[] Build(byte cmd, ReadOnlySpan<byte> payload)
    {
        using var ms = new MemoryStream(payload.Length + Tp6sProtocol.FrameOverhead);
        Write(ms, cmd, payload);
        return ms.ToArray();
    }
}

/// <summary>A 1-bit image exactly 576 dots wide. Bit set = black. MSB is the leftmost dot.</summary>
public sealed class MonoBitmap
{
    public int Height { get; }
    public byte[] Data { get; }   // Height * 72 bytes

    public MonoBitmap(int height)
    {
        Height = height;
        Data = new byte[height * Tp6sProtocol.BytesPerLine];
    }

    public MonoBitmap(int height, byte[] data)
    {
        if (data.Length != height * Tp6sProtocol.BytesPerLine) throw new ArgumentException("bad data size");
        Height = height; Data = data;
    }

    public void SetBlack(int x, int y) => Data[y * Tp6sProtocol.BytesPerLine + (x >> 3)] |= (byte)(0x80 >> (x & 7));

    public bool IsRowBlank(int y)
    {
        var row = Data.AsSpan(y * Tp6sProtocol.BytesPerLine, Tp6sProtocol.BytesPerLine);
        return row.IndexOfAnyExcept((byte)0) < 0;
    }

    /// <summary>
    /// Convert an 8-bit grey image the way the native library does: a narrower image is right-aligned on the
    /// 576-dot line and pixels with value &lt;= 128 become black. (The print pipeline pads images to 576 dots
    /// itself, and normally dithers first, so the input here is 576 wide and 0/255.)
    /// </summary>
    public static MonoBitmap FromGray(ReadOnlySpan<byte> gray, int width, int height, int threshold = 128)
    {
        var bmp = new MonoBitmap(height);
        int offset = Tp6sProtocol.DotsPerLine - width;
        int srcStart = 0;
        if (offset < 0) { srcStart = -offset; offset = 0; }
        int copy = Math.Min(width - srcStart, Tp6sProtocol.DotsPerLine);
        for (int y = 0; y < height; y++)
        {
            var row = gray.Slice(y * width, width);
            for (int x = 0; x < copy; x++)
                if (row[srcStart + x] <= threshold) bmp.SetBlack(offset + x, y);
        }
        return bmp;
    }
}

/// <summary>Encodes print jobs exactly like YkDataPacket.getPrintSepImgWithTypeCommand("EM_300DPI_2INCH", ...).</summary>
public static class JobEncoder
{
    /// <summary>
    /// One page: speed, density, raster packets (up to 4 rows each), then a paper feed.
    /// </summary>
    public static void EncodePage(Stream output, FrameWriter fw, MonoBitmap page, byte density,
                                  byte speed = Tp6sProtocol.DefaultSpeed, ushort feedDots = Tp6sProtocol.DefaultFeedDots)
    {
        fw.Write(output, Tp6sProtocol.CmdSetSpeed, [speed]);
        fw.Write(output, Tp6sProtocol.CmdSetDensity, [density]);
        int bpl = Tp6sProtocol.BytesPerLine;
        for (int y = 0; y < page.Height; y += Tp6sProtocol.MaxRowsPerPacket)
        {
            int rows = Math.Min(Tp6sProtocol.MaxRowsPerPacket, page.Height - y);
            fw.Write(output, Tp6sProtocol.CmdRaster, page.Data.AsSpan(y * bpl, rows * bpl));
        }
        fw.Write(output, Tp6sProtocol.CmdFeed, [(byte)feedDots, (byte)(feedDots >> 8)]);
    }

    public static byte[] EncodePage(MonoBitmap page, byte density, byte firstSeq = 1)
    {
        using var ms = new MemoryStream();
        EncodePage(ms, new FrameWriter(firstSeq), page, density);
        return ms.ToArray();
    }
}

/// <summary>Decoded 0xFF status report from the printer.</summary>
public sealed record PrinterStatus
{
    public float VoltageMv { get; init; }
    public ushort Flags { get; init; }
    public int Density { get; init; }
    public int AutoOffTime { get; init; }
    public int Speed { get; init; }
    public int BatteryPercent { get; init; }
    public DateTime ReceivedUtc { get; init; } = DateTime.UtcNow;

    public bool TurnedOn => (Flags & (1 << 0)) != 0;
    public bool BtConnected => (Flags & (1 << 1)) != 0;
    public bool Charging => (Flags & (1 << 2)) != 0;
    public bool Printing => (Flags & (1 << 3)) != 0;
    public bool Suspended => (Flags & (1 << 4)) != 0;
    public bool MotorOutOfSync => (Flags & (1 << 7)) != 0;
    public bool CoverOpen => (Flags & (1 << 8)) != 0;
    public bool LowBattery => (Flags & (1 << 9)) != 0;
    public bool Overheating => (Flags & (1 << 10)) != 0;
    public bool PaperOut => (Flags & (1 << 11)) != 0;
    public bool AllowPrint => (Flags & (1 << 12)) != 0;
    public bool Upgrading => (Flags & (1 << 14)) != 0;

    public bool HasError => CoverOpen || PaperOut || Overheating;

    public string Describe()
    {
        var parts = new List<string>();
        if (PaperOut) parts.Add("paper out");
        if (CoverOpen) parts.Add("cover open");
        if (Overheating) parts.Add("overheating");
        if (LowBattery) parts.Add("low battery");
        if (Printing) parts.Add("printing");
        if (Charging) parts.Add("charging");
        if (parts.Count == 0) parts.Add("ready");
        return $"{string.Join(", ", parts)}; battery {BatteryPercent}% ({VoltageMv / 1000f:0.00} V), density {Density}";
    }
}

/// <summary>Incremental parser for printer-to-host frames.</summary>
public sealed class FrameReader
{
    private readonly List<byte> _buf = new();

    public IEnumerable<(byte Cmd, byte Seq, byte[] Payload)> Feed(ReadOnlySpan<byte> data)
    {
        _buf.AddRange(data.ToArray());
        var frames = new List<(byte, byte, byte[])>();
        while (true)
        {
            int start = _buf.IndexOf(Tp6sProtocol.FrameStart);
            if (start < 0) { _buf.Clear(); break; }
            if (start > 0) _buf.RemoveRange(0, start);
            if (_buf.Count < Tp6sProtocol.FrameOverhead) break;
            int len = _buf[3] | (_buf[4] << 8);
            if (len > 4096) { _buf.RemoveAt(0); continue; }   // implausible: resync
            int total = len + Tp6sProtocol.FrameOverhead;
            if (_buf.Count < total) break;
            if (_buf[total - 1] != Tp6sProtocol.FrameEnd) { _buf.RemoveAt(0); continue; }
            var frame = _buf.GetRange(0, total).ToArray();
            _buf.RemoveRange(0, total);
            frames.Add((frame[1], frame[2], frame.AsSpan(5, len).ToArray()));
        }
        return frames;
    }

    public static bool ChecksumValid(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < Tp6sProtocol.FrameOverhead) return false;
        uint sum = 0x12345678;
        for (int i = 0; i < frame.Length; i++)
            if (i < frame.Length - 5 || i == frame.Length - 1) sum += frame[i];
        uint got = BitConverter.ToUInt32(frame.Slice(frame.Length - 5, 4));
        return got == sum;
    }

    public static PrinterStatus? ParseStatus(byte cmd, byte[] payload)
    {
        if (cmd != Tp6sProtocol.MsgStatus || payload.Length < 8) return null;
        short raw = BitConverter.ToInt16(payload, 0);
        return new PrinterStatus
        {
            // Same arithmetic as cusUnpkgPrinterStatus: raw * 3340 * 280 / 409600 (millivolts)
            VoltageMv = raw * 3340f * 280f / 409600f,
            Flags = BitConverter.ToUInt16(payload, 2),
            Density = payload[4],
            AutoOffTime = payload[5],
            Speed = payload[6],
            BatteryPercent = payload[7],
        };
    }
}
