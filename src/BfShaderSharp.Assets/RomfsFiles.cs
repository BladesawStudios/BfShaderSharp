using System.IO.Enumeration;
using BfresSharp;
using ZsDicSharp;

namespace BfShaderSharp.Assets;

/// <summary>The files of a game's romfs that preparation reads: its models, textures and shader archives, with the game's dictionaries.</summary>
/// <remarks>
/// A romfs holds Model, Tex and Shader folders and the Pack/ZsDic.pack.zs that its compressed files need. Reads return
/// the decompressed bytes. The external string table of the Shader folder maps the name hashes of Switch 2 files back to
/// names; a game without one has an empty map. Safe to use from many threads.
/// </remarks>
public sealed class RomfsFiles : IDisposable
{
    private readonly ZsDic _dictionaries;
    private readonly PackedFiles _packs;

    // The folders a file is looked for in, the one that wins first: the layers given, last to first, then the root.
    private readonly string[] _roots;

    public RomfsFiles(string root, IReadOnlyList<string>? layers = null)
    {
        Root = root;
        _roots = [.. (layers ?? []).Where(Directory.Exists).Reverse(), root];
        _dictionaries = File.Exists(Path.Combine(root, "Pack", "ZsDic.pack.zs")) ? ZsDic.FromRomfs(root) : ZsDic.Dictionaryless();
        _packs = new PackedFiles(pack => Read(Resolve(pack) ?? Path.Combine(root, pack)));
    }

    /// <summary>The romfs the dictionaries and the game's own files come from.</summary>
    public string Root { get; }

    /// <summary>The path of a file named relative to the romfs, from the first folder that has it; null when none does.</summary>
    public string? Resolve(string relative) => _roots.Select(root => Path.Combine(root, relative)).FirstOrDefault(File.Exists);

    public ZsDic Dictionaries => _dictionaries;

    public void Dispose() => _dictionaries.Dispose();

