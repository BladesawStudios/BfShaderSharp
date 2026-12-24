using BfShaderSharp.Bnsh;
using BfShaderSharp.Container;
using Xunit;

namespace BfShaderSharp.Tests.Container;

public class BnshWriterTests
{
    private static readonly byte[] Control = [.. Enumerable.Range(0, 0x7D1).Select(i => (byte)i)];

    private static BnshStage Stage(byte fill, StageBindings? names) => new(Enumerable.Repeat(fill, 0x100).ToArray(), Control, names);

    [Fact]
    public void What_is_written_reads_back()
    {
        StageBindings vertex = new() { Inputs = [new("sysPosAttr", 0), new("sysTexCoordAttr", 4)], UniformBuffers = [new("sysViewUniformBlock", 3)] };
        StageBindings compute = new() { StorageBuffers = [new("sysPosBuff", 1)], WorkGroup = (32, 1, 1) };
        BnshContents contents = new()
        {
            Name = "output",
            Programs = [new Dictionary<ShaderStage, BnshStage> { [ShaderStage.Vertex] = Stage(1, vertex), [ShaderStage.Fragment] = Stage(2, null) },
                        new Dictionary<ShaderStage, BnshStage> { [ShaderStage.Compute] = Stage(1, compute) }],
        };

        BnshFile file = BnshFile.Read(BnshWriter.Write(contents));

        Assert.Equal("output", file.Name);
        Assert.Equal(2, file.VariationCount);
        ShaderProgramBinary first = file.Variation(0).Program, second = file.Variation(1).Program;
        Assert.Equal(contents.Programs[0][ShaderStage.Vertex].ByteCode.ToArray(), first.Code(ShaderStage.Vertex)!.Value.ByteCode.ToArray());
        Assert.Equal(Control, second.Code(ShaderStage.Compute)!.Value.ControlCode.ToArray());
        Assert.Equal(4, first.Reflection(ShaderStage.Vertex)!.Value.InputSlot(1));
        Assert.Equal(3, first.Reflection(ShaderStage.Vertex)!.Value.UniformBufferSlot(0));
        Assert.Null(first.Reflection(ShaderStage.Fragment));
        Assert.Equal((32, 1, 1), second.Reflection(ShaderStage.Compute)!.Value.ComputeWorkGroup);
        Assert.Equal("sysPosBuff", second.Reflection(ShaderStage.Compute)!.Value.StorageBuffers.Key(0));
    }

    [Fact]
    public void Writing_what_was_read_changes_nothing()
    {
        BnshContents contents = new() { Name = "a", Programs = [new Dictionary<ShaderStage, BnshStage> { [ShaderStage.Vertex] = Stage(7, new() { Inputs = [new("b", 1), new("a", 0)] }) }] };
        byte[] once = BnshWriter.Write(contents);
        Assert.Equal(once, BnshWriter.Write(BnshContents.From(BnshFile.Read(once))));
    }

    [Fact]
    public void Every_name_is_found_by_walking_the_tree()
    {
        string[] names = ["sysPosAttr", "sysNormalAttr", "sysTangentAttr", "a", "b", "ab", "sysPosAttr2"];
        IReadOnlyList<ResDictNode> nodes = ResDictBuilder.Build(names);
        foreach (string name in names)
        {
            byte[] key = System.Text.Encoding.UTF8.GetBytes(name);
            ResDictNode node = nodes[nodes[0].Left];
            for (uint last = uint.MaxValue; last == uint.MaxValue || node.Reference > last;)
            {
                last = node.Reference;
                int place = key.Length - 1 - (int)(last >> 3);
                node = nodes[place >= 0 && (key[place] >> (int)(last & 7) & 1) != 0 ? node.Right : node.Left];
                if (node.Reference == uint.MaxValue) break;
            }

            Assert.Equal(name, node.Key);
        }
    }
}
