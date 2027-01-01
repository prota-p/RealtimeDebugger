using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Play in the Editor for the real-environment tests. Started as a PlayMode test in batchmode; only loads the tank scene and waits.
/// Observation (registration, Tracepoint, Inspect) is checked on the debugger side (tests/RealEnvironment/Unity).
/// </summary>
/// <remarks>
/// Even without input, the enemies' patrol and shelling pass through instrumented statements. The launcher reads the marks ([RTD-HARNESS]) from the log.
/// </remarks>
public class PlayTankScene
{
    private const float DefaultSeconds = 20f;

    [UnityTest]
    [Timeout(3600000)]
    public IEnumerator PlayForSeconds()
    {
        var seconds = float.TryParse(Environment.GetEnvironmentVariable("RTD_PLAY_SECONDS"), out var value) ? value : DefaultSeconds;
        yield return SceneManager.LoadSceneAsync("Assets/Scenes/TankScene.unity", LoadSceneMode.Single);

        Debug.Log($"[RTD-HARNESS] play start seconds={seconds} targetFrameRate={Application.targetFrameRate}");
        var start = Time.realtimeSinceStartup;
        var startFrame = Time.frameCount;
        while (Time.realtimeSinceStartup - start < seconds)
        {
            yield return null;
        }

        Debug.Log($"[RTD-HARNESS] play end frames={Time.frameCount - startFrame}");
    }
}
