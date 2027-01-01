using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>
/// Folder (layer) of a test source. <c>tests/&lt;layer&gt;/…</c>; for OS-dependent tests, <c>tests/Platforms/&lt;OS&gt;/&lt;layer&gt;/…</c>, because the folders of the layers live together in one project.
/// </summary>
/// <remarks>The assembly name of a test project represents the layer, but in Platforms the layers live together, so the layer is read from the source path.</remarks>
internal sealed class TestLayout
{
    private const string TestsFolder = "/tests/";
    private const string PlatformsFolder = "Platforms";

    private readonly string[] _segments;

    private TestLayout(string[] segments, bool isPlatform)
    {
        _segments = segments;
        IsPlatform = isPlatform;
    }

    /// <summary>Whether this is an OS-dependent test (<c>tests/Platforms/&lt;OS&gt;/</c>).</summary>
    public bool IsPlatform { get; }

    /// <summary>Folder of the layer (Unit, Integration, Browser, RealEnvironment, Benchmarks, Architecture, Harness, Fixtures …).</summary>
    public string Layer => Segment(IsPlatform ? 2 : 0);

    /// <summary>Folder after the folder of the layer (Policies in <c>tests/Architecture/Policies/…</c>).</summary>
    public string Next => Segment(IsPlatform ? 3 : 1);

    /// <summary>Path of the folder under <c>tests/</c>, separated by <c>/</c> (<c>Unit/UI/State</c>).</summary>
    public string Folder => string.Join("/", _segments.Take(_segments.Length - 1));

    /// <summary>Null if the source is not under <c>tests/</c> (such as a linked source of src).</summary>
    public static TestLayout? Of(SyntaxTree tree)
    {
        var path = ResolveParents(tree.FilePath.Replace('\\', '/'));
        // Case-sensitive (so that a folder named Tests under `tests/` is not mistaken)
        var start = path.LastIndexOf(TestsFolder, StringComparison.Ordinal);
        if (start < 0)
            return null;

        var segments = path.Substring(start + TestsFolder.Length).Split('/');
        return new TestLayout(segments, segments.Length > 2 && segments[0] == PlatformsFolder);
    }

    /// <summary>Resolves <c>..</c>. The compiler keeps it in the path of a source linked from another folder (<c>tests/Unit/../../src/…</c>).</summary>
    private static string ResolveParents(string path)
    {
        if (path.IndexOf("/../", StringComparison.Ordinal) < 0)
            return path;

        var resolved = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment == ".." && resolved.Count > 0)
                resolved.RemoveAt(resolved.Count - 1);
            else
                resolved.Add(segment);
        }

        return string.Join("/", resolved);
    }

    public bool IsTopLevel(params string[] layers) => !IsPlatform && layers.Contains(Layer);

    public bool IsPlatformLayer(params string[] layers) => IsPlatform && layers.Contains(Layer);

    private string Segment(int index) =>
        index < _segments.Length - 1 ? _segments[index] : string.Empty;
}
