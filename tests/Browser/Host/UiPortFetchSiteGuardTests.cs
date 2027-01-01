using System.Net;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Browser.Support;
using static RealtimeDebugger.Tests.Browser.Support.UiPortGuardHost;

namespace RealtimeDebugger.Tests.Browser.Host;

/// <summary>
/// Tests that the UI endpoint refuses a load by another page, which the Origin check cannot tell apart (a GET by <c>&lt;script src&gt;</c> or <c>&lt;img&gt;</c> carries no Origin).
/// </summary>
/// <remarks>Needs no browser (makes and sends the <c>Sec-Fetch-*</c> headers a browser attaches). Requests are sent with the Access Token cookie.</remarks>
[Trait("Category", "Integration")]
[Collection(UiPortGuardHost.Collection)]
public sealed class UiPortFetchSiteGuardTests
{
    /// <summary>
    /// From another port of localhost the browser attaches the cookie, so only <c>Sec-Fetch-Site</c> tells such a load apart
    /// (the page, a static asset; also when the header is repeated, or the navigation is into a frame).
    /// </summary>
    [Theory]
    [Trait("Threat", "ui-get-no-origin")]
    [InlineData("/", "same-site", "no-cors", "script")]
    [InlineData("/_framework/blazor.web.js", "same-site", "no-cors", "script")]
    [InlineData("/", "cross-site", "no-cors", "image")]
    [InlineData("/", "same-site", "navigate", "iframe")]
    [InlineData("/", "same-origin, same-site", "no-cors", "script")]
    public async Task Get_ShouldBeRejected_WhenLoadedByAnotherPage(string path, string site, string mode, string destination)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Fetch(path, site, mode, destination), TestContext.Current.CancellationToken);

        AssertRejected(response, HttpStatusCode.Forbidden, "fetch-site");
    }

    /// <summary>
    /// Positive control: loads by the page itself, opening the page from the address bar, and opening it by a link on another page (a link in a chat) pass.
    /// A request without the headers (not a page of a current browser) passes as well.
    /// </summary>
    [Theory]
    [InlineData("/_framework/blazor.web.js", "same-origin", "no-cors", "script")]
    [InlineData("/", "none", "navigate", "document")]
    [InlineData("/", "cross-site", "navigate", "document")]
    [InlineData("/", "same-site", "navigate", "document")]
    [InlineData("/", null, null, null)]
    public async Task Get_ShouldReach_WhenLoadedByOwnPageOrOpenedAsAPage(string path, string? site, string? mode, string? destination)
    {
        await using var host = await StartAsync();

        var response = await host.Http.SendAsync(Fetch(path, site, mode, destination), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains(LocalOrigin.RejectedHeader));
    }

    // The Sec-Fetch-* headers a browser attaches to a GET (null leaves all of them out).
    private static HttpRequestMessage Fetch(string path, string? site, string? mode, string? destination)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (site != null)
        {
            request.Headers.Add("Sec-Fetch-Site", site.Split(", "));
            request.Headers.Add("Sec-Fetch-Mode", mode);
            request.Headers.Add("Sec-Fetch-Dest", destination);
        }

        return request;
    }
}
