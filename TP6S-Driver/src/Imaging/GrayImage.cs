using TP6S.Protocol;

namespace TP6S.Imaging;

/// <summary>8-bit greyscale image, 0 = black, 255 = white.</summary>
public sealed class GrayImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public GrayImage(int width, int height, byte[]? pixels = null)
    {
        Width = width; Height = height;
        Pixels = pixels ?? new byte[width * height];
        if (Pixels.Length != width * height) throw new ArgumentException("pixel buffer size mismatch");
    }

    public static GrayImage White(int width, int height)
    {
        var g = new GrayImage(width, height);
        Array.Fill(g.Pixels, (byte)255);
        return g;
    }

    /// <summary>
    /// Make the image exactly 576 dots wide at 300 dpi.
    /// A 57/58 mm page (the paper size the printer service advertises) is centre-cropped 1:1, because
    /// its side margins are outside the 48 mm print head. Anything wider is scaled down; narrower is centred.
    /// </summary>
    public GrayImage FitToPrinter()
    {
        const int W = Tp6sProtocol.DotsPerLine;
        if (Width == W) return this;
        if (Width < W)
        {
            var o = White(W, Height);
            int off = (W - Width) / 2;
            for (int y = 0; y < Height; y++)
                Array.Copy(Pixels, y * Width, o.Pixels, y * W + off, Width);
            return o;
        }
        if (Width <= 700)   // up to ~59 mm at 300 dpi: crop the unprintable side margins
        {
            var o = new GrayImage(W, Height);
            int off = (Width - W) / 2;
            for (int y = 0; y < Height; y++)
                Array.Copy(Pixels, y * Width + off, o.Pixels, y * W, W);
            return o;
        }
        return ScaleToWidth(W);
    }

    /// <summary>Area-averaging downscale (keeps thin lines and text legible).</summary>
    public GrayImage ScaleToWidth(int newWidth)
    {
        double f = (double)Width / newWidth;
        int newHeight = Math.Max(1, (int)Math.Round(Height / f));
        var o = new GrayImage(newWidth, newHeight);
        for (int y = 0; y < newHeight; y++)
        {
            double sy0 = y * f, sy1 = Math.Min(Height, (y + 1) * f);
            for (int x = 0; x < newWidth; x++)
            {
                double sx0 = x * f, sx1 = Math.Min(Width, (x + 1) * f);
                double sum = 0, area = 0;
                for (int sy = (int)sy0; sy < Math.Ceiling(sy1); sy++)
                {
                    double wy = Math.Min(sy + 1, sy1) - Math.Max(sy, sy0);
                    if (wy <= 0) continue;
                    int row = sy * Width;
                    for (int sx = (int)sx0; sx < Math.Ceiling(sx1); sx++)
                    {
                        double wx = Math.Min(sx + 1, sx1) - Math.Max(sx, sx0);
                        if (wx <= 0) continue;
                        sum += Pixels[row + sx] * wx * wy; area += wx * wy;
                    }
                }
                o.Pixels[y * newWidth + x] = (byte)Math.Clamp((int)Math.Round(sum / Math.Max(area, 1e-9)), 0, 255);
            }
        }
        return o;
    }

    private bool RowIsWhite(int y, int limit = 250)
    {
        var row = Pixels.AsSpan(y * Width, Width);
        foreach (var p in row) if (p < limit) return false;
        return true;
    }

    /// <summary>Remove blank rows from the top and/or bottom, keeping a small margin.</summary>
    public GrayImage Trim(bool leading, bool trailing, int keepRows)
    {
        int top = 0, bottom = Height;
        if (trailing) { while (bottom > 0 && RowIsWhite(bottom - 1)) bottom--; bottom = Math.Min(Height, bottom + keepRows); }
        if (leading) { while (top < bottom && RowIsWhite(top)) top++; top = Math.Max(0, top - keepRows); }
        if (bottom <= top) return new GrayImage(Width, 1, Enumerable.Repeat((byte)255, Width).ToArray());
        if (top == 0 && bottom == Height) return this;
        var o = new GrayImage(Width, bottom - top);
        Array.Copy(Pixels, top * Width, o.Pixels, 0, o.Pixels.Length);
        return o;
    }

    /// <summary>
    /// threshold: hard cut at 50 % (best for pure text / barcodes).
    /// dither:    Floyd–Steinberg everywhere (best for photos).
    /// auto:      Floyd–Steinberg for mid-tones only; near-black and near-white pixels are snapped without
    ///            spreading error, so text stays crisp while photos and grey fills are still halftoned.
    /// </summary>
    public MonoBitmap ToMono(string mode)
    {
        var img = FitToPrinter();
        return mode.Trim().ToLowerInvariant() switch
        {
            "threshold" => MonoBitmap.FromGray(img.Pixels, img.Width, img.Height, 127),
            "dither" => img.FloydSteinberg(0, 255),
            _ => img.FloydSteinberg(40, 215),
        };
    }

    /// <summary>Floyd–Steinberg error diffusion, serpentine scan. Pixels outside (snapLow, snapHigh) are snapped.</summary>
    private MonoBitmap FloydSteinberg(int snapLow, int snapHigh)
    {
        int w = Width, h = Height;
        var mono = new MonoBitmap(h);
        var cur = new float[w + 2];
        var next = new float[w + 2];
        for (int x = 0; x < w; x++) cur[x + 1] = Pixels[x];
        for (int y = 0; y < h; y++)
        {
            Array.Clear(next);
            if (y + 1 < h) for (int x = 0; x < w; x++) next[x + 1] = Pixels[(y + 1) * w + x];
            bool ltr = (y & 1) == 0;
            for (int i = 0; i < w; i++)
            {
                int x = ltr ? i : w - 1 - i;
                int orig = Pixels[y * w + x];
                if (orig <= snapLow && snapLow > 0) { mono.SetBlack(x, y); continue; }
                if (orig >= snapHigh && snapHigh < 255) continue;
                float old = cur[x + 1];
                float val = old < 128 ? 0 : 255;
                if (val == 0) mono.SetBlack(x, y);
                float err = old - val;
                int d = ltr ? 1 : -1;
                cur[x + 1 + d] += err * 7 / 16f;
                next[x + 1 - d] += err * 3 / 16f;
                next[x + 1] += err * 5 / 16f;
                next[x + 1 + d] += err * 1 / 16f;
            }
            (cur, next) = (next, cur);   // 'cur' now holds row y+1 plus the diffused error
        }
        return mono;
    }
}
