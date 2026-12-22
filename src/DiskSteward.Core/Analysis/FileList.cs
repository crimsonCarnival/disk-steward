using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DiskSteward.Core;

/// <summary>
/// The files of a scan, packed. A drive holds millions of files, and an object with its own name string for each
/// takes about three times the memory, so a <see cref="ScannedFile"/> is made only when one is asked for.
/// Folder paths are not stored either, only the folders they can be made from.
/// Filtering and sorting give lists that share the packed data and hold only positions.
/// Add files from one thread, and only before the list is read.
/// </summary>
[CollectionBuilder(typeof(FileList), nameof(Create))]
public sealed class FileList : IReadOnlyList<ScannedFile>
{
    private readonly Store _store;
    private readonly int[]? _picked; // Null means every file of the store.

    public FileList() => _store = new Store();

    private FileList(Store store, int[] picked) => (_store, _picked) = (store, picked);

    public static FileList Create(ReadOnlySpan<ScannedFile> files)
    {
        var list = new FileList();
        foreach (var file in files) list.Add(file.Directory, file.Name, file.Length, file.LastWriteUtc);
        return list;
    }

    public int Count => _picked?.Length ?? _store.Count;

    public ScannedFile this[int index] => new(FolderOf(index), NameOf(index), LengthOf(index), WrittenOf(index));

    // Reading one value makes no ScannedFile, which matters when going through a whole drive.
    public long LengthOf(int index) => At(index).Length;
    public DateTime WrittenOf(int index) => new(At(index).Written, DateTimeKind.Utc);
    public string FolderOf(int index) => _store.PathOf(At(index).Folder);
    public string NameOf(int index) => _store.Name(At(index).Name);

    public long TotalBytes
    {
        get
        {
            long total = 0;
            for (var i = 0; i < Count; i++) total += LengthOf(i);
            return total;
        }
    }

    /// <summary>For files that do not come with a scanned folder.</summary>
    public void Add(string folder, ReadOnlySpan<char> name, long length, DateTime writtenUtc) =>
        Add(_store.Number(folder), name, length, writtenUtc);

    public void Add(FolderNode folder, ReadOnlySpan<char> name, long length, DateTime writtenUtc) =>
        Add(_store.Number(folder), name, length, writtenUtc);

    private void Add(int folder, ReadOnlySpan<char> name, long length, DateTime writtenUtc)
    {
        if (_picked is not null) throw new InvalidOperationException("A filtered list cannot grow.");
        _store.Add(folder, name, length, writtenUtc.Ticks);
    }

    /// <summary>Works a value out once per folder, then gives it for the file at a position in this list.</summary>
    public Func<int, T> PerFolder<T>(Func<string, T> of)
    {
        var values = _store.Folders.Select(f => of(f.Path)).ToArray();
        return i => values[At(i).Folder];
    }

    /// <param name="keep">Gets a position in this list.</param>
    public FileList Filter(Func<int, bool> keep)
    {
        var picked = new List<int>();
        for (var i = 0; i < Count; i++)
            if (keep(i)) picked.Add(_picked?[i] ?? i);
        return new FileList(_store, picked.ToArray());
    }

    /// <summary>The test runs once per folder, not once per file.</summary>
    public FileList FilterFolders(Func<string, bool> keep)
    {
        return Filter(PerFolder(keep));
    }

    /// <summary>Files of the same size keep their order.</summary>
    public FileList LargestFirst()
    {
        var sorted = _picked?.ToArray() ?? Enumerable.Range(0, Count).ToArray();
        var order = Enumerable.Range(0, sorted.Length).ToArray();
        var lengths = new long[sorted.Length];
        for (var i = 0; i < lengths.Length; i++) lengths[i] = LengthOf(i);
        Array.Sort(order, (a, b) => lengths[b].CompareTo(lengths[a]) is var c and not 0 ? c : a.CompareTo(b));
        for (var i = 0; i < order.Length; i++) order[i] = sorted[order[i]];
        return new FileList(_store, order);
    }

    /// <summary>Finds the files directly inside a folder without going through all of them each time.</summary>
    public Func<string, FileList> ByFolder()
    {
        var starts = new int[_store.Folders.Count + 1];
        for (var i = 0; i < Count; i++) starts[At(i).Folder + 1]++;
        for (var i = 1; i < starts.Length; i++) starts[i] += starts[i - 1];

        var grouped = new int[Count];
        var next = starts.ToArray();
        for (var i = 0; i < Count; i++) grouped[next[At(i).Folder]++] = _picked?[i] ?? i;
        return folder => new FileList(_store,
            _store.TryGetNumber(folder, out var number) ? grouped[starts[number]..starts[number + 1]] : []);
    }

    public IEnumerator<ScannedFile> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private ref readonly Entry At(int index) => ref _store.At(_picked is null ? index : _picked[index]);

    private readonly record struct Entry(long Length, long Written, int Folder, uint Name);

    private sealed class Store
    {
        // Data grows in blocks, so it is never copied as a whole. The first block starts small: most scans are.
        private const int EntryBits = 14, NameBits = 18;
        private const int EntryBlock = 1 << EntryBits, NameBlock = 1 << NameBits;
        private const ushort Wide = 0x8000;

