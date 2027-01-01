using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Policies;

/// <summary>
/// Catalog of the RealtimeDebugger architecture rules that check artifacts (dll, css, folders).
/// Rule IDs, convention requirements and fix guidance are policy (the text of a rule is the document line where its ID is written), and are owned here, not by the detection mechanism (Governance).
/// The catalog of the rules that read source is held by GovernanceRules in Analyzers.
/// </summary>
/// <remarks>
/// Governance tests are divided into 3 layers. The mechanism (Governance) holds the detection of rules; the conventions (this project) hold rule IDs,
/// convention requirements and governance targets; the verification (each test project) holds the bridge to assertions and the tuning values of each rule.
/// A rule ID is a permanent ID of the form `Arch.{area}.{rule}`. The checking method (NetArchTest / reflection) is an implementation detail, so it is not included in the ID.
/// Tuning values of each rule, such as an allowlist or excluded modules, are placed in the test class that uses them.
/// </remarks>
public static class ArchitecturePolicies
{

    /// <summary>Dependency direction of layers (common to Instrumentation / Observation. The same convention uses the same ID, and modules are distinguished by the Location of the violation).</summary>
    public static class Layering
    {
        public static readonly RuleIdentity DomainNoApplication = new(
            Id: "Arch.Layering.DomainNoApplication",
            Description: "The Domain layer must not depend on the Application layer",
            FixGuidance: "Reverse the direction of the dependency. Define the outside function Domain needs as an interface on the Domain side, and put the implementation in an outer layer");

        public static readonly RuleIdentity DomainNoInfrastructure = new(
            Id: "Arch.Layering.DomainNoInfrastructure",
            Description: "The Domain layer must not depend on the Infrastructure layer",
            FixGuidance: "Use the functions of Infrastructure through an Application port (interface), and let Composition inject the implementation");

        public static readonly RuleIdentity DomainNoPublic = new(
            Id: "Arch.Layering.DomainNoPublic",
            Description: "The Domain layer must not depend on the Public layer",
            FixGuidance: "Leave the conversion to a Public model to Application/Conversion. Express Domain only with its own VOs / aggregates");

        public static readonly RuleIdentity DomainNoTaskAsynchrony = new(
            Id: "Arch.Layering.DomainNoTaskAsynchrony",
            Description: "The Domain layer must not depend on System.Threading.Tasks (the mechanism of asynchronous execution)",
            FixGuidance: "Leave asynchronous execution to Application / Infrastructure. If an execution context is needed, pass it as an opaque token VO (such as CaptureContextToken)");

        public static readonly RuleIdentity DomainNoSynchronizationContext = new(
            Id: "Arch.Layering.DomainNoSynchronizationContext",
            Description: "The Domain layer must not depend on SynchronizationContext (the mechanism of execution contexts)",
            FixGuidance: "Hold the handle of the execution context in Infrastructure, and pass it to Domain as an opaque token VO");

        public static readonly RuleIdentity DomainNoProtocolTransport = new(
            Id: "Arch.Layering.DomainNoProtocolTransport",
            Description: "The Domain layer must not depend on Protocol.Transport (transport)",
            FixGuidance: "Transport is the responsibility of Infrastructure. Handle only contract types and VOs in Domain, and move sending and receiving to an outer layer");

        public static readonly RuleIdentity ApplicationNoComposition = new(
            Id: "Arch.Layering.ApplicationNoComposition",
            Description: "The Application layer must not depend on the Composition layer",
            FixGuidance: "The dependency is one way, Composition → Application. Let Composition construct and inject the implementation that is needed");

        public static readonly RuleIdentity ApplicationNoProtocolTransport = new(
            Id: "Arch.Layering.ApplicationNoProtocolTransport",
            Description: "The Application layer must not depend on Protocol.Transport (implementation details of transport)",
            FixGuidance: "Send and receive through an Application port (the interface of a channel / router), and confine the concrete types of Transport to Infrastructure / Composition");

