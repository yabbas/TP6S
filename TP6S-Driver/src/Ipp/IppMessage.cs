using System.Buffers.Binary;
using System.Text;

namespace TP6S.Ipp;

public static class Tag
{
    // delimiters
    public const byte OperationAttributes = 0x01, JobAttributes = 0x02, EndOfAttributes = 0x03,
                      PrinterAttributes = 0x04, UnsupportedAttributes = 0x05;
    // values
    public const byte Unsupported = 0x10, Unknown = 0x12, NoValue = 0x13,
                      Integer = 0x21, Boolean = 0x22, Enum = 0x23,
                      OctetString = 0x30, DateTime = 0x31, Resolution = 0x32, RangeOfInteger = 0x33,
                      BegCollection = 0x34, TextWithLanguage = 0x35, NameWithLanguage = 0x36, EndCollection = 0x37,
                      Text = 0x41, Name = 0x42, Keyword = 0x44, Uri = 0x45, UriScheme = 0x46, Charset = 0x47,
                      NaturalLanguage = 0x48, MimeMediaType = 0x49, MemberAttrName = 0x4A;
}

public readonly record struct IppResolution(int X, int Y, byte Units = 3);
public readonly record struct IppRange(int Low, int High);

/// <summary>A collection value: an ordered list of member attributes.</summary>
public sealed class IppCollection : List<IppAttribute>
{
    public IppCollection() { }
    public IppCollection(IEnumerable<IppAttribute> members) : base(members) { }
}

public sealed class IppAttribute
{
    public byte ValueTag { get; }
    public string Name { get; }
    public List<object> Values { get; } = new();

    public IppAttribute(byte tag, string name, params object[] values)
    {
        ValueTag = tag; Name = name; Values.AddRange(values);
    }

    public object? First => Values.Count > 0 ? Values[0] : null;
    public string? AsString => First as string;
    public int? AsInt => First is int i ? i : null;
    public bool? AsBool => First is bool b ? b : null;
    public override string ToString() => $"{Name}={string.Join(",", Values)}";
}

public sealed class IppGroup
{
    public byte Tag { get; }
    public List<IppAttribute> Attributes { get; } = new();
    public IppGroup(byte tag) { Tag = tag; }

    public IppAttribute? this[string name] => Attributes.FirstOrDefault(a => a.Name == name);
    public IppGroup Add(byte tag, string name, params object[] values) { Attributes.Add(new IppAttribute(tag, name, values)); return this; }
    public IppGroup Add(IppAttribute a) { Attributes.Add(a); return this; }
}

public sealed class IppMessage
{
    public byte VersionMajor { get; set; } = 2;
    public byte VersionMinor { get; set; } = 0;
    /// <summary>operation-id in requests, status-code in responses.</summary>
    public ushort Code { get; set; }
    public int RequestId { get; set; }
    public List<IppGroup> Groups { get; } = new();

    public IppGroup? Group(byte tag) => Groups.FirstOrDefault(g => g.Tag == tag);
    public IppAttribute? Find(byte groupTag, string name) => Group(groupTag)?[name];
    public IppGroup AddGroup(byte tag) { var g = new IppGroup(tag); Groups.Add(g); return g; }

    // ------------------------------------------------------------------ parsing

    /// <summary>Parse the IPP header and attributes; the stream is left at the start of the document data.</summary>
    public static IppMessage Parse(Stream s)
    {
        var r = new Reader(s);
        var m = new IppMessage
        {
            VersionMajor = r.U8(), VersionMinor = r.U8(),
            Code = r.U16(), RequestId = (int)r.U32(),
        };
        IppGroup? group = null;
        IppAttribute? last = null;
        while (true)
        {
            byte tag = r.U8();
            if (tag == Tag.EndOfAttributes) break;
            if (tag < 0x10)
            {
                group = m.AddGroup(tag); last = null;
                continue;
            }
            string name = Encoding.UTF8.GetString(r.Bytes(r.U16()));
            object value = ReadValue(r, tag);
            if (name.Length == 0 && last != null) last.Values.Add(value);
            else
            {
                group ??= m.AddGroup(Tag.OperationAttributes);
                last = new IppAttribute(tag, name, value);
                group.Attributes.Add(last);
            }
        }
        return m;
    }

    private static object ReadValue(Reader r, byte tag)
    {
        if (tag == Tag.BegCollection)
        {
            r.Bytes(r.U16());   // value of begCollection is empty
            return ReadCollection(r);
        }
        var v = r.Bytes(r.U16());
        return Decode(tag, v);
    }

    private static IppCollection ReadCollection(Reader r)
    {
        var col = new IppCollection();
        IppAttribute? member = null;
        while (true)
        {
            byte tag = r.U8();
            r.Bytes(r.U16());   // name: always empty inside collections
            if (tag == Tag.EndCollection) { r.Bytes(r.U16()); return col; }
            if (tag == Tag.MemberAttrName)
            {
                member = new IppAttribute(Tag.NoValue, Encoding.UTF8.GetString(r.Bytes(r.U16())));
                col.Add(member);
                continue;
            }
            object value = tag == Tag.BegCollection ? ReadCollectionAfterBeg(r) : Decode(tag, r.Bytes(r.U16()));
            if (member == null) continue;
            if (member.Values.Count == 0 && member.ValueTag == Tag.NoValue)
            {
                var replaced = new IppAttribute(tag, member.Name, value);
                col[col.Count - 1] = replaced; member = replaced;
            }
            else member.Values.Add(value);
        }
    }

    private static IppCollection ReadCollectionAfterBeg(Reader r) { r.Bytes(r.U16()); return ReadCollection(r); }

