using BfShaderSharp.Binary;

namespace BfShaderSharp.Prepared;

/// <summary>Writes shading models and their blobs as one prepared file.</summary>
/// <remarks>
/// The file is the header, the tables of every model, the model table, the string table and the blob table, then
/// the compressed blobs. The tables are built in memory and the blobs are streamed from the pool, so a file
/// of gigabytes of GLSL needs memory for its tables and the pool only. The writer reads the pool when called and
/// leaves it unchanged.
/// </remarks>
public static class PreparedWriter
{
    public static void Write(Stream output, IReadOnlyList<PreparedModelData> models, BlobPool blobs)
    {
        ByteSink sink = new();
        sink.Bytes(new byte[PreparedLayout.HeaderSize]);
        StringPool strings = new();
        int[] position = blobs.CanonicalOrder(out int[] stored);
        ModelSerializer serializer = new(sink, strings, position);
        foreach (PreparedModelData model in models) serializer.Write(model);
        sink.Align(8);
        long modelTable = sink.Length;
        foreach (long record in serializer.ModelOffsets) sink.U64((ulong)record);
        sink.Align(8);
        long stringTable = sink.Length;
        strings.Write(sink);
        sink.Align(8);
        long blobTable = sink.Length;
        long dataStart = WriteBlobTable(sink, blobs, stored, out long end);
        PatchHeader(sink, models.Count, modelTable, stringTable, blobTable, dataStart, end);
        output.Write(sink.Written);
        WriteBlobs(output, blobs, stored);
    }

    /// <summary>Writes a stages file: only the stages of some variations, to be read with a tables file of the same archive.</summary>
    /// <param name="output">Where the file is written.</param>
    /// <param name="tablesName">The file name of the tables file, a prepared file of the same archive holding all else.</param>
    /// <param name="models">For each model of the tables file, in its order, the variations that have stages and their blobs' numbers in <paramref name="blobs"/>, one for each stage.</param>
    /// <param name="blobs">The stages' blobs.</param>
    public static void WriteStages(Stream output, string tablesName, IReadOnlyList<IReadOnlyList<(int Variation, int[] Stages)>> models, BlobPool blobs)
    {
        ByteSink sink = new();
        sink.Bytes(new byte[PreparedLayout.HeaderSize]);
        int[] position = blobs.CanonicalOrder(out int[] stored);
        sink.Align(8);
        long lists = sink.Length;
        foreach (var model in models)
        {
            sink.U32((uint)model.Count);
            foreach ((int variation, int[] stages) in model.OrderBy(v => v.Variation))
            {
                if (stages.Length != PreparedLayout.StageCount) throw new ArgumentException("A variation must name one blob for each of the eight stages", nameof(models));
                sink.U32((uint)variation);
                foreach (int blob in stages) sink.I32(blob < 0 ? PreparedLayout.NoBlob : position[blob]);
            }
        }

        sink.Align(8);
        long name = sink.Length;
        byte[] encoded = System.Text.Encoding.UTF8.GetBytes(tablesName);
        sink.U32((uint)encoded.Length);
        sink.Bytes(encoded);
        sink.Align(8);
        long blobTable = sink.Length;
        long dataStart = WriteBlobTable(sink, blobs, stored, out long end);
        PatchHeader(sink, models.Count, lists, name, blobTable, dataStart, end);
        sink.PatchU32(4, PreparedLayout.StagesVersion);
        output.Write(sink.Written);
        WriteBlobs(output, blobs, stored);
    }

    private static long WriteBlobTable(ByteSink sink, BlobPool blobs, int[] stored, out long end)
    {
        int count = blobs.Count;
        long dataStart = (sink.Length + 8 + (long)count * PreparedLayout.BlobEntrySize + 7) / 8 * 8;
        sink.U32((uint)count);
        sink.U32(0);
        long offset = dataStart;
        for (int i = 0; i < count; i++)
        {
            var (compressed, rawSize) = blobs[stored[i]];
            sink.U64((ulong)offset);
            sink.U32((uint)compressed.Length);
            sink.U32((uint)rawSize);
            offset += (compressed.Length + 7) / 8 * 8;
        }

        sink.Align(8);
        end = offset;
        return dataStart;
    }

    private static void WriteBlobs(Stream output, BlobPool blobs, int[] stored)
    {
        byte[] padding = new byte[8];
        foreach (int number in stored)
        {
            byte[] compressed = blobs[number].Compressed;
            output.Write(compressed);
            output.Write(padding, 0, (8 - compressed.Length % 8) % 8);
        }
    }

    private static void PatchHeader(ByteSink sink, int modelCount, long modelTable, long stringTable, long blobTable, long dataStart, long fileSize)
    {
        sink.PatchU32(0, PreparedLayout.Magic);
        sink.PatchU32(4, PreparedLayout.Version);
        sink.PatchU32(8, (uint)modelCount);
        sink.PatchU64(0x10, (ulong)modelTable);
        sink.PatchU64(0x18, (ulong)stringTable);
        sink.PatchU64(0x20, (ulong)blobTable);
        sink.PatchU64(0x28, (ulong)dataStart);
        sink.PatchU64(0x30, (ulong)fileSize);
    }
}
