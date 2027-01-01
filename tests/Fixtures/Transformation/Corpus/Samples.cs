// The corpus of the IL engine (the corpus of the prototype, plus syntax found in real projects).
// Lists, one per method, the syntax that makes it hard to decide whether a variable is in scope and assigned, and which points become statements and which do not.
// The prefix of the method name is the category (Plain / Async / Iterator / Closure / LocalFn / Lowering / Control / Expr / Generic / Excluded).
// The contents have no meaning. Only the statement spans and the set of variables whose values can be read matter. Moving lines changes the line numbers in the expected-value files (Expected/).
using System.Runtime.CompilerServices;

namespace Corpus;

public sealed class Samples
{
    private int _field;
    private readonly List<int> _items = [1, 2, 3];

    // ---- Plain: baseline ----------------------------------------------------

    public int Plain_Locals(int a, string b)
    {
        var x = a + b.Length;
        var y = x * 2;
        _field = y;
        return y;
    }

    public static int Plain_Static(int a)
    {
        int declaredLater;
        var first = a + 1;
        declaredLater = first * 2;
        return declaredLater;
    }

    public void Plain_NestedBlocks(int n)
    {
        var outer = n;
        {
            var inner = outer + 1;
            _field = inner;
        }
        if (n > 0)
        {
            var inIf = outer * 3;
            _field += inIf;
        }
        var afterBlocks = outer;
        _field = afterBlocks;
    }

    public int Plain_OutAndRef(out int result, ref int counter, in int readOnly)
    {
        counter++;
        var before = counter + readOnly;
        result = before;
        return result;
    }

    public void Plain_OutVarAndDeconstruct(string text)
    {
        if (int.TryParse(text, out var parsed))
        {
            _field = parsed;
        }
        var (first, second) = (parsed, parsed + 1);
        _field = first + second;
    }

    public void Plain_PatternVariable(object value)
    {
        if (value is string { Length: > 0 } s)
        {
            _field = s.Length;
        }
        var afterPattern = _field;
        _field = afterPattern;
    }

    // ---- Async: hoisting of locals across an await ----------------------------------------

    public async Task<int> Async_Basic(int seed)
    {
        var before = seed + 1;
        await Task.Delay(1);
        var after = before * 2;
        _field = after;
        return after;
    }

    public async Task Async_LoopWithAwait(List<int> items)
    {
        var total = 0;
        foreach (var item in items)
        {
            total += item;
            await Task.Delay(1);
        }
        _field = total;
    }

    public static async Task<string> Async_Static(string prefix)
    {
        var built = prefix + "!";
        await Task.Yield();
        return built;
    }

    public async Task Async_TryCatch(int seed)
    {
        var attempts = 0;
        try
        {
            attempts++;
            await Task.Delay(1);
            _field = attempts + seed;
        }
        catch (InvalidOperationException ex)
        {
            var message = ex.Message;
            _field = message.Length;
        }
        finally
        {
            attempts = 0;
        }
    }

    // ---- Iterator: hoisting of locals across a yield -----------------------------------

    public IEnumerable<int> Iterator_Basic(int count)
    {
        var sum = 0;
        for (var i = 0; i < count; i++)
        {
            sum += i;
            yield return sum;
        }
    }

    public async IAsyncEnumerable<int> Iterator_Async(int count, [EnumeratorCancellation] CancellationToken token = default)
    {
        var produced = 0;
        while (produced < count)
        {
            await Task.Delay(1, token);
            produced++;
            yield return produced;
        }
    }

    // ---- Closure: locals captured by a lambda -----------------------------------------

    public Func<int> Closure_Capture(int start)
    {
        var captured = start * 10;
        var notCaptured = start + 1;
        Func<int> f = () => captured + start;
        _field = notCaptured;
        return f;
    }

    public Func<int> Closure_CapturesThis(int start)
    {
        var local = start;
        Func<int> f = () => _field + local;
        return f;
    }

