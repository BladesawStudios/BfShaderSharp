using BfShaderSharp.Lookup;
using BfShaderSharp.Materials;

namespace BfShaderSharp.Tests.Lookup;

public class ProgramVariantsTests
{
    // Three options in one static word and a dynamic word after it. Programs: all default; shadows on; quality high with shadows on and fog on.
    private static ProgramVariants Variants()
    {
        LookupOption shadows = new("shadows", 0, 0b1, 0, 0, ["off", "on"]);
        LookupOption quality = new("quality", 0, 0b110, 1, 1, ["low", "mid", "high"]);
        LookupOption fog = new("fog", 0, 0b1000, 3, 0, ["off", "on"]);
        uint[] words = [0b0010, 0, 0b0011, 0, 0b1101, 7];
        byte[] rows = new byte[words.Length * 4];
        Buffer.BlockCopy(words, 0, rows, 0, rows.Length);
        return new ProgramVariants([shadows, quality, fog], rows, 2, 1, 3);
    }

    [Fact]
    public void AChoiceHasAProgramWhateverTheDynamicWordsAre()
    {
        ProgramVariants variants = Variants();
        Assert.True(variants.IsCompiled(new Dictionary<string, string>()));
        Assert.True(variants.IsCompiled(new Dictionary<string, string> { ["shadows"] = "on", ["quality"] = "high", ["fog"] = "on" }));
        Assert.False(variants.IsCompiled(new Dictionary<string, string> { ["fog"] = "on" }));
        Assert.False(variants.IsCompiled(new Dictionary<string, string> { ["fog"] = "purple" }));
    }

    [Fact]
    public void EachVariantSaysTheFewestOptionsThatMustChangeWithIt()
    {
        IReadOnlyList<OptionVariant> found = Variants().Variants(new Dictionary<string, string>(), alongside: 2);
        string Said(OptionVariant v) => $"{v.Option}={v.Choice}" + string.Concat(v.Also.Select(a => $" +{a.Key}={a.Value}"));
        Assert.Equal(["shadows=on", "quality=high +shadows=on +fog=on", "fog=on +shadows=on +quality=high"], found.Select(Said));
        Assert.Equal(["shadows=on"], Variants().Variants(new Dictionary<string, string>(), alongside: 0).Select(Said));
    }

    [Fact]
    public void AnOptionsChoicesAndDefaultAreKnownByItsName()
    {
        Assert.Equal("mid", Variants().DefaultOf("quality"));
        Assert.Equal(["off", "on"], Variants().ChoicesOf("fog"));
        Assert.Null(Variants().DefaultOf("missing"));
    }

    [Fact]
    public void TheRenderInfosThatChooseOptionsAreListed()
    {
        RenderInfoOptions.Rule mode = RenderInfoOptions.Rules.Single(r => r.RenderInfo == "gsys_render_state_mode");
        Assert.Equal(("gsys_renderstate", 1), (mode.Option, mode.Words.ToList().IndexOf("mask")));
        Assert.Equal("1", MaterialShaderSelector.ChoiceOf("True"));
    }
}