        public static readonly RuleIdentity InfrastructureMessagingNoApplication = new(
            Id: "Arch.Layering.InfrastructureMessagingNoApplication",
            Description: "Infrastructure.Messaging must not depend on the Application layer",
            FixGuidance: "Do not call Application from Infrastructure. Make the direction one where Application uses Infrastructure through a port");

        public static readonly RuleIdentity ObservationConfigurationUseCaseNoInfrastructure = new(
            Id: "Arch.Layering.ObservationConfigurationUseCaseNoInfrastructure",
            Description: "A Configuration use case depends on an Application port, and must not depend directly on an Infrastructure adapter",
            FixGuidance: "Make the use case depend on a port (such as IObservationConfigurationFileStore), and let Composition inject the physical implementation");

        public static readonly RuleIdentity SessionUseCaseNoInfrastructure = new(
            Id: "Arch.Layering.SessionUseCaseNoInfrastructure",
            Description: "A Session use case (writing out Execution Facts) depends on an Application port, and must not depend directly on an Infrastructure adapter",
            FixGuidance: "Make the use case depend on a port (such as ISessionFileWriter), and let Composition inject the physical implementation");

        public static readonly RuleIdentity RecordingUseCaseNoInfrastructure = new(
            Id: "Arch.Layering.RecordingUseCaseNoInfrastructure",
            Description: "A Recording use case (materializing a Freeze) depends on an Application port, and must not depend directly on an Infrastructure adapter",
            FixGuidance: "Make the use case depend on a port (IRecordingStore), and let Composition inject the physical implementation");
    }

    /// <summary>Structure of Protocol (2 contracts + 1 transport), and confinement of protobuf.</summary>
    public static class Protocol
    {
        public static readonly RuleIdentity ContractsNoTransport = new(
            Id: "Arch.Protocol.ContractsNoTransport",
            Description: "The contracts (Messages / InstrumentationMap) must not depend on the transport (Transport)",
            FixGuidance: "A contract type does not know the transport mechanism. Put work that needs transport on the Transport side, or in the caller that receives the contract");

        public static readonly RuleIdentity ContractsIndependent = new(
            Id: "Arch.Protocol.ContractsIndependent",
            Description: "The wire contract (Messages) and the file contract (InstrumentationMap) must not depend on each other",
            FixGuidance: "They are independent contracts with different parties and different means of transmission. Give each contract its own copy of the vocabulary to share, or split it out as a common lexical contract");

        public static readonly RuleIdentity InfrastructureNoConcreteMessages = new(
            Id: "Arch.Protocol.InfrastructureNoConcreteMessages",
            Description: "Transport / Infrastructure must not depend on concrete message types (the only exception is ProtobufEnvelopeCodec)",
            FixGuidance: "Handle them through IProtocolMessage and generics. Confine the knowledge of concrete types to the Application layer and the codec");

        public static readonly RuleIdentity NoProtobufInPublicApi = new(
            Id: "Arch.Protocol.NoProtobufInPublicApi",
            Description: "Types from Google.Protobuf must not appear in the public API signatures of Instrumentation / Observation",
            FixGuidance: "Express public signatures with a Domain VO / Public model, and map to and from protobuf types in Application/Conversion");
    }

    /// <summary>Dependency direction of the UI layer (RCL of the debugger UI).</summary>
    public static class Ui
    {

        public static readonly RuleIdentity PartsHaveNoInjection = new(
            Id: "Arch.Ui.PartsHaveNoInjection",
            Description: "Run a Part (a component that is not a Pane or the Layout) on [Parameter] only, without DI injection (only IJSRuntime, framework infrastructure, is allowed)",
            FixGuidance: "Pass values from the parent with [Parameter]. When a Part seems to need to read the store, either a Pane should be added or a Projection is missing; do not solve it by adding a subscriber");

        public static readonly RuleIdentity DebuggerHostIsTouchedOnlyByStoreAndRequests = new(
            Id: "Arch.Ui.DebuggerHostIsTouchedOnlyByStoreAndRequests",
            Description: "In the UI, touch DebuggerHost only in 2 classes: the Observation State Store, where facts come in, and the Request Adapter, where requests go out (a Pane, Projection or Part does not know DebuggerHost)",
            FixGuidance: "Copy the fact to read into the store, or add a Read Port. Add the Command or configuration edit to send to IDebuggerRequests, and relay it in the Request Adapter. Do not make a shortcut where a Pane injects DebuggerHost");

