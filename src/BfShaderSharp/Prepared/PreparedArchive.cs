using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using BfShaderSharp.Binary;
using BfShaderSharp.Errors;

namespace BfShaderSharp.Prepared;

/// <summary>A prepared file: shading models with their programs, bindings and decompiled GLSL.</summary>
/// <remarks>
/// Reading checks the header and the table positions and nothing else; models, strings and blobs are read when asked
/// for. A blob is decompressed on request, and the file bytes are never copied, so a memory-mapped file costs only the
/// pages that are touched. A stages file (see <see cref="PreparedWriter.WriteStages"/>) reads its tables from the tables file it names, which every
/// stages file of one archive shares and which is mapped once for the process; its own blobs are numbered after that file's.
/// </remarks>
public sealed class PreparedArchive : IDisposable
{
    private readonly MappedFile? _mapping;
    private readonly ByteView _view;
    private readonly long _modelTable;
    private readonly long _stringTable;
    private readonly long _blobTable;

    // For a stages file: the tables file, and where each model's variations have their stages listed.
    private readonly PreparedArchive? _tables;
    private readonly Dictionary<int, long>[] _stages = [];

    // Tables files, mapped once and kept for the process. They are named by their content, so one path always holds the same bytes.
    private static readonly ConcurrentDictionary<string, Lazy<PreparedArchive>> Shared = new(StringComparer.OrdinalIgnoreCase);

    private PreparedArchive(ByteView view, PreparedArchive tables, MappedFile? mapping)
    {
        _mapping = mapping;
        _view = view;
        _tables = tables;
        ModelCount = view.Count(8);
        if (ModelCount != tables.ModelCount) throw new BfShaderFormatException($"The stages file lists {ModelCount} models and its tables file has {tables.ModelCount}", 8);
        _blobTable = Position(view, 0x20, 8);
        int own = view.Count(_blobTable);
        Position(view, 0x20, 8 + (long)own * PreparedLayout.BlobEntrySize);
        BlobCount = tables.BlobCount + own;
        StringCount = tables.StringCount;
        _stages = new Dictionary<int, long>[ModelCount];
        long at = Position(view, 0x10, (long)ModelCount * 4);
        for (int model = 0; model < ModelCount; model++)
        {
            int count = view.Count(at);
            at += 4;
            if (at + (long)count * PreparedLayout.StageListEntrySize > view.Length) throw new BfShaderFormatException("A stage list runs past the file", at);
            Dictionary<int, long> listed = new(count);
            for (int i = 0; i < count; i++, at += PreparedLayout.StageListEntrySize) listed[view.Count(at)] = at + 4;
            _stages[model] = listed;
        }
    }

    private PreparedArchive(ByteView view, MappedFile? mapping = null)
    {
        _mapping = mapping;
        _view = view;
        ModelCount = view.Count(8);
        _modelTable = Position(view, 0x10, (long)ModelCount * 8);
        _stringTable = Position(view, 0x18, 8);
        _blobTable = Position(view, 0x20, 8);
        StringCount = view.Count(_stringTable);
        BlobCount = view.Count(_blobTable);
        Position(view, 0x18, 4 + (long)(StringCount + 1) * 4);
        Position(view, 0x20, 8 + (long)BlobCount * PreparedLayout.BlobEntrySize);
    }

    public int ModelCount { get; }

    public int StringCount { get; }

    public int BlobCount { get; }

    /// <summary>Reads a prepared file from memory; a stages file also needs the tables file it names.</summary>
    public static PreparedArchive Read(ReadOnlyMemory<byte> bytes, PreparedArchive? tables = null)
    {
        ByteView view = Check(new ByteView(bytes));
        if (view.U32(4) != PreparedLayout.StagesVersion) return new PreparedArchive(view);
        return new PreparedArchive(view, tables ?? throw new BfShaderFormatException($"The stages file needs its tables file, {TablesName(view)}", 4), null);
    }

    private static ByteView Check(ByteView view)
    {
        if (view.Length < PreparedLayout.HeaderSize || view.U32(0) != PreparedLayout.Magic) throw new BfShaderFormatException("Not a prepared shader file", 0);
        if (view.U32(4) is not (PreparedLayout.Version or PreparedLayout.StagesVersion)) throw new BfShaderUnsupportedException($"Prepared file version {view.U32(4)} is not supported", 4);
        if (view.U64(0x30) != (ulong)view.Length) throw new BfShaderFormatException("Prepared file size does not match its header", 0x30);
        return view;
    }

