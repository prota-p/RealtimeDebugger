using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>The confirmation dialog (the part alone, without DI): only OK confirms, and cancel, Esc, and a click on the backdrop are all cancel (Enter does nothing). A click inside the card does not propagate to the backdrop.</summary>
public sealed class ConfirmOverlayTests
{
    [Fact]
    public void Confirm_ShouldRaiseOnlyOnConfirm()
    {
        using var context = new BunitContext();
        var (confirmed, cancelled) = (0, 0);
        var cut = Render(context, () => confirmed++, () => cancelled++);

        Assert.Equal("Remove tracepoint tp-0?", cut.Find("[data-confirm-message]").TextContent);

        // The click on OK stops at the card and does not propagate to the backdrop (cancel).
        cut.Find("[data-confirm-action='confirm']").Click();
        Assert.Equal((1, 0), (confirmed, cancelled));
    }

    [Fact]
    public void CancelButton_Escape_AndBackdrop_ShouldAllCancel()
    {
        using var context = new BunitContext();
        var (confirmed, cancelled) = (0, 0);
        var cut = Render(context, () => confirmed++, () => cancelled++);

        cut.Find("[data-confirm-action='cancel']").Click();
        cut.Find("[role='dialog']").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.Find("[role='dialog']").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.Find("[data-confirm='open']").Click();

        Assert.Equal((0, 3), (confirmed, cancelled));
    }

    private static IRenderedComponent<ConfirmOverlay> Render(BunitContext context, Action onConfirm, Action onCancel)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context.Render<ConfirmOverlay>(parameters => parameters
            .Add(p => p.Message, "Remove tracepoint tp-0?")
            .Add(p => p.ConfirmLabel, "Remove")
            .Add(p => p.CancelLabel, "Cancel")
            .Add(p => p.OnConfirm, onConfirm)
            .Add(p => p.OnCancel, onCancel));
    }
}
