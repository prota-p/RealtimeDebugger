using System;

namespace NetFrameworkApp
{
    /// <summary>
    /// A debuggee that checks that the execution, recorded values, expressions, and waits of instrumented statements arrive on .NET Framework 4.8.
    /// Driven by stdin commands (trace, exit).
    /// </summary>
    internal static class Program
    {
        private static void Main()
        {
            Console.WriteLine("Hello");

            while (true)
            {
                var command = Console.ReadLine();
                if (command == null || string.Equals(command, "exit", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (string.Equals(command, "trace", StringComparison.OrdinalIgnoreCase))
                {
                    Trace();
                }
            }
        }

        private static void Trace()
        {
            var payload = new Payload("net48", 7);
            var total = Add(payload.Count, 1);
            Console.WriteLine("TraceCommandExecuted:" + total);
        }

        private static int Add(int a, int b)
        {
            var sum = a + b;
            return sum;
        }
    }

    /// <summary>A value that is recorded as an object variable and whose children are followed by expressions.</summary>
    internal sealed class Payload
    {
        public Payload(string name, int count)
        {
            Name = name;
            Count = count;
        }

        public string Name { get; }

        public int Count { get; }

        public override string ToString() => "Payload(" + Name + ")";
    }
}
