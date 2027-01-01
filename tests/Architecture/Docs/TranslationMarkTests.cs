using RealtimeDebugger.DevCli.Docs;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>The mark of a translation and the pairs of translation and original, used by <c>dotnet dev.cs docs stale</c> / <c>docs stamp</c>.</summary>
public class TranslationMarkTests
{
    private const string Original = "docs/ja/guide/setup.md";
    private const string OldHash = "0123456789abcdef0123456789abcdef01234567";
    private const string NewHash = "89abcdef0123456789abcdef0123456789abcdef";
    private const string OldLine = $"<!-- translation-of: {Original} @ {OldHash} -->";
    private const string NewLine = $"<!-- translation-of: {Original} @ {NewHash} -->";

    [Theory]
    [InlineData("docs/en/guide/setup.md", "docs/ja/guide/setup.md")]
    [InlineData("README.md", "README.ja.md")]
    [InlineData("docs/en/README.md", null)]
    [InlineData("docs/ja/guide/setup.md", null)]
    [InlineData("docs/guide/setup.md", null)]
    [InlineData("README.ja.md", null)]
    [InlineData("docs/en/guide/setup.png", null)]
    [InlineData("dev/docs/self-observation.md", null)]
    public void OriginalOf_ShouldFollowThePath(string path, string? original) => Assert.Equal(original, Translations.OriginalOf(path));

    [Theory]
    [InlineData(OldLine + "\n\n# Title\n", true)]
    [InlineData("\uFEFF" + OldLine + "\r\n\r\n# Title\r\n", true)]
    [InlineData(OldLine, true)]
    [InlineData("# Title\n" + OldLine + "\n", false)]
    [InlineData("<!-- translation-of: " + Original + " @ 0123456 -->\n", false)]
    [InlineData(OldLine + " # Title\n", false)]
    [InlineData("", false)]
    public void Read_ShouldAcceptOnlyAWholeMarkOnTheFirstLine(string content, bool found) =>
        Assert.Equal(found ? new TranslationMark(Original, OldHash) : null, TranslationMark.Read(content));

    [Theory]
    [InlineData("# Title\n\ntext\n", NewLine + "\n\n# Title\n\ntext\n")]
    [InlineData("\uFEFF# Title\r\ntext\r\n", "\uFEFF" + NewLine + "\r\n\r\n# Title\r\ntext\r\n")]
    [InlineData(OldLine + "\n\n# Title\n", NewLine + "\n\n# Title\n")]
    [InlineData("\uFEFF" + OldLine + "\r\n\r\n# Title\r\n", "\uFEFF" + NewLine + "\r\n\r\n# Title\r\n")]
    [InlineData("<!-- translation-of: broken -->\n\n# Title\n", NewLine + "\n\n# Title\n")]
    public void WriteTo_ShouldReplaceOrInsertTheMark_KeepingBomAndLineEndings(string content, string expected) =>
        Assert.Equal(expected, new TranslationMark(Original, NewHash).WriteTo(content));

    [Theory]
    [InlineData(OldLine, OldHash, null)]
    [InlineData(OldLine, NewHash, "changed after the translation")]
    [InlineData(OldLine, null, "does not exist")]
    [InlineData("# Title", OldHash, "The first line is not a mark")]
    [InlineData("<!-- translation-of: docs/ja/other.md @ " + OldHash + " -->", OldHash, "names docs/ja/other.md")]
    public void StaleReason_ShouldNameWhyTheTranslationHasToBeLookedAt(string content, string? currentHash, string? reason)
    {
        var actual = Translations.StaleReason(content, Original, currentHash);

        if (reason is null)
            Assert.Null(actual);
        else
            Assert.Contains(reason, actual);
    }
}
