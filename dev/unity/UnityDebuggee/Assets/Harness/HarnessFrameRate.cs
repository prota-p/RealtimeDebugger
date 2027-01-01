using System;
using UnityEngine;

/// <summary>Applies the frame rate given by the launcher of the real-environment tests (both Play in the Editor and the Player).</summary>
/// <remarks>
/// With <c>-nographics</c> there is no vsync and it runs at thousands of fps, so the number of hits and the CPU usage would differ from a real machine by orders of magnitude.
/// Does nothing if the environment variable is absent, so the behavior when a human plays in the Editor does not change.
/// The asmdef does not reference Instrumentation, so this is not instrumented.
/// </remarks>
internal static class HarnessFrameRate
{
    private const string EnvironmentVariable = "RTD_TARGET_FRAME_RATE";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Apply()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable(EnvironmentVariable), out var frameRate) && frameRate > 0)
        {
            Application.targetFrameRate = frameRate;
        }
    }
}
