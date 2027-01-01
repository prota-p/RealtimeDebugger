using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.NetArch;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.UI.Requests;
using RealtimeDebugger.UI.Components.Layout;
using RealtimeDebugger.UI.Components.Shared;
using RealtimeDebugger.UI.Components.Timeline;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.UI;

/// <remarks>
/// Checks the metadata of the compiled assembly and the file layout (the UI rules that read source are held by the Analyzer).
/// Reads the output of the compiler, not the appearance of the source, so both the `@inject` directive and the <c>[Inject]</c> attribute are caught in the same way.
/// </remarks>
public class UiArchitectureTests
{
    private static readonly Assembly UiAssembly = typeof(ServiceCollectionExtensions).Assembly;

    /// <summary>Root namespace of the UI (= assembly name).</summary>
    private static readonly string UiNamespace = UiAssembly.GetName().Name!;

    /// <summary>Being a pane is expressed by the suffix, not the folder (coding-standards-ui.md「フォルダと命名」).</summary>
    private const string PaneSuffix = "Pane";

    /// <summary>Folder of the frames that hold panes. A non-pane here is a "container that holds panes", and has neither the store nor the Focus.</summary>
    private static readonly string ChromeNamespace = typeof(DebuggerLayout).Namespace!;

    private const string ComponentBaseMetadataName = "Microsoft.AspNetCore.Components.ComponentBase";

    private const string InjectAttributeMetadataName = "Microsoft.AspNetCore.Components.InjectAttribute";

    /// <summary>Where colors are defined. Only this may have raw color values.</summary>
    private const string TokenStyleSheet = "tokens.css";

    /// <summary>
    /// Values that need not go through a token because they carry no theme color. `transparent` is "place no color", and
    /// `currentColor` is "inherit the text color (= derived from a token)"; neither is subject to theme replacement.
    /// </summary>
    private static readonly string[] ColorKeywordsWithoutTheme = ["transparent", "currentColor"];

    /// <summary>Injections beyond what a frame may read (= observed facts and Focus).</summary>
    /// <remarks>
    /// Held with `nameof`, not string literals. If a type name is written directly as a literal, a rename
    /// **silently takes it out** of the check (it only fails to match and does not throw, so it breaks quietly in the loosening direction).
    /// </remarks>
    private static readonly string[] StateTypeNames =
        [nameof(ObservationStateStore), nameof(SharedObservationState), nameof(SourceFileCache), nameof(FocusState)];

    /// <summary>
    /// The only dependency a part may inject: infrastructure of the framework (the entry point to the browser). It brings in neither application state nor the observation stack,
    /// and bUnit provides its own, so unit tests need no DI (coding-standards-ui.md「UI 層 > コンポーネントの責務境界」).
    /// </summary>
    private static readonly string[] PartInjectionAllowlist = [nameof(Microsoft.JSInterop.IJSRuntime)];

    /// <summary>
    /// Allowlist of the parts that may call JS. A failed JS call brings down the whole host as an unhandled exception of the drawing loop (this actually happened),
    /// so the practice of "swallowing disconnection and disposal" is confined to one place. Held as types (a rename does not silently take one out of the check).
    /// </summary>
    private static readonly Type[] JsInteropAllowlist = [typeof(VirtualizedList<>), typeof(TimelineViewport), typeof(ShortcutKeys), typeof(HoverTips)];

    private static readonly IReadOnlyList<ComponentInjection> Components =
        ComponentInjectionRule.Scan(UiAssembly, ComponentBaseMetadataName, InjectAttributeMetadataName);

    /// <summary>
    /// If one injection is allowed in a part, the chain store → DebuggerHost → WebSocket server makes
    /// "a test that only wants to confirm the display of one row" require the whole observation stack.
    /// </summary>
    [Fact]
    public void Parts_ShouldNotHaveAnyInjection_ExceptJsRuntime() =>
        AssertSatisfied(ComponentInjectionRule.ShouldNotInjectExcept(
            Components,
            IsPart,
            PartInjectionAllowlist,
            ArchitecturePolicies.Ui.PartsHaveNoInjection));

