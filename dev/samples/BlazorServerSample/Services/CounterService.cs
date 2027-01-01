namespace BlazorServerSample.Services;

internal class CounterService
{
    private int _count;

    public int Count => _count;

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
}