        public static readonly RuleIdentity JsInteropIsConfined = new(
            Id: "Arch.Ui.JsInteropIsConfined",
            Description: "Limit JS interop (injection of IJSRuntime, and .razor.js) to the Parts on the allowlist (VirtualizedList, TimelineViewport, ShortcutKeys and HoverTips). Neither a Pane nor any other Part may call JS directly",
            FixGuidance: "If a browser API is needed, first add an entry point to an allowed Part (VirtualizedList / TimelineViewport / ShortcutKeys / HoverTips). If you decide that another Part needs JS, add it to the allowlist and update the rule, and catch JSDisconnected / ObjectDisposed in that Part too");

        public static readonly RuleIdentity JsModulesAreStateless = new(
            Id: "Arch.Ui.JsModulesAreStateless",
            Description: "A .razor.js must not hold state (mutable declarations at the top level of the file, registration of listeners, writes to properties; writes of the scroll position are excluded)",
            FixGuidance: "Hold state in the C# of the allowed Part, and have JS only notify input and write output (pass values to remember as arguments, and return results as return values). Only when there is a reason that only JS can hold it, write the form and the reason in the exception table");

        public static readonly RuleIdentity ChromeHasNoStateInjection = new(
            Id: "Arch.Ui.ChromeHasNoStateInjection",
            Description: "The Layout (what is under Layout except Panes) must not inject the Observation State Store or the Focus (it may read no more than the Pane Arrangement)",
            FixGuidance: "When it needs to read the store, that is the responsibility of a Pane, not of the Layout. Put a toolbar or a status bar in a feature folder as *Pane");

        public static readonly RuleIdentity PanesDoNotReferenceEachOther = new(
            Id: "Arch.Ui.PanesDoNotReferenceEachOther",
            Description: "A Pane must not reference another Pane directly (Panes are linked only through changes of the Focus)",
            FixGuidance: "Express what to convey between Panes as a change of FocusState. If there is a display Part to share, split it out to Components/Shared/");

        public static readonly RuleIdentity ColorsViaTokensOnly = new(
            Id: "Arch.Ui.ColorsViaTokensOnly",
            Description: "Specify colors through theme tokens (do not write literal color values outside the token definitions)",
            FixGuidance: "Add a variable to tokens.css, and reference it from the component with var(--…). This keeps the theme replaceable in one place, and keeps the premise that tests do not assert on colors");

        public static readonly RuleIdentity SharedLooksAreJudged = new(
            Id: "Arch.Ui.SharedLooksAreJudged",
            Description: "When the same look (5 or more shared declarations) appears in the scoped CSS of 2 or more components, make it a Part if it is a leaf, or add it to the list of allowed groups with a reason if it is a container",
            FixGuidance: "Make something whose content is one label and whose look is the Part itself (a leaf: button, badge, chip) a Part, and share it. " +
                         "Something whose content differs each time and only the skeleton is the same (a container: outer frame of a Pane, row of a list, bar) may stay duplicated; add it to the list in tests/Architecture/UI/CssDuplicationTests.cs with a reason. " +
                         "See the contents of a group with dotnet dev.cs csscheck");

        public static readonly RuleIdentity ControlsAreShared = new(
            Id: "Arch.Ui.ControlsAreShared",
            Description: "Build small pressable controls with the shared Parts (do not write a bare <button>; arrange connected segments with SegmentedChoice)",
            FixGuidance: "Use ToolButton for an operation, ToggleButton for on / off, SegmentedChoice for a switch that chooses one, and IconButton for an icon only. " +
                         "Only for a shape that fits none of them (such as an entrance in the shape of a search box), add it to the exception table in tests/Architecture/UI/UiArchitectureTests.cs with a reason");

