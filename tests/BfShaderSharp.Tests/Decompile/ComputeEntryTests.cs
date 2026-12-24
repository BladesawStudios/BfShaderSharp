using System.Buffers.Binary;
using BfShaderSharp.Bnsh;
using BfShaderSharp.Decompile;

namespace BfShaderSharp.Tests.Decompile;

public sealed class ComputeEntryTests
{
    // Reads the number of the group, stores it in shared memory, and exits.
    private static readonly ulong[] StoresItsGroup =
    [
        0x001F8000FC0007E0, 0xF0C8000002570000, 0xEF5C00000007FF00, 0xE30000000007000F,
        0x001F8000FC0007E0, 0xE2400FFFFF07000F, 0x50B0000000070F00, 0x50B0000000070F00,
    ];

    [Fact]
    public void ASwitchComputeProgramStartsAtItsFirstByte()
    {
        var code = new byte[StoresItsGroup.Length * 8];
        for (int at = 0; at < StoresItsGroup.Length; at++) BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(at * 8), StoresItsGroup[at]);
        string glsl = ShaderDecompiler.ToGlsl(new ShaderStageCode(ShaderStage.Compute, code, new byte[0x7D1], ShaderArchitecture.Maxwell));
        Assert.Contains("gl_WorkGroupID.x", glsl);
    }
}
