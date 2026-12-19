// Owner 2026-12-15 ("do not miss any file"): a reader for the Microsoft Compound File Binary format (the container of old Word .doc, Excel .xls,
// PowerPoint .ppt and Outlook .msg files), written from the published [MS-CFB] layout: header, FAT / DIFAT chains, the directory tree, the mini stream.
// Read only; every chain walk is bounded by the file's own sector count, so a damaged file throws instead of looping.
using System.Text;

namespace VAANI.Storage.Formats;

public sealed class CompoundFile
{
    public sealed record Entry(int Id, string Name, int Type, int Left, int Right, int Child, uint Start, long Size);

    private const uint EndOfChain = 0xFFFFFFFE, FreeSect = 0xFFFFFFFF;
    private readonly byte[] _b;
    private readonly int _sector, _mini;
    private readonly uint _miniCutoff;
    private readonly List<uint> _fat = new();
    private readonly List<uint> _miniFat = new();
    private readonly byte[] _miniStream;
    public IReadOnlyList<Entry> Entries { get; }

    public static readonly byte[] Signature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    public static bool IsCompoundFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var h = new byte[8];
            return fs.Read(h, 0, 8) == 8 && h.AsSpan().SequenceEqual(Signature);
        }
        catch (Exception) { return false; }
    }

    public CompoundFile(string path) : this(File.ReadAllBytes(path)) { }

    public CompoundFile(byte[] bytes)
    {
        _b = bytes;
        if (_b.Length < 512 || !_b.AsSpan(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("not a compound file");
        _sector = 1 << BitConverter.ToUInt16(_b, 0x1E);
        _mini = 1 << BitConverter.ToUInt16(_b, 0x20);
        if (_sector is not (512 or 4096) || _mini != 64) throw new InvalidDataException("unsupported sector size");
        var firstDir = BitConverter.ToUInt32(_b, 0x30);
        _miniCutoff = BitConverter.ToUInt32(_b, 0x38);
        var firstMiniFat = BitConverter.ToUInt32(_b, 0x3C);
        var firstDifat = BitConverter.ToUInt32(_b, 0x44);
        var numDifat = BitConverter.ToUInt32(_b, 0x48);
        // the FAT sector list: 109 entries in the header, then the DIFAT chain
        var fatSectors = new List<uint>();
        for (var i = 0; i < 109; i++)
        {
            var s = BitConverter.ToUInt32(_b, 0x4C + i * 4);
            if (s < 0xFFFFFFFA) fatSectors.Add(s);
        }
        var d = firstDifat;
        for (var n = 0; n < numDifat && d < 0xFFFFFFFA && n < SectorCount; n++)
        {
            var off = Offset(d);
            var per = _sector / 4 - 1;
            for (var i = 0; i < per; i++)
            {
                var s = BitConverter.ToUInt32(_b, off + i * 4);
                if (s < 0xFFFFFFFA) fatSectors.Add(s);
            }
            d = BitConverter.ToUInt32(_b, off + per * 4);
        }
        foreach (var fs in fatSectors)
        {
            var off = Offset(fs);
            for (var i = 0; i < _sector / 4; i++) _fat.Add(BitConverter.ToUInt32(_b, off + i * 4));
        }
        var miniFatBytes = ReadChain(firstMiniFat, long.MaxValue);
        for (var i = 0; i + 4 <= miniFatBytes.Length; i += 4) _miniFat.Add(BitConverter.ToUInt32(miniFatBytes, i));
        var dir = ReadChain(firstDir, long.MaxValue);
        var entries = new List<Entry>();
        for (var i = 0; i + 128 <= dir.Length; i += 128)
        {
            var nameLen = BitConverter.ToUInt16(dir, i + 0x40);
            var name = nameLen >= 2 && nameLen <= 64 ? Encoding.Unicode.GetString(dir, i, nameLen - 2) : "";
            var size = _sector == 512 ? BitConverter.ToUInt32(dir, i + 0x78) : (long)BitConverter.ToUInt64(dir, i + 0x78);
            entries.Add(new Entry(i / 128, name, dir[i + 0x42], BitConverter.ToInt32(dir, i + 0x44), BitConverter.ToInt32(dir, i + 0x48),
                BitConverter.ToInt32(dir, i + 0x4C), BitConverter.ToUInt32(dir, i + 0x74), size));
        }
        Entries = entries;
        _miniStream = entries.Count > 0 && entries[0].Type == 5 ? ReadChain(entries[0].Start, entries[0].Size) : Array.Empty<byte>();
    }

    private long SectorCount => (_b.Length - 512L) / _sector + 1;

    private int Offset(uint sector)
    {
        var off = 512L + (long)sector * _sector;
        if (off < 0 || off + _sector > _b.Length + (long)_sector) throw new InvalidDataException("sector out of range");
        return (int)off;
    }

    private byte[] ReadChain(uint start, long size)
    {
        using var ms = new MemoryStream();
        var s = start;
        long guard = 0;
        while (s != EndOfChain && s != FreeSect && s < 0xFFFFFFFA && ms.Length < size)
        {
            if (++guard > SectorCount + 1) throw new InvalidDataException("FAT chain loops");
            var off = Offset(s);
            var n = (int)Math.Min(_sector, Math.Min(_b.Length - off, size - ms.Length));
            if (n <= 0) break;
            ms.Write(_b, off, n);
            s = s < _fat.Count ? _fat[(int)s] : EndOfChain;
        }
        return ms.ToArray();
    }

    private byte[] ReadMiniChain(uint start, long size)
    {
        using var ms = new MemoryStream();
        var s = start;
        long guard = 0;
        while (s != EndOfChain && s != FreeSect && s < 0xFFFFFFFA && ms.Length < size)
        {
            if (++guard > _miniFat.Count + 1) throw new InvalidDataException("mini FAT chain loops");
            var off = (long)s * _mini;
            if (off >= _miniStream.Length) break;
            var n = (int)Math.Min(_mini, Math.Min(_miniStream.Length - off, size - ms.Length));
            ms.Write(_miniStream, (int)off, n);
            s = s < _miniFat.Count ? _miniFat[(int)s] : EndOfChain;
        }
        return ms.ToArray();
    }

    /// <summary>The bytes of a stream entry.</summary>
    public byte[] Read(Entry e) => e.Type != 2 ? Array.Empty<byte>() : e.Size < _miniCutoff ? ReadMiniChain(e.Start, e.Size) : ReadChain(e.Start, e.Size);

    /// <summary>The direct children of a storage (the root = entry 0), walking its red-black tree.</summary>
    public IReadOnlyList<Entry> Children(Entry storage)
    {
        var list = new List<Entry>();
        var stack = new Stack<int>();
        var seen = new HashSet<int>();
        if (storage.Child >= 0) stack.Push(storage.Child);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (id < 0 || id >= Entries.Count || !seen.Add(id)) continue;
            var e = Entries[id];
            list.Add(e);
            if (e.Left >= 0) stack.Push(e.Left);
            if (e.Right >= 0) stack.Push(e.Right);
        }
        return list;
    }

    public Entry Root => Entries[0];

    /// <summary>The stream with this name directly under <paramref name="storage"/> (root when null), or null.</summary>
    public Entry? Find(string name, Entry? storage = null) =>
        Children(storage ?? Root).FirstOrDefault(e => e.Type == 2 && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
}
