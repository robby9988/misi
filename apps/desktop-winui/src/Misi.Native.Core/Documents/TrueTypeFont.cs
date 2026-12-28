using System.Text;

namespace Misi.Native.Core.Documents;

/// <summary>
/// Read-only view of a glyf-based TrueType font plus the subset writer the PDF export needs.
/// A face is only usable when its OS/2 fsType grants outline embedding, so an exported PDF carries
/// glyphs this machine was allowed to embed instead of relying on the reader's font packs.
/// </summary>
internal sealed class TrueTypeFont
{
    private const int Editable = 0x0008;
    private const int NoSubsetting = 0x0100;
    private const int BitmapOnly = 0x0200;
    private const int MoreComponents = 0x0020;
    private const int WordsArgs = 0x0001;
    private const int OneScale = 0x0008;
    private const int TwoScales = 0x0040;
    private const int FourScales = 0x0080;

    private readonly byte[] _raw;
    private readonly Dictionary<string, (int Offset, int Length)> _tables;
    private readonly Dictionary<int, int> _glyphByCodepoint;
    private readonly int[] _locations;
    private readonly int _numberOfHMetrics;
    private readonly int _hmtx;
    private readonly int _unitsPerEm;

    private TrueTypeFont(byte[] raw, Dictionary<string, (int Offset, int Length)> tables)
    {
        _raw = raw;
        _tables = tables;
        var head = tables["head"].Offset;
        _unitsPerEm = U16(head + 18);
        BoundingBox = [S16(head + 36), S16(head + 38), S16(head + 40), S16(head + 42)];
        var longLoca = S16(head + 50) == 1;
        GlyphCount = U16(tables["maxp"].Offset + 4);
        var loca = tables["loca"].Offset;
        _locations = new int[GlyphCount + 1];
        for (var i = 0; i <= GlyphCount; i++)
        {
            var offset = longLoca ? U32(loca + i * 4) : (uint)U16(loca + i * 2) * 2;
            if (offset > tables["glyf"].Length) throw new InvalidDataException("字形偏移超出字体文件范围");
            _locations[i] = tables["glyf"].Offset + (int)offset;
        }
        var hhea = tables["hhea"].Offset;
        _numberOfHMetrics = Math.Max(1, U16(hhea + 34));
        Ascent = S16(hhea + 4);
        Descent = S16(hhea + 6);
        _hmtx = tables["hmtx"].Offset;
        var os2 = tables.TryGetValue("OS/2", out var found) ? found.Offset : 0;
        // OS/2 fsType bits 0–3 must permit installable or editable embedding.
        var flags = os2 == 0 ? NoSubsetting : U16(os2 + 8);
        Embeddable = (flags & 0x000F) is 0 or Editable && (flags & (BitmapOnly | NoSubsetting)) == 0;
        CapHeight = os2 != 0 && U16(os2) >= 2 ? S16(os2 + 88) : Ascent * 7 / 10;
        Family = ReadName(1) ?? "Font";
        PostScriptName = ReadName(6) ?? Family.Replace(" ", string.Empty, StringComparison.Ordinal);
        _glyphByCodepoint = ReadCmap();
    }

    public string Family { get; }
    public string PostScriptName { get; }
    public bool Embeddable { get; }
    public int GlyphCount { get; }
    public int[] BoundingBox { get; }
    public int Ascent { get; }
    public int Descent { get; }
    public int CapHeight { get; }

