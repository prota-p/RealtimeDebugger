namespace RealtimeDebugger.Observation.Application.Problems;

/// <summary>Port that turns a run × project that could not be written, or is not output, to the session files (trace-log, execution-activity) into a mark on the run.</summary>
/// <remarks>
/// Even if the record on screen (Flight Recorder) is complete, the files that AI reads are missing something. Do not end with a log; leave it in run-info (a small file, so it is likely to be writable) and on screen.
/// There is one mark per reason × BuildId, so the same project may be reported any number of times.
/// </remarks>
internal interface ISessionOutputGapReporter
{
    /// <param name="runId">The run known to the writer. If the run is neither connected nor kept in preparation for a reconnection, this becomes a Notice addressed to that run.</param>
    /// <param name="buildId">The BuildId if the project is known.</param>
    /// <param name="projectName">The name if the project is known.</param>
    /// <param name="detail">What could not be written (the description for the log and the mark).</param>
    [Governance.LeavesMark]
    void ReportNotWrittenToSession(Guid runId, Guid? buildId, string? projectName, string detail);
}
