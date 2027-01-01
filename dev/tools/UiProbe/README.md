# UiProbe

A development tool that operates and reads the UI of a running debugger from outside. **The debugger UI is a Web page opened in a browser (Chromium), so CDP (Chrome DevTools Protocol) reaches every operation.**

So as not to make a back door for verification in the product code, the CDP port is opened **only by the browser's start options**.

```bash
# 1. Start the debugger and open the UI in a throwaway-profile Chrome with CDP on 9222 (--headless: no window, 1400x900)
dotnet dev.cs debugger --cdp

# 2. Touch it from outside
dotnet run --project dev/tools/UiProbe -- eval "document.querySelectorAll('[data-pane]').length"
dotnet run --project dev/tools/UiProbe -- click "[data-scope-kind=file]"
dotnet run --project dev/tools/UiProbe -- click-when "<JS condition>" "[data-line=\"17\"] [data-gutter=T]" 5 --before "<JS that opens the window>"
dotnet run --project dev/tools/UiProbe -- drag "[data-orientation=vertical]" 120 0
dotnet run --project dev/tools/UiProbe -- shot ui.png
dotnet run --project dev/tools/UiProbe -- shot list.png --clip "[data-pane=configuration]" --mark "[data-config-kind=set]" --mark "[data-config-kind=row]"
```

- **Read by looking at `data-*`** (do not read by color, `class` or displayed text. The reason is in [testing.md](../../../docs/ja/development/testing.md)「テストの方針 > アサートの面」)
- The default port is 9222. It can be changed with `--port`
- When there are several tabs, choose the one to operate with `--tab <string contained in the URL>` (e.g. open `http://localhost:5710/?tab=a` and `?tab=b`, and use `--tab tab=a`). When omitted, the first page. The URL of the focus (queries such as `run=`) keeps queries that are not in its vocabulary, so the `tab=` mark does not disappear
- The UI port requires the cookie of the Access Token. `dotnet dev.cs debugger --cdp` opens the first tab with `?token=`, so tabs opened later in the same Chrome (the same profile) can open with the cookie. In a Chrome you started yourself, add `?token=<token>` to the first URL (for how to read it, see [.rtd/SKILL.md](../../../.rtd/SKILL.md)「Access Token」. Do not print the value to the terminal or logs)
- **`click-when` makes a real click at the moment the JS condition becomes true** (it aims at a window of tens of ms. The condition is polled, and if it does not hold, exit code 2 after the number of seconds (default 10)). The JS of `--before` is run on the same connection just before the polling (an operation that opens the window, such as opening a file. Run from a separate start, the window would pass during the about 1 second UiProbe takes to start)
- **`click` presses the center of the element by coordinates**, so it does not reach an element covered by another pane (it says which element it reached and fails). When a redraw replaces the element between press and release and the click reaches the parent, it presses again (the same for `click-when`). The default window of headless Chrome is small (about 760x480), so start it with `--window-size=1400,900` (`dotnet dev.cs debugger --headless` does so)
  - Whether it reached is judged by the element the selector points to at the time of the click (even if the element of a list row was replaced between measuring and pressing, reaching an element with the same content is enough)
- **Do not use `/json/new` to open a URL that contains `&` in a new tab** (it is cut at the first `&`). Open it with only `?tab=x`, then move with `eval "location.assign('<URL>')"`
- **`shot` captures with the viewport virtualized to 1400x900 (default)** (separate from the size of the real window). When the viewport changes, the scroll position is clamped toward the end and does not come back, so to measure a scroll position, read it with `eval` before `shot`
- **`shot --clip <selector>` cuts out only one element (a pane and the like), and `--mark <selector>` overlays a red frame and a number on a point of attention** (1, 2, … in the order written. A selector takes the first matching element. Exit code 2 if no element matches). The number sits on the top left corner of the frame. When it hides the content of a small element, move it outside the frame with `--mark "<selector> >> top"` (`bottom` / `left` / `right`)
  - The frames are an overlay added only while capturing, and are removed afterwards. Use them for the figures of review material and guides, and point to them by number in the text
- **`shot --size <W>x<H>` changes the size of the viewport, and `--scale <n>` draws 1 CSS px with n pixels** (only the number of pixels of the PNG becomes n times, without changing the layout. Use it for figures and photos that show text large). **`--when <JS condition>` captures at the moment the condition becomes true** (it aims at something displayed for tens of ms, such as a row that lights up for only 1 tick. If it does not hold, exit code 2 after the seconds of `--timeout` (default 10). Prints the time of capture in Unix milliseconds)
- When you do not want a window (agents use this), use `dotnet dev.cs debugger --headless` (start it in the background and wait for the `ready:` line). Even headless, the DOM, dimensions and hit tests can be read the same as with a window

## Measuring UI performance (measure)

Sets up the same observation in all open tabs, measures for the given number of seconds (default 20), and prints a table. Apply the same procedure to different numbers of tabs, or before and after a change, and compare.

```bash
# Open the browser host in headless Chrome, add tabs and measure (tabs can be opened with /json/new of CDP).
# Open the first tab with the Access Token (it moves to a cookie, so later tabs can be opened without the value)
RTD_TOKEN=$(jq -r .token "$LOCALAPPDATA/RealtimeDebugger/debugger-5700.json")
"C:/Program Files/Google/Chrome/Application/chrome.exe" --headless=new --window-size=1400,900 --remote-debugging-port=9222 \
  --user-data-dir=<throwaway folder> --no-first-run --disable-sync --disable-extensions "http://localhost:5710/?token=$RTD_TOKEN" &
curl -s -X PUT "http://localhost:9222/json/new?http://localhost:5710/"
dotnet run --project dev/tools/UiProbe -- measure 20 --click "[data-scope-kind=file]" --process RealtimeDebugger
```

| Column | Contents |
|---|---|
| DOM batches/s, interval | The number and interval of DOM updates (callbacks of the MutationObserver) |
| tick lag | "The current time − the time of the tick (`data-focus-tick-at`)" when the tick in the status bar changed. The time of a tick is the debuggee's clock, so measure on the same PC |
| ws frames/s, KB/s, bytes/frame | The WebSocket frames received (SignalR of Blazor Server. The amount of render diffs) |
| process CPU | The CPU time during that period of the process given with `--process` (% of 1 core) |

- The tick lag appears only when the status bar has a run in focus, so make each tab select a file with `--click`
- Edge with a throwaway profile signs in automatically with the Windows account and starts syncing, so use Chrome for measurement

The CDP client (`CdpClient`) is in [tests/Harness](../../../tests/Harness/README.md), and the browser tests ([tests/Browser](../../../tests/Browser/README.md)) and this CLI use the same one.
