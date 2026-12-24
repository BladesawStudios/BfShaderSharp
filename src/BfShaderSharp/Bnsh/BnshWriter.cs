using System.Text;
using BfShaderSharp.Binary;
using BfShaderSharp.Container;

namespace BfShaderSharp.Bnsh;

/// <summary>Writes Switch BNSH files in the layout the games' own files have.</summary>
/// <remarks>
/// Every pointer is noted as it is written, and the relocation table is made from those notes. Control code and byte code
/// that several stages share is stored once.
/// </remarks>
public sealed class BnshWriter
{
    private const int Alignment = 0x1000;
    private const int VariationSize = 0x40;
    private const int ObjectSize = 0x100;
    private const int PoolSize = 320;
    private const int PoolFlags = 97;
    // The GPU reads this far past the last instruction.
    private const int PrefetchMargin = 0x500;
    private const int ReflectionStages = 6;

    private static readonly ShaderStage[] StageOrder = [ShaderStage.Vertex, ShaderStage.TessellationControl, ShaderStage.TessellationEvaluation, ShaderStage.Geometry, ShaderStage.Fragment, ShaderStage.Compute];

    private readonly ByteSink _sink = new();
    private readonly SortedDictionary<long, long> _pointers = [];
    private readonly Dictionary<string, List<long>> _strings = new(StringComparer.Ordinal);

    private BnshWriter()
    {
    }

    public static byte[] Write(BnshContents contents)
    {
        BnshWriter writer = new();
        writer.Contents(contents);
        return writer._sink.Written.ToArray();
    }

    private void Contents(BnshContents file)
    {
        _sink.Bytes("BNSH"u8);
        _sink.U32(0);
        _sink.U8((byte)file.Version.Build);
        _sink.U8((byte)file.Version.Minor);
        _sink.U16((ushort)file.Version.Major);
        _sink.U16(0xFEFF);
        _sink.U8(12);
        _sink.U8(0);
        _sink.U32(0); // name, relocation table and file size are filled in at the end
        _sink.U16(0);
        _sink.U16(0x60);
        _sink.U32(0);
        _sink.U32(0);
        Zeros(64);

        long block = _sink.Length;
        _sink.Bytes("grsc"u8);
        _sink.U32(0);
        _sink.U64(0);
        _sink.U16(4);
        _sink.U16(0);
        _sink.U32(0);
        _sink.U32(file.CompilerVersion);
        _sink.I32(file.Programs.Count);
        long variationsAt = Pointer(), poolAt = Pointer();
        _sink.U64(file.ToolVersions);
        Zeros(40);
        long variations = _sink.Length;
        Point(variationsAt, variations);
        foreach (var _ in file.Programs)
        {
            Zeros(16);
            Pointer();
            Point(Pointer(), block);
            Zeros(32);
        }

        List<(long At, ReadOnlyMemory<byte> Code)> code = [];
        List<long> objects = [];
        Dictionary<string, long> control = [];
        for (int index = 0; index < file.Programs.Count; index++) objects.Add(Program(file.Programs[index], variations + index * (long)VariationSize, code, control));

        _sink.Align(8);
        Point(poolAt, _sink.Length);
        _sink.U32(PoolFlags);
        long poolSizeAt = _sink.Length;
        _sink.U32(0);
        long dataAt = Pointer();
        Zeros(16);
        long poolMemoryAt = Pointer();
        Zeros(40);
        Point(poolMemoryAt, _sink.Length);
        Zeros(PoolSize);
        long mainEnd = _sink.Length;

        foreach (long at in objects)
        {
            Point(at, _sink.Length);
            Zeros(ObjectSize);
        }

        long objectEnd = _sink.Length;
        _sink.Align(Alignment);
        long data = _sink.Length;
        Point(dataAt, data);
        Dictionary<string, long> written = [];
        foreach (var (at, bytes) in code) Point(at, Shared(written, bytes));
        Zeros(PrefetchMargin);
        _sink.Align(Alignment);
        long dataEnd = _sink.Length;
        _sink.PatchU32(poolSizeAt, (uint)(dataEnd - data));
        _sink.PatchU32(block + 4, (uint)(dataEnd - block));
        _sink.PatchU64(block + 8, (ulong)(dataEnd - block));

        long strings = Strings(file.Name);
        Relocations([(0, mainEnd), (mainEnd, objectEnd - mainEnd), (objectEnd, 0), (objectEnd, 0), (data, dataEnd - data), (strings, _sink.Length - strings)]);
        _sink.PatchU32(0x1C, (uint)_sink.Length);
    }

