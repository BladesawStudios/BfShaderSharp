using BfShaderSharp.Bfsha;
using BfShaderSharp.Bnsh;

namespace BfShaderSharp.Tests.Bfsha;

public class BfshaWriterTests
{
    private static readonly StageSymbols NoSymbols = new("", "", "", "");

    /// <summary>What is written reads back the same, and gives the same bytes when it is written again.</summary>
    [Fact]
    public void WritesWhatItReads()
    {
        byte[] file = BfshaWriter.Write(Contents());
        BfshaContents read = BfshaContents.From(BfshaFile.Read(file));
        Assert.Equal(file, BfshaWriter.Write(read));

        BfshaModel wanted = Contents().Models[0], model = Assert.Single(read.Models);
        Assert.Equal(wanted.Name, model.Name);
        Assert.Equal(wanted.Attributes, model.Attributes);
        Assert.Equal(wanted.Samplers, model.Samplers);
        Assert.Equal(["0", "1"], Assert.Single(model.StaticOptions).Choices);
        BfshaBlock block = Assert.Single(model.UniformBlocks);
        Assert.Equal(wanted.UniformBlocks[0].Uniforms, block.Uniforms);
        Assert.Equal(new byte[32], block.DefaultBuffer!.Value.ToArray());
        Assert.Equal(2, model.Programs.Count);
        Assert.Equal([1u], model.Programs[1].Key);
        Assert.Equal(wanted.Programs[1].Samplers, model.Programs[1].Samplers);
        Assert.Equal(2, BnshFile.Read(model.Bnsh).VariationCount);
    }

    private static BfshaContents Contents()
    {
        Dictionary<ShaderStage, BnshStage> stages = new()
        {
            [ShaderStage.Vertex] = new(new byte[0x100], new byte[0x40], null),
            [ShaderStage.Fragment] = new(new byte[0x180], new byte[0x40], null),
        };
        return new BfshaContents
        {
            Name = "test",
            Models =
            [
                new BfshaModel
                {
                    Name = "model", StaticKeyLength = 1, DynamicKeyLength = 0,
                    StaticOptions = [new BfshaOption("option", ["0", "1"], 0, -1, 0, 0, 0, 0, 1)], DynamicOptions = [],
                    Attributes = [new ShaderAttribute("_p0", 0, 0), new ShaderAttribute("_u0", 1, 8)],
                    Samplers = [new BfshaSampler("_a0", "", 0, NoSymbols with { Fragment = "texture" })],
                    UniformBlocks = [new BfshaBlock("material", 0, UniformBlockType.Material, 32, [new ShaderUniform("colour", 0, 1, 0)], new byte[32], NoSymbols)],
                    BoundBlocks = 0, SpecialBlocks = [0xFF, 0xFF, 0xFF, 0xFF], DefaultProgram = 0,
                    Programs =
                    [
                        new BfshaProgram([0], 0, 3, 0, [new StageLocations(-1, 0)], [new StageLocations(0, 0)]),
                        new BfshaProgram([1], 1, 1, 0, [new StageLocations(-1, -1)], [new StageLocations(0, -1)]),
                    ],
                    Bnsh = BnshWriter.Write(new BnshContents { Name = "dummy", Programs = [stages, stages] }),
                },
            ],
        };
    }
}
