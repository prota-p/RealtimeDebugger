using System.Reflection;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>The member reader: repeated reads switch to a reader made from an expression tree, but the values read are the same as with reflection.</summary>
public sealed class InspectableMemberReaderTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Theory]
    [InlineData(typeof(Sample), "Number")]
    [InlineData(typeof(Sample), "Text")]
    [InlineData(typeof(Sample), "Missing")]
    [InlineData(typeof(Sample), "_field")]
    [InlineData(typeof(Sample), "Hidden")]
    [InlineData(typeof(Sample), "Nested")]
    [InlineData(typeof(Point), "X")]
    [InlineData(typeof(Point), "_y")]
    public void ReadValue_ShouldReturnWhatReflectionReturns_BeforeAndAfterTheReaderIsCompiled(Type type, string name)
    {
        var target = type == typeof(Point) ? new Point(3, 4) : (object)new Sample();
        var member = MemberOf(type, name);
        var expected = member.Member is PropertyInfo property ? property.GetValue(target) : ((FieldInfo)member.Member).GetValue(target);

        var read = Enumerable.Range(0, InspectableMember.ReadsBeforeCompiling * 2).Select(_ => member.ReadValue(target)).ToArray();

        Assert.All(read, value => Assert.Equal(expected, value));
    }

    /// <summary>An actual object of a derived type can be read with the reader of a member declared in the base (the reader is made with a cast to the declaring type).</summary>
    [Fact]
    public void ReadValue_ShouldReadADerivedInstance_ThroughTheBaseMember()
    {
        var member = MemberOf(typeof(Sample), "Number");

        var read = Enumerable.Range(0, InspectableMember.ReadsBeforeCompiling * 2).Select(_ => member.ReadValue(new Derived())).ToArray();

        Assert.All(read, value => Assert.Equal(42, value));
    }

    private static InspectableMember MemberOf(Type type, string name)
    {
        MemberInfo info = (MemberInfo?)type.GetProperty(name, AnyInstance) ?? type.GetField(name, AnyInstance)!;
        var memberType = info is PropertyInfo property ? property.PropertyType : ((FieldInfo)info).FieldType;
        return new InspectableMember(name, info, memberType, isPublic: true);
    }

    private class Sample
    {
#pragma warning disable CS0414, IDE0051, IDE0052 // Read only by reflection and the reader
        private readonly int _field = 5;
#pragma warning restore CS0414, IDE0051, IDE0052

        public int Number => 42;

        public string Text => "hello";

        public string? Missing => null;

        public Point Nested => new(1, 2);

        private decimal Hidden => 9.5m;
    }

    private sealed class Derived : Sample;

    private readonly struct Point(int x, int y)
    {
        private readonly int _y = y;

        public int X { get; } = x;

        public override string ToString() => $"({X}, {_y})";
    }
}
