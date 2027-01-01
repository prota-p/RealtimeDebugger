using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Architecture.Analyzers.Protocol;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of the confinement of naming protobuf (RTD1301) (Analyzer self-tests).</summary>
public class ProtocolAnalyzerSelfTests
{
    private const string SourcePath = "/repo/src/Observation/Sample.cs";

    /// <summary>Shape of the protobuf types, and a message that has them (in place of the types Protocol generates). Placed in a separate file, whose diagnostics are not counted.</summary>
    private const string StubPath = "/repo/stub/Protobuf.cs";

    private const string ProtobufStub = """
        namespace Google.Protobuf
        {
            public sealed class ByteString { public int Length => 0; }
            namespace Collections { public sealed class RepeatedField<T> { public void Add(T item) { } } }
        }

        namespace Sample.Messages
        {
            public sealed class SampleMessage
            {
                public Google.Protobuf.Collections.RepeatedField<int> Items { get; } = new();
                public Google.Protobuf.ByteString Payload { get; } = new();
            }
        }
        """;

    private static readonly ProtobufConfinementAnalyzer Analyzer = new();

    /// <summary>Touching through a member of a message is not naming (it is used without writing the type name).</summary>
    [Fact]
    public async Task ProtobufConfinement_ShouldAllow_MemberAccessThroughMessages()
    {
        const string Source = """
            internal static class SampleConverter
            {
                public static int Fill(Sample.Messages.SampleMessage message)
                {
                    message.Items.Add(1);
                    return message.Payload.Length;
                }
            }
            """;

        Assert.Empty(await RunOutsideStubAsync(Source, ModuleAssemblyName));
    }

    [Fact]
    public async Task ProtobufConfinement_ShouldDetect_NamingTypesAndNamespaces()
    {
        const string Source = """
            using Google.Protobuf;

            internal static class SampleConverter
            {
                public static ByteString Copy(Google.Protobuf.ByteString value) => value;
            }
            """;

        var reasons = (await RunOutsideStubAsync(Source, ModuleAssemblyName)).Select(Reason).ToList();

        Assert.Contains("Named type or namespace: Google.Protobuf", reasons);
        Assert.Contains("Named type or namespace: ByteString", reasons);
    }

    /// <summary>Protocol is the only module that handles protobuf, so it is out of scope.</summary>
    [Fact]
    public async Task ProtobufConfinement_ShouldIgnore_Protocol()
    {
        const string Source = """
            internal static class SampleCodec
            {
                public static Google.Protobuf.ByteString Encode() => new();
            }
            """;

        Assert.Empty(await RunOutsideStubAsync(Source, typeof(IProtocolMessage).Assembly.GetName().Name!));
    }

    private static async Task<IReadOnlyList<Diagnostic>> RunOutsideStubAsync(string source, string assemblyName) =>
        [.. (await RunAsync(Analyzer, [(source, SourcePath), (ProtobufStub, StubPath)], assemblyName))
            .Where(diagnostic => diagnostic.Location.SourceTree?.FilePath != StubPath)];
}
