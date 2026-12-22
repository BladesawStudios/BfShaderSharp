using System.Collections.Concurrent;
using System.Security.Cryptography;
using Utf8Code = Ryujinx.Graphics.Shader.Utf8Code;
using BfShaderSharp.Bnsh;
using BfShaderSharp.Container;
using BfShaderSharp.Decompile;
using BfShaderSharp.Errors;
using BfShaderSharp.Prepared;

namespace BfShaderSharp.Preparation;

/// <summary>Decompiles stages to GLSL and stores the text as blobs, translating identical stage code once.</summary>
/// <remarks>
/// Stage code is identified by a hash of its bytes and stage, so the many variations that share a stage share one
/// translation and one blob. Safe to use from many threads; threads that ask for the same stage wait for the one
/// translating it. A stage that fails is remembered as failed and the reason is reported once.
/// </remarks>
internal sealed class StageCompiler(BlobPool blobs, StageText text = StageText.Raw, string? cacheDirectory = null)
{
    private readonly ConcurrentDictionary<string, Lazy<(int Blob, string? Error)>> _stages = new();
    private int _decompiled;

    internal int Decompiled => _decompiled;

    // The blob index of the stage's GLSL, or BlobPool.None with the reason when it cannot be decompiled. Reflected text depends on the names
    // and slots of the stage's reflection as well as on its code, so the reflection is part of what identifies the stage.
    internal (int Blob, string? Error) Compile(ShaderStageCode code, StageReflection? reflection = null)
    {
        string key = $"{(int)code.Stage}:{Convert.ToBase64String(SHA256.HashData(code.ByteCode.Span))}";
        if (text == StageText.Reflected) key += ":" + Signature(reflection);
        return _stages.GetOrAdd(key, _ => new Lazy<(int, string?)>(() => Translate(code, reflection))).Value;
    }

    private static string Signature(StageReflection? reflection)
    {
        if (reflection is not { } r) return "-";
        System.Text.StringBuilder builder = new();
        void Group(char tag, ResDict names, Func<int, int> slot)
        {
            for (int i = 0; i < names.Count; i++) builder.Append(tag).Append(names.Key(i)).Append('@').Append(slot(i)).Append(';');
        }

        Group('s', r.Samplers, r.SamplerSlot);
        Group('b', r.UniformBuffers, r.UniformBufferSlot);
        Group('i', r.Inputs, r.InputSlot);
        Group('o', r.Outputs, r.OutputSlot);
        return Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(builder.ToString())));
    }

    // The translation of a stage is kept in a folder when one is given, named by the stage's identity, so a program that shares stages with one prepared before (in this run or an earlier one) is not translated again.
    // The text of a stage depends on nothing but its identity and the way the text is made, which the name includes; a file is written whole and moved into place, so a half-written one is never read.
    private string? CacheFile(ShaderStageCode code, StageReflection? reflection)
    {
        if (cacheDirectory is null) return null;
        string identity = $"{CacheFormat}:{(int)text}:{(int)code.Stage}:{Convert.ToHexString(SHA256.HashData(code.ByteCode.Span))}:{(text == StageText.Reflected ? Signature(reflection) : "")}";
        return Path.Combine(cacheDirectory, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..32] + ".glsl");
    }

    // Bumped when the decompiler's output changes, so older cached text is not reused.
    private const int CacheFormat = 1;

    // Translations on their way to the folder, kept here until they are in it.
    private static readonly ConcurrentDictionary<string, Lazy<byte[]>> InFlight = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Task, byte> Writes = new();

    // A process that ends waits for what it still has to write, for a few seconds at most: it is only a cache.
    static StageCompiler() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Task.WaitAll([.. Writes.Keys], TimeSpan.FromSeconds(5));

    // Written off the compiling threads, which a scanner looking at each new file would otherwise hold up.
    private static void KeepLater(string file, byte[] bytes)
    {
        Task write = new(() => Keep(file, bytes));
        Writes[write] = 0;
        write.ContinueWith(done => Writes.TryRemove(done, out _), TaskScheduler.Default);
        write.Start(TaskScheduler.Default);
    }

    private static void Keep(string file, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temporary = file + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { InFlight.TryRemove(file, out _); }
    }

    private (int Blob, string? Error) Translate(ShaderStageCode code, StageReflection? reflection)
    {
        string? file = CacheFile(code, reflection);
        if (file is not null)
        {
            try { if (File.Exists(file)) return (blobs.Add(File.ReadAllBytes(file)), null); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        try
        {
            if (file is null) return (blobs.Add(Text(code, reflection)), null);

            // Two compilers that want one stage at once, each preparing for a different mesh, translate it once between them.
            Lazy<byte[]> mine = new(() => Text(code, reflection));
            Lazy<byte[]> translation = InFlight.GetOrAdd(file, mine);
            byte[] bytes;
            try { bytes = translation.Value; }
            catch
            {
                InFlight.TryRemove(new KeyValuePair<string, Lazy<byte[]>>(file, translation));
                throw;
            }

            if (translation == mine) KeepLater(file, bytes);
            return (blobs.Add(bytes), null);
        }
        catch (BfShaderFormatException ex)
        {
            return (BlobPool.None, ex.Message);
        }
    }

    private byte[] Text(ShaderStageCode code, StageReflection? reflection)
    {
        Interlocked.Increment(ref _decompiled);
        if (text == StageText.Reflected) return System.Text.Encoding.UTF8.GetBytes(ReflectedGlsl.Extract(code, reflection));

        using Utf8Code glsl = ShaderDecompiler.ToGlslUtf8(code, debug: true);
        return glsl.Span.ToArray();
    }
}
