using System.Linq;
using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Tests.Architecture.Analyzers;

/// <summary>
/// Diagnostics of the rules the Analyzer checks (diagnostic ID, requirement, fix guidance. The text of a rule is the document line that carries its permanent ID). The authority for rules that read source is here (for rules that check artifacts, it is Policies).
/// </summary>
/// <remarks>
/// Diagnostic IDs are <c>RTD1xxx</c> (<c>RTD0xxx</c> is for development tools), with the hundreds digit divided by area
/// (Concurrency 11xx, Conversion 12xx, Protocol 13xx, Ui 14xx, Domain 15xx, Tests 16xx, Comments 17xx, Recording 18xx, ExternalShape 19xx).
/// The permanent ID <c>Arch.{area}.{rule}</c> is held at the head of customTags. When several diagnostics check one rule, they share the permanent ID.
/// An exception is written at the place of the violation as <c>#pragma warning disable</c> with a comment giving the reason.
/// </remarks>
public static class GovernanceRules
{
    private const string Category = "Governance";

    /// <summary>Rules for concurrency and async (coding-standards-concurrency.md「並行処理・非同期」) that can be mechanized.</summary>
    public static class Concurrency
    {
        public static readonly DiagnosticDescriptor WallClock = Create(
            "RTD1101",
            "Arch.Concurrency.NoWallClock",
            title: "Go through an injected TimeProvider for periods, delays and timestamps",
            fixGuidance: "Inject and use TimeProvider. For an exception, such as a place with no injection surface, exclude it with #pragma warning disable RTD1101 and a comment giving the reason");

        public static readonly DiagnosticDescriptor AsyncVoid = Create(
            "RTD1102",
            "Arch.Concurrency.NoAsyncVoid",
            title: "Do not write async void, because its exceptions cannot be observed and bring down the process",
            fixGuidance: "Make it async Task. Where no value can be returned, such as raising an event, use a fire-and-forget form that catches and logs exceptions (such as SafeEventRaiser)");

        public static readonly DiagnosticDescriptor ObjectLock = Create(
            "RTD1103",
            "Arch.Concurrency.NoObjectLock",
            title: "Use System.Threading.Lock for lock fields",
            fixGuidance: "Change the type of the field to System.Threading.Lock. object is allowed only on a TFM without System.Threading.Lock (netstandard2.0), and the rule is not applied to that Compilation");
    }

    /// <summary>Purity of Application/Conversion (model mapping across a layer boundary).</summary>
    public static class Conversion
    {
        public static readonly DiagnosticDescriptor StaticOnly = Create(
            "RTD1201",
            "Arch.Conversion.StaticOnly",
            title: "Make the types of Application/Conversion stateless static classes",
            fixGuidance: "When it needs state or dependencies, move it out as the responsibility of an application service, not of Conversion");

        public static readonly DiagnosticDescriptor DecisionMarker = Create(
            "RTD1202",
            "Arch.Conversion.NoDecisionMarkers",
            title: "Limit Application/Conversion to pure model mapping (deciding whether to accept input, non-argument exceptions, and references to a Repository / Registry / Service are the responsibility of the use case)",
            fixGuidance: "Move decisions and references to state to the use case, and leave only the pure conversion part in Conversion. For the argument contract, only ArgumentNullException is allowed");

        public static readonly DiagnosticDescriptor MessageConstruction = Create(
            "RTD1203",
            "Arch.Conversion.MessageConstructionConfined",
            title: "Construct (new) a Protocol Message only under Application/Conversion",
            fixGuidance: "Move the construction to a converter in Application/Conversion, and have the caller only receive the converted result");
    }

    /// <summary>Confinement of protobuf in Protocol (2 contracts + 1 transport).</summary>
    public static class Protocol
    {
        public static readonly DiagnosticDescriptor ProtobufConfined = Create(
            "RTD1301",
            "Arch.Protocol.ProtobufConfinedToProtocol",
            title: "Do not name types or namespaces of Google.Protobuf in source outside src/Protocol/",
            fixGuidance: "Handle protobuf types only inside Protocol, and convert them to a Domain VO / Public model before passing them out (the conversion is in Application/Conversion)");
    }

