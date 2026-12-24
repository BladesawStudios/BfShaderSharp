namespace BfShaderSharp.Bnsh;

/// <summary>A name a stage is bound by and the slot it is bound to, or -1 when the hardware fills it in.</summary>
public readonly record struct StageBinding(string Name, int Slot);

/// <summary>The names of a stage's bindings, for <see cref="BnshWriter"/>. A name's place in its list is its place in the file.</summary>
public sealed record StageBindings
{
    public IReadOnlyList<StageBinding> Inputs { get; init; } = [];
    public IReadOnlyList<StageBinding> Outputs { get; init; } = [];
    public IReadOnlyList<StageBinding> Samplers { get; init; } = [];
    public IReadOnlyList<StageBinding> UniformBuffers { get; init; } = [];
    public IReadOnlyList<StageBinding> StorageBuffers { get; init; } = [];

    /// <summary>The size of a compute stage's group, or null for any other stage.</summary>
    public (int X, int Y, int Z)? WorkGroup { get; init; }

    /// <summary>The bindings a file has for a stage.</summary>
    public static StageBindings From(StageReflection reflection, bool compute) => new()
    {
        Inputs = List(reflection.Inputs, reflection.InputSlot),
        Outputs = List(reflection.Outputs, reflection.OutputSlot),
        Samplers = List(reflection.Samplers, reflection.SamplerSlot),
        UniformBuffers = List(reflection.UniformBuffers, reflection.UniformBufferSlot),
        StorageBuffers = List(reflection.StorageBuffers, reflection.StorageBufferSlot),
        WorkGroup = compute ? reflection.ComputeWorkGroup : null,
    };

    private static StageBinding[] List(Container.ResDict names, Func<int, int> slot) => [.. names.Keys().Select((name, index) => new StageBinding(name, slot(index)))];
}

/// <summary>A compiled stage to write: its code, its control code and what it is bound to.</summary>
public sealed record BnshStage(ReadOnlyMemory<byte> ByteCode, ReadOnlyMemory<byte> ControlCode, StageBindings? Bindings);

/// <summary>What a BNSH holds, for <see cref="BnshWriter"/>. The defaults are those of a Breath of the Wild effect.</summary>
public sealed record BnshContents
{
    public required string Name { get; init; }
    public Version Version { get; init; } = new(2, 1, 2);
    public uint CompilerVersion { get; init; } = 0x800;

    /// <summary>Four 16-bit version numbers of the tools, which the block header holds after its pool.</summary>
    public ulong ToolVersions { get; init; } = 0x11000A00010009;

    /// <summary>The programs, each with its stages.</summary>
    public required IReadOnlyList<IReadOnlyDictionary<ShaderStage, BnshStage>> Programs { get; init; }

    /// <summary>Takes a file apart into what a writer needs.</summary>
    public static BnshContents From(BnshFile file) => new()
    {
        Name = file.Name,
        Version = file.Header.Version,
        CompilerVersion = file.CompilerVersion,
        ToolVersions = file.ToolVersions,
        Programs = [.. file.Variations().Select(variation => Stages(variation.Program))],
    };

    private static Dictionary<ShaderStage, BnshStage> Stages(ShaderProgramBinary program)
    {
        Dictionary<ShaderStage, BnshStage> stages = [];
        for (ShaderStage stage = ShaderStage.Vertex; stage <= ShaderStage.Compute; stage++)
            if (program.Code(stage) is { } code)
                stages[stage] = new BnshStage(code.ByteCode, code.ControlCode, program.Reflection(stage) is { } names ? StageBindings.From(names, stage == ShaderStage.Compute) : null);
        return stages;
    }
}
