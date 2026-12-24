using BfShaderSharp.Binary;

namespace BfShaderSharp.Container;

/// <summary>An entry of a relocation table: neighbouring pointers, which can come back several times with the same gap between.</summary>
/// <remarks>The gap is counted in pointers too.</remarks>
internal readonly record struct PointerRun(long At, int Times, int Pointers, int Gap)
{
    public void Write(ByteSink sink)
    {
        sink.U32((uint)At);
        sink.U16((ushort)Times);
        sink.U8((byte)Pointers);
        sink.U8((byte)Gap);
    }

    /// <summary>Groups pointers as the games' own files do: a run goes together with the next one of its length, and with those that follow at the same distance.</summary>
    /// <param name="pointers">Where the pointers are, in order.</param>
    public static List<PointerRun> Find(IEnumerable<long> pointers)
    {
        List<(long At, int Count)> single = [];
        foreach (long at in pointers)
            if (single.Count > 0 && single[^1] is var (first, count) && at == first + count * 8L && count < byte.MaxValue) single[^1] = (first, count + 1);
            else single.Add((at, 1));

        Dictionary<long, int> lengths = single.ToDictionary(run => run.At, run => run.Count);
        Dictionary<int, Queue<long>> waiting = single.GroupBy(run => run.Count).ToDictionary(group => group.Key, group => new Queue<long>(group.Select(run => run.At)));

        List<PointerRun> runs = [];
        foreach (var (at, count) in single)
        {
            if (!lengths.Remove(at)) continue;
            Queue<long> others = waiting[count];
            while (others.TryPeek(out long other) && !lengths.ContainsKey(other)) others.Dequeue();
            long stride = others.TryPeek(out long next) ? next - at : 0, gap = stride / 8 - count;
            int times = 1;
            if (stride != 0 && gap <= byte.MaxValue)
                while (times < ushort.MaxValue && lengths.GetValueOrDefault(at + times * stride) == count) lengths.Remove(at + times++ * stride);
            runs.Add(new(at, times, count, times == 1 ? 0 : (int)gap));
        }

        return runs;
    }
}