        public static readonly RuleIdentity NoCodeBehind = new(
            Id: "Arch.Ui.NoCodeBehind",
            Description: "Do not add code-behind of a component (*.razor.cs)",
            FixGuidance: "Only .razor.css / .razor.js / the .cs of an enum or a parameter type may be separated. When @code grows too large, split out a Part, or move the logic to a Projection or the store");

        public static readonly RuleIdentity NoPagesFolder = new(
            Id: "Arch.Ui.NoPagesFolder",
            Description: "Do not create Pages/, because the UI is a single screen without routing",
            FixGuidance: "Components/Layout/ holds the skeleton of the screen. To add a display unit, express it as a slot of the Pane Arrangement and a Pane");

        public static readonly RuleIdentity LayersDependDownward = new(
            Id: "Arch.Ui.LayersDependDownward",
            Description: "Make the folders of the UI depend only on lower layers (Components → Text → Operations → Projections → State, Requests → Arrangement, Public → Eventing; folders on the same level do not depend on each other)",
            FixGuidance: "When a lower layer seems to need a type of an upper layer, move that type (value, enum) down to the lower layer. If behavior is needed, put an interface or a function argument in the lower layer and pass it from above. For the direction, see module-structure.md「フォルダの依存の向き」");

        public static readonly RuleIdentity DependsOnObservationAndProtocolOnly = new(
            Id: "Arch.Ui.DependsOnObservationAndProtocolOnly",
            Description: "The UI must not depend on src modules other than Observation / Protocol",
            FixGuidance: "Get the facts that are needed from the public API of DebuggerHost. When the UI seems to need to call another module directly, treat it as a sign that a fact is missing from the public surface of Observation");

        public static readonly RuleIdentity CachedProjectionsMatchUncached = new(
            Id: "Arch.Ui.CachedProjectionsMatchUncached",
            Description: "For a Projection that receives the previous result (a method with a previous argument), write a test that checks that the result is the same with and without the previous one",
            FixGuidance: "In tests/Unit, write a test that projects the same input with and without previous and compares the results, and put [Trait(\"Cache\", \"TypeName.MethodName\")] on it (the model is TraceTreeProjectionTests). The previous result is a cache of the Pane, on the condition that removing it does not change the behavior");

        public static readonly RuleIdentity PaneFailuresReachTheBoundary = new(
            Id: "Arch.Ui.PaneFailuresReachTheBoundary",
            Description: "In a Pane shown on the screen, pass DispatchExceptionAsync to RenderScheduler; in an invisible Pane, wrap the evaluation in FocusPolicyGuard.Run (do not leave a failure in the log only)",
            FixGuidance: "In a Pane shown on the screen, use new RenderScheduler(InvokeAsync, Render, Log, DispatchExceptionAsync) (the failure becomes a bar in that Pane). An invisible Pane in Components/Policies/ is outside the error boundary, so do not use DispatchExceptionAsync there; wrap the evaluation in FocusPolicyGuard.Run (the failure becomes a lamp on the status bar)");
    }

    /// <summary>Agreement between documents and the actual thing (words shown to readers are written in the documents those readers read).</summary>
    public static class Docs
    {
        public static readonly RuleIdentity ReasonVocabularyDocumented = new(
            Id: "Arch.Docs.ReasonVocabularyDocumented",
            Description: "Write the words of reasons and kinds shown to readers (enum values in camelCase) somewhere in the designated document, in the form `word`",
            FixGuidance: "When you add a value to the enum, write the meaning of that word in the document (.rtd/SKILL.md for words an AI reads, ui/problems.md for words on the screen). When you move the document, fix the pairs of words and document in the test");

        public static readonly RuleIdentity ReferencesResolve = new(
            Id: "Arch.Docs.ReferencesResolve",
            Description: "Point links in documents and references of the form document name「heading」 to a document and a heading that exist (all documents except records)",
            FixGuidance: "After a rename or a move, change the target to the new name; after a removal, delete or rewrite the reference. " +
                         "Write what is outside the repository (a neighboring repository) as text, not as a link, and move steps for this PC only to AGENTS.local.md (outside git). A heading is searched by its beginning, and「section > subsection」 as parent and child. " +
                         "A reference with only a file name resolves to the folder of the document it is written in, or to a name that is unique among the documents of the current rules. One with a folder (ui/problems.md) resolves to a path from the root, or to a unique document that ends with that path (when 2 match, write it in the link form [x.md](path)「heading」)");