    /// <summary>UI layer (the RCL of the Debugger UI).</summary>
    public static class Ui
    {
        public static readonly DiagnosticDescriptor ProjectionsStatic = Create(
            "RTD1401",
            "Arch.Ui.ProjectionsAreStatic",
            title: "Make a Projection a pure function (static class)",
            fixGuidance: "When it needs state or dependencies, move it out as the responsibility of the store or a Pane, not of the Projection");

        public static readonly DiagnosticDescriptor ProjectionsDoNotThrow = Create(
            "RTD1402",
            "Arch.Ui.ProjectionsDoNotThrow",
            title: "Do not throw exceptions in a Projection",
            fixGuidance: "For abnormal input and for branches that \"should never come\", fall back to showing nothing or changing nothing (return null, empty or the original value). When the callers can be narrowed, use the argument types so that it cannot come");

        public static readonly DiagnosticDescriptor OperationMenusStatic = Create(
            "RTD1403",
            "Arch.Ui.OperationMenusAreStatic",
            title: "Make the place that builds a list of operations a pure function (static class)",
            fixGuidance: "Move work that needs state or dependencies (opening a small window, making a request) out of Menus, as the responsibility of Object Operation (ObjectOperations), not of the list");

        public static readonly DiagnosticDescriptor OperationMenusDoNotThrow = Create(
            "RTD1404",
            "Arch.Ui.OperationMenusDoNotThrow",
            title: "Do not throw exceptions in the place that builds a list of operations",
            fixGuidance: "For an unknown object and for branches that \"should never come\", fall back to an empty list (the list runs every time it is opened, and a throw brings down the whole screen)");
    }

    /// <summary>Role tag convention and type name shapes of the domain layer.</summary>
    public static class Domain
    {
        /// <summary>Name of the role tag attribute (each module has it as an internal type, so it is matched by name, not by type).</summary>
        public const string RoleAttributeName = "DomainRoleAttribute";

        /// <summary>
        /// Suffixes not used for Domain types. Source: docs/ja/development/coding-standards.md「命名規則 > 避けたい形」
        /// (<c>XxxContext</c> collides with <c>Boundary Context</c>; with <c>XxxInfo</c> / <c>XxxMetadata</c>, what the type is stays vague).
        /// </summary>
        public static readonly string[] AvoidedShapeSuffixes = ["Context", "Info", "Metadata"];

        public static readonly DiagnosticDescriptor RoleTagRequired = Create(
            "RTD1501",
            "Arch.Domain.RoleTagRequired",
            title: "Put a role tag attribute (for example [DomainRole(DomainRole.ValueObject)]) on the top-level types of the domain layer",
            fixGuidance: "Put [DomainRole(DomainRole.Xxx)] right after the doc comment of the type, and add using RealtimeDebugger.Governance; to the file. Choose the role from layer-policies.md「役割の語彙」. For a partial type, the tag on any one of its declarations is enough");

        public static readonly DiagnosticDescriptor AggregatePartsConfined = Create(
            "RTD1504",
            "Arch.Domain.AggregatePartsConfined",
            title: "Do not make an internal part of an aggregate ([DomainRole(DomainRole.AggregatePart)]) public, and do not use its type or members from outside the domain layer",
            fixGuidance: "Add an operation to the aggregate root or an entity so that the part does not have to be returned. If the part is a domain object that corresponds to a noun in the glossary, change its role to entity (layer-policies.md「役割の語彙」)");

