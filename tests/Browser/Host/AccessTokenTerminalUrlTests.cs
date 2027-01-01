using RealtimeDebugger.Hosts.App.Services;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// The rule for writing the URL with the Access Token to the terminal at startup: write it only to a terminal a person is looking at; when the output goes to a file or a pipe
/// (the development entry writes to a log, CI, an AI starts it in the background), do not write the value, only where the value is and how to open it.
/// No browser is used (this is the layer that can reference the parts of the host).
/// </summary>
[Trait("Category", "Integration")]
public sealed class AccessTokenTerminalUrlTests
{
    // A value made for the test (not a real token).
    private const string Token = "test-token-value";

    private const string TokenFile = "C:/profile/RealtimeDebugger/debugger-5100.json";

    [Fact]
    public void WriteUrlToTerminal_ShouldWriteUrlWithToken_WhenOutputIsTerminal()
    {
        using var terminal = new StringWriter();

        var written = BrowserLauncher.WriteUrlToTerminal("http://localhost:5100/", Token, TokenFile, terminal, isOutputRedirected: false);

        Assert.True(written);
        Assert.Contains($"http://localhost:5100/?token={Token}", terminal.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Threat", "port-token")]
    public void WriteUrlToTerminal_ShouldWriteOnlyWhereTheTokenIs_WhenOutputIsRedirected()
    {
        using var terminal = new StringWriter();

        var written = BrowserLauncher.WriteUrlToTerminal("http://localhost:5100/", Token, TokenFile, terminal, isOutputRedirected: true);

        Assert.False(written);
        Assert.DoesNotContain(Token, terminal.ToString(), StringComparison.Ordinal);
        Assert.Contains($"?token=<token>", terminal.ToString(), StringComparison.Ordinal);
        Assert.Contains(TokenFile, terminal.ToString(), StringComparison.Ordinal);
    }
}