        public static readonly RuleIdentity ShippedGuideSelfContained = new(
            Id: "Arch.Docs.ShippedGuideSelfContained",
            Description: "In a document the debugger writes into the user's repository (.rtd/SKILL.md), point links and document「heading」 references only to files in its own folder (the rest of this repository is not there)",
            FixGuidance: "Write in the document itself what the reader needs to act, in a few sentences, instead of pointing to another document of this repository. A web link may stay. " +
                         "A path of this repository written as code (`src/...`) is a name to search in its source, not a link");

        public static readonly RuleIdentity BacklogWellFormed = new(
            Id: "Arch.Docs.BacklogWellFormed",
            Description: "Write the backlog list with the fixed columns and vocabulary, and point from documents only to ids that are in the list",
            FixGuidance: "Match the columns and the vocabulary of area, kind and state to docs/ja/development/backlog.md. " +
                         "When you delete a row, also delete or rewrite the text in documents that points to it");

        public static readonly RuleIdentity CodeNamesExist = new(
            Id: "Arch.Docs.CodeNamesExist",
            Description: "In code in the documents of the current rules, write only names, paths and dotnet dev.cs subcommands that exist in the repository",
            FixGuidance: "After a rename or a move, find where it went with git log -S <name> and fix it; after a removal, delete it from the document. " +
                         "For an outside name or an example written on purpose, add it to the table in tests/Architecture/Docs/DocumentExceptions.cs as (document, word, reason)");

        public static readonly RuleIdentity HeadingsUnique = new(
            Id: "Arch.Docs.HeadingsUnique",
            Description: "Make headings unique within one document, and under docs/ also unique across documents (exact match of the text)",
            FixGuidance: "If the same topic is written in 2 places, put it in one place and refer to it. If the topics differ, add to the heading what it is about (\"Policy\" → \"Policy of tests\"). " +
                         "If there is a reason they cannot be merged, add it to the table in tests/Architecture/Docs/DocumentExceptions.cs");

        public static readonly RuleIdentity NoForbiddenForms = new(
            Id: "Arch.Docs.NoForbiddenForms",
            Description: "Do not write line numbers, absolute paths of this PC, or dates (when something was decided) in the documents of the current rules",
            FixGuidance: "Instead of a line number, point with the name of a symbol or a section. Make an absolute path relative to the root, or move steps for this PC only to AGENTS.local.md (outside git). " +
                         "Delete a date, and write the current form and the reason in the text (git holds the history). If there is a reason to keep it, such as the source of a measurement, add it to the table in tests/Architecture/Docs/DocumentExceptions.cs");

        public static readonly RuleIdentity PlainWording = new(
            Id: "Arch.Docs.PlainWording",
            Description: "Write the Japanese documents with the words of ordinary technical writing (no coined words, no personification, no common nouns left in English)",
            FixGuidance: "Replace the word with the one in the table 「使わない語」 of docs/ja/development/writing-style.md, and write the sentence with a subject and a predicate. " +
                         "If the word has to be written (a quotation, an explanation of a name in the code), write it as code or add it to the table in tests/Architecture/Docs/DocumentExceptions.cs");

        public static readonly RuleIdentity CommentReferencesResolve = new(
            Id: "Arch.Docs.CommentReferencesResolve",
            Description: "Point references from code (.cs, .razor, .css, .js) to documents, of the form document name「heading」, to a document and a heading that exist",
            FixGuidance: "If the heading was renamed, change it to the new heading. Write the document name as a path from the root, or as a file name that is unique among the documents of the current rules (when 2 match, write the path). " +
                         "A heading is searched by its beginning, and「section > subsection」 as parent and child");