    /// <summary>Opens one face of a font file.</summary>
    /// <param name="path">TTF or TTC path.</param>
    /// <param name="face">Face index inside a collection.</param>
    /// <returns>The face when it is embeddable glyf TrueType, otherwise null.</returns>
    public static TrueTypeFont? TryOpen(string path, int face = 0)
    {
        byte[] raw;
        try
        {
            raw = File.ReadAllBytes(path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        if (raw.Length < 16) return null;
        var start = 0;
        if (U32(raw, 0) == 0x74746366)
        {
            if (face >= (int)U32(raw, 8)) return null;
            start = (int)U32(raw, 12 + face * 4);
        }
        else if (face > 0) return null;
        var numTables = U16(raw, start + 4);
        if (numTables == 0 || start + 12 + numTables * 16 > raw.Length) return null;
        var tables = new Dictionary<string, (int Offset, int Length)>(StringComparer.Ordinal);
        for (var i = 0; i < numTables; i++)
        {
            var entry = start + 12 + i * 16;
            tables[Tag(raw, entry)] = ((int)U32(raw, entry + 8), (int)U32(raw, entry + 12));
        }
        foreach (var required in new[] { "head", "hhea", "maxp", "hmtx", "loca", "glyf", "cmap" })
        {
            if (!tables.TryGetValue(required, out var table)) return null;
            if (table.Offset + table.Length > raw.Length) return null;
        }
        try
        {
            var font = new TrueTypeFont(raw, tables);
            return font.Embeddable && font._glyphByCodepoint.Count > 0 ? font : null;
        }
        catch (IndexOutOfRangeException) { return null; }
    }

    /// <summary>Looks up one code point.</summary>
    /// <param name="codepoint">Unicode code point, including values above U+FFFF.</param>
    /// <returns>Glyph identifier, or null when the face has no glyph.</returns>
    public int? Glyph(int codepoint) =>
        _glyphByCodepoint.TryGetValue(codepoint, out var gid) && gid != 0 ? gid : null;

    /// <summary>Advance width of one glyph in design units.</summary>
    /// <param name="gid">Glyph identifier.</param>
    public int Advance(int gid) => U16(_hmtx + Math.Min(gid, _numberOfHMetrics - 1) * 4);

    /// <summary>
    /// Builds a standalone TrueType program that keeps only the glyphs the document needs.
    /// </summary>
    /// <param name="codepoints">Code points to include.</param>
    /// <param name="tag">Subset prefix, for example <c>ABCDEF+</c>.</param>
    /// <param name="font">The subset font program.</param>
    /// <param name="cidByCodepoint">Maps each included code point to its CID, equal to its new glyph index.</param>
    /// <param name="widths">Maps each CID to its advance in units of 1/1000 em.</param>
    public void BuildSubset(
        IReadOnlyCollection<int> codepoints,
        string tag,
        out byte[] font,
        out Dictionary<int, int> cidByCodepoint,
        out Dictionary<int, int> widths)
    {
        var oldToNew = new Dictionary<int, int> { [0] = 0 };
        var order = new List<int> { 0 };
        cidByCodepoint = new Dictionary<int, int>();
        foreach (var codepoint in new SortedSet<int>(codepoints))
        {
            var gid = Glyph(codepoint);
            if (gid is null) continue;
            Include(gid.Value);
            cidByCodepoint[codepoint] = oldToNew[gid.Value];
        }
        void Include(int gid)
        {
            if (oldToNew.ContainsKey(gid)) return;
            oldToNew[gid] = order.Count;
            order.Add(gid);
            foreach (var child in Components(gid)) Include(child);
        }

        var glyf = new MemoryStream();
        var locations = new int[order.Count + 1];
        for (var i = 0; i < order.Count; i++)
        {
            locations[i] = (int)glyf.Length;
            var bytes = GlyphBytes(order[i], oldToNew);
            glyf.Write(bytes, 0, bytes.Length);
            while (glyf.Length % 4 != 0) glyf.WriteByte(0);
        }
        locations[order.Count] = (int)glyf.Length;
        var loca = new byte[(order.Count + 1) * 4];
        for (var i = 0; i <= order.Count; i++) WriteU32(loca, i * 4, (uint)locations[i]);

        var hmtx = new byte[order.Count * 4];
        widths = new Dictionary<int, int>();
        for (var i = 0; i < order.Count; i++)
        {
            var advance = Advance(order[i]);
            widths[i] = advance * 1000 / _unitsPerEm;
            WriteU16(hmtx, i * 4, (ushort)Math.Clamp(advance, 0, ushort.MaxValue));
            WriteU16(hmtx, i * 4 + 2, (ushort)(short)LeftSidebearing(order[i]));
        }

        var head = Copy("head");
        WriteU32(head, 8, 0);
        WriteU16(head, 50, 1);
        var maxp = Copy("maxp");
        WriteU16(maxp, 4, (ushort)order.Count);
        var hhea = Copy("hhea");
        WriteU16(hhea, 34, (ushort)order.Count);
        var post = new byte[32];
        WriteU32(post, 0, 0x00030000);
        var pieces = new List<(string Tag, byte[] Data)>
        {
            ("cmap", BuildCmap(cidByCodepoint)),
            ("glyf", glyf.ToArray()),
            ("head", head),
            ("hhea", hhea),
            ("hmtx", hmtx),
            ("loca", loca),
            ("maxp", maxp),
            ("name", BuildNameTable(tag + PostScriptName, tag + Family)),
            ("post", post)
        };
        foreach (var optional in new[] { "OS/2", "cvt ", "fpgm", "prep" })
            if (_tables.TryGetValue(optional, out var table) && table.Length > 0)
                pieces.Add((optional, Copy(optional)));
        pieces.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));

        font = Assemble(pieces);
        var headRecord = 12 + pieces.FindIndex(piece => piece.Tag == "head") * 16;
        WriteU32(font, (int)U32(font, headRecord + 8) + 8, unchecked(0xB1B0AFBA - Checksum(font)));
    }

