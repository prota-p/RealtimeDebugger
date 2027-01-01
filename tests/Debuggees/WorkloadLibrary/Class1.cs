namespace WorkloadLibrary;

public class Class1
{
    public static int Add(int a, int b)
    {
        return a + b;
    }

    /// <summary>For the Execution Node E2E: an async that calls a synchronous method after a wait (resumed on another thread). Yield always goes out to the thread pool (Task.Delay continues on the same thread if it finished before the await).</summary>
    public static async Task<int> AddLaterAsync(int a, int b)
    {
        await Task.Yield();
        return Add(a, b);
    }

    /// <summary>For the loop iteration E2E: calls Add on each iteration of the outer loop and runs the inner loop.</summary>
    public static int SumGrid(int rows, int columns)
    {
        var sum = 0;
        for (var row = 0; row < rows; row++)
        {
            sum = Add(sum, row);
            for (var column = 0; column < columns; column++)
            {
                sum += column;
            }
        }

        return sum;
    }

    /// <summary>For the loop iteration E2E: a loop with a wait in its body (each iteration may resume on another thread).</summary>
    public static async Task<int> SumLaterAsync(int count)
    {
        var total = 0;
        for (var step = 0; step < count; step++)
        {
            await Task.Yield();
            total = Add(total, step);
        }

        return total;
    }

    /// <summary>For the loop iteration E2E: drives an iterator with foreach (the head statement advances the same iterator on every iteration).</summary>
    public static int SumEach(int count)
    {
        var picked = 0;
        foreach (var value in Numbers(count))
        {
            picked = Add(picked, value);
        }

        return picked;
    }

    private static IEnumerable<int> Numbers(int count)
    {
        for (var number = 0; number < count; number++)
        {
            yield return number;
        }
    }
}
