using BlazorServerSample.Services;
using Microsoft.AspNetCore.Components;

namespace BlazorServerSample.Components.Pages;

public partial class Home
{
    [Inject]
    private CounterService? Counter { get; set; }

    private string _lastAction = "(none yet)";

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
}