    private byte[] GlyphBytes(int gid, Dictionary<int, int> oldToNew)
    {
        var start = _locations[gid];
        var length = _locations[gid + 1] - start;
        if (length <= 0) return [];
        var data = new byte[length];
        Array.Copy(_raw, start, data, 0, length);
        if ((short)U16(data, 0) >= 0) return data;
        var pos = 10;
        while (pos + 4 <= length)
        {
            var flags = U16(data, pos);
            if (oldToNew.TryGetValue(U16(data, pos + 2), out var mapped)) WriteU16(data, pos + 2, (ushort)mapped);
            pos += 4 + ((flags & WordsArgs) != 0 ? 4 : 2);
            if ((flags & OneScale) != 0) pos += 2;
            else if ((flags & TwoScales) != 0) pos += 4;
            else if ((flags & FourScales) != 0) pos += 8;
            if ((flags & MoreComponents) == 0) break;
        }
        return data;
    }

    private IEnumerable<int> Components(int gid)
    {
        var start = _locations[gid];
        var length = _locations[gid + 1] - start;
        if (length <= 10 || S16(start) >= 0) yield break;
        var pos = start + 10;
        var end = start + length;
        while (pos + 4 <= end)
        {
            var flags = U16(_raw, pos);
            yield return U16(_raw, pos + 2);
            pos += 4 + ((flags & WordsArgs) != 0 ? 4 : 2);
            if ((flags & OneScale) != 0) pos += 2;
            else if ((flags & TwoScales) != 0) pos += 4;
            else if ((flags & FourScales) != 0) pos += 8;
            if ((flags & MoreComponents) == 0) yield break;
        }
    }

    private int LeftSidebearing(int gid)
    {
        if (gid < _numberOfHMetrics) return S16(_hmtx + gid * 4 + 2);
        var extra = _hmtx + _numberOfHMetrics * 4 + (gid - _numberOfHMetrics) * 2;
        return extra + 1 < _raw.Length ? S16(extra) : 0;
    }

    private Dictionary<int, int> ReadCmap()
    {
        var map = new Dictionary<int, int>();
        var baseOffset = _tables["cmap"].Offset;
        var best = -1;
        var count = U16(baseOffset + 2);
        for (var i = 0; i < count; i++)
        {
            var record = baseOffset + 4 + i * 8;
            var platform = U16(record);
            var encoding = U16(record + 2);
            var offset = baseOffset + (int)U32(record + 4);
            if (offset + 2 > _raw.Length) continue;
            var format = U16(offset);
            var rank = (platform, encoding, format) switch
            {
                (3, 10, 12) => 6,
                (0, 4, 12) => 6,
                (3, 1, 4) => 5,
                (0, 3, 4) => 5,
                (0, 6, 4) => 5,
                (0, 0, 12) => 4,
                (0, 0, 4) => 3,
                (_, _, 12) => 2,
                (_, _, 4) => 1,
                _ => 0
            };
            if (rank <= best) continue;
            best = rank;
            map.Clear();
            ReadSubtable(offset, format, map);
        }
        return map;
    }

