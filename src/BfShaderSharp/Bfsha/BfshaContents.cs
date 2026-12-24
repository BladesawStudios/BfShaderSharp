using BfShaderSharp.Container;
using BfShaderSharp.Errors;

namespace BfShaderSharp.Bfsha;

/// <summary>An option to write.</summary>
/// <remarks>The block offset is where the option's value is in the block of options, if there is one, and the flag says whether shaders can read it there. The values are the numbers the choices stand for in the shaders.</remarks>
public sealed record BfshaOption(string Name, IReadOnlyList<string> Choices, int DefaultChoice, int BlockOffset, int Flag, int KeyOffset, int KeyIndex, int Shift, uint Mask, IReadOnlyList<uint>? Values = null);

/// <summary>The names something has in the code of each stage, empty where it is not used.</summary>
public readonly record struct StageSymbols(string Vertex, string Geometry, string Fragment, string Compute);

/// <summary>A sampler to write.</summary>
public sealed record BfshaSampler(string Name, string Annotation, int Index, StageSymbols Symbols);

/// <summary>A uniform block to write.</summary>
public sealed record BfshaBlock(string Name, int Index, UniformBlockType Type, int ByteSize, IReadOnlyList<ShaderUniform> Uniforms, ReadOnlyMemory<byte>? DefaultBuffer, StageSymbols Symbols);

/// <summary>A program to write.</summary>
/// <remarks>The key is the words of its choices, static ones first. The variation is the one of the model's BNSH that holds its shaders.</remarks>
public sealed record BfshaProgram(IReadOnlyList<uint> Key, int Variation, uint UsedAttributes, int Flags, IReadOnlyList<StageLocations> Samplers, IReadOnlyList<StageLocations> UniformBlocks);

/// <summary>A shading model to write.</summary>
public sealed record BfshaModel
{
    public required string Name { get; init; }
    public required int StaticKeyLength { get; init; }
    public required int DynamicKeyLength { get; init; }
    public required IReadOnlyList<BfshaOption> StaticOptions { get; init; }
    public required IReadOnlyList<BfshaOption> DynamicOptions { get; init; }
    public required IReadOnlyList<ShaderAttribute> Attributes { get; init; }
    public required IReadOnlyList<BfshaSampler> Samplers { get; init; }
    public required IReadOnlyList<BfshaBlock> UniformBlocks { get; init; }

    /// <summary>Which uniform blocks the game binds itself, a bit for each.</summary>
    public required uint BoundBlocks { get; init; }

    /// <summary>The numbers of the blocks for the material, shape, skeleton and options, 0xFF for none.</summary>
    public required byte[] SpecialBlocks { get; init; }

    public required int DefaultProgram { get; init; }
    public required IReadOnlyList<BfshaProgram> Programs { get; init; }

    /// <summary>The BNSH file with the shaders.</summary>
    public required ReadOnlyMemory<byte> Bnsh { get; init; }
}

/// <summary>What a BFSHA file of version 3 holds, for <see cref="BfshaWriter"/>.</summary>
public sealed record BfshaContents
{
    public required string Name { get; init; }
    public string Path { get; init; } = "";

    /// <summary>A number of the header whose meaning is not known: 26 in most of Breath of the Wild's files.</summary>
    public int Unknown { get; init; } = 26;

    public required IReadOnlyList<BfshaModel> Models { get; init; }

    /// <summary>Takes a file apart into what a writer needs.</summary>
    public static BfshaContents From(BfshaFile file)
    {
        if (file.Header.VersionMajor != BfshaWriter.Version) throw new BfShaderUnsupportedException("Only BFSHA files of version 3 are written", 8);
        return new() { Name = file.Name, Path = file.Path, Unknown = file.Unknown, Models = [.. file.Models().Select(From)] };
    }

    private static BfshaModel From(ShaderModel model)
    {
        int words = model.RowWords;
        ReadOnlySpan<uint> keys = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(model.KeyRows.Span);
        var programs = new BfshaProgram[model.ProgramCount];
        for (int index = 0; index < programs.Length; index++)
        {
            ShaderProgram program = model.Program(index);
            programs[index] = new BfshaProgram(keys.Slice(index * words, words).ToArray(), program.VariationIndex, program.UsedAttributeFlags, program.Flags,
                [.. Enumerable.Range(0, program.SamplerCount).Select(program.Sampler)], [.. Enumerable.Range(0, program.UniformBlockCount).Select(program.UniformBlock)]);
        }

        return new BfshaModel
        {
            Name = model.Name, StaticKeyLength = model.StaticKeyLength, DynamicKeyLength = model.DynamicKeyLength,
            StaticOptions = [.. model.StaticOptions.All().Select(From)], DynamicOptions = [.. model.DynamicOptions.All().Select(From)],
            Attributes = [.. model.Attributes.All()],
            Samplers = [.. model.Samplers.All().Select((sampler, index) => new BfshaSampler(sampler.Name, sampler.Annotation, sampler.Index, model.SamplerSymbols(index)))],
            UniformBlocks = [.. model.UniformBlocks.All().Select((block, index) => new BfshaBlock(block.Name, block.Index, block.Type, block.ByteSize, [.. block.Uniforms.All()], block.DefaultBuffer is { IsEmpty: false } buffer ? buffer : default(ReadOnlyMemory<byte>?), model.UniformBlockSymbols(index)))],
            BoundBlocks = model.BoundBlocks, SpecialBlocks = model.SpecialBlocks, DefaultProgram = model.DefaultProgramIndex, Programs = programs, Bnsh = model.BnshBytes,
        };
    }

    private static BfshaOption From(ShaderOption option) => new(option.Name, [.. option.Choices.Keys()], option.DefaultChoice, option.BlockOffset, option.Flag, option.KeyOffset, option.KeyIndex, option.Shift, option.Mask, option.Values);
}