    // Model files whose name (without its extensions) matches any pattern; every model file when there are none. A pattern may use * and ?.
    public IReadOnlyList<string> ModelFiles(IReadOnlyList<string> patterns) =>
        [.. Files("Model", "*.bfres*").Concat(Files("Model", "*.sbfres")).Concat(PackedModels()).Where(path => patterns.Count == 0 || patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, StemOf(path), true))).Order(StringComparer.Ordinal)];

    // Tex holds BNTX files; a game with a TexToGo folder (Tears of the Kingdom) keeps its material textures there as TXTG or BNTX files.
    public IReadOnlyList<string> TextureFiles() => [.. Files("Tex", "*.bntx*").Concat(Files("TexToGo", "*.txtg")).Concat(Files("TexToGo", "*.bntx*")).Order(StringComparer.Ordinal)];

    // A game that keeps its shader archives in Pack/Bootup_Graphics.pack (Breath of the Wild) has them listed as files inside that pack.
    public IReadOnlyList<string> ShaderFiles() => [.. Files("Shader", "*.bfsha*", layered: false).Concat(PackedShaders()).Order(StringComparer.Ordinal)];

    // The files of a model's own textures: a Breath of the Wild model keeps them as BNTX files inside its Tex.sbfres, Tex1.sbfres and so on, loose in the Model folder or inside the pack that holds the model.
    // A model whose name ends in a number also has the files of the name without it, after any of its own, and a numbered character face those its faces share.
    public IReadOnlyList<string> ModelTextureFiles(string stem) =>
        [.. new[] { stem, SharedStemOf(stem) }.OfType<string>().Concat(FaceStemsOf(stem)).SelectMany(TextureFilesNamed)];

    // The files a game keeps a model's animations in, beside the model's own: Stem.anim files and the files of the stem Stem_Animation.
    public IReadOnlyList<string> AnimationFiles(string stem) =>
        [.. ModelFiles([stem, stem + "_Animation"]).Where(path => !string.Equals(StemOf(path), stem, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith(stem + ".anim.", StringComparison.OrdinalIgnoreCase))];

    public string? TextureFile(string name) =>
        new[] { ("Tex", ".bntx.zs"), ("Tex", ".bntx"), ("TexToGo", ".txtg"), ("TexToGo", ".bntx.zs"), ("TexToGo", ".bntx") }
            .Select(place => Resolve(Path.Combine(place.Item1, name + place.Item2))).FirstOrDefault(path => path is not null);

    // The baked-lighting tile files of a game that has them (the Bake/Scene folder of Tears of the Kingdom), in name order.
    public IReadOnlyList<string> BakeTiles() => [.. Files("Bake/Scene", "*.bkres.zs").Order(StringComparer.Ordinal)];

    // The file name up to its first dot: Land_A.Land_A_01.bfres.zs is Land_A.
    public static string StemOf(string path)
    {
        string name = Path.GetFileName(path);
        int dot = name.IndexOf('.');
        return dot < 0 ? name : name[..dot];
    }

    // Name for Name-01, whose texture files the numbered models of that name share; null for a stem that does not end in a dash and digits.
    public static string? SharedStemOf(string stem)
    {
        int dash = stem.LastIndexOf('-');
        return dash > 0 && dash < stem.Length - 1 && stem.AsSpan(dash + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? stem[..dash] : null;
    }

    // UMii_Hylia_Face and UMii_Hylia_Face_Edit for UMii_Hylia_Face_M_020, whose eyes, brows and skin those hold; empty for any other stem.
    private static IReadOnlyList<string> FaceStemsOf(string stem) =>
        stem.Split('_') is ["UMii", var race, "Face", _, var number] && number.Length > 0 && number.All(char.IsAsciiDigit) ? [$"UMii_{race}_Face", $"UMii_{race}_Face_Edit"] : [];

    // What tells a file from a later version of itself: its path, size and time, those of the pack for a file inside one.
    public string Stamp(string path)
    {
        string file = PackedFiles.IsNested(path) ? PackedFiles.Split(path).Pack : path;
        FileInfo info = new(Path.IsPathRooted(file) ? file : Resolve(file) ?? Path.Combine(Root, file));
        return info.Exists ? $"{path}:{info.Length}:{info.LastWriteTimeUtc.Ticks}" : path;
    }

    public byte[] Read(string path)
    {
        byte[] data = PackedFiles.IsNested(path) ? _packs.Read(path) : File.ReadAllBytes(path);
        return GameFile.Decode(data, path, _dictionaries);
    }

    public Dictionary<ulong, string> ExternalNames()
    {
        string? table = Files("Shader", "ExternalBinaryString.bfres*").FirstOrDefault();
        return table is null ? [] : BfresFile.Read(Read(table)).NamesByHash();
    }

    private IEnumerable<string> TextureFilesNamed(string stem) =>
        Files("Model", stem + ".Tex*.sbfres").Concat(PackedModels().Where(path => Path.GetFileName(path).StartsWith(stem + ".Tex", StringComparison.Ordinal))).Where(path => StemOf(path) == stem).Order(StringComparer.Ordinal);

    // The shader archives are the game's own: a layer never replaces them.
    private IEnumerable<string> PackedShaders() => PackedEntries("Pack/Bootup_Graphics.pack", "Shader/", ".sbfsha", layered: false);

    private IEnumerable<string> PackedModels() => PackedEntries("Pack/TitleBG.pack", "Model/", ".sbfres").Concat(PackedEntries("Pack/Bootup_Graphics.pack", "Model/", ".sbfres"));

    private IEnumerable<string> PackedEntries(string pack, string folder, string extension, bool layered = true) =>
        (layered ? Resolve(pack) : File.Exists(Path.Combine(Root, pack)) ? Path.Combine(Root, pack) : null) is not null ? _packs.Entries(pack, folder).Where(name => name.EndsWith(extension, StringComparison.Ordinal)).Select(name => PackedFiles.Join(pack, name)) : [];

    // The files of a folder across the folders of the romfs; a file the layers and the root both have is the layer's.
    private IEnumerable<string> Files(string folder, string pattern, bool layered = true)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string root in layered ? _roots : [Root])
        {
            string path = Path.Combine(root, folder);
            if (!Directory.Exists(path)) continue;
            foreach (string file in Directory.EnumerateFiles(path, pattern, SearchOption.TopDirectoryOnly))
                if (seen.Add(Path.GetFileName(file))) yield return file;
        }
    }
}
