using System.Text;
using BfShaderSharp.Binary;
using BfShaderSharp.Container;

namespace BfShaderSharp.Bfsha;

/// <summary>Writes BFSHA files of version 3, those of Breath of the Wild, in the layout the game's own files have.</summary>
/// <remarks>Every file of Breath of the Wild comes out as it was, byte for byte.</remarks>
public sealed class BfshaWriter
{
    internal const int Version = 3;
    private const int Alignment = 0x1000, ModelSize = 0xC0, FirstVariation = 0xC0, VariationSize = 0x40, ModelsAt = 0x78;

    private readonly ByteSink _sink = new();
    private readonly SortedDictionary<long, long> _pointers = [];
    private readonly Dictionary<string, List<long>> _strings = new(StringComparer.Ordinal);

    private BfshaWriter()
    {
    }

    public static byte[] Write(BfshaContents contents)
    {
        BfshaWriter writer = new();
        writer.Contents(contents);
        return writer._sink.Written.ToArray();
    }

    private void Contents(BfshaContents file)
    {
        _sink.Bytes("FSHA    "u8);
        _sink.U16(1);
        _sink.U16(Version);
        _sink.U16(0xFEFF);
        _sink.U8(12);
        _sink.U8(0);
        Zeros(16); // name, first block, relocation table and file size are filled in at the end
        Point(Pointer(), ModelsAt - 0x40);
        long poolAt = Pointer(), poolSizeAt = _sink.Length;
        _sink.U64(0);
        String(file.Name);
        String(file.Path);
        long modelsAt = Pointer(), namesAt = Pointer();
        Zeros(24);
        _sink.U16((ushort)file.Models.Count);
        _sink.U16((ushort)file.Unknown);
        _sink.U32(0);
        long models = _sink.Length;
        Point(modelsAt, models);
        long[][] fields = [.. file.Models.Select(Header)];
        Names(namesAt, file.Models.Select(model => model.Name));
        foreach (var (model, (index, field)) in file.Models.Zip(fields.Index())) Model(model, models + index * ModelSize, field);

        _sink.Align(8);
        long strings = _sink.Length;
        Point(poolAt, strings);
        Strings(file.Name);
        long end = _sink.Length;
        _sink.PatchU64(poolSizeAt, (ulong)(end - strings));
        _sink.PatchU32(0x14, (uint)(strings & 0xFFFF) << 16);
        _sink.Align(Alignment);
        long shaders = _sink.Length;
        foreach (var (model, (index, field)) in file.Models.Zip(fields.Index()))
        {
            _sink.Align(Alignment);
            long bnsh = _sink.Length;
            Point(field[^1], bnsh);
            foreach (var (program, at) in model.Programs.Zip(_variations[index])) Point(at, bnsh + FirstVariation + program.Variation * (long)VariationSize);
            _sink.Bytes(model.Bnsh.Span);
        }

        _sink.Align(Alignment);
        _sink.PatchU64(strings + 8, (ulong)(_sink.Length - strings));
        Relocations(end, shaders);
        _sink.PatchU32(0x1C, (uint)_sink.Length);
    }

    private readonly List<long[]> _variations = [];

    // Gives where the pointers of the model are.
    private long[] Header(BfshaModel model)
    {
        String(model.Name);
        long[] fields = [Room(), Pointer(), Room(), .. Enumerable.Range(3, 9).Select(_ => Pointer())];
        long keys = Pointer();
        Point(Pointer(), ModelsAt - 0x40);
        long symbols = Pointer(), bnsh = Pointer();
        Zeros(0x18);
        _sink.U32(model.BoundBlocks);
        _sink.I32(model.DefaultProgram);
        _sink.U16((ushort)model.StaticOptions.Count);
        _sink.U16((ushort)model.DynamicOptions.Count);
        _sink.I32(model.Programs.Count);
        _sink.U8((byte)model.StaticKeyLength);
        _sink.U8((byte)model.DynamicKeyLength);
        _sink.U8((byte)model.Attributes.Count);
        _sink.U8((byte)model.Samplers.Count);
        _sink.U8((byte)model.UniformBlocks.Count);
        _sink.U8(0);
        _sink.Bytes(model.SpecialBlocks);
        Zeros(6);
        return [.. fields, keys, symbols, bnsh];
    }

