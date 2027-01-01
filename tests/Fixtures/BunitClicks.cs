using AngleSharp.Dom;
using Bunit;
using Bunit.Rendering;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace RealtimeDebugger.Tests.Fixtures;

/// <summary>
/// bUnit clicks while re-rendering is in progress.
/// </summary>
/// <remarks>
/// On every render, Blazor compares the delegates of event attributes; when one has changed, it assigns a new event handler id and discards the old id.
/// A lambda that captures a loop variable (such as <c>@onclick="() =&gt; Seek(bucket)"</c>) is a different instance every time, so
/// the id held by the element at the time it was found becomes invalid at the next re-render. While live ticks re-render at 10 Hz,
/// one turn can come in between find → click, so both are done inside the renderer's dispatcher, letting nothing cut in.
/// Even so, under heavy load an element found inside the dispatcher sometimes pointed to an old id (the guess is that bUnit updates its markup
/// later than the re-render is applied; not verified). A click that did not arrive because its id was old has not run the handler, so
/// find the element again and click again (never clicks twice).
/// </remarks>
internal static class BunitClicks
{
    /// <summary>Finds the element that matches the selector and clicks it, within one turn of the renderer.</summary>
    public static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector)
        where TComponent : IComponent =>
        ClickAsync(cut, () => cut.Find(selector));

    /// <summary>Finds an element and clicks it, within one turn of the renderer (use this one when the search involves filtering).</summary>
    /// <param name="cut">The rendered component whose dispatcher is borrowed.</param>
    /// <param name="find">The expression that finds the element to click (searches the current markup of this component).</param>
    public static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, Func<IElement> find)
        where TComponent : IComponent =>
        RetryStaleAsync(() => cut.InvokeAsync(() => find().ClickAsync()));

    /// <summary>A click with a click position (<see cref="MouseEventArgs.OffsetX"/> and so on). Used for a click target that decides the meaning from the position (the timeline).</summary>
    public static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, MouseEventArgs eventArgs)
        where TComponent : IComponent =>
        RetryStaleAsync(() => cut.InvokeAsync(() => cut.Find(selector).ClickAsync(eventArgs)));

    /// <summary>A click whose position is decided from the markup just before the click. Where the meaning of a position moves with re-rendering (the timeline while viewing the latest in LIVE), keeps deciding the position and clicking within one turn.</summary>
    /// <param name="eventArgs">The expression that creates the click position (it may read from the markup rendered in this turn).</param>
    public static Task ClickAsync<TComponent>(IRenderedComponent<TComponent> cut, string selector, Func<MouseEventArgs> eventArgs)
        where TComponent : IComponent =>
        RetryStaleAsync(() => cut.InvokeAsync(() => cut.Find(selector).ClickAsync(eventArgs())));

    // A click with an old id has not arrived (the handler has not run), so find the element again in the next turn of the dispatcher. The number of attempts is large enough compared with the re-render frequency.
    private const int StaleClickAttempts = 10;

    private static async Task RetryStaleAsync(Func<Task> click)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await click();
                return;
            }
            catch (UnknownEventHandlerIdException) when (attempt < StaleClickAttempts)
            {
            }
        }
    }
}