    private void ReadSubtable(int offset, int format, Dictionary<int, int> map)
    {
        if (format == 12)
        {
            var groups = (int)U32(offset + 12);
            for (var i = 0; i < groups; i++)
            {
                var record = offset + 16 + i * 12;
                var start = (int)U32(record);
                var finish = (int)U32(record + 4);
                var glyph = (int)U32(record + 8);
                for (var code = start; code <= finish; code++) map.TryAdd(code, glyph + (code - start));
            }
            return;
        }
        if (format == 4)
        {
            var segments = U16(offset + 6) / 2;
            var ends = offset + 14;
            var starts = ends + segments * 2 + 2;
            var deltas = starts + segments * 2;
            var ranges = deltas + segments * 2;
            for (var i = 0; i < segments; i++)
            {
                var finish = U16(ends + i * 2);
                var start = U16(starts + i * 2);
                var range = U16(ranges + i * 2);
                for (var code = start; code <= finish && code != 0xFFFF; code++)
                {
                    int glyph;
                    if (range == 0) glyph = (code + S16(deltas + i * 2)) & 0xFFFF;
                    else
                    {
                        var address = ranges + i * 2 + range + (code - start) * 2;
                        if (address + 1 >= _raw.Length) continue;
                        glyph = U16(address);
                        if (glyph != 0) glyph = (glyph + S16(deltas + i * 2)) & 0xFFFF;
                    }
                    if (glyph != 0) map.TryAdd(code, glyph);
                }
            }
            return;
        }
        if (format != 6) return;
        var first = U16(offset + 6);
        var count = U16(offset + 8);
        for (var i = 0; i < count; i++)
        {
            var glyph = U16(offset + 10 + i * 2);
            if (glyph != 0) map.TryAdd(first + i, glyph);
        }
    }

    private string? ReadName(int id)
    {
        if (!_tables.TryGetValue("name", out var table)) return null;
        var count = U16(table.Offset + 2);
        var storage = table.Offset + U16(table.Offset + 4);
        for (var i = 0; i < count; i++)
        {
            var record = table.Offset + 6 + i * 12;
            if (U16(record + 6) != id) continue;
            var platform = U16(record);
            var length = U16(record + 8);
            var offset = storage + U16(record + 10);
            if (offset + length > table.Offset + table.Length) continue;
            if (platform is 0 or 3) return Encoding.BigEndianUnicode.GetString(_raw, offset, length);
            if (platform == 1) return Encoding.UTF8.GetString(_raw, offset, length);
        }
        return null;
    }

    private byte[] Copy(string tag)
    {
        var table = _tables[tag];
        var data = new byte[table.Length];
        Array.Copy(_raw, table.Offset, data, 0, table.Length);
        return data;
    }

    private static byte[] Assemble(List<(string Tag, byte[] Data)> pieces)
    {
        var count = pieces.Count;
        var size = 12 + count * 16;
        foreach (var piece in pieces) size += (piece.Data.Length + 3) / 4 * 4;
        var raw = new byte[size];
        WriteU32(raw, 0, 0x00010000);
        WriteU16(raw, 4, (ushort)count);
        var selector = 0;
        while ((2 << selector) <= count) selector++;
        WriteU16(raw, 6, (ushort)(16 << selector));
        WriteU16(raw, 8, (ushort)selector);
        WriteU16(raw, 10, (ushort)((count - (1 << selector)) * 16));
        var offset = 12 + count * 16;
        for (var i = 0; i < count; i++)
        {
            var entry = 12 + i * 16;
            WriteTag(raw, entry, pieces[i].Tag);
            WriteU32(raw, entry + 4, Checksum(pieces[i].Data));
            WriteU32(raw, entry + 8, (uint)offset);
            WriteU32(raw, entry + 12, (uint)pieces[i].Data.Length);
            Array.Copy(pieces[i].Data, 0, raw, offset, pieces[i].Data.Length);
            offset += (pieces[i].Data.Length + 3) / 4 * 4;
        }
        return raw;
    }

