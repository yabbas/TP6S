using System.Buffers.Binary;
using System.Text;

namespace TP6S.Imaging;

/// <summary>Decoder for PWG Raster (PWG 5102.4), the format Windows' IPP class driver sends to driverless printers.</summary>
public static class PwgRaster
{
    public const int HeaderSize = 1796;

    public sealed record PageInfo(int Width, int Height, int DpiX, int DpiY, int BitsPerColor, int BitsPerPixel,
                                  int BytesPerLine, int ColorSpace, int NumCopies, string MediaType);

    public static bool IsPwg(ReadOnlySpan<byte> data) => data.Length >= 4 && data[..4].SequenceEqual("RaS2"u8);

    /// <summary>Decode every page to 8-bit grey at 300 dpi-equivalent width handling done by the caller.</summary>
    public static IEnumerable<(PageInfo Info, GrayImage Image)> ReadPages(Stream s)
    {
        var sync = ReadExact(s, 4);
        if (sync == null || !IsPwg(sync)) throw new InvalidDataException("Not a PWG raster stream (missing RaS2)");
        while (true)
        {
            var hdr = ReadExact(s, HeaderSize);
            if (hdr == null) yield break;
            var info = ParseHeader(hdr);
            yield return (info, DecodePage(s, info));
        }
    }

