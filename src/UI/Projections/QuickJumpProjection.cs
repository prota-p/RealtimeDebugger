using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of a quick jump candidate. When confirmed, a file becomes the file of the Focus, and a method becomes the method of the Focus.</summary>
public enum QuickJumpKind
{
    File,
    Method,
}

/// <summary>
/// One quick jump candidate. <see cref="Label"/> is the text to match against (the relative path for a file, the shortened name for a method),
/// <see cref="Detail"/> is the annotation (the project name for a file, the file's relative path for a method), and <see cref="FullName"/> is for hover.
/// </summary>
public sealed record QuickJumpCandidate(QuickJumpKind Kind, Guid BuildId, int FileIndex, int? MethodIndex, string Label, string Detail, string FullName);

/// <summary>A candidate that matched the input. <see cref="Positions"/> is the positions of the matched characters of <see cref="QuickJumpCandidate.Label"/> (ascending).</summary>
public sealed record QuickJumpMatch(QuickJumpCandidate Candidate, IReadOnlyList<int> Positions, int Score);

/// <summary>A piece of a label. Either a run of matched characters or a run of unmatched ones.</summary>
public readonly record struct QuickJumpSegment(string Text, bool IsMatch);

/// <summary>One row of the result list (only the rows in the visible range are made).</summary>
public sealed record QuickJumpRow(int Index, QuickJumpCandidate Candidate, IReadOnlyList<QuickJumpSegment> Segments, HeatSummary Heat, bool IsActive);

/// <summary>
/// The run of the Focus → quick jump candidates, and the fuzzy match with the input.
/// </summary>
/// <remarks>
/// A match is "the characters of the input are contained in the label in order" (case-insensitive, whitespace ignored). The order is by descending score. The score adds
/// 1 per matched character, 8 at the head of a word (the beginning, after a separator, an uppercase after a lowercase), 8 when matched right after the previous character,
/// and 2 within the file name of a file (after the last `/` or `\`). If two ways of matching have the same score, the one that ends earlier (a consecutively matched word before the head of a later word).
/// Candidates with the same score are ordered by shorter label, file, then label.
/// If the input is empty, only files are shown, in the order of project name and relative path (showing methods too would only make the list long).
/// </remarks>
internal static class QuickJumpProjection
{
    private const int MatchPoint = 1;
    private const int WordStartPoint = 8;
    private const int ConsecutivePoint = 8;
    private const int FileNamePoint = 2;

    /// <summary>The files and methods of all projects of the run. In the order of project name, then the order of the Map.</summary>
    public static IReadOnlyList<QuickJumpCandidate> Candidates(RunState run)
    {
        var candidates = new List<QuickJumpCandidate>();
        foreach (var project in run.Projects.OrderBy(project => project.ProjectName, StringComparer.Ordinal))
        {
            var files = project.InstrumentationMap.FileMappings;
            for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
            {
                var path = files[fileIndex].FileRelativePath;
                candidates.Add(new QuickJumpCandidate(QuickJumpKind.File, project.BuildId, fileIndex, null, path, project.ProjectName, $"{project.ProjectName}/{path}"));

                var methods = files[fileIndex].MethodMappings;
                var sharedPrefixLength = MethodDisplayName.SharedPrefixLength(methods);
                for (var methodIndex = 0; methodIndex < methods.Count; methodIndex++)
                {
                    var fullName = methods[methodIndex].MethodName;
                    candidates.Add(new QuickJumpCandidate(
                        QuickJumpKind.Method, project.BuildId, fileIndex, methodIndex, MethodDisplayName.Shorten(fullName, sharedPrefixLength), path, fullName));
                }
            }
        }

        return candidates;
    }

    /// <summary>The candidates that match the input, by descending score. If the input is empty (whitespace only), only files, in the order of the candidates.</summary>
    public static IReadOnlyList<QuickJumpMatch> Match(IReadOnlyList<QuickJumpCandidate> candidates, string? query)
    {
        var pattern = Normalize(query);
        if (pattern.Length == 0)
        {
            return candidates.Where(candidate => candidate.Kind == QuickJumpKind.File).Select(candidate => new QuickJumpMatch(candidate, [], 0)).ToList();
        }

        var matcher = new FuzzyMatcher(pattern);
        var matches = new List<QuickJumpMatch>();
        foreach (var candidate in candidates)
        {
            // The Map's relative paths keep the separators of the OS that built them (`\` on Windows).
            var fileNameStart = candidate.Kind == QuickJumpKind.File ? candidate.Label.LastIndexOfAny(['/', '\\']) + 1 : int.MaxValue;
            if (matcher.TryMatch(candidate.Label, fileNameStart) is { } match)
            {
                matches.Add(new QuickJumpMatch(candidate, match.Positions, match.Score));
            }
        }

        matches.Sort(static (left, right) =>
        {
            var byScore = right.Score.CompareTo(left.Score);
            if (byScore != 0)
            {
                return byScore;
            }

            var byLength = left.Candidate.Label.Length.CompareTo(right.Candidate.Label.Length);
            if (byLength != 0)
            {
                return byLength;
            }

            var byKind = left.Candidate.Kind.CompareTo(right.Candidate.Kind);
            return byKind != 0 ? byKind : StringComparer.Ordinal.Compare(left.Candidate.Label, right.Candidate.Label);
        });
        return matches;
    }

