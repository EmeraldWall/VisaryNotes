using System.Buffers.Binary;
using System.Text;
using static VisaryNotes.Core.Documents.LittleEndian;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>A minimal reader for Compound File Binary containers (version 3 and 4).</summary>
internal sealed class CompoundFile
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private readonly byte[] _data;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly uint _miniCutoff;
    private readonly List<uint> _fat = new();
    private readonly List<uint> _miniFat = new();
    private readonly Dictionary<string, (uint Start, long Size)> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] _miniStream = [];

    public CompoundFile(byte[] data)
    {
        _data = data;
        ReadOnlySpan<byte> magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        if (data.Length < 512 || !data.AsSpan(0, 8).SequenceEqual(magic))
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var sectorShift = U16(data, 0x1E);
        var miniShift = U16(data, 0x20);
        if (sectorShift is not (9 or 12) || miniShift != 6)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        _sectorSize = 1 << sectorShift;
        _miniSectorSize = 1 << miniShift;
        _miniCutoff = (uint)I32(data, 0x38);

        // The FAT sectors are listed in the header DIFAT (109 entries) and then in chained DIFAT sectors.
        var fatSectors = new List<uint>();
        for (var i = 0; i < 109; i++)
        {
            var s = (uint)I32(data, 0x4C + i * 4);
            if (s < 0xFFFFFFFA)
                fatSectors.Add(s);
        }
        var difat = (uint)I32(data, 0x44);
        var guard = 0;
        while (difat < 0xFFFFFFFA && guard++ < 10000)
        {
            var off = Offset(difat);
            var per = _sectorSize / 4 - 1;
            for (var i = 0; i < per; i++)
            {
                var s = (uint)I32(data, off + i * 4);
                if (s < 0xFFFFFFFA)
                    fatSectors.Add(s);
            }
            difat = (uint)I32(data, off + per * 4);
        }
        foreach (var s in fatSectors)
        {
            var off = Offset(s);
            for (var i = 0; i < _sectorSize / 4; i++)
                _fat.Add((uint)I32(data, off + i * 4));
        }

        var dir = Chain((uint)I32(data, 0x30), long.MaxValue, mini: false);
        (uint Start, long Size) root = (EndOfChain, 0);
        for (var p = 0; p + 128 <= dir.Length; p += 128)
        {
            var nameLen = U16(dir, p + 64);
            var type = dir[p + 66];
            if (nameLen < 2 || nameLen > 64 || type == 0)
                continue;
            var name = Encoding.Unicode.GetString(dir, p, nameLen - 2);
            var start = (uint)I32(dir, p + 116);
            var size = (uint)I32(dir, p + 120);
            if (type == 5)
                root = (start, size);
            else if (type == 2)
                _entries.TryAdd(name, (start, size));
        }

        var miniFatStart = (uint)I32(data, 0x3C);
        if (miniFatStart < 0xFFFFFFFA)
        {
            var mf = Chain(miniFatStart, long.MaxValue, mini: false);
            for (var i = 0; i + 4 <= mf.Length; i += 4)
                _miniFat.Add((uint)I32(mf, i));
        }
        if (root.Start < 0xFFFFFFFA)
            _miniStream = Chain(root.Start, root.Size, mini: false);
    }

    public bool Has(string name) => _entries.ContainsKey(name);

    public byte[]? Stream(string name)
    {
        if (!_entries.TryGetValue(name, out var e))
            return null;
        if (e.Size > ReadLimits.MaxFileBytes)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        return e.Size < _miniCutoff ? Chain(e.Start, e.Size, mini: true) : Chain(e.Start, e.Size, mini: false);
    }

    private int Offset(uint sector)
    {
        var off = (long)(sector + 1) * _sectorSize;
        if (off + _sectorSize > _data.Length)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        return (int)off;
    }

    private byte[] Chain(uint start, long size, bool mini)
    {
        var fat = mini ? _miniFat : _fat;
        var unit = mini ? _miniSectorSize : _sectorSize;
        using var ms = new MemoryStream();
        var sector = start;
        var guard = 0;
        while (sector < 0xFFFFFFFA && ms.Length < size)
        {
            if (guard++ > fat.Count + 1)
                throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
            if (mini)
            {
                var off = (long)sector * unit;
                if (off + unit > _miniStream.Length)
                    break;
                ms.Write(_miniStream, (int)off, unit);
            }
            else
            {
                ms.Write(_data, Offset(sector), unit);
            }
            if (sector >= fat.Count)
                break;
            sector = fat[(int)sector];
        }
        var bytes = ms.ToArray();
        return size < bytes.Length ? bytes[..(int)size] : bytes;
    }
}

/// <summary>Little endian numbers at any place in a byte array, 0 when the place is outside it.</summary>
internal static class LittleEndian
{
    public static int U16(byte[] d, int at) => at >= 0 && at + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at)) : 0;
    public static int I32(byte[] d, int at) => at >= 0 && at + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at)) : 0;
    public static double F64(byte[] d, int at) => at >= 0 && at + 8 <= d.Length ? BinaryPrimitives.ReadDoubleLittleEndian(d.AsSpan(at)) : 0;
}