    public static Func<int, int> Closure_StaticNoCapture()
    {
        Func<int, int> f = x =>
        {
            var doubled = x * 2;
            return doubled + 1;
        };
        return f;
    }

    public int Closure_LambdaBodyStatements(int start)
    {
        var offset = 5;
        Func<int, int> f = x =>
        {
            var inner = x + offset;
            var twice = inner * 2;
            return twice;
        };
        return f(start);
    }

    public async Task<int> Closure_AsyncPlusLambda(int seed)
    {
        var captured = seed + 5;
        await Task.Delay(1);
        Func<int> f = () => captured * 2;
        var result = f();
        return result;
    }

    public int Closure_NestedLambda(int a)
    {
        var outerCaptured = a + 1;
        Func<int, Func<int>> outer = x =>
        {
            var middle = x + outerCaptured;
            Func<int> inner = () => middle + outerCaptured;
            return inner;
        };
        return outer(a)();
    }

    // ---- LocalFn: local functions ---------------------------------------------------------

    public int LocalFn_Capturing(int a)
    {
        var captured = a * 2;
        int Add(int x)
        {
            var sum = x + captured;
            return sum;
        }
        return Add(1);
    }

    public int LocalFn_Static(int a)
    {
        var doubled = a * 2;
        static int Square(int x)
        {
            var product = x * x;
            return product;
        }
        return Square(doubled);
    }

    // ---- Lowering: statements expanded in place (hoisting should not happen) ------------------------------

    public int Lowering_Foreach(IEnumerable<int> items)
    {
        var total = 0;
        foreach (var item in items)
        {
            total += item;
        }
        return total;
    }

    public void Lowering_UsingStatement()
    {
        using (var stream = new MemoryStream())
        {
            var length = stream.Length;
            _field = (int)length;
        }
    }

    public void Lowering_UsingDeclaration()
    {
        using var stream = new MemoryStream();
        var length = stream.Length;
        _field = (int)length;
    }

    public void Lowering_Lock()
    {
        lock (_items)
        {
            var count = _items.Count;
            _field = count;
        }
    }

    // ---- Control: control syntax (without braces, switch, for(;;)) ---------------------------------

    public int Control_BracelessIfElse(int a)
    {
        var result = 0;
        if (a > 0)
            result = a;
        else
            result = -a;
        return result;
    }

    public string Control_SwitchStatement(int kind)
    {
        var label = "";
        switch (kind)
        {
            case 0:
                var zero = "zero";
                label = zero;
                break;
            case 1:
                label = "one";
                break;
            default:
                label = "many";
                break;
        }
        return label;
    }

    public string Control_SwitchExpression(int kind)
    {
        var text = kind switch
        {
            0 => "zero",
            1 => "one",
            _ => "many",
        };
        return text;
    }

    public int Control_InfiniteFor(int limit)
    {
        var i = 0;
        for (; ; )
        {
            i++;
            if (i >= limit) break;
        }
        return i;
    }

    public int Control_WhileDo(int limit)
    {
        var i = 0;
        while (i < limit) i++;
        do
        {
            var step = 1;
            i -= step;
        } while (i > 0);
        return i;
    }

    // ---- Expr: expression-bodied members -------------------------------------------------------------

    public int Expr_Method(int a) => a * 2 + _field;

    public int Expr_Property => _field + 1;

    public int this[int index] => _items[index];

    // ---- Generic: types that contain type parameters (the side where StaticTypeName is null) ------------------

    public T Generic_Method<T>(T value, int times)
    {
        var copy = value;
        var count = times;
        return copy;
    }

    // ---- Excluded: types that cannot be boxed into object?[] (ref structs, pointers) ----------------------

    public int Excluded_RefStructAndPointer(int[] data)
    {
        Span<int> span = data.AsSpan();
        var length = span.Length;
        unsafe
        {
            fixed (int* p = data)
            {
                var firstValue = *p;
                length += firstValue;
            }
        }
        return length;
    }
}

public struct SampleStruct
{
    private int _value;

