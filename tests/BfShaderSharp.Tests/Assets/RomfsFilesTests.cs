using BfShaderSharp.Assets;

namespace BfShaderSharp.Tests.Assets;

public sealed class RomfsFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"romfs-{Guid.NewGuid():N}");

    public RomfsFilesTests()
    {
        foreach (string file in new[] { "Model/Link.Link.bfres", "Model/Land_A.Land_A_01.bfres.zs", "Model/Land_B.Land_B_01.bfres.zs", "Tex/Tex_A.bntx", "Tex/Tex_B.bntx.zs", "Shader/Model.bfsha" })
        {
            string path = Path.Combine(_root, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
        }
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void ModelFilesAreSelectedByTheNameBeforeTheFirstDot()
    {
        using RomfsFiles romfs = new(_root);
        Assert.Equal(3, romfs.ModelFiles([]).Count);
        Assert.Equal(["Land_A.Land_A_01.bfres.zs", "Land_B.Land_B_01.bfres.zs"], romfs.ModelFiles(["Land_*"]).Select(Path.GetFileName));
        Assert.Equal(["Link.Link.bfres"], romfs.ModelFiles(["link"]).Select(Path.GetFileName));
        Assert.Empty(romfs.ModelFiles(["Nothing"]));
    }

    [Fact]
    public void TexturesAreFoundByNameWithOrWithoutCompression()
    {
        using RomfsFiles romfs = new(_root);
        Assert.EndsWith("Tex_A.bntx", romfs.TextureFile("Tex_A"));
        Assert.EndsWith("Tex_B.bntx.zs", romfs.TextureFile("Tex_B"));
        Assert.Null(romfs.TextureFile("Tex_C"));
        Assert.Equal(2, romfs.TextureFiles().Count);
        Assert.Single(romfs.ShaderFiles());
    }

    [Fact]
    public void AModelsAnimationFilesAreItsAnimFilesAndTheFilesOfItsAnimationStem()
    {
        foreach (string file in new[] { "Land_A.anim.bfres.zs", "Land_A_Animation.anim.bfres.zs", "Land_A_Animation.sbfres", "Land_A_L.anim.bfres.zs" })
            File.WriteAllBytes(Path.Combine(_root, "Model", file), [1]);
        using RomfsFiles romfs = new(_root);
        Assert.Equal(["Land_A.anim.bfres.zs", "Land_A_Animation.anim.bfres.zs", "Land_A_Animation.sbfres"], romfs.AnimationFiles("Land_A").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(romfs.AnimationFiles("Link"));
    }

    [Fact]
    public void ANumberedModelHasItsOwnTextureFilesAndThenThoseOfItsNameWithoutTheNumber()
    {
        foreach (string file in new[] { "House.Tex.sbfres", "House.Tex2.sbfres", "House-01.Tex.sbfres", "House_Far.Tex.sbfres" })
            File.WriteAllBytes(Path.Combine(_root, "Model", file), [1]);
        using RomfsFiles romfs = new(_root);
        Assert.Equal(["House-01.Tex.sbfres", "House.Tex.sbfres", "House.Tex2.sbfres"], romfs.ModelTextureFiles("House-01").Select(Path.GetFileName));
        Assert.Equal(["House.Tex.sbfres", "House.Tex2.sbfres"], romfs.ModelTextureFiles("House-14").Select(Path.GetFileName));
        Assert.Equal(["House.Tex.sbfres", "House.Tex2.sbfres"], romfs.ModelTextureFiles("House").Select(Path.GetFileName));
    }

    [Fact]
    public void ANumberedFaceAlsoHasTheTextureFilesItsFacesShare()
    {
        foreach (string file in new[] { "UMii_Hylia_Face.Tex.sbfres", "UMii_Hylia_Face_Edit.Tex.sbfres", "UMii_Korogu_Face_M_001.Tex.sbfres" })
            File.WriteAllBytes(Path.Combine(_root, "Model", file), [1]);
        using RomfsFiles romfs = new(_root);
        Assert.Equal(["UMii_Hylia_Face.Tex.sbfres", "UMii_Hylia_Face_Edit.Tex.sbfres"], romfs.ModelTextureFiles("UMii_Hylia_Face_M_020").Select(Path.GetFileName));
        Assert.Equal(["UMii_Korogu_Face_M_001.Tex.sbfres"], romfs.ModelTextureFiles("UMii_Korogu_Face_M_001").Select(Path.GetFileName));
        Assert.Equal(["UMii_Hylia_Face.Tex.sbfres"], romfs.ModelTextureFiles("UMii_Hylia_Face").Select(Path.GetFileName));
        Assert.Empty(romfs.ModelTextureFiles("UMii_Hylia_Hair_M_001"));
    }

    [Theory]
    [InlineData("House-01", "House")]
    [InlineData("A-B-3", "A-B")]
    [InlineData("House", null)]
    [InlineData("House-A1", null)]
    [InlineData("House-", null)]
    [InlineData("-01", null)]
    public void OnlyANameEndingInADashAndDigitsSharesTextureFiles(string stem, string? shared) => Assert.Equal(shared, RomfsFiles.SharedStemOf(stem));

    [Fact]
    public void StemIsTheNameUpToTheFirstDot()
    {
        Assert.Equal("Land_A", RomfsFiles.StemOf("x/Model/Land_A.Land_A_01.bfres.zs"));
        Assert.Equal("plain", RomfsFiles.StemOf("plain"));
    }

    [Fact]
    public void AVariantFileOfAStemGetsAnEntryNameOfItsOwn()
    {
        Assert.Equal("Npc", ModelFileImporter.EntryName("Npc", "Npc.Npc.bfres.mc"));
        Assert.Equal("Npc/Npc_Black", ModelFileImporter.EntryName("Npc", "Npc.Npc_Black.bfres.mc"));
        Assert.Equal("Npc", ModelFileImporter.EntryName("Npc", "Npc.bfres.zs"));
        Assert.Equal("Animal_Bear", ModelFileImporter.EntryName("Animal_Bear", "Animal_Bear.sbfres"));
    }

    [Fact]
    public void ReadReturnsUncompressedFilesAsTheyAreAndAGameWithoutAStringTableHasNoNames()
    {
        using RomfsFiles romfs = new(_root);
        Assert.Equal(new byte[] { 1, 2, 3 }, romfs.Read(Path.Combine(_root, "Model", "Link.Link.bfres")));
        Assert.Empty(romfs.ExternalNames());
    }
}
