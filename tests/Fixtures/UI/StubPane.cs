using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using RealtimeDebugger.UI.Arrangement;

namespace RealtimeDebugger.Tests.Fixtures.UI;

/// <summary>
/// The stand-in for a pane. Fills the slot with light content that has no dependencies, to check only the behavior of the frame (layout), separated from the implementation of panes.
/// </summary>
internal sealed class StubPane : ComponentBase
{
    [Parameter, EditorRequired]
    public PaneSlot Slot { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "stub-pane");
        builder.AddAttribute(2, "data-stub-pane", Slot.ToString());
        builder.OpenElement(3, "span");
        builder.AddContent(4, "Stub pane");
        builder.CloseElement();
        builder.CloseElement();
    }
}
