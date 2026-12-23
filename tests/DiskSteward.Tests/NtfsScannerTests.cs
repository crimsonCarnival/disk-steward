using System.Buffers.Binary;
using System.Text;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>The NTFS reader is checked against a small volume image built here, record by record.</summary>
public sealed class NtfsScannerTests
{
    private const int Sector = 512, Cluster = 4096, Record = 1024, MftCluster = 4, Records = 64;
    private const uint Directory = 0x10, Reparse = 0x400;
    private static readonly DateTime Written = new(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    [Fact]
    public void Files_folders_links_and_sizes_come_out_of_the_file_table()
    {
        var image = new Volume();
        image.Folder(5, 5, ".");
        image.Folder(30, 5, "docs");
        image.File(31, 30, "a.txt", size: 100);
        image.File(32, 30, "long name.bin", size: 5000, dosName: "LONGNA~1.BIN", nonResident: true);
        image.File(33, 30, "linked.dat", size: 7, secondName: (5, "also.dat"));
        image.Folder(34, 5, "junction", Reparse);
        image.File(35, 34, "behind-junction.txt", size: 999);
        image.File(36, 5, "compressed.exe", size: 8000, nonResident: true, attributes: Reparse, reparseTag: 0x80000017);
        image.File(37, 5, "cloud.txt", size: 50, attributes: Reparse, reparseTag: 0x9000001A);
        image.File(38, 5, "deleted.txt", size: 1, inUse: false);
        image.File(39, 5, "split.iso", size: -1);
        image.Extension(40, baseRecord: 39, dataSize: 12345);

        var scan = NtfsScanner.Scan(image.Read, @"C:\");

        Assert.Equal(
            [
                (@"C:\also.dat", 7L), (@"C:\compressed.exe", 8000L), (@"C:\docs\a.txt", 100L),
                (@"C:\docs\linked.dat", 7L), (@"C:\docs\long name.bin", 5000L), (@"C:\split.iso", 12345L),
            ],
            scan.Files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => (f.Path, f.Length)));
        Assert.Equal(25459, scan.Root.Bytes);
        Assert.Equal(6, scan.Root.FileCount);
        Assert.Equal(["docs"], scan.Root.Children.Select(c => c.Name));
        Assert.Equal(Written, scan.Files.First().LastWriteUtc);
        Assert.Equal([@"C:\cloud.txt", @"C:\junction"], scan.Skipped.Select(s => s.Path).Order());
        Assert.All(scan.Skipped, s => Assert.Equal(SkipReason.ReparsePoint, s.Reason));
    }

    [Fact]
    public void A_volume_that_is_not_ntfs_is_refused()
    {
        static int Zeros(long offset, byte[] buffer, int count) => count;

        Assert.Throws<InvalidDataException>(() => NtfsScanner.Scan(Zeros, @"C:\"));
    }

    [Fact]
    public void A_record_caught_mid_write_is_reported_as_skipped()
    {
        var image = new Volume();
        image.Folder(5, 5, ".");
        image.File(31, 5, "a.txt", size: 1);
        image.Tear(31);

        var scan = NtfsScanner.Scan(image.Read, @"C:\");

        Assert.Empty(scan.Files);
        Assert.Equal(SkipReason.IoError, Assert.Single(scan.Skipped).Reason);
        Assert.True(scan.IsPartial);
    }

    private sealed class Volume
    {
        private readonly byte[] _bytes = new byte[MftCluster * Cluster + Records * Record];

        public Volume()
        {
            "NTFS    "u8.CopyTo(_bytes.AsSpan(3));
            BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(0x0B), Sector);
            _bytes[0x0D] = Cluster / Sector;
            BinaryPrimitives.WriteInt64LittleEndian(_bytes.AsSpan(0x30), MftCluster);
            _bytes[0x40] = unchecked((byte)-10); // 2^10 bytes per record.

            // Record 0 describes the table itself: one run of clusters.
            var run = new byte[] { 0x11, Records * Record / Cluster, MftCluster, 0 };
            Put(0, inUse: true, directory: false, baseRecord: 0, NonResident(0x80, Records * Record, run));
        }

        public int Read(long offset, byte[] buffer, int count)
        {
            Assert.Equal(0, offset % Sector);
            Assert.Equal(0, count % Sector);
            var available = (int)Math.Min(count, _bytes.Length - offset);
            Array.Copy(_bytes, offset, buffer, 0, available);
            return available;
        }

        public void Folder(int record, int parent, string name, uint attributes = 0) =>
            Put(record, true, directory: true, 0,
                Standard(attributes | Directory), Name(parent, name, 1), attributes == Reparse ? ReparsePoint(0xA0000003) : []);

        public void File(int record, int parent, string name, long size, string? dosName = null,
            (int Parent, string Name)? secondName = null, bool nonResident = false, uint attributes = 0,
            uint reparseTag = 0, bool inUse = true) =>
            Put(record, inUse, directory: false, 0,
                Standard(attributes), Name(parent, name, 1),
                dosName is null ? [] : Name(parent, dosName, 2),
                secondName is { } second ? Name(second.Parent, second.Name, 0) : [],
                reparseTag == 0 ? [] : ReparsePoint(reparseTag),
                size < 0 ? [] : nonResident ? NonResident(0x80, size, [0x11, 1, 1, 0]) : Resident(0x80, new byte[size > 200 ? 200 : size]));

        public void Extension(int record, int baseRecord, long dataSize) =>
            Put(record, true, false, baseRecord, NonResident(0x80, dataSize, [0x11, 1, 1, 0]));

        /// <summary>Damages the check word at the end of the record's first sector.</summary>
        public void Tear(int record) => _bytes[MftCluster * Cluster + record * Record + Sector - 1] ^= 0xFF;

        private void Put(int number, bool inUse, bool directory, int baseRecord, params byte[][] attributes)
        {
            var record = _bytes.AsSpan(MftCluster * Cluster + number * Record, Record);
            "FILE"u8.CopyTo(record);
            BinaryPrimitives.WriteUInt16LittleEndian(record[4..], 0x30); // Update sequence array.
            BinaryPrimitives.WriteUInt16LittleEndian(record[6..], Record / Sector + 1);
            BinaryPrimitives.WriteUInt16LittleEndian(record[0x10..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(record[0x14..], 0x38);
            BinaryPrimitives.WriteUInt16LittleEndian(record[0x16..], (ushort)((inUse ? 1 : 0) | (directory ? 2 : 0)));
            BinaryPrimitives.WriteInt64LittleEndian(record[0x20..], baseRecord == 0 ? 0 : (uint)baseRecord | (1L << 48));

            var at = 0x38;
            foreach (var attribute in attributes.Where(a => a.Length > 0))
            {
                attribute.CopyTo(record[at..]);
                at += attribute.Length;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(record[at..], 0xFFFFFFFF);

            // NTFS saves the last two bytes of each sector aside and puts a check word there.
            record[0x30] = 7;
            for (var sector = 1; sector <= Record / Sector; sector++)
            {
                var end = record.Slice(sector * Sector - 2, 2);
                end.CopyTo(record[(0x30 + sector * 2)..]);
                end[0] = 7;
                end[1] = 0;
            }
        }

        private static byte[] Resident(uint type, byte[] content)
        {
            var attribute = new byte[(24 + content.Length + 7) & ~7];
            BinaryPrimitives.WriteUInt32LittleEndian(attribute, type);
            BinaryPrimitives.WriteUInt32LittleEndian(attribute.AsSpan(4), (uint)attribute.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(attribute.AsSpan(16), (uint)content.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(20), 24);
            content.CopyTo(attribute, 24);
            return attribute;
        }

        private static byte[] NonResident(uint type, long size, byte[] runs)
        {
            var attribute = new byte[(64 + runs.Length + 7) & ~7];
            BinaryPrimitives.WriteUInt32LittleEndian(attribute, type);
            BinaryPrimitives.WriteUInt32LittleEndian(attribute.AsSpan(4), (uint)attribute.Length);
            attribute[8] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(32), 64);
            BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(48), size);
            runs.CopyTo(attribute, 64);
            return attribute;
        }

        private static byte[] Standard(uint attributes)
        {
            var content = new byte[48];
            BinaryPrimitives.WriteInt64LittleEndian(content.AsSpan(8), Written.ToFileTimeUtc());
            BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(32), attributes);
            return Resident(0x10, content);
        }

        private static byte[] Name(int parent, string name, byte space)
        {
            var content = new byte[66 + name.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(content, (uint)parent | (1L << 48));
            content[64] = (byte)name.Length;
            content[65] = space;
            Encoding.Unicode.GetBytes(name).CopyTo(content, 66);
            return Resident(0x30, content);
        }

        private static byte[] ReparsePoint(uint tag)
        {
            var content = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(content, tag);
            return Resident(0xC0, content);
        }
    }
}