    /// <summary>One row of the list. The heat is read at the run's current tick when the row is drawn (only the heat advances, without rebuilding the matches).</summary>
    public static QuickJumpRow Row(int index, QuickJumpMatch match, RunState? run, bool isActive)
    {
        var candidate = match.Candidate;
        var heat = HeatSummary.Cold;
        if (run?.FindProject(candidate.BuildId) is { } project && (uint)candidate.FileIndex < (uint)project.InstrumentationMap.FileMappings.Count)
        {
            heat = candidate.MethodIndex is { } methodIndex
                ? HeatRollup.OfStatements(project, run.TickSeq, project.Index.StatementsOfMethod(candidate.FileIndex, methodIndex))
                : HeatRollup.OfStatements(project, run.TickSeq, project.Index.StatementsOfFile(candidate.FileIndex));
        }

        return new QuickJumpRow(index, candidate, Segments(candidate.Label, match.Positions), heat, isActive);
    }

    /// <summary>Cuts a label into runs of matched characters and runs of unmatched ones.</summary>
    public static IReadOnlyList<QuickJumpSegment> Segments(string label, IReadOnlyList<int> positions)
    {
        if (positions.Count == 0)
        {
            return [new QuickJumpSegment(label, false)];
        }

        var segments = new List<QuickJumpSegment>();
        var start = 0;
        var next = 0;
        while (start < label.Length)
        {
            var isMatch = next < positions.Count && positions[next] == start;
            var end = start + 1;
            if (isMatch)
            {
                next++;
                while (next < positions.Count && positions[next] == end)
                {
                    next++;
                    end++;
                }
            }
            else
            {
                var until = next < positions.Count ? positions[next] : label.Length;
                end = until;
            }

            segments.Add(new QuickJumpSegment(label[start..end], isMatch));
            start = end;
        }

        return segments;
    }

    private static string Normalize(string? query) =>
        query is null ? string.Empty : string.Concat(query.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    private static bool IsWordStart(string label, int index)
    {
        if (index == 0)
        {
            return true;
        }

        var previous = label[index - 1];
        var current = label[index];
        return previous is '/' or '\\' or '.' or '_' or '-' or ' ' or '(' or '<' or ',' or ':'
            || (char.IsUpper(current) && char.IsLower(previous));
    }

    /// <summary>
    /// Matches one input against many labels. Finds the way of matching with the maximum score by dynamic programming (label length × input length).
    /// The table is reused instead of being rebuilt per candidate (because thousands of candidates are matched on every keystroke).
    /// </summary>
    private sealed class FuzzyMatcher(string pattern)
    {
        private const int None = int.MinValue / 2;

        private int[] _score = [];
        private int[] _from = [];

        public (int[] Positions, int Score)? TryMatch(string label, int fileNameStart)
        {
            var m = pattern.Length;
            var n = label.Length;
            if (m > n || !IsSubsequence(label))
            {
                return null;
            }

            if (_score.Length < m * n)
            {
                _score = new int[m * n];
                _from = new int[m * n];
            }

            for (var i = 0; i < m; i++)
            {
                // The best for the previous character among positions two or more back (a way of matching that is not consecutive).
                var bestBefore = None;
                var bestBeforeAt = -1;
                for (var j = 0; j < n; j++)
                {
                    if (i > 0 && j >= 2 && _score[((i - 1) * n) + j - 2] > bestBefore)
                    {
                        bestBefore = _score[((i - 1) * n) + j - 2];
                        bestBeforeAt = j - 2;
                    }

                    var cell = (i * n) + j;
                    _score[cell] = None;
                    _from[cell] = -1;
                    if (char.ToLowerInvariant(label[j]) != pattern[i])
                    {
                        continue;
                    }

                    var point = MatchPoint + (IsWordStart(label, j) ? WordStartPoint : 0) + (j >= fileNameStart ? FileNamePoint : 0);
                    if (i == 0)
                    {
                        _score[cell] = point;
                        continue;
                    }

                    if (bestBefore > None)
                    {
                        _score[cell] = bestBefore + point;
                        _from[cell] = bestBeforeAt;
                    }

                    if (j >= 1 && _score[((i - 1) * n) + j - 1] is var adjacent && adjacent > None && adjacent + point + ConsecutivePoint > _score[cell])
                    {
                        _score[cell] = adjacent + point + ConsecutivePoint;
                        _from[cell] = j - 1;
                    }
                }
            }

            var last = (m - 1) * n;
            var end = -1;
            for (var j = 0; j < n; j++)
            {
                if (_score[last + j] > None && (end < 0 || _score[last + j] > _score[last + end]))
                {
                    end = j;
                }
            }

            if (end < 0)
            {
                return null;
            }

            var positions = new int[m];
            var score = _score[last + end];
            for (var i = m - 1; i >= 0; i--)
            {
                positions[i] = end;
                end = _from[(i * n) + end];
            }

            return (positions, score);
        }

        private bool IsSubsequence(string label)
        {
            var i = 0;
            for (var j = 0; j < label.Length && i < pattern.Length; j++)
            {
                if (char.ToLowerInvariant(label[j]) == pattern[i])
                {
                    i++;
                }
            }

            return i == pattern.Length;
        }
    }
}