        public static readonly DiagnosticDescriptor AggregatesHoldNoServices = Create(
            "RTD1505",
            "Arch.Domain.AggregatesHoldNoServices",
            title: "Do not hold a domain service in a field or a property of an aggregate (aggregate root, entity, internal part)",
            fixGuidance: "Receive the service as an argument of the method that uses it (the caller has it). Remembering it creates a path that uses it before it is remembered, and a construction tied to the DI wiring");

        public static readonly DiagnosticDescriptor AvoidedShapes = Create(
            "RTD1503",
            "Arch.Naming.AvoidedShapes",
            title: "Do not use the shapes to avoid (" + string.Join(" / ", AvoidedShapeSuffixes.Select(suffix => "Xxx" + suffix)) + ") in type names of the Domain layer",
            fixGuidance: "Restate what the type represents in the words of ubiquitous-language.md, and use one of the shapes in coding-standards「型名の形」 (for example, XxxCatalog for a catalog shared by settings, XxxSummary for the outline of a run)");
    }

    /// <summary>Conventions for test code (testing.md「命名と層の指定」).</summary>
    public static class TestCode
    {
        private const string NoTimeLiteralInWaits = "Arch.Tests.NoTimeLiteralInWaits";

        public const int MaxFileLines = 500;

        public static readonly DiagnosticDescriptor MethodName = Create(
            "RTD1603",
            "Arch.Tests.MethodName",
            title: "Include the result in the name of a test method as _Should + a word starting with an uppercase letter (Target_ShouldResult_WhenCondition; the condition may also come first)",
            fixGuidance: "Put the result in the name as a word starting with Should (for example, Capture_ShouldWriteImages_WhenCovered). By default, put the condition at the end as When…");

        public static readonly DiagnosticDescriptor FileLength = Create(
            "RTD1604",
            "Arch.Tests.FileLength",
            title: "Keep a test file within " + MaxFileLines + " lines",
            fixGuidance: "Split the test class along the behavior it verifies, and name the file and the class after that behavior (do not name them after a task or a Phase). Put shared builders in Support");

        public static readonly DiagnosticDescriptor ClassInOneFile = Create(
            "RTD1609",
            "Arch.Tests.ClassInOneFile",
            title: "Declare a test class in one file (do not split it across files with partial)",
            fixGuidance: "Split the class along the behavior it verifies into classes with their own names, and put shared setup in a type next to the tests. partial on a class declared in a single file is allowed (source generators need it)");

        public static readonly DiagnosticDescriptor NamespaceMatchesFolder = Create(
            "RTD1610",
            "Arch.Tests.NamespaceMatchesFolder",
            title: "Match the namespace of a type under tests/ to its folder",
            fixGuidance: "Change the namespace to the one the folder gives, or move the file to the folder of its namespace (the move command of dev/tools/RefactorCli does both)");

        public static readonly DiagnosticDescriptor LayerMarker = Create(
            "RTD1605",
            "Arch.Tests.LayerMarker",
            title: "Make the layer marker match the layer of the project (integration, browser and OS-dependent real environment: the Integration trait on the class; real environment and benchmarks: Explicit; unit and governance: no Integration trait)",
            fixGuidance: "Put [Trait(\"Category\", \"Integration\")] on the class of an integration or browser test / make a real environment or benchmark test [Fact(Explicit = true)] / remove the Integration trait from unit and governance tests. Move a test whose marker does not match its layer to the project of the matching layer");

        public static readonly DiagnosticDescriptor NoNamespaceLiteral = Create(
            "RTD1606",
            "Arch.Tests.NoNamespaceLiteral",
            title: "Do not write a namespace as a string literal in governance tests",
            fixGuidance: "Derive it from typeof(...).Namespace or from the assembly name (typeof(...).Assembly.GetName().Name / the csproj file name). A string does not follow a rename or a move, and silently drops out of the check");

        public static readonly DiagnosticDescriptor LayerReference = Create(
            "RTD1607",
            "Arch.Tests.LayerReference",
            title: "Do not use Harness from the unit and governance layers of OS-dependent tests (the layers share one project, so project references cannot block it)",
            fixGuidance: "Move verification that runs processes or windows to the RealEnvironment/ layer. Put the material the unit layer needs in Support/ or Fixtures");