    /// <summary>In the UI, only 2 classes touch DebuggerHost: "entrance of facts = store / exit of requests = request adapter" (module-structure.md「UI（デバッガ UI）」).</summary>
    [Fact]
    public void DebuggerHost_ShouldBeTouchedOnlyByStoreAndRequestAdapter() =>
        AssertSatisfied(NamespaceDependencyRule.ShouldNotDependOnAny(
            UiAssembly,
            UiNamespace,
            [typeof(RealtimeDebugger.Observation.Public.DebuggerHost).FullName!],
            ArchitecturePolicies.Ui.DebuggerHostIsTouchedOnlyByStoreAndRequests,
            excludedTypeNames: [nameof(SharedObservationState), nameof(DebuggerRequestAdapter)]));

    [Fact]
    public void JsRuntime_ShouldBeInjectedOnlyByAllowlistedComponents() =>
        AssertSatisfied(ComponentInjectionRule.ShouldNotInjectAny(
            Components,
            type => !IsJsInteropAllowed(type),
            [nameof(Microsoft.JSInterop.IJSRuntime)],
            ArchitecturePolicies.Ui.JsInteropIsConfined));

    /// <summary>Only the parts of the allowlist may have a `.razor.js` too (nothing but a module of the same name becomes a place for JS).</summary>
    [Fact]
    public void JsModules_ShouldBelongOnlyToAllowlistedComponents() =>
        AssertNoUiPathMatches(
            Directory.EnumerateFiles(UiRoot(), "*.razor.js", SearchOption.AllDirectories)
                .Where(path => !JsInteropAllowlist.Any(type => ComponentName(type) == Path.GetFileName(path)[..^".razor.js".Length])),
            ArchitecturePolicies.Ui.JsInteropIsConfined);

    /// <summary>A frame may read up to the arrangement of panes. Once it starts reading the store, it is a pane.</summary>
    [Fact]
    public void Chrome_ShouldNotInjectStateOrFocus() =>
        AssertSatisfied(ComponentInjectionRule.ShouldNotInjectAny(
            Components,
            IsChrome,
            StateTypeNames,
            ArchitecturePolicies.Ui.ChromeHasNoStateInjection));

    /// <summary>Panes are linked only through changes of the Focus (FocusState) (1 of ui-internals.md「設計原則（骨格）」).</summary>
    [Theory]
    [MemberData(nameof(PaneTypeNames))]
    public void Pane_ShouldNotDependOn_OtherPanes(string paneTypeName) =>
        AssertSatisfied(NamespaceDependencyRule.TypeShouldNotDependOnAny(
            UiAssembly,
            paneTypeName,
            // What is checked is this one pane. The arrangement of panes pointing to all panes with typeof is a legitimate reference,
            // and is not included in the check (because it is not a pane).
            [.. PaneFullNames().Where(name => !name.EndsWith($".{paneTypeName}", StringComparison.Ordinal))],
            ArchitecturePolicies.Ui.PanesDoNotReferenceEachOther));

    /// <summary>
    /// Discipline of keeping colors gathered in one place. It is the premise of theme replacement and of the test convention "do not assert on colors".
    /// </summary>
    [Fact]
    public void StyleSheets_ShouldNotContain_LiteralColors()
    {
        var repositoryRoot = FindRepositoryRoot();

        AssertSatisfied(LiteralColorRule.Scan(
            repositoryRoot,
            EnumerateFiles(UiRoot(), "*.css").Where(path => Path.GetFileName(path) != TokenStyleSheet),
            ColorKeywordsWithoutTheme,
            ArchitecturePolicies.Ui.ColorsViaTokensOnly));
    }

    /// <summary>
    /// Needing code-behind is a sign that something should be extracted into a part, or that logic is eroding into Razor.
    /// Only `.razor.css` / `.razor.js`, and `.cs` of enums and parameter types, may be separated.
    /// </summary>
    [Fact]
    public void Components_ShouldNotHaveCodeBehind() =>
        AssertNoUiPathMatches(
            Directory.EnumerateFiles(UiRoot(), "*.razor.cs", SearchOption.AllDirectories),
            ArchitecturePolicies.Ui.NoCodeBehind);

