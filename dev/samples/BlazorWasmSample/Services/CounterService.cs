namespace BlazorWasmSample.Services;

/// <summary>The logic to instrument. .razor files are not instrumented, so put the processing to observe on the .cs side.</summary>
internal class CounterService
{
    private int _count;
    private int _tick;

    public int Count => _count;

    public int Tick => _tick;

    public int Increment(int amount)
    {
        _count = SampleLibrary.Class1.Add(_count, amount);
        return _count;
    }

    public int Reset()
    {
        _count = SampleLibrary.Class1.Multiply(_count, 0);
        return _count;
    }

    /// <summary>One round of the automatic loop. Includes a loop and a branch so that the heatmap shows different intensities.</summary>
    public int Step()
    {
        _tick++;

        var accumulated = 0;
        for (var i = 0; i < 3; i++)
        {
            accumulated = SampleLibrary.Class1.Add(accumulated, i);
        }

        if (_tick % 5 == 0)
        {
            _count = SampleLibrary.Class1.Add(_count, accumulated);
        }
        else
        {
            _count = SampleLibrary.Class1.Add(_count, 1);
        }

        return _count;
    }
}
