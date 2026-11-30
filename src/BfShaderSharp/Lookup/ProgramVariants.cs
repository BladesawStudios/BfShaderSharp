using System.Buffers.Binary;
using BfShaderSharp.Bfsha;

namespace BfShaderSharp.Lookup;

/// <summary>A choice of a static option that some program was compiled with, and the other options that have to change with it.</summary>
/// <remarks><see cref="Also"/> is empty where a program has the choice and every other static option as it was.</remarks>
public sealed record OptionVariant(string Option, string Choice, IReadOnlyList<KeyValuePair<string, string>> Also);

/// <summary>Says which static option choices of a shading model there are programs for, starting from the choices a material makes.</summary>
/// <remarks>
/// A game can only run the programs its shader archive holds, so a static option can be set to another choice only where a program was compiled with it. Only the static half of a program's key
/// counts; the renderer picks the dynamic options as it draws. Options that are not named take their default choice.
/// </remarks>
public sealed class ProgramVariants
{
    private readonly LookupOption[] _options;
    private readonly ReadOnlyMemory<byte> _keys;
    private readonly int _rowBytes, _words, _programs;
    private readonly Dictionary<string, int> _named = [];
    private readonly List<int>[] _byWord;

    public ProgramVariants(IReadOnlyList<LookupOption> staticOptions, ReadOnlyMemory<byte> keyRows, int rowWords, int staticWords, int programCount)
    {
        (_options, _keys, _rowBytes, _words, _programs) = ([.. staticOptions], keyRows, rowWords * 4, staticWords, programCount);
        _byWord = [.. Enumerable.Range(0, staticWords).Select(_ => new List<int>())];
        for (int i = 0; i < _options.Length; i++)
        {
            _named.TryAdd(_options[i].Name, i);
            _byWord[_options[i].Word].Add(i);
        }
    }

    // The keys are copied, so what is returned does not hold the archive the model was read from.
    public static ProgramVariants Of(ShaderModel model) =>
        new([.. model.Options().Take(model.StaticOptions.Count)], model.KeyRows.ToArray(), model.RowWords, model.StaticKeyLength, model.ProgramCount);

    // The choice an option takes when it is not named, or null for a name that is no static option.
    public string? DefaultOf(string option) => _named.TryGetValue(option, out int at) ? _options[at].Choices[_options[at].DefaultChoice] : null;

    // The choices of a static option, or none for a name that is no static option.
    public IReadOnlyList<string> ChoicesOf(string option) => _named.TryGetValue(option, out int at) ? _options[at].Choices : [];

    public bool IsCompiled(IReadOnlyDictionary<string, string> choices)
    {
        if (Row(choices) is not { } row) return false;
        for (int program = 0; program < _programs; program++)
            if (Differences(program, row, [], 0) == 0) return true;
        return false;
    }

    /// <summary>Every other choice of a static option that a program has while at most <paramref name="alongside"/> further options differ, each with the fewest that must.</summary>
    public IReadOnlyList<OptionVariant> Variants(IReadOnlyDictionary<string, string> choices, int alongside)
    {
        if (Row(choices) is not { } row) return [];
        Dictionary<(int Option, int Choice), (int Program, int[] Differ)> found = [];
        Span<int> differ = stackalloc int[alongside + 1];
        for (int program = 0; program < _programs; program++)
        {
            int count = Differences(program, row, differ, differ.Length);
            if (count == 0 || count > differ.Length) continue;
            for (int i = 0; i < count; i++)
            {
                int option = differ[i], choice = _options[option].ChoiceOf(Word(program, _options[option].Word));
                if (choice >= _options[option].Choices.Count) continue;
                if (!found.TryGetValue((option, choice), out var held) || held.Differ.Length > count) found[(option, choice)] = (program, differ[..count].ToArray());
            }
        }

        string ChoiceOf(int program, int option) => _options[option].Choices[_options[option].ChoiceOf(Word(program, _options[option].Word))];
        return [.. found.OrderBy(f => f.Key.Option).ThenBy(f => f.Key.Choice).Select(f => new OptionVariant(_options[f.Key.Option].Name, _options[f.Key.Option].Choices[f.Key.Choice],
            [.. f.Value.Differ.Where(o => o != f.Key.Option).Select(o => KeyValuePair.Create(_options[o].Name, ChoiceOf(f.Value.Program, o)))]))];
    }

    // The static key of the choices, or null where one of them does not exist.
    private uint[]? Row(IReadOnlyDictionary<string, string> choices)
    {
        uint[] row = new uint[_words];
        foreach (LookupOption option in _options) row[option.Word] = option.WithChoice(row[option.Word], option.DefaultChoice);
        foreach (var (name, value) in choices)
        {
            if (!_named.TryGetValue(name, out int at)) continue;
            int choice = _options[at].Choices.ToList().IndexOf(value);
            if (choice < 0) return null;
            row[_options[at].Word] = _options[at].WithChoice(row[_options[at].Word], choice);
        }

        return row;
    }

    // How many static options a program has otherwise than the row, counting no further than one past the limit, and which as far as there is room.
    private int Differences(int program, uint[] row, Span<int> which, int limit)
    {
        int count = 0;
        for (int word = 0; word < _words; word++)
        {
            uint apart = Word(program, word) ^ row[word];
            if (apart == 0) continue;
            foreach (int option in _byWord[word])
            {
                if ((apart & _options[option].Mask) == 0) continue;
                if (count < which.Length) which[count] = option;
                if (++count > limit) return count;
            }
        }

        return count;
    }

    private uint Word(int program, int word) => BinaryPrimitives.ReadUInt32LittleEndian(_keys.Span[(program * _rowBytes + word * 4)..]);
}
