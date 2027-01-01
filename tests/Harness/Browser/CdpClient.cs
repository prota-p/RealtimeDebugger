using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// A thin client that connects over CDP to a running browser (the tab that has the debugger UI open).
/// </summary>
/// <remarks>
/// Uses only a few methods (Runtime.evaluate / Input.dispatchMouseEvent / Page.captureScreenshot /
/// Emulation.setDeviceMetricsOverride / clearDeviceMetricsOverride; Target.createTarget / closeTarget on the browser-wide endpoint;
/// enabling a domain and receiving events for measurement), and needs nothing but the BCL.
/// </remarks>
public sealed class CdpClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ClientWebSocket _socket;
    private int _lastRequestId;

    private CdpClient(ClientWebSocket socket) => _socket = socket;

    /// <summary>Connects to the first page (tab).</summary>
    public static Task<CdpClient> ConnectAsync(int port, CancellationToken cancellationToken = default) =>
        ConnectAsync(port, urlContains: null, cancellationToken);

    /// <param name="urlContains">Selects the connection target by a string contained in the URL of the page (tab). When null, the first page.</param>
    public static async Task<CdpClient> ConnectAsync(int port, string? urlContains, CancellationToken cancellationToken = default)
    {
        var webSocketUrl = await FindPageWebSocketUrlAsync(port, urlContains, cancellationToken).ConfigureAwait(false);

        return await ConnectToTargetAsync(webSocketUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connects to a specified page (tab). Used when measuring with multiple tabs open (<see cref="ListPageTargetsAsync"/>).</summary>
    public static async Task<CdpClient> ConnectToTargetAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(webSocketDebuggerUrl), cancellationToken).ConfigureAwait(false);

        return new CdpClient(socket);
    }

    /// <summary>Connects to the browser-wide endpoint (the connection target of <c>/json/version</c>). Used to open and close tabs (<see cref="CreateTargetAsync"/>).</summary>
    public static async Task<CdpClient> ConnectToBrowserAsync(int port, CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var versionJson = await http.GetStringAsync($"http://127.0.0.1:{port}/json/version", cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(versionJson);
        var webSocketUrl = document.RootElement.GetProperty("webSocketDebuggerUrl").GetString()
            ?? throw new InvalidOperationException($"No browser webSocketDebuggerUrl on port {port}.");

        return await ConnectToTargetAsync(webSocketUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connects to a page (tab) specified by id (the id returned by <see cref="CreateTargetAsync"/>).</summary>
    public static Task<CdpClient> ConnectToPageAsync(int port, string targetId, CancellationToken cancellationToken = default) =>
        ConnectToTargetAsync($"ws://127.0.0.1:{port}/devtools/page/{targetId}", cancellationToken);

    /// <summary>
    /// Opens the URL in a new tab and returns its id (call on the browser-wide endpoint). Unlike <c>/json/new?&lt;URL&gt;</c>, the URL is not cut at <c>&amp;</c>.
    /// </summary>
    public async Task<string> CreateTargetAsync(string url, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("Target.createTarget", new { url }, cancellationToken).ConfigureAwait(false);

        return ResultOf(response, "Target.createTarget").GetProperty("targetId").GetString()
            ?? throw new InvalidOperationException("Target.createTarget returned no targetId.");
    }

    /// <summary>Places a script that runs at the start of documents loaded from now on (before the scripts of the page).</summary>
    public async Task AddScriptOnNewDocumentAsync(string source, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("Page.addScriptToEvaluateOnNewDocument", new { source }, cancellationToken).ConfigureAwait(false);
        _ = ResultOf(response, "Page.addScriptToEvaluateOnNewDocument");
    }

    /// <summary>Navigates this tab to the URL (does not wait for the end of loading; the caller waits for an element with <see cref="WaitForAsync"/>).</summary>
    public async Task NavigateAsync(string url, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("Page.navigate", new { url }, cancellationToken).ConfigureAwait(false);
        _ = ResultOf(response, "Page.navigate");
    }

    /// <summary>Closes a tab (call on the browser-wide endpoint).</summary>
    public async Task CloseTargetAsync(string targetId, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("Target.closeTarget", new { targetId }, cancellationToken).ConfigureAwait(false);
        ResultOf(response, "Target.closeTarget");
    }

    /// <summary>
    /// Closes the browser (call on the browser-wide endpoint). It writes the settings of the profile (<c>Local State</c>) before exiting, so unlike killing the process, the settings remain.
    /// The socket is cut partway through closing, so this only sends, without waiting for the response.
    /// </summary>
    public async Task CloseBrowserAsync(CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _lastRequestId);
        var request = JsonSerializer.SerializeToUtf8Bytes(new { id, method = "Browser.close", @params = new { } }, SerializerOptions);
        await _socket.SendAsync(request, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the viewport of the tab to the given size (changes the layout width without touching the window size). <see cref="CaptureScreenshotAsync"/> removes the setting after capturing.
    /// </summary>
    public async Task SetViewportAsync(int width, int height, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync(
            "Emulation.setDeviceMetricsOverride",
            new { width, height, deviceScaleFactor = 1, mobile = false },
            cancellationToken).ConfigureAwait(false);
        ResultOf(response, "Emulation.setDeviceMetricsOverride");
    }

    public static async Task<IReadOnlyList<(string Url, string WebSocketDebuggerUrl)>> ListPageTargetsAsync(
        int port,
        CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var listJson = await http.GetStringAsync($"http://127.0.0.1:{port}/json/list", cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(listJson);

        return
        [
            .. document.RootElement.EnumerateArray()
                .Where(target => target.TryGetProperty("type", out var type) && type.GetString() == "page")
                .Select(target => (
                    target.GetProperty("url").GetString() ?? string.Empty,
                    target.GetProperty("webSocketDebuggerUrl").GetString() ?? string.Empty)),
        ];
    }

    /// <summary>Enables a CDP domain (to receive its events; for example, <c>Network</c>).</summary>
    public Task EnableAsync(string domain, CancellationToken cancellationToken = default) =>
        CallAsync($"{domain}.enable", new { }, cancellationToken);

    /// <summary>Keeps receiving events for the given time and returns the params of those whose name matches. Make no other calls during this time.</summary>
    public async Task<IReadOnlyList<JsonElement>> CollectEventsAsync(string eventName, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        var events = new List<JsonElement>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(duration);

        try
        {
            while (true)
            {
                var message = await ReceiveAsync(window.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(message);
                if (document.RootElement.TryGetProperty("method", out var method) && method.GetString() == eventName)
                {
                    events.Add(document.RootElement.GetProperty("params").Clone());
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Collection ends when the time runs out. The receive was cut partway, so this socket cannot be used afterwards (the caller reconnects).
        }

        return events;
    }

    /// <summary>Evaluates a JS expression and returns the value as a string (null if none is returned).</summary>
    public async Task<string?> EvaluateAsync(string expression, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync(
            "Runtime.evaluate",
            new { expression, returnByValue = true },
            cancellationToken).ConfigureAwait(false);

        if (!response.TryGetProperty("result", out var outer) ||
            !outer.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("value", out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    /// <summary>
    /// Keeps evaluating the expression until it becomes the expected value (the observation of <see cref="TestWait"/> = evaluating the expression). The UI re-renders asynchronously, so always read by polling.
    /// </summary>
    public Task<string?> WaitForAsync(
        string expression,
        Func<string?, bool> predicate,
        CancellationToken cancellationToken = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0) =>
        TestWait.UntilAsync(
            () => EvaluateAsync(expression, cancellationToken),
            predicate,
            expression,
            cancellationToken,
            callerFilePath,
            callerLineNumber);

    /// <summary>
    /// Really clicks the center of the element specified by the selector (goes through the hit test of the coordinates). Also verifies that the click reached the element.
    /// </summary>
    /// <remarks>
    /// If a re-render swaps the element between press and release (such as list rows reused by position), the browser sends the click
    /// to the common parent, not the pressed element, and the handler does not run. If the pressed element left the document, no click is created.
    /// In both cases, measure and press again.
    /// If it is swapped between measuring and pressing, the click reaches the element the selector points to now (another element with the same content comes to the same position;
    /// right after a list is created, its rendered range shifts by one row and returns). Arrival is judged by the element the selector points to at click time, not the measured one.
    /// If it reached another element (the target moved or is covered), fail without pressing again (another operation has happened).
    /// If the parent has its own click handler, its operation happens once before the retry (cannot be told from here).
    /// If that operation is an on/off toggle, the result can be reversed.
    /// </remarks>
    public async Task ClickAsync(string selector, CancellationToken cancellationToken = default)
    {
        var startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            var (x, y) = await WatchClickAndMeasureCenterAsync(selector, cancellationToken).ConfigureAwait(false);

            await DispatchMouseAsync("mousePressed", x, y, buttons: 0, cancellationToken).ConfigureAwait(false);
            await DispatchMouseAsync("mouseReleased", x, y, buttons: 0, cancellationToken).ConfigureAwait(false);

            var landed = await WaitForAsync(ClickLandingExpression, value => !string.IsNullOrEmpty(value), cancellationToken).ConfigureAwait(false);
            // none = the browser did not create a click (such as a disabled element), gone = the page navigated as a result of the press. Neither is a case for pressing again.
            if (landed is "target" or "none" or "gone")
            {
                return;
            }

            if (landed is not ("ancestor" or "replaced") || Stopwatch.GetElapsedTime(startedAt) >= TestTimeouts.Condition)
            {
                throw new InvalidOperationException($"The click on {selector} did not reach the element. It landed on: {landed}");
            }
        }
    }

    /// <summary>Grabs the element specified by the selector and moves it (such as dragging a splitter).</summary>
    public async Task DragAsync(string selector, double dx, double dy, CancellationToken cancellationToken = default)
    {
        const int steps = 6;
        var (x, y) = await CenterOfAsync(selector, cancellationToken).ConfigureAwait(false);

        await DispatchMouseAsync("mousePressed", x, y, buttons: 0, cancellationToken).ConfigureAwait(false);

        for (var step = 1; step <= steps; step++)
        {
            await DispatchMouseAsync(
                "mouseMoved",
                x + (dx * step / steps),
                y + (dy * step / steps),
                buttons: 1,
                cancellationToken).ConfigureAwait(false);
        }

        await DispatchMouseAsync("mouseReleased", x + dx, y + dy, buttons: 0, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Types text into the focused input field (raises the same input events as a person typing). Select the input field first with <see cref="ClickAsync"/>.</summary>
    public Task TypeAsync(string text, CancellationToken cancellationToken = default) =>
        CallAsync("Input.insertText", new { text }, cancellationToken);

    /// <summary>Presses and releases Enter on the focused element (real key events).</summary>
    public async Task PressEnterAsync(CancellationToken cancellationToken = default)
    {
        const int enterKeyCode = 13;
        await CallAsync("Input.dispatchKeyEvent", new { type = "keyDown", key = "Enter", code = "Enter", windowsVirtualKeyCode = enterKeyCode, text = "\r" }, cancellationToken).ConfigureAwait(false);
        await CallAsync("Input.dispatchKeyEvent", new { type = "keyUp", key = "Enter", code = "Enter", windowsVirtualKeyCode = enterKeyCode }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Captures a PNG rendered at the given resolution, without touching the size of the real window.</summary>
    /// <param name="clip">The area to cut out (in viewport coordinates). When omitted, the whole viewport.</param>
    /// <param name="deviceScaleFactor">How many pixels to draw 1px of CSS with. The layout does not change; only the pixel count of the PNG is multiplied by this.</param>
    public async Task<byte[]> CaptureScreenshotAsync(
        int width = 1400,
        int height = 900,
        (double X, double Y, double Width, double Height)? clip = null,
        double deviceScaleFactor = 1,
        CancellationToken cancellationToken = default)
    {
        object parameters = clip is { } area
            ? new { format = "png", clip = new { x = area.X, y = area.Y, width = area.Width, height = area.Height, scale = 1 } }
            : new { format = "png" };

        await CallAsync(
            "Emulation.setDeviceMetricsOverride",
            new { width, height, deviceScaleFactor, mobile = false },
            cancellationToken).ConfigureAwait(false);

        try
        {
            var response = await CallAsync("Page.captureScreenshot", parameters, cancellationToken)
                .ConfigureAwait(false);

            var data = response.GetProperty("result").GetProperty("data").GetString() ?? string.Empty;

            return Convert.FromBase64String(data);
        }
        finally
        {
            await CallAsync("Emulation.clearDeviceMetricsOverride", new { }, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, statusDescription: null, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                // If the caller has closed the tab (browser) first, a socket with no pending receive stays Open while only its peer is gone.
                // There is just no peer left to close, so do not treat this as a cleanup failure.
            }
        }

        _socket.Dispose();
    }

    private async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _lastRequestId);
        var request = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters }, SerializerOptions);

        await _socket.SendAsync(request, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);

        // Responses do not necessarily come in the same order as the requests (event notifications come in between), so match them by id.
        while (true)
        {
            var message = await ReceiveAsync(cancellationToken).ConfigureAwait(false);
            var document = JsonDocument.Parse(message);

            if (document.RootElement.TryGetProperty("id", out var responseId) && responseId.GetInt32() == id)
            {
                return document.RootElement.Clone();
            }
        }
    }

    // CDP returns a failure in the error of the response (it does not become an exception). Turn the failure into an exception with the method name before the caller reads the result.
    private static JsonElement ResultOf(JsonElement response, string method) =>
        response.TryGetProperty("error", out var error)
            ? throw new InvalidOperationException($"{method} failed: {error}")
            : response.GetProperty("result");

    private async Task<string> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var message = new StringBuilder();

        while (true)
        {
            var received = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            message.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));

            if (received.EndOfMessage)
            {
                return message.ToString();
            }
        }
    }

    private async Task<(double X, double Y)> CenterOfAsync(string selector, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(selector);
        var expression =
            $$"""
            (() => {
                const element = document.querySelector({{json}});
                if (!element) { return null; }
                const rect = element.getBoundingClientRect();
                return JSON.stringify({ x: rect.x + rect.width / 2, y: rect.y + rect.height / 2 });
            })()
            """;

        // The JS null returned when the element is absent becomes an empty string when the value is converted to a string.
        var result = await EvaluateAsync(expression, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(result))
        {
            throw new InvalidOperationException($"Element not found: {selector}");
        }

        using var document = JsonDocument.Parse(result);

        return (document.RootElement.GetProperty("x").GetDouble(), document.RootElement.GetProperty("y").GetDouble());
    }

    /// <summary>
    /// Where the click landed. The target element or inside it = target, a parent of the target element = ancestor, no click was created = none,
    /// the page navigated and the watch disappeared with it = gone, otherwise = the element it reached. Empty before the release.
    /// </summary>
    private const string ClickLandingExpression = "window.rtdClickWatch ? (window.rtdClickLanding ?? '') : 'gone'";

    /// <summary>Measures the center of the element and, in the same evaluation, places a watch that remembers where the next click lands (no re-render comes in between measuring and placing).</summary>
    private async Task<(double X, double Y)> WatchClickAndMeasureCenterAsync(string selector, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(selector);
        var expression =
            $$"""
            (() => {
                const element = document.querySelector({{json}});
                if (!element) { return null; }
                window.rtdClickWatch?.abort();
                window.rtdClickWatch = new AbortController();
                window.rtdClickLanding = null;
                document.addEventListener('click', event => {
                    const target = event.target;
                    // If the elements of the rows were swapped after measuring, the selector now points to another element. Judge the landing by that one.
                    const current = document.querySelector({{json}}) ?? element;
                    window.rtdClickLanding = current.contains(target) || element.contains(target) ? 'target'
                        : target.contains(current) || target.contains(element) ? 'ancestor'
                        : target.tagName.toLowerCase() + (target.className ? '.' + String(target.className).trim().replace(/\s+/g, '.') : '');
                }, { capture: true, once: true, signal: window.rtdClickWatch.signal });
                let pressed = null;
                document.addEventListener('mousedown', event => { pressed = event.target; },
                    { capture: true, once: true, signal: window.rtdClickWatch.signal });
                // The click is created in the same task as mouseup. If it has not come by the task after mouseup, it was not created.
                // If the pressed element is detached from the document, a re-render between press and release removed the whole element (with no common parent, the browser creates no click).
                document.addEventListener('mouseup', () => setTimeout(() => { window.rtdClickLanding ??= pressed && !pressed.isConnected ? 'replaced' : 'none'; }, 0),
                    { capture: true, once: true, signal: window.rtdClickWatch.signal });
                const rect = element.getBoundingClientRect();
                return JSON.stringify({ x: rect.x + rect.width / 2, y: rect.y + rect.height / 2 });
            })()
            """;

        var result = await EvaluateAsync(expression, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(result))
        {
            throw new InvalidOperationException($"Element not found: {selector}");
        }

        using var document = JsonDocument.Parse(result);

        return (document.RootElement.GetProperty("x").GetDouble(), document.RootElement.GetProperty("y").GetDouble());
    }

    private Task DispatchMouseAsync(string type, double x, double y, int buttons, CancellationToken cancellationToken) =>
        CallAsync(
            "Input.dispatchMouseEvent",
            new { type, x, y, button = "left", buttons, clickCount = 1 },
            cancellationToken);

    private static async Task<string> FindPageWebSocketUrlAsync(int port, string? urlContains, CancellationToken cancellationToken)
    {
        foreach (var (url, webSocketDebuggerUrl) in await ListPageTargetsAsync(port, cancellationToken).ConfigureAwait(false))
        {
            if (urlContains is null || url.Contains(urlContains, StringComparison.Ordinal))
            {
                return webSocketDebuggerUrl.Length > 0
                    ? webSocketDebuggerUrl
                    : throw new InvalidOperationException("Page target has no webSocketDebuggerUrl.");
            }
        }

        throw new InvalidOperationException(
            urlContains is null
                ? $"No CDP page target on port {port}. Is the debugger UI running with --remote-debugging-port?"
                : $"No CDP page target on port {port} whose URL contains '{urlContains}'.");
    }
}