        public static readonly RuleIdentity DocumentsReadable = new(
            Id: "Arch.Docs.DocumentsReadable",
            Description: "Keep a document of the current rules to a size that can be read at once (300 lines per document, 300 characters per line outside tables, 200 characters per table cell)",
            FixGuidance: "When the number of lines is over, split the document by topic (separate the commit that copies from the commit that rewrites, and check with dotnet dev.cs docs moved). " +
                         "Split a long line into bullets or a table, one fact each, and cut restatements and duplicates. An existing excess is allowed up to the value in the table in tests/Architecture/Docs/DocumentExceptions.cs; when it decreases, lower the value");

        public static readonly RuleIdentity IndexCovers = new(
            Id: "Arch.Docs.IndexCovers",
            Description: "Make the documents of the current rules under docs/ja and dev/docs reachable from the index in AGENTS.md",
            FixGuidance: "When you add a document, add a row \"what to know → document\" to AGENTS.md「Index」 (for a folder with one topic, a row that points to the folder is enough)");

        public static readonly RuleIdentity TranslationsListed = new(
            Id: "Arch.Docs.TranslationsListed",
            Description: "Link every Japanese document and every English translation from docs/en/README.md, place a translation in docs/en/ at the relative path its original has in docs/ja/, and record the original on its first line",
            FixGuidance: "Add the document to the table in docs/en/README.md. Write the first line of a translation with dotnet dev.cs docs stamp <path>. " +
                         "A document under docs/ belongs in docs/ja/ (Japanese original) or docs/en/ (its translation); procedures for development go in dev/docs/");

        public static readonly RuleIdentity AuthorityNotCircular = new(
            Id: "Arch.Docs.AuthorityNotCircular",
            Description: "Do not write in 2 documents that the other one is the authority (either neither has the text, or both have different texts)",
            FixGuidance: "Decide on one place for the text, write the full text there, and point to it from the other with a phrase and a link");

        public static readonly RuleIdentity NoDuplicateSentences = new(
            Id: "Arch.Docs.NoDuplicateSentences",
            Description: "Do not write the same fact with the same sentence in 2 documents",
            FixGuidance: "Leave the full text in one place, and point to it from the other with a phrase and a link. If there is a reason to keep both on purpose, add it to the table in tests/Architecture/Docs/DocumentExceptions.cs as (document, beginning of the sentence, reason)");

        public static readonly RuleIdentity UnimplementedMarked = new(
            Id: "Arch.Docs.UnimplementedMarked",
            Description: "Write「未実装」 (not implemented) in the documents of the current rules with an existing backlog id, in the form（未実装: B123）",
            FixGuidance: "For something that cannot be done now, find or add a backlog row and attach its id. For an idea, move it to the backlog and delete it from the document. " +
                         "If the row is closed (done), rewrite the text to the current form. If the word is not used as a mark, add it to the exception table");

        public static readonly RuleIdentity PromisesTested = new(
            Id: "Arch.Docs.PromisesTested",
            Description: "Put the mark [Trait(\"Spec\", …)] on a test that protects each promise ID of the external specification (`Spec.…`), and write the ID of each test mark in a document",
            FixGuidance: "When you add a promise, put [Trait(\"Spec\", \"Spec.…\")] on the test that protects it (if there is none, write one). " +
                         "When you delete or rename a promise, also delete or fix the mark on the test. If a test no longer protects the promise, suspect the change, not the test");

        public static readonly RuleIdentity RulesDocumented = new(
            Id: "Arch.Docs.RulesDocumented",
            Description: "Write the ID of each governance rule (Policies and Analyzer) somewhere in the documents of the current rules, and write in documents only IDs that have a rule",
            FixGuidance: "When you add a rule, write its ID in the form (`Arch.…`) on the document line that states the rule. If there is no text of the rule, add one line. " +
                         "When you delete or rename a rule, also delete or fix the ID in the document");
    }

    /// <summary>Volume and writing style of comments in code (coding-standards.md「コメント方針」. The length of a single one is RTD1702 of the Analyzer).</summary>
    public static class Comments
    {
        public static readonly RuleIdentity VolumeBounded = new(
            Id: "Arch.Comments.VolumeBounded",
            Description: "Do not increase the comment ratio of each module and of the tests (comments / code, in non-whitespace characters) above the current value",
            FixGuidance: "Cut restatements of the code. Move a long reason to the authority document, and point to it with document name「heading」. " +
                         "When the ratio decreases, lower the current value in tests/Architecture/Comments/CommentVolumeTests.cs");