    private void Model(BfshaModel model, long at, long[] fields)
    {
        BfshaOption[] options = [.. model.StaticOptions, .. model.DynamicOptions];
        _sink.Align(8);
        List<(long Choices, long Values)> optionsAt = [];
        foreach (var (table, field) in new[] { (model.StaticOptions, fields[0]), (model.DynamicOptions, fields[2]) })
        {
            if (table.Count > 0) Point(field, _sink.Length);
            foreach (BfshaOption option in table) optionsAt.Add(Option(option));
        }

        Point(fields[4], _sink.Length);
        foreach (ShaderAttribute attribute in model.Attributes)
        {
            _sink.U8((byte)attribute.Index);
            _sink.U8((byte)attribute.Location);
        }

        _sink.Align(8);
        Point(fields[6], _sink.Length);
        foreach (BfshaSampler sampler in model.Samplers)
        {
            String(sampler.Annotation);
            _sink.U64((byte)sampler.Index);
        }

        Point(fields[8], _sink.Length);
        long firstBlock = _sink.Length, uniform = firstBlock + model.UniformBlocks.Count * ShaderUniformBlock.Size;
        List<(long Names, long Default)> blocksAt = [];
        foreach (BfshaBlock block in model.UniformBlocks)
        {
            Point(Pointer(), uniform);
            uniform += block.Uniforms.Count * ShaderUniform.Size;
            blocksAt.Add((Pointer(), Room()));
            _sink.U8((byte)block.Index);
            _sink.U8((byte)block.Type);
            _sink.U16((ushort)block.ByteSize);
            _sink.U32((uint)block.Uniforms.Count);
        }

        Point(fields[10], _sink.Length);
        foreach (ShaderUniform variable in model.UniformBlocks.SelectMany(block => block.Uniforms))
        {
            String("");
            _sink.I32(variable.Index);
            _sink.U16((ushort)variable.Offset);
            _sink.U16((byte)variable.BlockIndex);
        }

        Point(fields[11], _sink.Length);
        List<(long Samplers, long Blocks, long Variation)> programsAt = [];
        foreach (BfshaProgram program in model.Programs)
        {
            programsAt.Add((Pointer(), Pointer(), Pointer()));
            Point(Pointer(), at);
            _sink.U32(program.UsedAttributes);
            _sink.U16((ushort)program.Flags);
            _sink.U16((ushort)model.Samplers.Count);
            _sink.U64((ushort)model.UniformBlocks.Count);
        }

        _variations.Add([.. programsAt.Select(program => program.Variation)]);
        Point(fields[12], _sink.Length);
        foreach (uint word in model.Programs.SelectMany(program => program.Key)) _sink.U32(word);
        foreach (var (block, places) in model.UniformBlocks.Zip(blocksAt))
        {
            if (block.DefaultBuffer is not { } buffer) continue;
            _sink.Align(8);
            Point(places.Default, _sink.Length);
            _sink.Bytes(buffer.Span);
        }

        foreach (var (option, places) in options.Zip(optionsAt))
        {
            if (option.Values is not { } values) continue;
            Point(places.Values, _sink.Length);
            foreach (uint value in values) _sink.U32(value);
        }

        Symbols(fields[13], model);
        Names(fields[1], model.StaticOptions.Select(option => option.Name));
        Names(fields[3], model.DynamicOptions.Select(option => option.Name));
        Names(fields[5], model.Attributes.Select(attribute => attribute.Name));
        Names(fields[7], model.Samplers.Select(sampler => sampler.Name));
        Names(fields[9], model.UniformBlocks.Select(block => block.Name));
        foreach (var (block, places) in model.UniformBlocks.Zip(blocksAt)) Names(places.Names, block.Uniforms.Select(variable => variable.Name));
        foreach (var (option, places) in options.Zip(optionsAt)) Names(places.Choices, option.Choices);
        foreach (var (program, places) in model.Programs.Zip(programsAt))
        {
            Point(places.Samplers, _sink.Length);
            Locations(program.Samplers);
            Point(places.Blocks, _sink.Length);
            Locations(program.UniformBlocks);
        }
    }

