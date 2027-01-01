using Bunit;
using RealtimeDebugger.UI.Components.Toolbar;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>About shows the license and where the third-party notices are, and returns the close operation to the parent (the part alone, without DI).</summary>
public sealed class AboutOverlayTests
{
    [Fact]
    public void AboutOverlay_ShouldShowLicense_AndRaiseClose()
    {
        using var context = new BunitContext();
        var closed = 0;

        var cut = context.Render<AboutOverlay>(parameters => parameters
            .Add(p => p.Title, "Realtime Debugger")
            .Add(p => p.License, "Licensed under the Apache License 2.0.")
            .Add(p => p.NoticesFileHint, "See THIRD-PARTY-NOTICES.txt")
            .Add(p => p.CloseLabel, "Close")
            .Add(p => p.OnClose, () => closed++));

        Assert.Equal("Licensed under the Apache License 2.0.", cut.Find("[data-about-notice=license]").TextContent);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", cut.Markup);

        cut.Find("[data-about-action=close]").Click();

        Assert.Equal(1, closed);
    }
}
