using ConsoleSample.Util;

namespace ConsoleSample;

internal class Program
{
    static async Task Main()
    {
        var calc = new Calculator();
        var iteration = 0;
        for (; ; )
        {
            var status = new LoopStatus(iteration++, "Hello");
            Console.WriteLine(status.Message);
            SampleLibrary.Class1.Add(1, 2);
            await Task.Delay(500);
            SampleLibrary.Class1.Subtract(5, 3);
            await Task.Delay(500);
            SampleLibrary.Class1.Multiply(4, 2);
            await Task.Delay(500);
            calc.Add(10, 20);
            await Task.Delay(500);
            calc.Subtract(15, 5);
            await Task.Delay(500);
            calc.Multiply(3, 7);
            await Task.Delay(500);
            status.ToString();
        }
    }
}