    private (long Choices, long Values) Option(BfshaOption option)
    {
        String(option.Name);
        long choices = Pointer(), values = Room();
        _sink.U8((byte)option.Choices.Count);
        _sink.U8((byte)option.DefaultChoice);
        _sink.U16((ushort)option.BlockOffset);
        _sink.U8((byte)option.Flag);
        _sink.U8((byte)option.KeyOffset);
        _sink.U8((byte)option.KeyIndex);
        _sink.U8((byte)option.Shift);
        _sink.U64(option.Mask);
        return (choices, values);
    }

    private void Symbols(long field, BfshaModel model)
    {
        _sink.Align(8);
        Point(field, _sink.Length);
        long samplers = Pointer(), blocks = Pointer();
        Zeros(16);
        foreach (var (at, symbols) in new[] { (samplers, model.Samplers.Select(sampler => sampler.Symbols)), (blocks, model.UniformBlocks.Select(block => block.Symbols)) })
        {
            if (symbols.Any()) Point(at, _sink.Length);
            foreach (StageSymbols names in symbols)
                foreach (string name in (ReadOnlySpan<string>)[names.Vertex, names.Geometry, names.Fragment, names.Compute]) String(name);
        }
    }

    private void Locations(IReadOnlyList<StageLocations> locations)
    {
        foreach (StageLocations location in locations)
        {
            _sink.I32(location.Vertex);
            _sink.I32(location.Geometry);
            _sink.I32(location.Fragment);
            _sink.I32(location.Compute);
        }
    }

    private void Names(long field, IEnumerable<string> names)
    {
        IReadOnlyList<ResDictNode> nodes = ResDictBuilder.Build(names);
        if (nodes.Count == 1) return;
        _sink.Align(8);
        Point(field, _sink.Length);
        _sink.U32(0);
        _sink.I32(nodes.Count - 1);
        foreach (ResDictNode node in nodes)
        {
            _sink.U32(node.Reference);
            _sink.U16(node.Left);
            _sink.U16(node.Right);
            String(node.Key);
        }
    }

    private void Strings(string name)
    {
        long start = _sink.Length;
        _sink.Bytes("_STR"u8);
        _sink.U32(0);
        _sink.U64(0);
        _strings.TryAdd("", []);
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
    }

    // Two sections: everything up to the names, and the shaders.
    private void Relocations(long end, long shaders)
    {
        long table = _sink.Length;
        var pointers = _pointers.ToLookup(pointer => pointer.Value >= shaders, pointer => pointer.Key);
        List<PointerRun>[] runs = [PointerRun.Find(pointers[false]), PointerRun.Find(pointers[true])];

        _sink.PatchU32(0x18, (uint)table);
        _sink.Bytes("_RLT"u8);
        _sink.U32((uint)table);
        _sink.I32(runs.Length);
        _sink.U32(0);
        foreach (var (start, size, first, count) in new[] { (0L, end, 0, runs[0].Count), (shaders, table - shaders, runs[0].Count, runs[1].Count) })
        {
            _sink.U64(0);
            _sink.U32((uint)start);
            _sink.U32((uint)size);
            _sink.I32(first);
            _sink.I32(count);
        }

        foreach (PointerRun run in runs.SelectMany(list => list)) run.Write(_sink);
    }

    private void String(string text)
    {
        if (!_strings.TryGetValue(text, out List<long>? places)) _strings[text] = places = [];
        places.Add(Pointer());
    }

    // Leaves room for a pointer and notes that one is there.
    private long Pointer()
    {
        long at = _sink.Length;
        _sink.U64(0);
        _pointers[at] = 0;
        return at;
    }

    // Leaves room for a pointer that the table of pointers only lists when it leads somewhere.
    private long Room()
    {
        _sink.U64(0);
        return _sink.Length - 8;
    }

    private void Point(long at, long target)
    {
        _sink.PatchU64(at, (ulong)target);
        _pointers[at] = target;
    }

    private void Zeros(int count) => _sink.Bytes(new byte[count]);
}