    private static uint U32(byte[] h, int off) => BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(off, 4));

    public static PageInfo ParseHeader(byte[] h)
    {
        string Str(int off) { var span = h.AsSpan(off, 64); int z = span.IndexOf((byte)0); return Encoding.ASCII.GetString(z < 0 ? span : span[..z]); }
        var info = new PageInfo(
            Width: (int)U32(h, 372), Height: (int)U32(h, 376),
            DpiX: (int)U32(h, 276), DpiY: (int)U32(h, 280),
            BitsPerColor: (int)U32(h, 384), BitsPerPixel: (int)U32(h, 388), BytesPerLine: (int)U32(h, 392),
            ColorSpace: (int)U32(h, 400), NumCopies: (int)U32(h, 340), MediaType: Str(128));
        if (info.Width <= 0 || info.Height <= 0 || info.Width > 20000 || info.Height > 200000)
            throw new InvalidDataException($"Unsupported PWG page size {info.Width}x{info.Height}");
        if (info.BitsPerPixel is not (1 or 8 or 16 or 24 or 32 or 48))
            throw new InvalidDataException($"Unsupported PWG bits per pixel {info.BitsPerPixel}");
        return info;
    }

    // CUPS/PWG colour spaces
    private const int CsW = 0, CsRgb = 1, CsK = 3, CsSGray = 18, CsSRgb = 19, CsAdobeRgb = 20;

    private static GrayImage DecodePage(Stream s, PageInfo p)
    {
        int bpl = p.BytesPerLine;
        int unit = Math.Max(1, p.BitsPerPixel / 8);                     // bytes per compression unit
        bool inverted = p.ColorSpace == CsK;                            // K: 0 = white
        byte fill = inverted ? (byte)0x00 : (byte)0xFF;
        var img = new GrayImage(p.Width, p.Height);
        var line = new byte[bpl];
        int y = 0;
        while (y < p.Height)
        {
            int repeat = ReadByte(s) + 1;
            int pos = 0;
            while (pos < bpl)
            {
                int c = ReadByte(s);
                if (c == 128)
                {
                    line.AsSpan(pos).Fill(fill);
                    pos = bpl;
                }
                else if (c < 128)
                {
                    int count = (c + 1) * unit;
                    var px = ReadExact(s, unit) ?? throw new EndOfStreamException();
                    for (int i = 0; i < count && pos < bpl; i++) line[pos++] = px[i % unit];
                }
                else
                {
                    int count = (257 - c) * unit;
                    var lit = ReadExact(s, count) ?? throw new EndOfStreamException();
                    int n = Math.Min(count, bpl - pos);
                    Array.Copy(lit, 0, line, pos, n);
                    pos += n;
                }
            }
            for (int r = 0; r < repeat && y < p.Height; r++, y++)
                ConvertLine(line, img.Pixels.AsSpan(y * p.Width, p.Width), p);
        }
        return img;
    }

    private static void ConvertLine(byte[] src, Span<byte> dst, PageInfo p)
    {
        int w = p.Width;
        switch (p.BitsPerPixel)
        {
            case 1:
                for (int x = 0; x < w; x++)
                {
                    bool bit = (src[x >> 3] & (0x80 >> (x & 7))) != 0;
                    bool black = p.ColorSpace == CsK ? bit : !bit;
                    dst[x] = black ? (byte)0 : (byte)255;
                }
                break;
            case 8:
                for (int x = 0; x < w; x++) dst[x] = p.ColorSpace == CsK ? (byte)(255 - src[x]) : src[x];
                break;
            case 16:   // 16-bit grey, big-endian
                for (int x = 0; x < w; x++) dst[x] = p.ColorSpace == CsK ? (byte)(255 - src[2 * x]) : src[2 * x];
                break;
            default:   // RGB-like: 24/32/48 bits
                int bpp = p.BitsPerPixel / 8, step = p.BitsPerColor == 16 ? 2 : 1;
                for (int x = 0; x < w; x++)
                {
                    int o = x * bpp;
                    int r = src[o], g = src[o + step], b = src[o + 2 * step];
                    dst[x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                }
                break;
        }
    }

    private static int ReadByte(Stream s)
    {
        int b = s.ReadByte();
        if (b < 0) throw new EndOfStreamException("PWG raster truncated");
        return b;
    }

    private static byte[]? ReadExact(Stream s, int n)
    {
        var buf = new byte[n];
        int got = 0;
        while (got < n)
        {
            int r = s.Read(buf, got, n - got);
            if (r <= 0) return got == 0 ? null : throw new EndOfStreamException("PWG raster truncated");
            got += r;
        }
        return buf;
    }

    /// <summary>Encoder (8-bit sgray only) used by the self-test.</summary>
    public static byte[] Encode(IEnumerable<GrayImage> pages, int dpi = 300)
    {
        using var ms = new MemoryStream();
        ms.Write("RaS2"u8);
        foreach (var pg in pages)
        {
            var h = new byte[HeaderSize];
            Encoding.ASCII.GetBytes("PwgRaster").CopyTo(h, 0);
            void Put(int off, int v) => BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(off, 4), (uint)v);
            Put(276, dpi); Put(280, dpi); Put(340, 1);
            Put(352, pg.Width * 72 / dpi); Put(356, pg.Height * 72 / dpi);
            Put(372, pg.Width); Put(376, pg.Height); Put(384, 8); Put(388, 8); Put(392, pg.Width);
            Put(396, 0); Put(400, CsSGray); Put(420, 1);
            ms.Write(h);
            for (int y = 0; y < pg.Height; y++)
            {
                ms.WriteByte(0);   // repeat 1
                var row = pg.Pixels.AsSpan(y * pg.Width, pg.Width);
                int x = 0;
                while (x < row.Length)
                {
                    int run = 1;
                    while (x + run < row.Length && run < 128 && row[x + run] == row[x]) run++;
                    if (run > 1) { ms.WriteByte((byte)(run - 1)); ms.WriteByte(row[x]); x += run; continue; }
                    int lit = 1;
                    while (x + lit < row.Length && lit < 128 && (x + lit + 1 >= row.Length || row[x + lit] != row[x + lit + 1])) lit++;
                    if (lit == 1) { ms.WriteByte(0); ms.WriteByte(row[x]); x++; continue; }
                    ms.WriteByte((byte)(257 - lit)); ms.Write(row.Slice(x, lit)); x += lit;
                }
            }
        }
        return ms.ToArray();
    }
}
