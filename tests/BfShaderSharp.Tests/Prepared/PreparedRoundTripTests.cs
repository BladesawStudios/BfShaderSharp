using System.Text;
using BfShaderSharp.Bnsh;
using BfShaderSharp.Errors;
using BfShaderSharp.Lookup;
using BfShaderSharp.Prepared;

namespace BfShaderSharp.Tests.Prepared;

public class PreparedRoundTripTests
{
    private static byte[] Rows(params uint[] words)
    {
        byte[] bytes = new byte[words.Length * 4];
        for (int i = 0; i < words.Length; i++) BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), words[i]);
        return bytes;
    }

    private static (byte[] File, int Vertex, int Fragment, int Default) Build()
    {
        BlobPool blobs = new(quality: 4);
        int vertex = blobs.Add(Encoding.UTF8.GetBytes("void main() { /* vertex */ }"));
        int fragment = blobs.Add(Encoding.UTF8.GetBytes("void main() { /* fragment */ }"));
        int defaults = blobs.Add([1, 2, 3, 4]);
        LookupOption shadows = new("shadows", 0, 0b11, 0, 0, ["off", "on"]);
        LookupOption quality = new("quality", 0, 0b1100, 2, 1, ["low", "mid", "high"]);
        PreparedModelData model = new("model", [shadows, quality], Rows(0b0100, 0b0101, 0b1001), 1,
            [new PreparedSampler("_a0", "albedo", 0)], [new PreparedAttribute("position", 0, 3)],
            [new PreparedBlock("gsys_material", 2, 1, 16, [new PreparedUniform("tint", 0, 4, 2)], defaults)],
            [[vertex, -1, -1, -1, fragment, -1, -1, -1], [-1, -1, -1, -1, fragment, -1, -1, -1]],
            [new PreparedProgramData(0, [new PreparedBinding(1, -1), new PreparedBinding(-1, 2)]),
             new PreparedProgramData(0, [new PreparedBinding(3, 4), new PreparedBinding(5, 6)]),
             new PreparedProgramData(1, [new PreparedBinding(-1, -1), new PreparedBinding(7, 8)])]);
        using MemoryStream stream = new();
        PreparedWriter.Write(stream, [model], blobs);
        return (stream.ToArray(), vertex, fragment, defaults);
    }

    [Fact]
    public void ReadsBackWhatWasWritten()
    {
        var (file, vertex, fragment, defaults) = Build();
        PreparedArchive archive = PreparedArchive.Read(file);
        PreparedModel model = archive.Model("model")!;
        Assert.Equal(3, model.ProgramCount);
        Assert.Equal("void main() { /* vertex */ }", model.Glsl(0, ShaderStage.Vertex));
        Assert.Equal(-1, model.StageBlob(1, ShaderStage.Vertex));
        Assert.Equal("void main() { /* fragment */ }", model.Glsl(2, ShaderStage.Fragment));
        Assert.Null(model.Glsl(2, ShaderStage.Vertex));
        Assert.Equal(new PreparedBinding(3, 4), model.Program(1).Sampler(0));
        Assert.Equal(new PreparedBinding(5, 6), model.Program(1).UniformBlock(0));
        Assert.Equal(new PreparedBinding(7, 8), model.Program(2).UniformBlock(0));
        Assert.Equal(new PreparedSampler("_a0", "albedo", 0), model.Samplers()[0]);
        Assert.Equal(new PreparedAttribute("position", 0, 3), model.Attributes()[0]);
        PreparedBlock block = model.Blocks()[0];
        Assert.Equal("tint", block.Uniforms[0].Name);
        Assert.Equal([1, 2, 3, 4], archive.Blob(block.DefaultBuffer));
        Assert.Equal(model.StageBlob(0, ShaderStage.Fragment), model.StageBlob(1, ShaderStage.Fragment));
    }

    [Fact]
    public void StoresIdenticalBlobsOnce()
    {
        BlobPool blobs = new(quality: 4);
        Assert.Equal(blobs.Add([9, 9, 9]), blobs.Add([9, 9, 9]));
        Assert.NotEqual(blobs.Add([9, 9, 9]), blobs.Add([9, 9, 8]));
        Assert.Equal(2, blobs.Count);
    }

    [Fact]
    public void LookupFindsProgramsFromStoredKeys()
    {
        PreparedModel model = PreparedArchive.Read(Build().File).Model(0);
        ProgramLookup lookup = model.CreateLookup();
        Assert.Equal(0, lookup.Find(new Dictionary<string, string> { ["shadows"] = "off", ["quality"] = "mid" }));
        Assert.Equal(1, lookup.Find(new Dictionary<string, string> { ["shadows"] = "on", ["quality"] = "mid" }));
        Assert.Equal(2, lookup.Find(new Dictionary<string, string> { ["shadows"] = "on", ["quality"] = "high" }));
        Assert.Equal(-1, lookup.Find(new Dictionary<string, string> { ["shadows"] = "maybe" }));
        Assert.Equal(1, lookup.Find(new Dictionary<string, string> { ["shadows"] = "on" }));
    }

    [Fact]
    public void RejectsBytesThatAreNotAPreparedFile()
    {
        Assert.Throws<BfShaderFormatException>(() => PreparedArchive.Read(new byte[0x40]));
        byte[] truncated = Build().File[..0x80];
        Assert.Throws<BfShaderFormatException>(() => PreparedArchive.Read(truncated));
    }

    [Fact]
    public void RejectsBlobIndexesOutsideTheFile()
    {
        PreparedArchive archive = PreparedArchive.Read(Build().File);
        Assert.Throws<BfShaderFormatException>(() => archive.Blob(99));
        Assert.Throws<BfShaderFormatException>(() => archive.String(99));
    }

    [Fact]
    public void OpensAFileByMappingItAndReadsTheSameGlsl()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Build().File);
            using PreparedArchive archive = PreparedArchive.Open(path);
            Assert.Equal("void main() { /* vertex */ }", archive.Model("model")!.Glsl(0, ShaderStage.Vertex));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A tables file holds the model with no stages; the stages file lists those of variation 0.
    private static (byte[] Tables, byte[] Stages) BuildSplit()
    {
        BlobPool shared = new(quality: 4);
        int defaults = shared.Add([1, 2, 3, 4]);
        PreparedModelData model = new("model", [], Rows(0, 1), 1, [], [],
            [new PreparedBlock("gsys_material", 2, 1, 16, [], defaults)],
            [[-1, -1, -1, -1, -1, -1, -1, -1], [-1, -1, -1, -1, -1, -1, -1, -1]],
            [new PreparedProgramData(0, [new PreparedBinding(1, -1)]), new PreparedProgramData(1, [new PreparedBinding(2, -1)])]);
        using MemoryStream tables = new();
        PreparedWriter.Write(tables, [model], shared);

        BlobPool own = new(quality: 4);
        int vertex = own.Add(Encoding.UTF8.GetBytes("void main() { /* vertex */ }"));
        using MemoryStream stages = new();
        PreparedWriter.WriteStages(stages, "model.tables", [[(0, [vertex, -1, -1, -1, -1, -1, -1, -1])]], own);
        return (tables.ToArray(), stages.ToArray());
    }

    [Fact]
    public void ReadsAStagesFileThroughItsTablesFile()
    {
        var (tables, stages) = BuildSplit();
        PreparedArchive archive = PreparedArchive.Read(stages, PreparedArchive.Read(tables));
        PreparedModel model = archive.Model("model")!;
        Assert.Equal("void main() { /* vertex */ }", model.Glsl(0, ShaderStage.Vertex));
        Assert.Null(model.Glsl(0, ShaderStage.Fragment));
        Assert.Null(model.Glsl(1, ShaderStage.Vertex));
        Assert.Equal(new PreparedBinding(2, -1), model.Program(1).UniformBlock(0));
        Assert.Equal([1, 2, 3, 4], archive.Blob(model.Blocks()[0].DefaultBuffer));
        Assert.Throws<BfShaderFormatException>(() => PreparedArchive.Read(stages));
    }

    // One stages file is linked into many models' folders, so any one name of it can be removed while another is being read.
    [Fact]
    public void FindsTheTablesFileInTheSharedFolderAndCanBeDeletedWhileOpen()
    {
        var (tables, stages) = BuildSplit();
        string root = Directory.CreateTempSubdirectory().FullName;
        Directory.CreateDirectory(Path.Combine(root, "shared"));
        Directory.CreateDirectory(Path.Combine(root, "model.shaders"));
        File.WriteAllBytes(Path.Combine(root, "shared", "model.tables"), tables);
        string path = Path.Combine(root, "model.shaders", "material.bfsp");
        File.WriteAllBytes(path, stages);
        using (PreparedArchive archive = PreparedArchive.Open(path))
        {
            File.Delete(path);
            Assert.Equal("void main() { /* vertex */ }", archive.Model("model")!.Glsl(0, ShaderStage.Vertex));
        }
    }
}