    // Writes a program and returns where the pointer to its object data is.
    private long Program(IReadOnlyDictionary<ShaderStage, BnshStage> stages, long variation, List<(long At, ReadOnlyMemory<byte> Code)> code, Dictionary<string, long> control)
    {
        _sink.Align(8);
        Point(variation + 0x10, _sink.Length);
        _sink.U32(2);
        _sink.U32(0);
        long[] stageAt = [.. StageOrder.Select(_ => Pointer())];
        Zeros(40);
        _sink.U32(ObjectSize);
        _sink.U32(0);
        long objectAt = Pointer();
        Point(Pointer(), variation);
        long reflectionAt = Pointer();
        Zeros(32);

        var present = StageOrder.Select((stage, index) => (Index: index, Stage: stages.GetValueOrDefault(stage))).Where(entry => entry.Stage is not null).Select(entry => (entry.Index, Stage: entry.Stage!)).ToList();
        List<long> controlAt = [];
        foreach (var (index, stage) in present)
        {
            Point(stageAt[index], _sink.Length);
            _sink.U64(0);
            controlAt.Add(Pointer());
            code.Add((Pointer(), stage.ByteCode));
            _sink.I32(stage.ByteCode.Length);
            _sink.I32(stage.ControlCode.Length);
            Zeros(32);
        }

        long[] recordAt = [];
        if (present.Any(entry => entry.Stage.Bindings is not null))
        {
            Point(reflectionAt, _sink.Length);
            recordAt = [.. Enumerable.Range(0, ReflectionStages).Select(_ => Pointer())];
            Zeros(16);
        }

        foreach (var (at, entry) in controlAt.Zip(present)) Point(at, Shared(control, entry.Stage.ControlCode));
        Names(present.Where(entry => entry.Stage.Bindings is not null).Select(entry => (recordAt[entry.Index], entry.Stage.Bindings!)).ToList());
        return objectAt;
    }

    private void Names(List<(long At, StageBindings Bindings)> stages)
    {
        List<(StageBindings Bindings, long[] Dictionaries, long Slots)> records = [];
        foreach (var (at, names) in stages)
        {
            _sink.Align(8);
            Point(at, _sink.Length);
            long[] dictionaries = [.. Enumerable.Range(0, 5).Select(_ => Pointer())];
            int outputs = names.Inputs.Count, samplers = outputs + names.Outputs.Count, blocks = samplers + names.Samplers.Count, buffers = blocks + names.UniformBuffers.Count, count = buffers + names.StorageBuffers.Count;
            _sink.I32(outputs);
            _sink.I32(samplers);
            _sink.I32(blocks);
            _sink.I32(buffers);
            long slots = Pointer();
            _sink.I32(names.WorkGroup?.X ?? 0);
            _sink.I32(names.WorkGroup?.Y ?? 0);
            _sink.I32(names.WorkGroup?.Z ?? 0);
            _sink.I32(count);
            Zeros(16);
            records.Add((names, dictionaries, slots));
        }

        foreach (var (names, dictionaries, slotsAt) in records)
        {
            IReadOnlyList<StageBinding>[] groups = [names.Inputs, names.Outputs, names.Samplers, names.UniformBuffers, names.StorageBuffers];
            foreach (var (at, group) in dictionaries.Zip(groups))
            {
                if (group.Count == 0) continue;
                _sink.Align(8);
                Point(at, _sink.Length);
                _sink.Bytes("_DIC"u8);
                _sink.I32(group.Count);
                foreach (ResDictNode node in ResDictBuilder.Build(group.Select(binding => binding.Name)))
                {
                    _sink.U32(node.Reference);
                    _sink.U16(node.Left);
                    _sink.U16(node.Right);
                    if (!_strings.TryGetValue(node.Key, out var places)) _strings[node.Key] = places = [];
                    places.Add(Pointer());
                }
            }

            if (groups.All(group => group.Count == 0)) continue;
            _sink.Align(8);
            Point(slotsAt, _sink.Length);
            foreach (StageBinding binding in groups.SelectMany(group => group)) _sink.I32(binding.Slot);
        }
    }

