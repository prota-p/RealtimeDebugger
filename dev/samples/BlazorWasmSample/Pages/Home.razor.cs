using BlazorWasmSample.Services;
using Microsoft.AspNetCore.Components;

namespace BlazorWasmSample.Pages;

public partial class Home : IDisposable
{
    private static readonly TimeSpan LoopInterval = TimeSpan.FromMilliseconds(200);

    [Inject]
    private CounterService? Counter { get; set; }

    private string _lastAction = "(none yet)";
    private bool _looping;
    private PeriodicTimer? _loopTimer;

    private void OnIncrementClicked()
    {
        var count = Counter!.Increment(1);
        _lastAction = $"+1 -> {count}";
    }

    private async Task OnAddTenClicked()
    {
        await Task.Delay(300);
        var count = Counter!.Increment(10);
        _lastAction = $"+10 -> {count}";
    }

    private void OnResetClicked()
    {
        var count = Counter!.Reset();
        _lastAction = $"Reset -> {count}";
    }

    private async Task OnToggleLoopClicked()
    {
        if (_looping)
        {
            StopLoop();
            return;
        }

        _looping = true;
        _loopTimer = new PeriodicTimer(LoopInterval);

        // The browser is single-threaded, so always yield with await when waiting (a synchronous wait freezes the whole screen)
        while (await _loopTimer.WaitForNextTickAsync())
        {
            var count = Counter!.Step();
            _lastAction = $"loop -> {count}";
            StateHasChanged();
        }
    }

    private void StopLoop()
    {
        _looping = false;
        _loopTimer?.Dispose();
        _loopTimer = null;
    }

    public void Dispose() => StopLoop();
}
