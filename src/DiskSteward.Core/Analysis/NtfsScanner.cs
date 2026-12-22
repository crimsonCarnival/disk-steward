using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Core;

/// <summary>Reads <paramref name="count"/> bytes of the volume at a sector-aligned offset.</summary>
public delegate int VolumeReader(long offset, byte[] buffer, int count);

/// <summary>
/// Lists a whole NTFS volume by reading its master file table, without changing anything.
/// This depends on the on-disk format of NTFS, which Microsoft documents only in part, so any
/// layout it does not understand raises <see cref="InvalidDataException"/> and the standard scan
/// takes over.
/// </summary>
public static class NtfsScanner
{
    private const int RootRecord = 5;
    private const int FirstUserRecord = 24; // Below this are NTFS's own files, which Windows never lists.
    private const int ChunkBytes = 1 << 20;
    private const uint ReparseAttribute = 0x400;
    private const uint CompressedByWindows = 0x80000017; // Shown by Windows as an ordinary file.

    private sealed class Entry
    {
        public bool Used;
        public bool Directory;
        public ushort Sequence;
        public uint Attributes;
        public uint ReparseTag;
        public long Written;
        public long Size;
        public List<(int Parent, ushort Sequence, string Name)>? Names;
    }

    public static ScanResult Scan(VolumeReader read, string root, IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var boot = new byte[4096];
        if (read(0, boot, boot.Length) < 512 || !boot.AsSpan(3, 8).SequenceEqual("NTFS    "u8))
            throw new InvalidDataException("Not an NTFS volume.");

        var sector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(0x0B));
        var perCluster = boot[0x0D] > 0x80 ? 1 << (256 - boot[0x0D]) : boot[0x0D];
        var cluster = sector * perCluster;
        var recordCode = (sbyte)boot[0x40];
        var recordBytes = recordCode < 0 ? 1 << -recordCode : recordCode * cluster;
        if (sector < 512 || cluster <= 0 || recordBytes is < 1024 or > 4096)
            throw new InvalidDataException("Unexpected NTFS geometry.");

