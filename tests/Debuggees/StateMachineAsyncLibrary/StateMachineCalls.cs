namespace StateMachineAsyncLibrary;

/// <summary>State machine async. Called from a runtime async caller, and calls a runtime async callback after a suspension.</summary>
public static class StateMachineCalls
{
    public static async Task<int> CallBackAsync(string tag, Func<string, Task<int>> callback)
    {
        await Task.Yield();
        var result = await callback(tag);
        return result + 1;
    }
}
