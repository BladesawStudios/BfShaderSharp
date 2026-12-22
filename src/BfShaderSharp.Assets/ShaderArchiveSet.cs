using System.Collections.Concurrent;
using BfresSharp.Model.Material;
using BfShaderSharp.Bfsha;
using BfShaderSharp.Materials;
using BfShaderSharp.Pack;

namespace BfShaderSharp.Assets;

/// <summary>The shader archives of a game as program selectors, by archive name (and their material block layouts), with a hash of each archive's source.</summary>
/// <remarks>
/// Selection needs only the option tables of an archive, so it runs from the BFSHA directly and does not wait for the
/// archive to be compiled to GLSL; the program numbers are the same in the prepared file. An archive that is not in the set
/// selects -1. Sources lists the name and content hash of each archive, which a pack records so a program number can be
/// checked against the archive it came from. Safe to call from many threads.
/// </remarks>
public sealed class ShaderArchiveSet
{
    private readonly Dictionary<string, MaterialShaderSelector> _selectors = [];
    private readonly Dictionary<string, BfshaFile> _archives = [];
    private readonly Dictionary<string, string> _paths = [];
    private readonly ConcurrentDictionary<(string, string), MaterialBlockLayout?> _layouts = new();
    private readonly List<(string Name, BlobKey Source)> _sources = [];

    public IReadOnlyList<(string Name, BlobKey Source)> Sources => _sources;

    /// <summary>A set with no archives, for preparations that select no programs.</summary>
    public static ShaderArchiveSet Empty => new();

    // The sets loaded so far, by what they were read from. A set only reads once built, so every model prepared in this process shares it: reading, parsing and
    // hashing the game's archives is most of a second and hundreds of megabytes, and was done again for each model, by every job at once.
    private static readonly ConcurrentDictionary<string, Lazy<ShaderArchiveSet>> Loaded = new(StringComparer.OrdinalIgnoreCase);

    public static ShaderArchiveSet Load(RomfsFiles romfs, IReadOnlyDictionary<ulong, string> names)
    {
        List<string> paths = [.. romfs.ShaderFiles()];
        string key = string.Join('|', paths.Select(path => romfs.Stamp(path))) + "|" + names.Count;
        return Loaded.GetOrAdd(key, _ => new Lazy<ShaderArchiveSet>(() => Read(romfs, paths, names))).Value;
    }

    private static ShaderArchiveSet Read(RomfsFiles romfs, IReadOnlyList<string> paths, IReadOnlyDictionary<ulong, string> names)
    {
        ShaderArchiveSet set = new();
        foreach (string path in paths)
        {
            byte[] bytes = romfs.Read(path);
            BfshaFile archive = BfshaFile.Read(bytes);
            set._archives[archive.Name] = archive;
            set._paths[archive.Name] = path;
            set._selectors[archive.Name] = MaterialShaderSelector.For(archive, names);
            set._sources.Add((archive.Name, BlobKey.Of(bytes)));
        }

        return set;
    }

    /// <summary>The archive of that name, already read, and the file it was read from, so a caller that prepares its programs does not read it again.</summary>
    public (BfshaFile Archive, string Path)? Find(string name) => _archives.TryGetValue(name, out BfshaFile? archive) ? (archive, _paths[name]) : null;

    public int Select(Material material) => Select(material, null);

    /// <summary>The program the material runs under the draw-time options a renderer sets, which win over the material's own.</summary>
    public int Select(Material material, IReadOnlyDictionary<string, string>? drawTime) =>
        _selectors.TryGetValue(material.ShaderAssign.ShaderArchiveName, out MaterialShaderSelector? selector) ? selector.Select(material, drawTime) : -1;

    /// <summary>The material block layout of the material's shading model, or null when the archive or model is not in the set or declares none.</summary>
    public MaterialBlockLayout? LayoutOf(Material material)
    {
        ShaderAssign assign = material.ShaderAssign;
        return _layouts.GetOrAdd((assign.ShaderArchiveName, assign.ShadingModelName), key =>
            _archives.TryGetValue(key.Item1, out BfshaFile? archive) && archive.Model(key.Item2) is { } model ? MaterialBlockLayout.Of(model) : null);
    }
}