        var first = new byte[Math.Max(recordBytes, sector)];
        var table = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x30)) * cluster;
        if (read(table, first, first.Length) < recordBytes || !Repair(first.AsSpan(0, recordBytes), sector))
            throw new InvalidDataException("The file table cannot be read.");
        var (runs, tableBytes) = TableRuns(first.AsSpan(0, recordBytes));
        if (runs.Sum(r => r.Clusters) * cluster < tableBytes)
            throw new InvalidDataException("The file table is split in a way this reader does not follow.");

        var entries = new Entry?[tableBytes / recordBytes];
        var torn = new List<SkippedPath>();
        var buffer = new byte[ChunkBytes];
        var number = 0;
        long bytes = 0;
        var files = 0;
        var sinceReport = Stopwatch.StartNew();

        foreach (var (start, clusters) in runs)
        {
            var remaining = clusters * cluster;
            for (var offset = start * cluster; remaining > 0 && number < entries.Length && !ct.IsCancellationRequested;)
            {
                var count = (int)Math.Min(remaining, ChunkBytes);
                if (read(offset, buffer, count) != count) throw new InvalidDataException("The file table ends early.");
                offset += count;
                remaining -= count;

                for (var at = 0; at + recordBytes <= count && number < entries.Length; at += recordBytes, number++)
                {
                    var record = buffer.AsSpan(at, recordBytes);
                    if (!record.StartsWith("FILE"u8)) continue;
                    if (!Repair(record, sector)) torn.Add(new SkippedPath($"{root}$MFT record {number}", SkipReason.IoError));
                    else Parse(record, number, entries, ref files, ref bytes);
                }
                if (sinceReport.ElapsedMilliseconds >= 200)
                {
                    progress?.Report(new ScanProgress(files, bytes, root));
                    sinceReport.Restart();
                }
            }
        }

        return Build(entries, root, torn, ct.IsCancellationRequested, clock);
    }

    /// <summary>Scans a drive such as C:\. Needs administrator rights; the volume is opened for reading only.</summary>
    public static ScanResult ScanVolume(string root, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var drive = new DriveInfo(root);
        if (!drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not an NTFS volume.");

        using var volume = File.OpenHandle($@"\\.\{root.TrimEnd('\\')}", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Scan((offset, buffer, count) => ReadFully(volume, offset, buffer.AsSpan(0, count)), root, progress, ct);
    }

    private static int ReadFully(SafeFileHandle volume, long offset, Span<byte> into)
    {
        var total = 0;
        while (total < into.Length)
        {
            var got = RandomAccess.Read(volume, into[total..], offset + total);
            if (got == 0) break;
            total += got;
        }
        return total;
    }

    /// <summary>Puts back the bytes NTFS moves aside at each sector end. False if a sector was not written whole.</summary>
    private static bool Repair(Span<byte> record, int sector)
    {
        var array = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        // The stride is 512 bytes even on disks with larger sectors.
        var stride = count > 1 ? record.Length / (count - 1) : sector;
        if (array + count * 2 > record.Length || (count - 1) * stride > record.Length) return false;

        for (var i = 1; i < count; i++)
        {
            var end = record.Slice(i * stride - 2, 2);
            if (!end.SequenceEqual(record.Slice(array, 2))) return false;
            record.Slice(array + i * 2, 2).CopyTo(end);
        }
        return true;
    }

    private static (List<(long Lcn, long Clusters)> Runs, long Size) TableRuns(ReadOnlySpan<byte> record)
    {
        for (var at = (int)BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]); Attribute(record, at, out var attribute); at += attribute.Length)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(attribute) != 0x80 || attribute[8] == 0 || attribute[9] != 0) continue;

            var runs = new List<(long, long)>();
            var data = attribute[BinaryPrimitives.ReadUInt16LittleEndian(attribute[32..])..];
            long cluster = 0;
            for (var i = 0; i < data.Length && data[i] != 0;)
            {
                int lengthBytes = data[i] & 0x0F, offsetBytes = data[i] >> 4;
                i++;
                if (lengthBytes is 0 or > 8 || offsetBytes > 8 || i + lengthBytes + offsetBytes > data.Length)
                    throw new InvalidDataException("Damaged run list.");
                var length = Number(data.Slice(i, lengthBytes), signed: false);
                i += lengthBytes;
                if (offsetBytes == 0) continue; // Sparse: nothing on disk.
                cluster += Number(data.Slice(i, offsetBytes), signed: true);
                i += offsetBytes;
                runs.Add((cluster, length));
            }
            return (runs, BinaryPrimitives.ReadInt64LittleEndian(attribute[48..]));
        }
        throw new InvalidDataException("The file table has no data.");
    }

    private static long Number(ReadOnlySpan<byte> bytes, bool signed)
    {
        long value = 0;
        for (var i = bytes.Length - 1; i >= 0; i--) value = (value << 8) | bytes[i];
        var spare = 64 - bytes.Length * 8;
        return signed ? (value << spare) >> spare : value;
    }

    private static bool Attribute(ReadOnlySpan<byte> record, int at, out ReadOnlySpan<byte> attribute)
    {
        attribute = default;
        if (at < 0 || at + 24 > record.Length || BinaryPrimitives.ReadUInt32LittleEndian(record[at..]) == 0xFFFFFFFF) return false;
        var length = BinaryPrimitives.ReadInt32LittleEndian(record[(at + 4)..]);
        if (length < 24 || at + length > record.Length) return false;
        attribute = record.Slice(at, length);
        return true;
    }

    private static void Parse(ReadOnlySpan<byte> record, int number, Entry?[] entries, ref int files, ref long bytes)
    {
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(record[0x16..]);
        if ((flags & 1) == 0) return;

        // A file with many attributes continues in further records that point back to the first.
        var owner = (int)(BinaryPrimitives.ReadInt64LittleEndian(record[0x20..]) & 0xFFFF_FFFF_FFFF);
        var isBase = owner == 0;
        if (isBase) owner = number;
        if (owner >= entries.Length) return;
        var entry = entries[owner] ??= new Entry();
        if (isBase)
        {
            entry.Used = true;
            entry.Directory = (flags & 2) != 0;
            entry.Sequence = BinaryPrimitives.ReadUInt16LittleEndian(record[0x10..]);
            if (!entry.Directory) files++;
        }

        for (var at = (int)BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]); Attribute(record, at, out var attribute); at += attribute.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(attribute);
            var resident = attribute[8] == 0;
            ReadOnlySpan<byte> content = default;
            if (resident)
            {
                var length = BinaryPrimitives.ReadInt32LittleEndian(attribute[16..]);
                var offset = BinaryPrimitives.ReadUInt16LittleEndian(attribute[20..]);
                if (length < 0 || offset + length > attribute.Length) continue;
                content = attribute.Slice(offset, length);
            }

            switch (type)
            {
                case 0x10 when content.Length >= 36:
                    entry.Written = BinaryPrimitives.ReadInt64LittleEndian(content[8..]);
                    entry.Attributes = BinaryPrimitives.ReadUInt32LittleEndian(content[32..]);
                    break;
                case 0x30 when content.Length >= 66 && content[65] != 2 && content.Length >= 66 + content[64] * 2: // 2 is the short DOS name.
                    var parent = BinaryPrimitives.ReadInt64LittleEndian(content);
                    (entry.Names ??= []).Add(((int)(parent & 0xFFFF_FFFF_FFFF), (ushort)(parent >>> 48),
                        Encoding.Unicode.GetString(content.Slice(66, content[64] * 2))));
                    break;
                case 0x80 when attribute[9] == 0: // The unnamed stream is the file's content.
                    if (resident) entry.Size = content.Length;
                    else if (BinaryPrimitives.ReadInt64LittleEndian(attribute[16..]) == 0)
                        entry.Size = BinaryPrimitives.ReadInt64LittleEndian(attribute[48..]);
                    bytes += entry.Size;
                    break;
                case 0xC0 when content.Length >= 4:
                    entry.ReparseTag = BinaryPrimitives.ReadUInt32LittleEndian(content);
                    break;
            }
        }
    }

    private static ScanResult Build(Entry?[] entries, string root, List<SkippedPath> skipped, bool canceled, Stopwatch clock)
    {
        var rootNode = new FolderNode(root, root);
        var folders = new Dictionary<int, FolderNode?> { [RootRecord] = rootNode };
        var files = new FileList();
        var folderNames = new HashSet<string>(StringComparer.Ordinal); // Equal names share a string.

        static bool Linked(Entry e) => (e.Attributes & ReparseAttribute) != 0 && e.ReparseTag != CompressedByWindows;

        FolderNode? Folder(int number, ushort sequence, int depth)
        {
            if (number >= entries.Length || entries[number] is not { Used: true, Directory: true } entry) return null;
            if (sequence != 0 && number != RootRecord && entry.Sequence != sequence) return null; // The record was reused.
            if (folders.TryGetValue(number, out var known)) return known;
            if (number < FirstUserRecord || entry.Names is not [var name, ..] || Linked(entry) || depth > 512) return null;

            folders[number] = null; // Stops a damaged table from looping.
            if (Folder(name.Parent, name.Sequence, depth + 1) is not { } parent) return null;
            if (!folderNames.TryGetValue(name.Name, out var shared)) folderNames.Add(shared = name.Name);
            return folders[number] = parent.Add(shared);
        }

        for (var number = FirstUserRecord; number < entries.Length; number++)
        {
            if (entries[number] is not { Used: true, Names: { } names } entry) continue;
            if (entry.Directory && !Linked(entry))
            {
                Folder(number, 0, 0);
                continue;
            }
            foreach (var (parentNumber, sequence, name) in names)
            {
                if (Folder(parentNumber, sequence, 0) is not { } parent) continue;
                if (Linked(entry))
                {
                    skipped.Add(new SkippedPath(Path.Combine(parent.Path, name), SkipReason.ReparsePoint));
                    continue;
                }
                files.Add(parent, name, entry.Size,
                    entry.Written > 0 ? DateTime.FromFileTimeUtc(entry.Written) : default);
                parent.Bytes += entry.Size;
                parent.FileCount++;
            }
            if (!entry.Directory) entries[number] = null; // Packed now; holding both would double the peak.
        }

        var order = new List<FolderNode> { rootNode };
        for (var i = 0; i < order.Count; i++) order.AddRange(order[i].Children);
        for (var i = order.Count - 1; i >= 0; i--)
            foreach (var child in order[i].Children)
            {
                order[i].Bytes += child.Bytes;
                order[i].FileCount += child.FileCount;
            }

        return new ScanResult(rootNode, files, skipped, canceled, clock.Elapsed);
    }
}
