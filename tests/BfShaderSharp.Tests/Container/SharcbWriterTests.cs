using BfShaderSharp.Bnsh;
using BfShaderSharp.Sharc;
using Xunit;

namespace BfShaderSharp.Tests.Container;

public class SharcbWriterTests
{
    // One program named "p" of a vertex and a pixel stage, without options.
    private static readonly byte[] Programs = [38, 0, 0, 0, 1, 0, 0, 0, 30, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, (byte)'p', 0, 8, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0];

    private static byte[] Control(int size)
    {
        byte[] control = new byte[0x848];
        BitConverter.GetBytes(0x98761234).CopyTo(control, 0);
        BitConverter.GetBytes(size).CopyTo(control, 0x704);
        return control;
    }

    [Fact]
    public void Written_files_read_back_the_same()
    {
        byte[] code = [.. Enumerable.Range(0, 0x180).Select(value => (byte)value)];
        SharcVariation[] stages =
        [
            new(SharcStage.Vertex, code, Control(code.Length), [new("Context", 0, 64)], [], [new("aPosition", 0)], [new("cColor", 16)], [], ShaderArchitecture.Maxwell),
            new(SharcStage.Pixel, code, Control(code.Length), [], [new("buffer", 2, 4), new("other", 5, 16)], [], [], [new("cTexture", 1)], ShaderArchitecture.Maxwell) { Images = [new("image", 3)] },
        ];

        byte[] file = SharcbWriter.Write("test", stages, Programs);
        SharcbFile read = SharcbFile.Read(file);

        Assert.Equal("test", read.Name);
        Assert.Equal("p", Assert.Single(read.Programs).Name);
        Assert.Equal(Programs, read.ProgramList.ToArray());
        foreach (var (wanted, found) in stages.Zip(read.Variations))
        {
            Assert.Equal(wanted.ByteCode.ToArray(), found.ByteCode.ToArray());
            Assert.Equal(wanted.ControlCode.ToArray(), found.ControlCode.ToArray());
            Assert.Equal(wanted.Blocks, found.Blocks);
            Assert.Equal(wanted.Buffers, found.Buffers);
            Assert.Equal(wanted.Attributes, found.Attributes);
            Assert.Equal(wanted.Uniforms, found.Uniforms);
            Assert.Equal(wanted.Samplers, found.Samplers);
            Assert.Equal(wanted.Images, found.Images);
        }

        Assert.Equal(file, SharcbWriter.Write(read.Name, read.Variations, read.ProgramList.Span));
    }
}