    public void Struct_Instance(int add)
    {
        var next = _value + add;
        _value = next;
    }
}

// ---- Syntax found in real projects -------------------------------------------------------

// primary constructor: parameters used by members are captured in the field <name>P. A parameter used only in initializers (unused) does not become a field
public sealed class PrimaryCtor(int seed, string name, int unused)
{
    private readonly int _base = unused * 2;

    public int Use(int x)
    {
        var y = x + seed + _base;
        return y + name.Length;
    }

    public async Task<int> UseAsync(int x)
    {
        await Task.Yield();
        var z = x + seed;
        return z;
    }
}

public sealed class Lambdas
{
    private int _field;

    // async lambda: <>4__this of the state machine is the display class
    public Func<Task<int>> AsyncLambda_Capturing(int a)
    {
        var captured = a + 1;
        return async () =>
        {
            await Task.Yield();
            var inner = captured * 2;
            return inner;
        };
    }

    // async lambda that captures only this: becomes an instance method of the user's type, and <>4__this of the state machine is the user's type
    public Func<Task> AsyncLambda_ThisOnly()
    {
        return async () =>
        {
            await Task.Yield();
            _field = 1;
        };
    }

    // Generic display class and state machine
    public Func<T> Generic_Closure<T>(T value)
    {
        var copy = value;
        return () => copy;
    }

    public async Task<T> Generic_Async<T>(T value)
    {
        await Task.Yield();
        var kept = value;
        return kept;
    }
}

// Synthesized members (accessors of auto-properties, synthesized members of records) do not become statements. The user's methods of a record do
public record Person(string Name, int Age)
{
    public int Score { get; set; }

    public string Describe()
    {
        var text = $"{Name}:{Age}";
        return text;
    }
}

// Initializers are statements that belong to no method. A ctor chained with this() has no initializers, and the point of this() is the entry of the ctor
public sealed class Initializers
{
    private static readonly int s_seed = 40 + 2;
    private int _counter = s_seed;

    public Initializers()
    {
        _counter++;
    }

    public Initializers(int start) : this()
    {
        _counter += start;
    }

    public int Counter => _counter;
}

public class InitializerBase(int value)
{
    public int Value { get; } = value;
}

// 2 ctors: an initializer (including property initializers and the lambdas inside) is one shared statement, inserted into each ctor. The base call is a statement of each ctor
public sealed class SharedInitializers : InitializerBase
{
    private int _count = 1;
    private readonly Func<int, int> _twice = x => x * 2;

    public int Auto { get; set; } = 5;

    public SharedInitializers() : base(0)
    {
        _count++;
    }

    public SharedInitializers(int start) : base(start * 2)
    {
        _count += _twice(start);
    }

    public int Count => _count + Auto;
}

// No ctor written (the implicit default ctor): there is no point for the base call; the only points are the initializers
public sealed class ImplicitCtor
{
    private int _value = 3;

    public int Value => _value;
}

// For an implicit base call, the declaration of the ctor becomes the point
public sealed class DeclaredCtor
{
    private readonly List<int> _items = [];

    public DeclaredCtor(int first)
    {
        _items.Add(first);
    }

    public int Count => _items.Count;
}

// struct: there is no base call. With 2 ctors, the initializers are shared statements. The fields are below the ctors
public struct StructInitializers
{
    public StructInitializers()
    {
    }

    public StructInitializers(int seed)
    {
        _value = seed;
    }

    public readonly int Value => _value + _step;

    private int _step = 2;
    private int _value;
}

// A struct with 1 ctor and the fields above the ctor: in Release, the initializer and the first statement of the body cannot be told apart
public struct SingleCtorStruct
{
    private int _step = 2;
    private int _value;

    public SingleCtorStruct(int seed)
    {
        _value = seed;
    }

    public readonly int Value => _value + _step;
}

// Explicit static ctor: the initializers of static fields are outside the body
public static class StaticCtor
{
    private static int s_count = 1;

    static StaticCtor()
    {
        s_count++;
    }

    public static int Count => s_count;
}