    private static object Decode(byte tag, byte[] v) => tag switch
    {
        Tag.Integer or Tag.Enum when v.Length == 4 => BinaryPrimitives.ReadInt32BigEndian(v),
        Tag.Boolean when v.Length == 1 => v[0] != 0,
        Tag.Resolution when v.Length == 9 => new IppResolution(BinaryPrimitives.ReadInt32BigEndian(v), BinaryPrimitives.ReadInt32BigEndian(v.AsSpan(4)), v[8]),
        Tag.RangeOfInteger when v.Length == 8 => new IppRange(BinaryPrimitives.ReadInt32BigEndian(v), BinaryPrimitives.ReadInt32BigEndian(v.AsSpan(4))),
        Tag.TextWithLanguage or Tag.NameWithLanguage => DecodeWithLanguage(v),
        Tag.OctetString or Tag.DateTime => v,
        >= 0x40 and <= 0x5F => Encoding.UTF8.GetString(v),
        _ => v,
    };

    private static string DecodeWithLanguage(byte[] v)
    {
        if (v.Length < 4) return "";
        int ll = BinaryPrimitives.ReadUInt16BigEndian(v);
        int tl = BinaryPrimitives.ReadUInt16BigEndian(v.AsSpan(2 + ll));
        return Encoding.UTF8.GetString(v, 4 + ll, tl);
    }

    // ------------------------------------------------------------------ writing

    public byte[] ToBytes()
    {
        var w = new MemoryStream();
        w.WriteByte(VersionMajor); w.WriteByte(VersionMinor);
        WriteU16(w, Code); WriteU32(w, (uint)RequestId);
        foreach (var g in Groups)
        {
            w.WriteByte(g.Tag);
            foreach (var a in g.Attributes) WriteAttribute(w, a.ValueTag, a.Name, a.Values);
        }
        w.WriteByte(Tag.EndOfAttributes);
        return w.ToArray();
    }

    private static void WriteAttribute(Stream w, byte tag, string name, List<object> values)
    {
        if (values.Count == 0) { WriteTlv(w, Tag.NoValue, name, Array.Empty<byte>()); return; }
        for (int i = 0; i < values.Count; i++)
        {
            string n = i == 0 ? name : "";
            if (values[i] is IppCollection col)
            {
                WriteTlv(w, Tag.BegCollection, n, Array.Empty<byte>());
                foreach (var member in col)
                {
                    WriteTlv(w, Tag.MemberAttrName, "", Encoding.UTF8.GetBytes(member.Name));
                    for (int j = 0; j < member.Values.Count; j++)
                    {
                        if (member.Values[j] is IppCollection)
                            WriteAttribute(w, member.ValueTag, "", new List<object> { member.Values[j] });
                        else
                            WriteTlv(w, member.ValueTag, "", Encode(member.ValueTag, member.Values[j]));
                    }
                }
                WriteTlv(w, Tag.EndCollection, "", Array.Empty<byte>());
            }
            else WriteTlv(w, tag, n, Encode(tag, values[i]));
        }
    }

    private static byte[] Encode(byte tag, object v)
    {
        switch (v)
        {
            case int i: { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, i); return b; }
            case bool bo: return [(byte)(bo ? 1 : 0)];
            case IppResolution res:
            {
                var b = new byte[9];
                BinaryPrimitives.WriteInt32BigEndian(b, res.X); BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4), res.Y); b[8] = res.Units;
                return b;
            }
            case IppRange rg:
            {
                var b = new byte[8];
                BinaryPrimitives.WriteInt32BigEndian(b, rg.Low); BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4), rg.High);
                return b;
            }
            case DateTimeOffset dt: return EncodeDate(dt);
            case byte[] raw: return raw;
            case string s: return Encoding.UTF8.GetBytes(s);
            default: throw new ArgumentException($"cannot encode {v.GetType()} for tag {tag:X2}");
        }
    }

    private static byte[] EncodeDate(DateTimeOffset dt)
    {
        var u = dt.ToUniversalTime();
        var b = new byte[11];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)u.Year);
        b[2] = (byte)u.Month; b[3] = (byte)u.Day; b[4] = (byte)u.Hour; b[5] = (byte)u.Minute; b[6] = (byte)u.Second;
        b[7] = (byte)(u.Millisecond / 100); b[8] = (byte)'+'; b[9] = 0; b[10] = 0;
        return b;
    }

    private static void WriteTlv(Stream w, byte tag, string name, byte[] value)
    {
        w.WriteByte(tag);
        var nb = Encoding.UTF8.GetBytes(name);
        WriteU16(w, (ushort)nb.Length); w.Write(nb);
        WriteU16(w, (ushort)value.Length); w.Write(value);
    }

    private static void WriteU16(Stream w, ushort v) { w.WriteByte((byte)(v >> 8)); w.WriteByte((byte)v); }
    private static void WriteU32(Stream w, uint v) { WriteU16(w, (ushort)(v >> 16)); WriteU16(w, (ushort)v); }

    private sealed class Reader
    {
        private readonly Stream _s;
        public Reader(Stream s) { _s = s; }
        public byte U8() { int b = _s.ReadByte(); if (b < 0) throw new EndOfStreamException("IPP message truncated"); return (byte)b; }
        public ushort U16() => (ushort)((U8() << 8) | U8());
        public uint U32() => ((uint)U16() << 16) | U16();
        public byte[] Bytes(int n)
        {
            var b = new byte[n]; int got = 0;
            while (got < n) { int r = _s.Read(b, got, n - got); if (r <= 0) throw new EndOfStreamException("IPP message truncated"); got += r; }
            return b;
        }
    }
}