    private long Strings(string name)
    {
        _sink.Align(8);
        long start = _sink.Length;
        _strings.TryAdd("", []);
        _strings.TryAdd(name, []);
        _sink.Bytes("_STR"u8);
        _sink.U32(0);
        _sink.U64(0);
        _sink.I32(_strings.Count - 1);
        foreach (var (text, places) in _strings.OrderBy(entry => entry.Key, ResDictBuilder.TreeOrder))
        {
            long at = _sink.Length;
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            _sink.U16((ushort)bytes.Length);
            _sink.Bytes(bytes);
            _sink.U8(0);
            _sink.Align(2);
            foreach (long place in places) Point(place, at);
            if (text == name) _sink.PatchU32(0x10, (uint)at + 2);
        }

        _sink.Align(8);
        _sink.PatchU64(start + 8, (ulong)(_sink.Length - start));
        return start;
    }

    // Lists every pointer by the section it points into, runs of neighbouring pointers as one entry.
    private void Relocations((long Start, long Size)[] sections)
    {
        List<(long At, int Count)>[] runs = [.. sections.Select(_ => new List<(long, int)>())];
        foreach (var (at, target) in _pointers)
        {
            if (target == 0) continue;
            var list = runs[Array.FindLastIndex(sections, section => target >= section.Start && target < section.Start + section.Size)];
            if (list.Count > 0 && list[^1] is var (first, count) && at == first + count * 8L && count < byte.MaxValue) list[^1] = (first, count + 1);
            else list.Add((at, 1));
        }

        long table = _sink.Length;
        _sink.PatchU32(0x18, (uint)table);
        _sink.Bytes("_RLT"u8);
        _sink.U32((uint)table);
        _sink.I32(sections.Length);
        _sink.U32(0);
        int entries = 0;
        foreach (var (section, list) in sections.Zip(runs))
        {
            _sink.U64(0);
            _sink.U32((uint)section.Start);
            _sink.U32((uint)section.Size);
            _sink.I32(entries);
            _sink.I32(list.Count);
            entries += list.Count;
        }

        foreach (var (at, count) in runs.SelectMany(list => list))
        {
            _sink.U32((uint)at);
            _sink.U16(1);
            _sink.U8((byte)count);
            _sink.U8(0);
        }
    }

    private long Shared(Dictionary<string, long> written, ReadOnlyMemory<byte> bytes)
    {
        string key = Convert.ToHexString(System.IO.Hashing.XxHash128.Hash(bytes.Span)) + bytes.Length;
        if (written.TryGetValue(key, out long at)) return at;
        _sink.Align(8);
        written[key] = at = _sink.Length;
        _sink.Bytes(bytes.Span);
        return at;
    }

    // Leaves room for a pointer and notes that one is there.
    private long Pointer()
    {
        long at = _sink.Length;
        _sink.U64(0);
        _pointers[at] = 0;
        return at;
    }

    private void Point(long at, long target)
    {
        _sink.PatchU64(at, (ulong)target);
        _pointers[at] = target;
    }

    private void Zeros(int count) => _sink.Bytes(new byte[count]);
}