        public static readonly RuleIdentity NotCopiedFromDocuments = new(
            Id: "Arch.Comments.NotCopiedFromDocuments",
            Description: "Do not write in a comment the same sentence as in the documents of the current rules",
            FixGuidance: "Leave only the main point in the comment, and point to the details with document name「heading」 (when the same fact is in 2 places, only one of them goes stale)");

        public static readonly RuleIdentity TypeNamesByCref = new(
            Id: "Arch.Comments.TypeNamesByCref",
            Description: "Write <see cref> when you name a type in the prose of an XML doc (a name that is the same as a canonical term of the glossary may be written as a term)",
            FixGuidance: "Make it <see cref=\"TypeName\"/> (the compiler checks that it exists, and it follows a rename). If you mean a term, not a type, use the canonical term of the glossary");

        public static readonly RuleIdentity English = new(
            Id: "Arch.Comments.English",
            Description: "Write code comments, and the text the product and the tools output, in English (in tests, text in string literals is test data and is not checked)",
            FixGuidance: "Write it in English. Only a document heading quoted in 「」 stays as the document spells it. If the Japanese itself is what the code checks, add the file to the exception table with the reason");

        public static readonly RuleIdentity SuppressionHasReason = new(
            Id: "Arch.Comments.SuppressionHasReason",
            Description: "Write a comment giving the reason when you turn off a governance diagnostic (RTD…) with #pragma warning disable",
            FixGuidance: "Write // reason on the same line, or make the line just before it a comment with the reason. The reason is why it may be outside the rule (for RTD1801, where the mark is left, or why it is outside the promise)");
    }

    /// <summary>Placement of test code (testing.md「フォルダと namespace」. The rules that read source are the diagnostics RTD16xx of the Analyzer).</summary>
    public static class TestCode
    {
        public static readonly RuleIdentity FolderSize = new(
            Id: "Arch.Tests.FolderSize",
            Description: "Keep the .cs files placed directly in one folder under tests/ to a number that can be seen at a glance (15)",
            FixGuidance: "Add a level under the folder, with an axis that fits what the folder holds (a group of subject types, the role of the parts), and make the namespaces follow");
    }

    /// <summary>Dependency direction of WindowsScreenCapture (Windows implementation of external observation).</summary>
    public static class WindowsScreenCapture
    {
        public static readonly RuleIdentity DependsOnObservationPublicOnly = new(
            Id: "Arch.WindowsScreenCapture.DependsOnObservationPublicOnly",
            Description: "WindowsScreenCapture must not depend on anything of Observation other than Public (the port) and the Screenshot VOs of Domain that are arguments of the port",
            FixGuidance: "When something is needed from Observation, add it to the contract of the port (Public/Screenshots). Do not call Application / Infrastructure directly");
    }

    /// <summary>Dependencies brought in by the instrumentation that enters the process of the user's app (and by the bundled Protocol).</summary>
    public static class Instrumentation
    {
        public static readonly RuleIdentity CarriesOnlyAllowedPackages = new(
            Id: "Arch.Instrumentation.CarriesOnlyAllowedPackages",
            Description: "Limit the packages that Instrumentation and Protocol reference to those in the allowed table (BCL supplements and encoding). Do not bring in well-known libraries that the app itself is likely to use (such as Serilog and Microsoft.Extensions.*)",
            FixGuidance: "Keep a small version of the needed function inside Instrumentation (for logs, InstrumentationLog). If a package has to be added, check what happens when it conflicts with the dependencies of the user's app, and add it to the allowed table with the reason");
    }

