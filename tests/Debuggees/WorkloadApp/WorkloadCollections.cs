namespace WorkloadApp;

/// <summary>
/// For the E2E of Inspect on sequences (expressions are written like <c>payload.Collections.Numbers</c>). Has one of each kind of sequence:
/// with a count and an index, without a count, without an index, a dictionary whose keys can be written in an expression, a multidimensional array, one that throws partway through enumeration, and a string over 256 characters.
/// </summary>
internal sealed class WorkloadCollections
{
    /// <summary>A sequence over the number of elements copied without being asked (100). Each value equals its index.</summary>
    public List<int> Numbers { get; } = [.. Enumerable.Range(0, NumbersCount)];

    /// <summary>A sequence without a count (enumerating it runs computation). The even numbers of <see cref="Numbers"/>.</summary>
    public IEnumerable<int> Evens => Numbers.Where(value => value % 2 == 0);

    /// <summary>A sequence with a count and without an index (its elements cannot be pointed to by an expression).</summary>
    public HashSet<string> Tags { get; } = ["slow", "retry"];

    /// <summary>A dictionary whose keys can be written in an expression (an element is <c>Scores["alice"]</c>).</summary>
    public Dictionary<string, int> Scores { get; } = new() { ["alice"] = 3, ["bob"] = 5 };

    /// <summary>A multidimensional array (an element is <c>Grid[1, 2]</c>).</summary>
    public int[,] Grid { get; } = { { 1, 2, 3 }, { 4, 5, 6 } };

    /// <summary>A sequence that throws when its 3rd element is taken.</summary>
    public IEnumerable<int> Failing => FailAfterTwo();

    /// <summary>A string over the summary limit (256 characters).</summary>
    public string LongText { get; } = new('x', LongTextLength);

    public const int NumbersCount = 250;

    public const int LongTextLength = 300;

    public override string ToString() => "WorkloadCollections";

    private static IEnumerable<int> FailAfterTwo()
    {
        yield return 1;
        yield return 2;
        throw new InvalidOperationException("sequence failed");
    }
}
