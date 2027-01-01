using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

/// <summary>
/// Assignment, compound assignment, and <c>++</c> <c>--</c> in expressions: writes to fields, properties, and what an index points at the same way as when written in C#, and returns the same value.
/// Local variables and parameters (copies from the time of the hit), members of a value of a value type, and places that cannot be written are rejected with a reason.
/// </summary>
public sealed class TraceValueExpressionAssignmentTests
{
    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionAssignmentTests";

    private static readonly TraceValueExpressionCompiler Compiler = new(new ClrTypeNameResolver());

    private static (string Name, Type Type, object? Value) V<T>(string name, T value) => (name, typeof(T), value);

    private static TraceValueExpressionCompilationResult Compile(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        Compiler.Compile(3, expression, variables.Select(v => ExpressionScopeVariable.Resolved(v.Name, v.Type)).ToArray());

    private static object? Eval(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.True(result.IsAccepted, $"{expression} → {result.Status}: {result.ErrorSummary}");
        var evaluation = result.Compiled!.Evaluate(variables.Select(v => v.Value).ToArray());
        Assert.True(evaluation.Status == TraceValueEvaluationStatus.Ok, $"{expression} → {evaluation.Status}: {evaluation.Detail}");
        return evaluation.Value;
    }

    private static string Rejected(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.False(result.IsAccepted, $"{expression} should be rejected");
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        return result.ErrorSummary;
    }

    // ==== Assignment ====

    [Fact]
    public void Assign_ShouldWriteFieldsAndProperties_AndReturnTheAssignedValue()
    {
        var player = new Player();

        Assert.Equal(100, Eval("p.Hp = 100", V("p", player)));
        Assert.Equal(100, player.Hp);
        Assert.Equal("neo", Eval("p.Name = \"neo\"", V("p", player)));
        Assert.Equal("neo", player.Name);
        // The right side is implicitly converted to the type of the left (int → double, null → reference type). The value of the expression has the type of the left.
        Assert.Equal(3.0, Eval("p.Speed = 3", V("p", player)));
        Assert.Equal(3.0, player.Speed);
        Assert.Null(Eval("p.Name = null", V("p", player)));
        Assert.Null(player.Name);
    }

    [Fact]
    public void Assign_ShouldWriteNonPublicMembers_LikeReadingThem()
    {
        var player = new Player();

        Assert.Equal(7, Eval("p._secret = 7", V("p", player)));
        Assert.Equal(7, player.Secret);
        // Properties with a non-public setter and init-only properties can also be written (the setter exists).
        Assert.Equal(5, Eval("p.Level = 5", V("p", player)));
        Assert.Equal(5, player.Level);
        Assert.Equal("x", Eval("p.Tag = \"x\"", V("p", player)));
        Assert.Equal("x", player.Tag);
    }

    [Fact]
    public void Assign_ShouldWriteElements_OfArraysIndexersAndDictionaries()
    {
        var bag = new Bag();

        Assert.Equal(9, Eval("b.Numbers[1] = 9", V("b", bag)));
        Assert.Equal([1, 9, 3], bag.Numbers);
        Assert.Equal(8, Eval("b.List[2] = 8", V("b", bag)));
        Assert.Equal([10, 20, 8], bag.List);
        Assert.Equal(2, Eval("b.ByName[\"k\"] = 2", V("b", bag)));
        Assert.Equal(2, bag.ByName["k"]);
        Assert.Equal(4, Eval("b.Grid[1, 0] = 4", V("b", bag)));
        Assert.Equal(4, bag.Grid[1, 0]);
        // An array element is a location, so an element of a value type can be written as a whole.
        Eval($"b.Points[0] = new {Here}.Point(5, 6)", V("b", bag));
        Assert.Equal(new Point(5, 6), bag.Points[0]);
    }

    [Fact]
    public void Assign_ShouldWriteStaticMembers()
    {
        World.Speed = 1;
        World.Label = "a";

        Assert.Equal(2, Eval($"{Here}.World.Speed = 2"));
        Assert.Equal(2, World.Speed);
        Assert.Equal("b", Eval($"{Here}.World.Label = \"b\""));
        Assert.Equal("b", World.Label);
    }

    [Fact]
    public void Assign_ShouldBeRightAssociative_AndWorkInsideLambdas()
    {
        var a = new Player();
        var b = new Player();

        Assert.Equal(4, Eval("a.Hp = b.Hp = 4", V("a", a), V("b", b)));
        Assert.Equal((4, 4), (a.Hp, b.Hp));

        var players = new List<Player> { new(), new() };
        Assert.Equal(2, Eval("ps.Count(p => (p.Hp = 50) == 50)", V("ps", players)));
        Assert.All(players, player => Assert.Equal(50, player.Hp));
    }

    // ==== Compound assignment, ++, -- ====

    [Fact]
    public void CompoundAssign_ShouldComputeLikeCSharp()
    {
        var player = new Player { Hp = 10, Speed = 1.5, Name = "a", Small = 250 };
        var expected = new Player { Hp = 10, Speed = 1.5, Name = "a", Small = 250 };

        Assert.Equal(expected.Hp += 5, Eval("p.Hp += 5", V("p", player)));
        Assert.Equal(expected.Hp -= 3, Eval("p.Hp -= 3", V("p", player)));
        Assert.Equal(expected.Hp *= 4, Eval("p.Hp *= 4", V("p", player)));
        Assert.Equal(expected.Hp /= 5, Eval("p.Hp /= 5", V("p", player)));
        Assert.Equal(expected.Hp %= 7, Eval("p.Hp %= 7", V("p", player)));
        Assert.Equal(expected.Speed *= 2, Eval("p.Speed *= 2", V("p", player)));
        Assert.Equal(expected.Name += "!", Eval("p.Name += \"!\"", V("p", player)));
        // byte is computed as int and then converted back to byte (the same as compound assignment in C#; overflow is truncated).
        Assert.Equal(expected.Small += 10, Eval("p.Small += 10", V("p", player)));
        Assert.Equal((expected.Hp, expected.Speed, expected.Name, expected.Small), (player.Hp, player.Speed, player.Name, player.Small));
    }

    [Fact]
    public void IncrementAndDecrement_ShouldReturnNewValueWhenPrefix_AndOldValueWhenPostfix()
    {
        var player = new Player { Hp = 10, Speed = 1.5, Small = 255 };

        Assert.Equal(11, Eval("++p.Hp", V("p", player)));
        Assert.Equal(11, Eval("p.Hp++", V("p", player)));
        Assert.Equal(12, player.Hp);
        Assert.Equal(11, Eval("--p.Hp", V("p", player)));
        Assert.Equal(11, Eval("p.Hp--", V("p", player)));
        Assert.Equal(10, player.Hp);
        Assert.Equal(2.5, Eval("++p.Speed", V("p", player)));
        // Adding to 255 of a byte wraps to 0 (the same as the default in C#).
        Assert.Equal((byte)0, Eval("++p.Small", V("p", player)));

        var bag = new Bag();
        Assert.Equal(20, Eval("b.List[1]++", V("b", bag)));
        Assert.Equal(21, bag.List[1]);
        Assert.Equal(22, Eval("++b.List[1] + 0", V("b", bag)));
    }

    [Fact]
    public void ReadThenWrite_ShouldEvaluateTheTargetOnce()
    {
        var counting = new Counting();

        // The instance on the left (a getter) and the index expression run only once.
        Eval("c.Next.Hp += 1", V("c", counting));
        Assert.Equal(1, counting.Calls);
        Eval("c.Next.Hp++", V("c", counting));
        Assert.Equal(2, counting.Calls);
        Eval("c.Numbers[c.NextIndex()] += 5", V("c", counting));
        Assert.Equal(1, counting.IndexCalls);
        Assert.Equal([5, 0], counting.Numbers);
    }

    [Fact]
    public void CoalesceAssign_ShouldAssignOnlyWhenNull()
    {
        var player = new Player { Name = null };

        Assert.Equal("first", Eval("p.Name ??= \"first\"", V("p", player)));
        Assert.Equal("first", Eval("p.Name ??= \"second\"", V("p", player)));
        Assert.Equal("first", player.Name);
        Assert.Equal(3, Eval("p.Bonus ??= 3", V("p", player)));
        Assert.Equal(3, Eval("p.Bonus ??= 9", V("p", player)));
        Assert.Contains("never null", Rejected("p.Hp ??= 1", V("p", player)));
    }

    // ==== What is rejected with a reason ====

    [Theory]
    [InlineData("i = 5", "'i' cannot be assigned: an expression sees a copy of local variables and parameters")]
    [InlineData("i += 1", "'i' cannot be assigned")]
    [InlineData("i++", "'i' cannot be assigned")]
    [InlineData("--i", "'i' cannot be assigned")]
    [InlineData("p = null", "'p' cannot be assigned")]
    [InlineData("ps.Select(x => x = null)", "'x' cannot be assigned")]
    public void LocalsAndParameters_ShouldBeRejected_BecauseTheExpressionSeesACopy(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("i", 1), V("p", new Player()), V("ps", new List<Player>())));
    }

    [Theory]
    [InlineData("pt.X = 1", "A member of a value of type 'Point' cannot be assigned: the expression would change a copy")]
    [InlineData("p.Position.X = 1", "A member of a value of type 'Point' cannot be assigned")]
    [InlineData("p.Origin.X++", "A member of a value of type 'Point' cannot be assigned")]
    [InlineData("b.Points[0].X = 1", "A member of a value of type 'Point' cannot be assigned")]
    public void MembersOfValueTypes_ShouldBeRejected_BecauseACopyWouldChange(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("pt", new Point(1, 2)), V("p", new Player()), V("b", new Bag())));
    }

    [Theory]
    [InlineData("p.Id = 2", "The readonly field 'Id' cannot be assigned")]
    [InlineData("p.Computed = 2", "The property 'Computed' has no setter")]
    [InlineData("p.Name.Length = 2", "The property 'Length' has no setter")]
    [InlineData("p.Name[0] = 'x'", "The indexer of 'String' has no setter")]
    [InlineData("int.MaxValue = 2", "A constant cannot be assigned")]
    [InlineData("p.Hp + 1 = 2", "The left-hand side of an assignment must be a field, a property or an element")]
    [InlineData("p.GetHp() = 2", "The left-hand side of an assignment must be")]
    [InlineData("p?.Hp = 2", "The left-hand side of an assignment must be")]
    [InlineData("5++", "A constant cannot be assigned")]
    [InlineData("p.Hp = \"text\"", "Cannot implicitly convert type 'String' to 'Int32'")]
    [InlineData("p.Hp = 1.5", "Cannot implicitly convert type 'Double' to 'Int32'")]
    [InlineData("p.Hp += 1.5", "Cannot implicitly convert type 'Double' to 'Int32'")]
    [InlineData("p.Name++", "Operator '++' cannot be applied to an operand of type 'String'")]
    [InlineData("p.Hp = ", "Unexpected end of expression")]
    public void OtherTargets_ShouldBeRejected_WithTheReason(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("p", new Player())));
    }

    [Fact]
    public void LeftSide_ShouldBeCheckedBeforeTheRightSide()
    {
        // The first error in reading order: if the left is a place that cannot be written, it is said before an error on the right.
        Assert.Contains("'i' cannot be assigned", Rejected("i = nothing.Here", V("i", 1)));
    }

    [Fact]
    public void AssignmentChain_ShouldWork_UpToTheLengthLimitOfAnExpression()
    {
        // A right-associative chain recurses to the right, but the length limit of an expression (1,000 characters) determines the depth, so the stack is not exhausted.
        var player = new Player();
        var chain = string.Concat(Enumerable.Repeat("p.Hp=", (TraceValueExpressionCompiler.MaxExpressionLength - 1) / 5)) + "7";

        Assert.Equal(7, Eval(chain, V("p", player)));
        Assert.Equal(7, player.Hp);
    }

    public sealed class Player
    {
        public readonly int Id = 1;
#pragma warning disable IDE0044, CS0649 // A non-public field to be written from expressions
        private int _secret;
#pragma warning restore IDE0044, CS0649

        public int Hp { get; set; }

        public double Speed { get; set; }

        public byte Small { get; set; }

        public string? Name { get; set; } = "name";

        public int? Bonus { get; set; }

        public int Level { get; private set; }

        public string Tag { get; init; } = string.Empty;

        public int Computed => Hp * 2;

        public Point Position { get; set; }

        public Point Origin;

        public int Secret => _secret;

        public int GetHp() => Hp;
    }

    public struct Point(int x, int y)
    {
        public int X = x;

        public int Y = y;
    }

    public sealed class Bag
    {
        public int[] Numbers { get; } = [1, 2, 3];

        public List<int> List { get; } = [10, 20, 30];

        public Dictionary<string, int> ByName { get; } = [];

        public int[,] Grid { get; } = new int[2, 2];

        public Point[] Points { get; } = [new Point(1, 2)];
    }

    public sealed class Counting
    {
        private readonly Player _player = new();

        public int Calls { get; private set; }

        public int IndexCalls { get; private set; }

        public int[] Numbers { get; } = new int[2];

        public Player Next
        {
            get
            {
                Calls++;
                return _player;
            }
        }

        public int NextIndex() => IndexCalls++;
    }

    public static class World
    {
        public static int Speed;

        public static string Label { get; set; } = string.Empty;
    }
}
