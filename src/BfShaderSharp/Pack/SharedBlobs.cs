namespace BfShaderSharp.Pack;

/// <summary>Blobs that several packs hold, kept once in a folder beside them in place of a copy in each.</summary>
/// <remarks>A pack lists such a blob with an offset of zero, where no blob of its own can start. A pack written without a folder holds everything itself.</remarks>
internal static class SharedBlobs
{
    public const long Offset = 0;

    // Smaller blobs stay in their pack, where reading them costs no file of their own.
    public const int From = 64 * 1024;

    public static string FolderBeside(string pack) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pack))!, "shared");

    public static string FileOf(string folder, BlobKey key) => Path.Combine(folder, $"{key.High:x16}{key.Low:x16}.blob");

    // Written under a name of its own and moved into place, so another pack's writer or reader only ever sees a whole file.
    public static void Keep(string folder, BlobKey key, ReadOnlySpan<byte> stored)
    {
        string file = FileOf(folder, key);
        if (new FileInfo(file) is { Exists: true } there && there.Length == stored.Length) return;
        Directory.CreateDirectory(folder);
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        using (FileStream output = File.Create(temporary)) output.Write(stored);
        try { File.Move(temporary, file, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(file)) { File.Delete(temporary); }
    }
}