        public static readonly DiagnosticDescriptor RenderWaitEntrance = Create(
            "RTD1608",
            "Arch.Tests.RenderWaitEntrance",
            title: "Go through the entrance for bUnit render waits (integration: do not call WaitFor… outside RenderWaits; unit: always pass the limit argument)",
            fixGuidance: "In integration tests, use RenderWaits.WaitUntil. In unit tests, pass UnitTimeouts.Hang as the limit argument (do not rely on the default limit of bUnit, 1 second)");

        public static readonly DiagnosticDescriptor TimeLiteralInWait = Create(
            "RTD1601",
            NoTimeLiteralInWaits,
            title: "Do not write the time of a wait or a sleep as a numeric literal",
            fixGuidance: "For a limit, use TestTimeouts (integration, real environment) / UnitTimeouts (unit). Make the window of a negative check or the pace of input a named constant with a comment giving the reason");

        public static readonly DiagnosticDescriptor TimeoutDeclaration = Create(
            "RTD1602",
            NoTimeLiteralInWaits,
            title: "Do not declare a time with Timeout in its name outside TestTimeouts / UnitTimeouts",
            fixGuidance: "Put the limit in TestTimeouts / UnitTimeouts and reference it. Exclude a value that is not the limit of a wait (such as an input value passed to the product) with #pragma warning disable RTD1602 and the reason");
    }

    /// <summary>Comments in code (coding-standards.md「コメント方針」).</summary>
    public static class Comments
    {
        public static readonly DiagnosticDescriptor ShortComments = Create(
            "RTD1702",
            "Arch.Comments.ShortComments",
            title: "Do not make a single comment long (4 lines for a block of //, 400 characters for <summary>, 800 characters for <remarks>)",
            fixGuidance: "Cut restatements of the code. Move a long reason to the authority document, and leave the main point and document name「heading」 in the comment. If <summary> is long, move the details to <remarks>. " +
                         "Only for an excess that cannot be fixed now, use #pragma warning disable RTD1702 with the reason (the id of the backlog item that will clean it up)");
    }

    /// <summary>Promises of the record (coding-standards.md「事実を破棄するときは欠損を記録する」).</summary>
    public static class Recording
    {
        /// <summary>Name of the attribute put on an entry point that leaves a mark (each module has it as an internal type, so it is matched by name, not by type).</summary>
        public const string LeavesMarkAttributeName = "LeavesMarkAttribute";

        /// <summary>Name of the attribute put on an entry point that writes directly to the mark itself (sink).</summary>
        public const string MarkSinkAttributeName = "MarkSinkAttribute";

        public static readonly DiagnosticDescriptor NoSilentCatch = Create(
            "RTD1801",
            "Arch.Recording.NoSilentCatch",
            title: "Leave a mark in the record in a catch of the layers that carry facts; do not leave it with only a log",
            fixGuidance: "Do one of these: call an entry point that leaves a mark (a method with [LeavesMark] or [MarkSink]), rethrow, or return the failure as a named value. " +
                         "If the mark is left elsewhere or the case is outside the promise, use #pragma warning disable RTD1801 with that reason");

        public static readonly DiagnosticDescriptor MarkPortReachesSink = Create(
            "RTD1802",
            "Arch.Recording.MarkPortReachesSink",
            title: "Call a sink ([MarkSink]) or another entry point that leaves a mark from an entry point that leaves a mark ([LeavesMark])",
            fixGuidance: "Call a sink or another entry point inside it. If the method writes directly to the mark itself, change it to [MarkSink] (a person reads the contents of a sink)");

