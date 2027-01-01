namespace RealtimeDebugger.UI.Eventing;

/// <summary>
/// Where work that must not hold the renderer of a Viewpoint runs (work whose cost grows with the amount of records).
/// </summary>
internal interface IBackgroundRunner
{
    Task<T> RunAsync<T>(Func<T> work);
}

/// <summary>Runs the work on the thread pool.</summary>
internal sealed class ThreadPoolBackgroundRunner : IBackgroundRunner
{
    public Task<T> RunAsync<T>(Func<T> work) => Task.Run(work);
}