    /// <summary>Instrumentation of self-observation (watching RTD with RTD) does not slip into the artifacts of a normal build.</summary>
    public static class SelfObservation
    {
        public static readonly RuleIdentity ProductBuildIsNotInstrumented = new(
            Id: "Arch.SelfObservation.ProductBuildIsNotInstrumented",
            Description: "The product assemblies of a normal build (other than Instrumentation) must not reference the instrumentation runtime or embed an Instrumentation Map",
            FixGuidance: "Let src/Directory.Build.props / .targets apply instrumentation only when RtdSelfObserve=true, and keep the output separate in artifacts/self-observe/. If an instrumented DLL remains in the normal obj / bin, delete that obj / bin and build again");
    }

    /// <summary>Security protections that are kept by how code is written and where settings are placed (those kept by behavior are held by the tests of each layer with the `Threat` Trait).</summary>
    public static class Security
    {
        public static readonly RuleIdentity HtmlSinksAreConfined = new(
            Id: "Arch.Security.HtmlSinksAreConfined",
            Description: "Limit code that inserts raw HTML (MarkupString and AddMarkupContent in Razor; innerHTML, outerHTML, insertAdjacentHTML and document.write in JS) to the places on the allowlist",
            FixGuidance: "Draw values that come from the debuggee as text (@value in Razor, textContent in JS). If static content (such as an SVG we wrote) has to be inserted, check that no outside value gets into it, and add the place to the allowlist");

        public static readonly RuleIdentity GitCallsUseStandardArguments = new(
            Id: "Arch.Security.GitCallsUseStandardArguments",
            Description: "Limit code that starts git to the files on the allowlist, and pass the standard arguments (-c core.fsmonitor=false) there",
            FixGuidance: "Use the existing function that calls git (DevCli/Git of the development entry point). To call it from another place, pass the standard arguments (also --no-ext-diff --no-textconv when producing a diff), and add the file to the allowlist");

        public static readonly RuleIdentity DependenciesAreLockedAndAudited = new(
            Id: "Arch.Security.DependenciesAreLockedAndAudited",
            Description: "In a project that we restore, fix the versions of dependencies in a lock file (committed to git), and make the build fail on a restore that differs from the lock file and on a dependency with a published vulnerability",
            FixGuidance: "Put a new project where DependencyPolicy.props takes effect (under src/, tests/, dev/tools/ or dev/samples/), or import it in the csproj. Create the lock file by a restore with -p:RestoreLockedMode=false, and commit it to git");

        public static readonly RuleIdentity ThreatKeysMatchTests = new(
            Id: "Arch.Security.ThreatKeysMatchTests",
            Description: "The `Threat` Trait of a test names a key in the table of the threat model, and a key whose state says it is defended has a test with that Trait",
            FixGuidance: "Spell the Trait as the key in the table 「脅威と対策」 of threat-model.md (add the row first for a new threat). Give a defended key a regression test with the Trait. " +
                         "If the defense cannot be pinned by a test, add the key to the exceptions with the reason; remove an exception once a test exists");
    }

    /// <summary>Who decides the output destination of logs (coding-standards.md「ログの責務」).</summary>
    public static class Logging
    {
        public static readonly RuleIdentity OutputIsOwnedByHost = new(
            Id: "Arch.Logging.OutputIsOwnedByHost",
            Description: "Limit code that creates an output destination of logs (Serilog, building a host or a logger factory, writing directly to the console) to the files on the allowlist. In a library that builds a host, remove the default output destinations",
            FixGuidance: "Write logs to ILogger, and leave the output destination to the outermost host (DebuggerApp of Hosts/App). If a host is built inside a library, remove the default output destinations with ClearProviders, and register the ILoggerFactory that was received. " +
                         "To add text shown directly to a person (how to use it, how to stop it), check that it is not a log, and add the file to the allowlist");
    }

    /// <summary>Visibility of the domain layer.</summary>
    public static class Domain
    {
        public static readonly RuleIdentity PublicTypesReachableFromPublicSurface = new(
            Id: "Arch.Domain.PublicTypesReachableFromPublicSurface",
            Description: "Limit the public types of the Domain layer to those reachable from the public signatures of the Public layer (the surface a host touches)",
            FixGuidance: "Make a Domain type that cannot be reached from the public surface internal (tests use InternalsVisibleTo). To show a value to the host, put it in a signature of DebuggerHost or of a Public type");
    }
}
