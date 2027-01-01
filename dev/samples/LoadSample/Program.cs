namespace LoadSample;

/// <summary>
/// A debuggee that keeps running statements at a steady, high rate, for checking how the debugger behaves over a long time
/// (<c>dotnet dev.cs soak</c>). Like a game loop: every frame, each actor moves, turns at the walls and fires now and then.
/// </summary>
internal static class Program
{
    // 60 frames a second, as a game does. With every statement of Actor.cs traced, this gives several hundred hits a second.
    private const int FramesPerSecond = 60;

    private const int ActorCount = 3;

    private static async Task Main()
    {
        var field = new Field(Width: 40, Height: 24);
        var actors = new Actor[ActorCount];
        for (var i = 0; i < actors.Length; i++)
        {
            actors[i] = new Actor(i, field);
        }

        Console.WriteLine($"LoadSample: {ActorCount} actors at {FramesPerSecond} frames a second (Ctrl+C stops)");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / FramesPerSecond));
        var frame = 0L;
        while (await timer.WaitForNextTickAsync())
        {
            frame++;
            foreach (var actor in actors)
            {
                actor.Update(frame);
            }
        }
    }
}
