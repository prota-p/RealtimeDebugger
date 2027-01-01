using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>
/// Small clickable shared parts (the parts alone, without DI): the selected mark is added here, and the attributes with the meaning of each segment stay as the caller gave them.
/// While waiting for a response a mark is shown, and an in-place input field splits Enter, leaving the field, and Esc into commit and cancel.
/// </summary>
public sealed class SharedControlTests
{
    private static readonly string[] Orders = ["tree", "time"];

    [Fact]
    public void SegmentedChoice_ShouldMarkTheCurrentValue_AndPassThePickedOne()
    {
        using var context = new BunitContext();
        string? picked = null;
        var cut = context.Render<SegmentedChoice<string>>(parameters => parameters
            .Add(p => p.Options, Orders)
            .Add(p => p.Value, "tree")
            .Add(p => p.Label, order => order.ToUpperInvariant())
            .Add(p => p.OptionAttributes, order => new Dictionary<string, object> { ["data-order-toggle"] = order })
            .Add(p => p.OnSelect, EventCallback.Factory.Create<string>(this, order => picked = order)));

        Assert.Equal(["true", "false"], cut.FindAll("[data-order-toggle]").Select(button => button.GetAttribute("data-selected")));
        Assert.Equal("TIME", cut.Find("[data-order-toggle=time]").TextContent);

        cut.Find("[data-order-toggle=time]").Click();
        Assert.Equal("time", picked);
    }

    [Fact]
    public void ToggleButton_ShouldMarkOn_AndRaiseOnToggle()
    {
        using var context = new BunitContext();
        var toggled = 0;
        var cut = context.Render<ToggleButton>(parameters => parameters
            .Add(p => p.On, true)
            .Add(p => p.OnToggle, EventCallback.Factory.Create(this, () => toggled++))
            .AddUnmatched("data-follow-toggle", true)
            .AddChildContent("Follow"));

        Assert.Equal("true", cut.Find("[data-follow-toggle]").GetAttribute("data-selected"));
        cut.Find("[data-follow-toggle]").Click();
        Assert.Equal(1, toggled);
    }

    /// <summary>A button waiting for a response shows the mark inside and has data-pending. Neither is there when not waiting.</summary>
    [Fact]
    public void ToolButton_ShouldShowThePendingMark_OnlyWhilePending()
    {
        using var context = new BunitContext();
        var cut = context.Render<ToolButton>(parameters => parameters
            .Add(p => p.Pending, true)
            .AddChildContent("Freeze"));

        Assert.Equal("true", cut.Find("button").GetAttribute("data-pending"));
        Assert.NotNull(cut.Find("button [data-pending-mark]"));

        cut.Render(parameters => parameters.Add(p => p.Pending, false));
        Assert.False(cut.Find("button").HasAttribute("data-pending"));
        Assert.Empty(cut.FindAll("[data-pending-mark]"));
    }

    [Fact]
    public void TextInput_ShouldCommitOnEnterAndBlur_AndCancelOnEscape()
    {
        using var context = new BunitContext();
        var (committed, cancelled, keys) = (0, 0, 0);
        var cut = context.Render<TextInput>(parameters => parameters
            .Add(p => p.OnCommit, EventCallback.Factory.Create(this, () => committed++))
            .Add(p => p.OnCancel, EventCallback.Factory.Create(this, () => cancelled++))
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyboardEventArgs>(this, _ => keys++)));

        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.Find("input").Blur();
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "a" });

        // Keys other than commit and cancel also reach the caller's OnKeyDown.
        Assert.Equal((2, 1, 3), (committed, cancelled, keys));
    }
}
