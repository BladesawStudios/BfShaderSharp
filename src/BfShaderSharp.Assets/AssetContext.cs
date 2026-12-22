using System.Collections.Concurrent;
using BfShaderSharp.Materials;
using BfShaderSharp.Pack;
using BfShaderSharp.Pack.Records;

namespace BfShaderSharp.Assets;

/// <summary>What every importer of one preparation shares: the pack being written, the romfs, the shader archives and the name table.</summary>
/// <remarks>
/// UsedTextures collects the names of the textures that imported materials sample, so the texture step can import only
/// those, and Programs the shader programs they run. All members are safe to use from many threads.
/// </remarks>
public sealed class AssetContext(PackWriter pack, RomfsFiles romfs, ShaderArchiveSet shaders, IReadOnlyDictionary<ulong, string> names, TextureStorage storage = TextureStorage.Native, int linearLevel = 3, IReadOnlyList<string>? assignTypes = null)
{
    public PackWriter Pack { get; } = pack;

    public RomfsFiles Romfs { get; } = romfs;

    public ShaderArchiveSet Shaders { get; } = shaders;

    public IReadOnlyDictionary<ulong, string> Names { get; } = names;

    public ConcurrentDictionary<string, byte> UsedTextures { get; } = new(StringComparer.Ordinal);

    // The record blob of each texture imported so far, so a name the game unified into another texture can be given the same record.
    public ConcurrentDictionary<string, BlobKey> TextureRecords { get; } = new(StringComparer.Ordinal);

    // The record blob of each material block layout, so a layout is written once however many materials use it.
    public ConcurrentDictionary<MaterialBlockLayout, BlobKey> LayoutKeys { get; } = new();

    public UnifyTex Unify { get; set; } = UnifyTex.Empty;

    public TextureStorage Storage { get; } = storage;

    public int LinearLevel { get; } = linearLevel;

    public ProgramUse Programs { get; } = new() { Shaders = shaders };

    // The draw passes whose programs are chosen for every shape of an imported model; none by default.
    public IReadOnlyList<string> AssignTypes { get; } = assignTypes ?? [];
}
