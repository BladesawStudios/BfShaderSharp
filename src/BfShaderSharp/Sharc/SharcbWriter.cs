using System.Text;

namespace BfShaderSharp.Sharc;

/// <summary>Writes a SHARC file in the Switch layout.</summary>
/// <remarks>
/// Stages with the same byte code share it, and so do those with the same control code. Names go into the string table
/// in the order the stages use them, after the name of the file. The hardware reads ahead, so there is room after the last program.
/// </remarks>
public static class SharcbWriter
{
    private const int Version = 9, Alignment = 0x1000, CodeAlignment = 0x100, CodeRoom = 0x400, StageHeader = 16;

    /// <param name="name">The name of the file, without its extension.</param>
    /// <param name="variations">Every compiled stage, in the order the programs index them.</param>
    /// <param name="programs">The list of programs as a file has it, its size first: <see cref="SharcbFile.ProgramList"/>. It is the same on Wii U.</param>
    public static byte[] Write(string name, IReadOnlyList<SharcVariation> variations, ReadOnlySpan<byte> programs)
    {
        Dictionary<string, int> names = new(StringComparer.Ordinal);
        List<byte> text = [];
        int Text(string value)
        {
            if (names.TryGetValue(value, out int known)) return known;
            names[value] = known = text.Count;
            text.AddRange(Encoding.UTF8.GetBytes(value));
            text.Add(0);
            return known;
        }

        Text(name);
        Dictionary<Bytes, long> codes = [], controls = [];
        List<(long At, ReadOnlyMemory<byte> Code)> placed = [];
        long codeEnd = 0;
        using MemoryStream list = new();
        using BinaryWriter writer = new(list);
        writer.Write(0);
        writer.Write(variations.Count);
        foreach (SharcVariation variation in variations)
        {
            long start = list.Length, body = start + StageHeader;
            Bytes code = new(variation.ByteCode), control = new(variation.ControlCode);
            if (!codes.TryGetValue(code, out long codeAt))
            {
                codes[code] = codeAt = Align(codeEnd, CodeAlignment);
                placed.Add((codeAt, variation.ByteCode));
                codeEnd = codeAt + variation.ByteCode.Length;
            }

            bool shared = controls.TryGetValue(control, out long controlAt);
            // Lists follow the header, and the control code before them when it is this stage's own.
            int at = 0x5C;
            if (!shared)
            {
                controls[control] = controlAt = body + 0x60;
                at = 0x60 + variation.ControlCode.Length;
            }

            // The names of images come before those of the buffers, though the images are listed last.
            foreach (string symbol in variation.Blocks.Select(block => block.Name).Concat(variation.Attributes.Concat(variation.Images).Select(symbol => symbol.Name))) Text(symbol);
            var lists = new List<int[]>[]
            {
                Blocks(variation.Blocks),
                Symbols(variation.Attributes), Blocks(variation.Buffers), Symbols(variation.Uniforms), Symbols(variation.Samplers), Symbols(variation.Images),
            };
            List<int[]> Blocks(IReadOnlyList<SharcBlock> blocks) => [.. blocks.Select(block => new[] { Text(block.Name), 0, block.Location, block.Size })];
            List<int[]> Symbols(IReadOnlyList<SharcSymbol> symbols) => [.. symbols.Select(symbol => new[] { Text(symbol.Name), 0, symbol.Location })];
            int[] offsets = new int[lists.Length];
            for (int index = 0; index < lists.Length; index++)
            {
                if (lists[index].Count == 0) continue;
                offsets[index] = at;
                at += lists[index].Sum(entry => entry.Length * 4);
            }

            int size = (int)Align(at, 8);
            foreach (int value in (ReadOnlySpan<int>)[size + StageHeader, (int)variation.Stage, 0, size]) writer.Write(value);
            writer.Write(codeAt);
            writer.Write(variation.ControlCode.Length);
            writer.Write((long)(int)(controlAt - body) & 0xFFFFFFFF);
            // The header has them in another order.
            foreach (int index in (ReadOnlySpan<int>)[0, 2, 1, 3, 4, 5])
            {
                writer.Write(lists[index].Count);
                writer.Write((long)offsets[index]);
            }

            if (!shared)
            {
                writer.Write(0);
                writer.Write(variation.ControlCode.Span);
            }

            foreach (int value in lists.SelectMany(entries => entries).SelectMany(entry => entry)) writer.Write(value);
            writer.Write(new byte[size + StageHeader - (list.Length - start)]);
        }

        int listSize = (int)list.Length;
        list.Position = 0;
        writer.Write(listSize);

        long textSize = Align(text.Count, Alignment);
        long data = Align(SharcbFile.NameOffset + textSize + listSize + programs.Length, Alignment), dataSize = Align(codeEnd + CodeRoom, Alignment);
        byte[] file = new byte[data + dataSize];
        "BAHS"u8.CopyTo(file);
        int[] header = [Version, file.Length, 5, 0, (int)textSize, (int)dataSize, (int)data];
        Buffer.BlockCopy(header, 0, file, 4, header.Length * 4);
        text.CopyTo(file, (int)SharcbFile.NameOffset);
        int lists0 = (int)(SharcbFile.NameOffset + textSize);
        list.ToArray().CopyTo(file, lists0);
        programs.CopyTo(file.AsSpan(lists0 + listSize));
        foreach (var (at, code) in placed) code.Span.CopyTo(file.AsSpan((int)(data + at)));
        return file;
    }

    private static long Align(long value, int alignment) => (value + alignment - 1) / alignment * alignment;

    private readonly struct Bytes(ReadOnlyMemory<byte> data) : IEquatable<Bytes>
    {
        private readonly ReadOnlyMemory<byte> _data = data;

        public bool Equals(Bytes other) => _data.Span.SequenceEqual(other._data.Span);

        public override bool Equals(object? obj) => obj is Bytes other && Equals(other);

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.AddBytes(_data.Span);
            return hash.ToHashCode();
        }
    }
}