    private static byte[] BuildNameTable(string postscript, string family)
    {
        var strings = new[] { family, "Regular", postscript, postscript, "Version 1.000", postscript };
        var payload = new List<byte>();
        var records = new List<(int Id, int Offset, int Length)>();
        for (var i = 0; i < strings.Length; i++)
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(strings[i]);
            records.Add((i + 1, payload.Count, bytes.Length));
            payload.AddRange(bytes);
        }
        var table = new byte[6 + records.Count * 12 + payload.Count];
        WriteU16(table, 2, (ushort)records.Count);
        WriteU16(table, 4, (ushort)(6 + records.Count * 12));
        for (var i = 0; i < records.Count; i++)
        {
            var entry = 6 + i * 12;
            WriteU16(table, entry, 3);
            WriteU16(table, entry + 2, 1);
            WriteU16(table, entry + 4, 0x409);
            WriteU16(table, entry + 6, (ushort)records[i].Id);
            WriteU16(table, entry + 8, (ushort)records[i].Length);
            WriteU16(table, entry + 10, (ushort)records[i].Offset);
        }
        payload.CopyTo(table, 6 + records.Count * 12);
        return table;
    }

    private static byte[] BuildCmap(Dictionary<int, int> cidByCodepoint)
    {
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach (var pair in cidByCodepoint.OrderBy(entry => entry.Key))
        {
            if (groups.Count > 0)
            {
                var last = groups[^1];
                if (last.End + 1 == pair.Key && last.Glyph + (pair.Key - last.Start) == pair.Value)
                {
                    groups[^1] = (last.Start, pair.Key, last.Glyph);
                    continue;
                }
            }
            groups.Add((pair.Key, pair.Key, pair.Value));
        }
        var table = new byte[28 + groups.Count * 12];
        WriteU16(table, 2, 1);
        WriteU16(table, 4, 3);
        WriteU16(table, 6, 10);
        WriteU32(table, 8, 12);
        WriteU16(table, 12, 12);
        WriteU32(table, 16, (uint)table.Length - 12);
        WriteU32(table, 24, (uint)groups.Count);
        for (var i = 0; i < groups.Count; i++)
        {
            var entry = 28 + i * 12;
            WriteU32(table, entry, (uint)groups[i].Start);
            WriteU32(table, entry + 4, (uint)groups[i].End);
            WriteU32(table, entry + 8, (uint)groups[i].Glyph);
        }
        return table;
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        var full = data.Length / 4 * 4;
        for (var i = 0; i < full; i += 4) sum += U32(data, i);
        if (full == data.Length) return sum;
        var tail = 0u;
        for (var i = 0; i < data.Length - full; i++) tail |= (uint)data[full + i] << ((3 - i) * 8);
        return sum + tail;
    }

    private int U16(int index) => U16(_raw, index);
    private uint U32(int index) => U32(_raw, index);
    private int S16(int index) => (short)U16(_raw, index);

    private static int U16(byte[] data, int index) => data[index] << 8 | data[index + 1];
    private static uint U32(byte[] data, int index) =>
        (uint)(data[index] << 24 | data[index + 1] << 16 | data[index + 2] << 8 | data[index + 3]);

    private static string Tag(byte[] data, int index) => Encoding.ASCII.GetString(data, index, 4);
    private static void WriteTag(byte[] data, int index, string tag) =>
        Encoding.ASCII.GetBytes(tag.PadRight(4)).CopyTo(data, index);

    private static void WriteU16(byte[] data, int index, ushort value)
    {
        data[index] = (byte)(value >> 8);
        data[index + 1] = (byte)value;
    }

    private static void WriteU32(byte[] data, int index, uint value)
    {
        data[index] = (byte)(value >> 24);
        data[index + 1] = (byte)(value >> 16);
        data[index + 2] = (byte)(value >> 8);
        data[index + 3] = (byte)value;
    }
}