    /// <summary>
    /// Wiring that brings failures of drawing and evaluation to the boundary that catches them (a notice bar for a pane shown on the screen, a lamp of the status bar for an invisible pane).
    /// Forgetting to pass it normally causes nothing, and only on a failure does it go back to "appears only in the log", so it is stopped when the pane is made.
    /// </summary>
    [Fact]
    public void Panes_ShouldWireRenderFailures_ToTheBoundary()
    {
        var repositoryRoot = FindRepositoryRoot();

        AssertSatisfied(PaneFailureWiringRule.Scan(
            repositoryRoot,
            EnumerateFiles(Path.Combine(UiRoot(), "Components"), "*.razor"),
            policyFolder: "src/UI/Components/Policies",
            ArchitecturePolicies.Ui.PaneFailuresReachTheBoundary));
    }

    /// <summary>
    /// A Projection that takes the previous result has a test that "passing the previous result gives the same result". The previous result is a cache of the pane,
    /// on the condition that removing it does not change the behavior (coding-standards-ui「状態と単方向データフロー」).
    /// </summary>
    [Fact]
    public void CachedProjections_ShouldHaveATest_ComparingWithAndWithoutThePreviousResult()
    {
        var repositoryRoot = FindRepositoryRoot();

        AssertSatisfied(CachedProjectionRule.Scan(
            repositoryRoot,
            EnumerateFiles(Path.Combine(UiRoot(), "Projections"), "*.cs"),
            EnumerateFiles(Path.Combine(repositoryRoot, "tests", "Unit"), "*.cs"),
            ArchitecturePolicies.Ui.CachedProjectionsMatchUncached));
    }

    /// <summary>Files where a raw &lt;button&gt; is allowed, and the reasons. Only shapes that match none of the shared parts are listed.</summary>
    private static readonly IReadOnlyDictionary<string, string> RawButtonAllowlist = new Dictionary<string, string>
    {
        ["src/UI/Components/StatusBar/StatusBarPane.razor"] = "A count in the status bar is text in the shape of a link that jumps to its destination when pressed (it has no button frame)",
        ["src/UI/Components/Toolbar/ToolbarPane.razor"] = "The entrance of quick jump has the shape of a search box",
    };

    /// <summary>
    /// Keeps the shape in one place (makes the selected mark, the waiting-for-response form and the disabled form uniform). Does not let raw buttons or joined segments be made outside the parts.
    /// </summary>
    [Fact]
    public void Controls_ShouldBeBuiltFromSharedParts()
    {
        var repositoryRoot = FindRepositoryRoot();

        AssertSatisfied(SharedControlRule.Scan(
            repositoryRoot,
            EnumerateFiles(Path.Combine(UiRoot(), "Components"), "*.razor"),
            sharedFolder: "src/UI/Components/Shared",
            RawButtonAllowlist,
            ArchitecturePolicies.Ui.ControlsAreShared));
    }

    [Fact]
    public void Ui_ShouldNotHave_PagesFolder() =>
        AssertNoUiPathMatches(
            Directory.EnumerateDirectories(UiRoot(), "Pages", SearchOption.AllDirectories),
            ArchitecturePolicies.Ui.NoPagesFolder);

    /// <summary>
    /// The src modules other than those the UI may depend on.
    /// </summary>
    /// <remarks>
    /// The allowlist is the 2 of Observation and Protocol. Observation is where facts are obtained (module-structure.md「UI（デバッガ UI）」).
    /// Protocol is `ProjectInstrumentationMap` (the file contract), which the public API of `DebuggerHost` itself returns, so
    /// the UI side cannot avoid it; it is shared vocabulary, the wire / file contract, not an implementation detail of Observation, so it is permanently allowed
    /// (the only ProjectReference of `src/UI` is Observation, and Protocol is a transitive reference).
    /// The root namespace of a module is the same as its assembly name, so it is derived from the assembly of a public type of the module.
    /// </remarks>
    public static TheoryData<string> ForbiddenModuleNamespaces() => new(
        typeof(RealtimeDebugger.Instrumentation.Public.InstrumentationFacade).Assembly.GetName().Name!,
        typeof(RealtimeDebugger.Transformation.Public.AssemblyInstrumentationFacade).Assembly.GetName().Name!);

    [Theory]
    [MemberData(nameof(ForbiddenModuleNamespaces))]
    public void Ui_ShouldNotDependOn_ModulesOtherThanObservationAndProtocol(string forbiddenNamespace) =>
        AssertNamespaceShouldNotDependOn(
            UiAssembly,
            UiNamespace,
            forbiddenNamespace,
            ArchitecturePolicies.Ui.DependsOnObservationAndProtocolOnly);

