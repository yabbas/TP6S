using TP6S.Imaging;
using TP6S.Ipp;
using TP6S.Protocol;

namespace TP6S;

/// <summary>
/// Checks the encoder against byte streams captured by running the official app's native library
/// (libykDataPacket.so, arm64) in an emulator, plus round-trip tests for PWG raster and IPP encoding.
/// </summary>
public static class SelfTest
{
    public static int Run(string vectorsDir)
    {
        int failures = 0, count = 0;
        foreach (var grayPath in Directory.GetFiles(vectorsDir, "*.gray").OrderBy(p => p))
        {
            var name = Path.GetFileNameWithoutExtension(grayPath);
            var raw = File.ReadAllBytes(grayPath);
            int w = BitConverter.ToUInt16(raw, 0), h = BitConverter.ToUInt16(raw, 2), density = raw[4];
            var gray = raw.AsSpan(5, w * h);
            var expected = File.ReadAllBytes(Path.ChangeExtension(grayPath, ".expected"));
            var mono = MonoBitmap.FromGray(gray, w, h, 128);
            var actual = JobEncoder.EncodePage(mono, (byte)density);
            count++;
            if (actual.AsSpan().SequenceEqual(expected))
                Console.WriteLine($"PASS  {name,-14} {w}x{h} density {density}: {actual.Length} bytes identical");
            else
            {
                failures++;
                int at = 0;
                while (at < Math.Min(actual.Length, expected.Length) && actual[at] == expected[at]) at++;
                Console.WriteLine($"FAIL  {name}: lengths {actual.Length} vs {expected.Length}, first difference at byte {at}");
            }
        }

        // PWG raster round trip (sgray 8-bit, random content incl. runs)
        var rnd = new Random(7);
        var page = new GrayImage(673, 300);
        for (int i = 0; i < page.Pixels.Length; i++) page.Pixels[i] = (byte)(i % 673 < 200 ? 255 : rnd.Next(4) == 0 ? rnd.Next(256) : 0);
        var pwg = PwgRaster.Encode([page, page]);
        var back = PwgRaster.ReadPages(new MemoryStream(pwg)).ToList();
        bool pwgOk = back.Count == 2 && back.All(p => p.Image.Pixels.AsSpan().SequenceEqual(page.Pixels));
        Console.WriteLine($"{(pwgOk ? "PASS" : "FAIL")}  PWG raster round trip");
        failures += pwgOk ? 0 : 1; count++;

        // IPP encode / parse round trip including nested collections
        var msg = new IppMessage { Code = 0x000B, RequestId = 42 };
        msg.AddGroup(Tag.OperationAttributes)
           .Add(Tag.Charset, "attributes-charset", "utf-8")
           .Add(Tag.Keyword, "requested-attributes", "all", "media-col-database");
        msg.AddGroup(Tag.JobAttributes).Add(Tag.BegCollection, "media-col", new IppCollection([
            new IppAttribute(Tag.BegCollection, "media-size", new IppCollection([
                new IppAttribute(Tag.Integer, "x-dimension", 5700), new IppAttribute(Tag.Integer, "y-dimension", 10000)])),
            new IppAttribute(Tag.Keyword, "media-source", "main")]));
        var parsed = IppMessage.Parse(new MemoryStream(msg.ToBytes()));
        var col = parsed.Find(Tag.JobAttributes, "media-col")?.First as IppCollection;
        var size = col?.FirstOrDefault(a => a.Name == "media-size")?.First as IppCollection;
        bool ippOk = parsed.RequestId == 42 && parsed.Find(Tag.OperationAttributes, "requested-attributes")?.Values.Count == 2
                     && size?.FirstOrDefault(a => a.Name == "y-dimension")?.AsInt == 10000
                     && col?.FirstOrDefault(a => a.Name == "media-source")?.AsString == "main";
        Console.WriteLine($"{(ippOk ? "PASS" : "FAIL")}  IPP message round trip");
        failures += ippOk ? 0 : 1; count++;

        // Status frame decoding (real frames captured from the printer)
        var reader = new FrameReader();
        var frames = reader.Feed(Convert.FromHexString("64ff0a0800a70c0b100c03552fe95934129b64ff150800980c03100c03552fdd5934129b")).ToList();
        var s1 = FrameReader.ParseStatus(frames[0].Cmd, frames[0].Payload);
        var s2 = FrameReader.ParseStatus(frames[1].Cmd, frames[1].Payload);
        bool stOk = frames.Count == 2 && s1 is { Printing: true, BatteryPercent: 47, Density: 12, Speed: 85, PaperOut: false }
                    && s2 is { Printing: false, AllowPrint: true }
                    && FrameReader.ChecksumValid(Convert.FromHexString("64ff0a0800a70c0b100c03552fe95934129b"));
        Console.WriteLine($"{(stOk ? "PASS" : "FAIL")}  status frame parsing ({s1?.Describe()})");
        failures += stOk ? 0 : 1; count++;

        Console.WriteLine(failures == 0 ? $"All {count} checks passed." : $"{failures} of {count} checks FAILED.");
        return failures == 0 ? 0 : 1;
    }
}
