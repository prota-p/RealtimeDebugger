using System.Reflection;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>
/// The words of the vocabularies written to the files of `.rtd/`. Outside readers read them by the word, so this pins that a word does not change even when an enum is renamed.
/// When you add a value to an enum, add it to the table too (nothing may be written out without deciding its word).
/// </summary>
public sealed class ExternalVocabularyTests
{
    public static TheoryData<Enum, string> Words =>
    [
        (TraceLogLineType.Meta, "meta"), (TraceLogLineType.Rotated, "rotated"), (TraceLogLineType.Lost, "lost"),
        (TraceLogLineType.WaitStart, "waitStart"), (TraceLogLineType.WaitEnd, "waitEnd"), (TraceLogLineType.Held, "held"), (TraceLogLineType.CurrentSet, "currentSet"),
        (TraceLogLineType.Node, "node"), (TraceLogLineType.Tick, "tick"),
        (LostOrigin.Source, "source"), (LostOrigin.Debugger, "debugger"), (LostOrigin.Writer, "writer"),
        (LostReason.EventBuffer, "eventBuffer"), (LostReason.Internal, "internal"),
        (LostReason.ExecutionNodeLimit, "executionNodeLimit"),
        (LostReason.UnknownTraceEventKind, "unknownTraceEventKind"), (LostReason.OversizedExecutedBits, "oversizedExecutedBits"),
        (LostReason.ProcessingFailed, "processingFailed"), (LostReason.TickCallbackFailed, "tickCallbackFailed"),
        (LostReason.QueueOverflow, "queueOverflow"), (LostReason.WriterFailed, "writerFailed"), (LostReason.AppendFailed, "appendFailed"),
        (LostReason.Unspecified, "unknown"),
        (LostKind.TraceEvent, "traceEvent"), (LostKind.ExecutionActivity, "executionActivity"), (LostKind.ExecutionNode, "executionNode"), (LostKind.Unspecified, "unknown"),
        (VariableKind.Unspecified, "unspecified"), (VariableKind.Null, "null"), (VariableKind.Primitive, "primitive"), (VariableKind.String, "string"), (VariableKind.Object, "object"), (VariableKind.Void, "void"),
        (EvaluationStatus.Unspecified, "unspecified"), (EvaluationStatus.Ok, "ok"), (EvaluationStatus.IntermediateNull, "intermediateNull"),
        (EvaluationStatus.KeyNotFound, "keyNotFound"), (EvaluationStatus.IndexOutOfRange, "indexOutOfRange"), (EvaluationStatus.EvaluationThrew, "evaluationThrew"),
        (EvaluationStatus.StepLimitReached, "stepLimitReached"),
        (WaitEndReason.Unspecified, "unspecified"), (WaitEndReason.Elapsed, "elapsed"), (WaitEndReason.Resume, "resume"), (WaitEndReason.Shutdown, "shutdown"), (WaitEndReason.Disconnect, "disconnect"),
        (UnrecordedObservationReason.ProjectRejected, "projectRejected"), (UnrecordedObservationReason.ProjectNotRegistered, "projectNotRegistered"),
        (UnrecordedObservationReason.InvalidTick, "invalidTick"), (UnrecordedObservationReason.InvalidRecord, "invalidRecord"),
        (UnrecordedObservationReason.TickProcessingFailed, "tickProcessingFailed"), (UnrecordedObservationReason.TicksNotReceived, "ticksNotReceived"),
        (UnrecordedObservationReason.UnknownMessage, "unknownMessage"), (UnrecordedObservationReason.NotWrittenToSession, "notWrittenToSession"),
        (BuildSnapshotSource.Complete, "complete"), (BuildSnapshotSource.Partial, "partial"), (BuildSnapshotSource.Missing, "missing"),
        (BuildSnapshotSource.NotAvailable, "notAvailable"), (BuildSnapshotSource.Unknown, "unknown"),
        (BuildSnapshotMissingReason.NoSourceSnapshot, "noSourceSnapshot"), (BuildSnapshotMissingReason.Rejected, "rejected"),
        (BuildSnapshotMissingReason.ImportFailed, "importFailed"), (BuildSnapshotMissingReason.NoOutput, "noOutput"), (BuildSnapshotMissingReason.NotBundled, "notBundled"),
        (RecordingNotFrozenReason.TooLarge, "tooLarge"), (RecordingNotFrozenReason.Other, "other"), (RecordingNotFrozenReason.Empty, "empty"),
        (ScreenshotIndexLineType.Meta, "meta"), (ScreenshotIndexLineType.Frame, "frame"), (ScreenshotIndexLineType.Coverage, "coverage"),
        (CoverageState.Started, "started"), (CoverageState.Stopped, "stopped"),
        (CoverageStopReason.Unbound, "unbound"), (CoverageStopReason.Minimized, "minimized"), (CoverageStopReason.RunEnded, "run-ended"),
        (CoverageStopReason.Failed, "failed"), (CoverageStopReason.Disabled, "disabled"), (CoverageStopReason.DebuggerStopped, "debugger-stopped"),
        (CoverageStopReason.Unspecified, "unknown"),
        (ScreenshotTargetKind.Process, "process"), (ScreenshotTargetKind.Window, "window"), (ScreenshotTargetKind.Desktop, "desktop"),
    ];