    /// <summary>Layers of the UI (from bottom to top). Folders on the same level do not depend on each other either.</summary>
    private static readonly string[][] Layers =
    [
        ["Eventing"],
        ["Arrangement", "Public"],
        ["State", "Requests"],
        ["Projections"],
        ["Operations"],
        ["Text"],
        ["Components"],
    ];

    /// <summary>Manual assembly of parts (DI registration). It bundles all the layers, so it is excluded from the direction check.</summary>
    private static readonly string[] CompositionTypeNames = [nameof(ServiceCollectionExtensions), nameof(ServiceProviderExtensions)];

    /// <summary>All pairs of (lower layer, layer above or on the same level that it must not depend on).</summary>
    public static TheoryData<string, string> ForbiddenLayerDependencies()
    {
        var data = new TheoryData<string, string>();
        for (var lower = 0; lower < Layers.Length; lower++)
        {
            foreach (var source in Layers[lower])
            {
                foreach (var target in Layers.Skip(lower).SelectMany(layer => layer).Where(folder => folder != source))
                {
                    data.Add(source, target);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ForbiddenLayerDependencies))]
    public void Layer_ShouldNotDependOn_UpperOrSiblingLayers(string source, string target) =>
        AssertSatisfied(NamespaceDependencyRule.ShouldNotDependOnAny(
            UiAssembly,
            $"{UiNamespace}.{source}",
            [$"{UiNamespace}.{target}"],
            ArchitecturePolicies.Ui.LayersDependDownward,
            CompositionTypeNames));

    /// <summary>A folder not in the layer table is not covered by the direction check, so when a folder is added, this requires adding it to the table too.</summary>
    [Fact]
    public void Layers_ShouldCoverEveryUiFolder()
    {
        var prefix = $"{UiNamespace}.";
        var listed = Layers.SelectMany(layer => layer).ToHashSet(StringComparer.Ordinal);
        var findings = UiAssembly.GetTypes()
            .Select(type => type.Namespace)
            .Where(name => name is not null && name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(name => name![prefix.Length..].Split('.')[0])
            .Distinct(StringComparer.Ordinal)
            .Where(folder => !listed.Contains(folder))
            .Select(folder => new RuleFinding($"src/UI/{folder}", "It is not in the layer table (Layers)"))
            .ToList();

        AssertSatisfied(RuleResults.From(ArchitecturePolicies.Ui.LayersDependDownward, findings));
    }

    public static TheoryData<string> PaneTypeNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in PaneNames())
        {
            data.Add(name);
        }

        return data;
    }

    /// <summary>Common assert of the rules where the existence of a file or folder is itself the violation.</summary>
    private static void AssertNoUiPathMatches(IEnumerable<string> matches, RuleIdentity identity)
    {
        var uiRoot = UiRoot();
        var violations = matches
            .Select(path => Path.GetRelativePath(uiRoot, path))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", violations.Select(path => "  src/UI/" + path.Replace('\\', '/')))}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}");
    }

    private static string UiRoot() => Path.Combine(FindRepositoryRoot(), "src", "UI");

    private static IEnumerable<string> PaneFullNames() =>
        Components.Select(component => component.Component)
            .Where(IsPane)
            .Select(type => type.FullName ?? type.Name)
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> PaneNames() =>
        Components.Select(component => component.Component)
            .Where(IsPane)
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

    private static bool IsPane(Type type) => type.Name.EndsWith(PaneSuffix, StringComparison.Ordinal);

    private static bool IsChrome(Type type) => !IsPane(type) && type.Namespace == ChromeNamespace;

    private static bool IsPart(Type type) => !IsPane(type) && !IsChrome(type);

    private static bool IsJsInteropAllowed(Type type) =>
        JsInteropAllowlist.Any(allowed => allowed == (type.IsGenericType ? type.GetGenericTypeDefinition() : type));

    /// <summary>The file name of a generic part (`VirtualizedList`1`) is also `VirtualizedList.razor.js`. Compared after dropping the arity.</summary>
    private static string ComponentName(Type type) => type.Name.Split('`')[0];
}