        public static readonly DiagnosticDescriptor MarkBeforeLog = Create(
            "RTD1803",
            "Arch.Recording.MarkBeforeLog",
            title: "Leave the mark first and write the log after it, in a catch and in an entry point that leaves a mark",
            fixGuidance: "Move the log call after the first call to an entry point that leaves a mark (so that the mark remains even if the log throws)");
    }

    /// <summary>External Shape (coding-standards.md「コメント方針」). The meaning of a field is written in only one place, the XML doc of the type.</summary>
    public static class ExternalShape
    {
        /// <summary>Name of the attribute put on a type of an External Shape (each module has it as an internal type, so it is matched by name, not by type).</summary>
        public const string AttributeName = "ExternalShapeAttribute";

        /// <summary>Limit on the number of characters of the doc of one field or value (counted in the same way as RTD1702).</summary>
        public const int MaxMemberDocChars = 200;

        private const string Marked = "Arch.ExternalShape.Marked";

        public static readonly DiagnosticDescriptor SerializedTypeMarked = Create(
            "RTD1901",
            Marked,
            title: "Put [ExternalShape] on a type that is written to JSON or read from JSON",
            fixGuidance: "Put [Governance.ExternalShape] on the type, and write the meaning of its fields and values in the XML doc. For JSON that no outside reader reads (Protocol, internal logs), use #pragma warning disable RTD1901 with the reason",
            reportedAtCompilationEnd: true);

        public static readonly DiagnosticDescriptor MemberTypeMarked = Create(
            "RTD1902",
            Marked,
            title: "Put [ExternalShape] also on the type of a field of an External Shape when it is a type of the solution",
            fixGuidance: "Put [Governance.ExternalShape] on the type of the field (including the element type and the type inside Nullable), so that every shape a reader follows is marked");

        public static readonly DiagnosticDescriptor MembersDocumented = Create(
            "RTD1903",
            "Arch.ExternalShape.Documented",
            title: "Write a doc of the meaning for the fields and values of an External Shape",
            fixGuidance: "Write it in <param> of the type for a positional record, and in <summary> for properties and enum values. If the original type has the meaning, point to it with <see cref> and write only the difference");

        public static readonly DiagnosticDescriptor ShortMemberDocs = Create(
            "RTD1904",
            "Arch.ExternalShape.ShortMemberDocs",
            title: "Keep the doc of one field or value of an External Shape within " + MaxMemberDocChars + " characters",
            fixGuidance: "Cut restatements. Move how to read across types to the guide in .rtd/SKILL.md, and what concerns the whole type to <summary> / <remarks> of the type");
    }

    /// <summary>Code transformation (code-transformation.md「計画と適用の 2 責務」). Keeps the time to weave a method linear in its size.</summary>
    public static class Transformation
    {
        public static readonly DiagnosticDescriptor LinearInstructionEdits = Create(
            "RTD1001",
            "Arch.Transformation.LinearInstructionEdits",
            title: "Do not edit or search the instruction list of a method body with the Cecil APIs that scan the whole list on every call",
            fixGuidance: "Insert with InstructionChain and rebuild the list once per step with InstructionChain.Commit, shorten with ShortFormOptimizer, and look up positions in a dictionary built once");
    }

    /// <summary>Permanent ID of the diagnostic (<c>Arch.{area}.{rule}</c>).</summary>
    public static string ArchId(DiagnosticDescriptor descriptor) => descriptor.CustomTags.First();

    /// <remarks>The text of a rule is on the document line that carries its permanent ID (searching for the ID gets there. A governance test checks that it is written in a document).</remarks>
    private static DiagnosticDescriptor Create(string id, string archId, string title, string fixGuidance, bool reportedAtCompilationEnd = false) =>
        new(
            id,
            title,
            messageFormat: "{0}: " + title + " (" + archId + ")",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: fixGuidance + " (search the documents for " + archId + " to read the rule)",
            customTags: reportedAtCompilationEnd ? new[] { archId, WellKnownDiagnosticTags.CompilationEnd } : new[] { archId });
}