    [Theory]
    [MemberData(nameof(Words))]
    public void Word_ShouldBeTheCharactersTheReadersAlreadyRead(Enum value, string expected)
    {
        Assert.Equal(expected, NameOf(value));

        Assert.Equal(value, Parse(value.GetType(), expected));
    }

    [Fact]
    public void EveryValueOfTheVocabularies_ShouldBeInTheTable()
    {
        var pinned = Words.Select(row => (Enum)row.Data.Item1).ToHashSet();
        var missing = pinned.Select(value => value.GetType()).Distinct()
            .SelectMany(type => Enum.GetValues(type).Cast<Enum>())
            .Where(value => !pinned.Contains(value))
            .Select(value => $"{value.GetType().Name}.{value}");

        Assert.Empty(missing);
    }

    private sealed record Line(LostOrigin Origin, LostReason Reason, LostKind? Kind, CoverageStopReason? StopReason);

    /// <summary>An unknown word is read as Unspecified if the enum has it, which keeps the counts and boundaries (values from a version mismatch are not discarded).</summary>
    [Fact]
    public void UnknownWord_ShouldReadAsUnspecified_WhenTheVocabularyHasIt()
    {
        var line = JsonSerializer.Deserialize<Line>("""{"origin":"writer","reason":"fromTheFuture","kind":"alsoNew","stopReason":42}""", AiReadableFileJson.Options)!;

        Assert.Equal(new Line(LostOrigin.Writer, LostReason.Unspecified, LostKind.Unspecified, CoverageStopReason.Unspecified), line);
    }

    /// <summary>An unknown word of a vocabulary without Unspecified cannot be read; even for an optional field it is not read as "the field is absent" (the caller counts it as a broken line).</summary>
    [Theory]
    [InlineData("""{"origin":"elsewhere","reason":"queueOverflow"}""")]
    [InlineData("""{"origin":"Writer","reason":"queueOverflow"}""")]
    [InlineData("""{"origin":2,"reason":"queueOverflow"}""")]
    public void UnknownWord_ShouldNotBeRead_WhenTheVocabularyHasNoUnspecified(string json)
        => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Line>(json, AiReadableFileJson.Options));

    [Fact]
    public void UnknownWord_ShouldNotReadAsAbsent_ForAnOptionalField()
        => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BuildSnapshotMissingReason?>("\"tooSmall\"", AiReadableFileJson.Options));

    private static string NameOf(Enum value)
        => (string)typeof(ExternalVocabulary).GetMethod(nameof(ExternalVocabulary.NameOf))!.MakeGenericMethod(value.GetType()).Invoke(null, [value])!;

    private static object? Parse(Type enumType, string name)
        => typeof(ExternalVocabularyTests).GetMethod(nameof(TryParse), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(enumType).Invoke(null, [name]);

    private static object? TryParse<TEnum>(string name)
        where TEnum : struct, Enum
        => ExternalVocabulary.TryParse<TEnum>(name, out var value) ? value : null;
}