        private readonly List<Entry[]> _entries = [];
        private readonly List<byte[]> _names = [];
        private int _nameEnd; // In the last block.
        // Folder numbers found by path. The paths are made when compared, so none is kept.
        private readonly HashSet<int> _numbers;
        private readonly HashSet<int>.AlternateLookup<string> _byPath;
        // Files of a folder mostly follow each other. One reference, so readers on other threads see a matching pair.
        private Tuple<int, string>? _lastPath;

        public Store()
        {
            _numbers = new(new ByPath(Folders));
            _byPath = _numbers.GetAlternateLookup<string>();
        }

        public int Count { get; private set; }
        public List<FolderNode> Folders { get; } = [];

        public ref readonly Entry At(int index)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            return ref _entries[index >> EntryBits][index & (EntryBlock - 1)];
        }

        public string PathOf(int number)
        {
            if (_lastPath is { } last && last.Item1 == number) return last.Item2;
            var path = Folders[number].Path;
            _lastPath = new(number, path);
            return path;
        }

        public bool TryGetNumber(string path, out int number) => _byPath.TryGetValue(path, out number);

        public void Add(int folder, ReadOnlySpan<char> name, long length, long written)
        {
            var at = Count & (EntryBlock - 1);
            if (at == 0) _entries.Add(new Entry[Count == 0 ? 16 : EntryBlock]);
            var block = _entries[^1];
            if (at == block.Length)
            {
                Array.Resize(ref block, block.Length * 2);
                _entries[^1] = block;
            }
            block[at] = new Entry(length, written, folder, Save(name));
            Count++;
        }

        public int Number(string path) => TryGetNumber(path, out var number) ? number : Append(new FolderNode(path, path));

        public int Number(FolderNode folder)
        {
            var number = folder.Number;
            if (number < Folders.Count && ReferenceEquals(Folders[number], folder)) return number;
            return folder.Number = TryGetNumber(folder.Path, out number) ? number : Append(folder);
        }

        private int Append(FolderNode folder)
        {
            Folders.Add(folder);
            _numbers.Add(Folders.Count - 1);
            return Folders.Count - 1;
        }

        /// <summary>
        /// One byte per character when all of them fit, two otherwise. UTF-8 is not used because Windows allows
        /// names that are not valid Unicode, and those must come back exactly.
        /// </summary>
        private uint Save(ReadOnlySpan<char> name)
        {
            if (name.Length >= Wide) throw new PathTooLongException();
            var wide = name.ContainsAnyExceptInRange('\0', '\u00FF');
            var size = sizeof(ushort) + name.Length * (wide ? sizeof(char) : 1);
            Reserve(size);

            var into = _names[^1].AsSpan(_nameEnd, size);
            var header = (ushort)(name.Length | (wide ? Wide : 0));
            MemoryMarshal.Write(into, in header);
            into = into[sizeof(ushort)..];
            if (wide) MemoryMarshal.AsBytes(name).CopyTo(into);
            else for (var i = 0; i < name.Length; i++) into[i] = (byte)name[i];

            var at = ((uint)(_names.Count - 1) << NameBits) | (uint)_nameEnd;
            _nameEnd += size;
            return at;
        }

        private void Reserve(int size)
        {
            if (_names.Count > 0 && _nameEnd + size <= _names[^1].Length) return;
            if (_names.Count == 1 && _names[0].Length < NameBlock)
            {
                var first = _names[0];
                Array.Resize(ref first, Math.Clamp(Math.Max(first.Length * 2, _nameEnd + size), 0, NameBlock));
                _names[0] = first;
                if (_nameEnd + size <= first.Length) return;
            }
            if (_names.Count == 1 << (32 - NameBits)) Full();
            _names.Add(new byte[_names.Count == 0 ? Math.Max(1024, size) : NameBlock]);
            _nameEnd = 0;
        }

        /// <summary>Exact case: Windows can hold two folders whose names differ only in case.</summary>
        private sealed class ByPath(List<FolderNode> folders) : IEqualityComparer<int>, IAlternateEqualityComparer<string, int>
        {
            public bool Equals(int a, int b) => a == b;
            public int GetHashCode(int number) => GetHashCode(folders[number].Path);
            public bool Equals(string path, int number) => folders[number].Path == path;
            public int GetHashCode(string path) => path.GetHashCode();
            public int Create(string path) => throw new NotSupportedException();
        }

        [DoesNotReturn]
        private static void Full() => throw new IOException("Too many files for one scan.");

        public string Name(uint at)
        {
            var from = _names[(int)(at >> NameBits)].AsSpan((int)(at & (NameBlock - 1)));
            var header = MemoryMarshal.Read<ushort>(from);
            from = from[sizeof(ushort)..];
            var length = header & ~Wide;
            return (header & Wide) != 0
                ? new string(MemoryMarshal.Cast<byte, char>(from[..(length * sizeof(char))]))
                : string.Create(length, from[..length], static (text, bytes) =>
                {
                    for (var i = 0; i < text.Length; i++) text[i] = (char)bytes[i];
                });
        }
    }
}