    // The name of the tables file a stages file reads from.
    private static string TablesName(ByteView view)
    {
        long at = Position(view, 0x18, 4);
        return Encoding.UTF8.GetString(view.Bytes(at + 4, view.Count(at)).Span);
    }

    // The tables file is beside the stages file, or in the shared folder beside the folder the stages file is in.
    private static PreparedArchive Tables(string path, string name)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string file = Path.Combine(folder, name);
        if (!File.Exists(file)) file = Path.Combine(Path.GetDirectoryName(folder) ?? folder, "shared", name);
        Lazy<PreparedArchive> tables = Shared.GetOrAdd(file, f => new Lazy<PreparedArchive>(() => Open(f)));
        try { return tables.Value; }
        catch
        {
            Shared.TryRemove(file, out _);
            throw;
        }
    }

    // Maps the file instead of reading it, so opening costs nothing and only the programs that are used are loaded from disk.
    public static PreparedArchive Open(string path)
    {
        MappedFile mapping = MappedFile.Open(path);
        try
        {
            ByteView view = Check(new ByteView(mapping.Memory));
            return view.U32(4) == PreparedLayout.StagesVersion ? new PreparedArchive(view, Tables(path, TablesName(view)), mapping) : new PreparedArchive(view, mapping);
        }
        catch
        {
            ((IDisposable)mapping).Dispose();
            throw;
        }
    }

    public void Dispose() => (_mapping as IDisposable)?.Dispose();

    public PreparedModel Model(int index)
    {
        if ((uint)index >= (uint)ModelCount) throw new ArgumentOutOfRangeException(nameof(index));
        PreparedArchive tables = _tables ?? this;
        return new PreparedModel(this, tables._view, (long)tables._view.U64(tables._modelTable + (long)index * 8), index);
    }

    // Where a variation's eight blob numbers are listed in a stages file, and the number its first own blob has; -1 when this is not a stages file.
    internal int? ListedStage(int model, int variation, int stage)
    {
        if (_tables is null) return null;
        if (!_stages[model].TryGetValue(variation, out long at)) return -1;
        int own = _view.I32(at + stage * 4L);
        return own < 0 ? -1 : _tables.BlobCount + own;
    }

    public PreparedModel? Model(string name)
    {
        for (int i = 0; i < ModelCount; i++)
        {
            PreparedModel model = Model(i);
            if (model.Name == name) return model;
        }

        return null;
    }

    public IEnumerable<PreparedModel> Models()
    {
        for (int i = 0; i < ModelCount; i++) yield return Model(i);
    }

    public string String(int index)
    {
        if (_tables is not null) return _tables.String(index);
        if ((uint)index >= (uint)StringCount) throw new BfShaderFormatException($"String index {index} is out of range", _stringTable);
        long offsets = _stringTable + 4;
        long data = offsets + (long)(StringCount + 1) * 4;
        uint start = _view.U32(offsets + (long)index * 4);
        uint end = _view.U32(offsets + (long)(index + 1) * 4);
        return Encoding.UTF8.GetString(_view.Bytes(data + start, end - start).Span);
    }

    // Decompresses a blob: the GLSL of a stage or the default contents of a uniform block.
    public byte[] Blob(int index)
    {
        if ((uint)index >= (uint)BlobCount) throw new BfShaderFormatException($"Blob index {index} is out of range", _blobTable);
        if (_tables is not null)
        {
            if (index < _tables.BlobCount) return _tables.Blob(index);
            index -= _tables.BlobCount;
        }
        long entry = _blobTable + 8 + (long)index * PreparedLayout.BlobEntrySize;
        ReadOnlyMemory<byte> compressed = _view.Bytes((long)_view.U64(entry), _view.U32(entry + 8));
        byte[] raw = new byte[_view.U32(entry + 12)];
        if (!BrotliDecoder.TryDecompress(compressed.Span, raw, out int written) || written != raw.Length)
            throw new BfShaderFormatException($"Blob {index} does not decompress", (long)_view.U64(entry));
        return raw;
    }

    public string Glsl(int blob) => Encoding.UTF8.GetString(Blob(blob));

    // Checks that a table the header points at fits in the file, and returns its position.
    private static long Position(ByteView view, int field, long size)
    {
        long at = view.Position(field);
        if (at < PreparedLayout.HeaderSize || at + size > view.Length) throw new BfShaderFormatException($"Table of {size} bytes runs past the file", at);
        return at;
    }
}
