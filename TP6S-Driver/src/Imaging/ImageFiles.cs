using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TP6S.Protocol;

namespace TP6S.Imaging;

public static class ImageFiles
{
    /// <summary>Load PNG/JPEG/BMP/GIF/TIFF and scale it to the 576-dot print width.</summary>
    public static GrayImage LoadForPrinting(string path)
    {
        BitmapSource src;
        using (var fs = File.OpenRead(path))
        {
            var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            src = dec.Frames[0];
        }
        // Flatten transparency onto white, then convert to 8-bit grey.
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        var g = new GrayImage(w, h);
        for (int i = 0, j = 0; i < g.Pixels.Length; i++, j += 4)
        {
            double a = px[j + 3] / 255.0;
            double lum = 0.114 * px[j] + 0.587 * px[j + 1] + 0.299 * px[j + 2];
            g.Pixels[i] = (byte)Math.Round(lum * a + 255 * (1 - a));
        }
        return w == Tp6sProtocol.DotsPerLine ? g : g.ScaleToWidth(Tp6sProtocol.DotsPerLine);
    }

    public static void SavePng(MonoBitmap bmp, string path)
    {
        var src = BitmapSource.Create(Tp6sProtocol.DotsPerLine, bmp.Height, 300, 300, PixelFormats.BlackWhite, null,
                                      bmp.Data.Select(b => (byte)~b).ToArray(), Tp6sProtocol.BytesPerLine);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>Render a test page: text, a grey ramp and alignment marks.</summary>
    public static GrayImage RenderTestPage(string statusLine)
    {
        const int W = Tp6sProtocol.DotsPerLine, H = 560;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
            var pen = new Pen(Brushes.Black, 4);
            dc.DrawRectangle(null, pen, new Rect(2, 2, W - 4, H - 4));
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var faceN = new Typeface("Segoe UI");
            void Text(string s, double size, double y, Typeface tf)
            {
                var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, Brushes.Black, 1.0)
                { MaxTextWidth = W - 40, TextAlignment = TextAlignment.Center };
                dc.DrawText(ft, new Point(20, y));
            }
            Text("TP6-S", 64, 18, face);
            Text("Windows printer test page", 30, 110, faceN);
            Text(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), 26, 152, faceN);
            Text(statusLine, 22, 190, faceN);
            // grey ramp (shows the dithering)
            var ramp = new LinearGradientBrush(Colors.Black, Colors.White, 0);
            dc.DrawRectangle(ramp, null, new Rect(20, 290, W - 40, 70));
            // fine lines: 1, 2, 3, 4 dots
            for (int i = 0; i < 4; i++)
                dc.DrawRectangle(Brushes.Black, null, new Rect(20, 390 + i * 22, W - 40, i + 1));
            // edge marks: the full 576-dot width
            Text("48 mm print width", 22, 470, faceN);
            for (int x = 0; x < W; x += 48)
                dc.DrawRectangle(Brushes.Black, null, new Rect(x, 506, 2, 40));
            dc.DrawRectangle(Brushes.Black, null, new Rect(W - 2, 506, 2, 40));
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var px = new byte[W * H * 4];
        rtb.CopyPixels(px, W * 4, 0);
        var g = new GrayImage(W, H);
        for (int i = 0, j = 0; i < g.Pixels.Length; i++, j += 4)
            g.Pixels[i] = (byte)Math.Round(0.114 * px[j] + 0.587 * px[j + 1] + 0.299 * px[j + 2]);
        return g;
    }
}
