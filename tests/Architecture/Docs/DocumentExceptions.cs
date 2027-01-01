using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>
/// Allowed in the document checks as written on purpose (document, word, reason). These only ever decrease (when one is added, the diff is checked at the review gate).
/// A row that no longer matches anything turns red, so it is removed after the fix.
/// </summary>
public static class DocumentExceptionTables
{
    /// <summary>Names, paths and subcommands (<c>Arch.Docs.CodeNamesExist</c>).</summary>
    public static readonly DocumentException[] CodeNames =
    [
        new(".rtd/SKILL.md", "Services/Checkout.cs", "Example of how to write a file in the user's project"),
        new("dev/unity/README.md", "Editor/Data/Tools/BuildPipeline/Compilation/Unity.ILPP.Runner", "Inside the Unity install location"),
        new("docs/ja/development/layer-policies.md", "UseCase", "Pattern of the folder layout (`Application/<UseCase>/`). Not a name"),
        new("docs/ja/development/layer-policies.md", "MessageConverter", "Suffix in the naming rules (not the name of a type)"),
        new("docs/ja/internals/configuration-persistence.md", "dev/unity/UnityDebuggee/Assembly-CSharp", "Example of the key by which settings and commands name a project (not a file)"),
        new("docs/ja/internals/code-transformation.md", "UserSettings/RealtimeDebugger/dotnet-path.txt", "Location inside the user's Unity project"),
        new("docs/ja/guide/setup.md", "UserSettings/RealtimeDebugger/dotnet-path.txt", "Location inside the user's Unity project"),
        new("docs/en/guide/setup.md","UserSettings/RealtimeDebugger/dotnet-path.txt", "Location inside the user's Unity project"),
        new("docs/ja/development/benchmarks.md", "ScriptRunBehaviourUpdate", "Item in the Unity Profiler"),
        new("docs/ja/development/coding-standards.md", "DoAsync", "Example of how to write"),
        new("docs/ja/development/coding-standards.md", "IBar", "Example of how to write"),
        new("docs/ja/development/coding-standards-concurrency.md", "SomethingAsync", "Example of how to write"),
        new("docs/ja/development/coding-standards-ui.md", "InputFile", "Example that names a Blazor component that is not used"),
        new("src/Instrumentation/PACKAGE.md", "tools/THIRD-PARTY-NOTICES.txt", "Location inside the package"),
        new("dev/tools/DevCli/README.md", "tools/net10.0", "Location inside the package"),
        new("dev/tools/DevCli/README.md", "RealtimeDebugger/feed", "Location under the user's LocalApplicationData"),
        new("dev/tools/DevCli/README.md", "Editor/CodeGen", "Location inside the Unity package"),
        new("dev/tools/DevCli/README.md", "Runtime/Transformer~", "Location inside the Unity package"),
        new("dev/tools/DevCli/README.md", "RealtimeDebugger/unity", "Location under the user's LocalApplicationData"),
        new("docs/ja/internals/code-transformation.md", "Library/PackageCache", "Location inside the user's Unity project"),
        new("dev/unity/README.md", "Library/PackageCache", "Location inside the throwaway Unity project that the tests make"),
    ];

    /// <summary>Duplicated headings (<c>Arch.Docs.HeadingsUnique</c>).</summary>
    public static readonly DocumentException[] Headings =
    [
    ];

    /// <summary>Current values that exceed the readable size (<c>Arch.Docs.DocumentsReadable</c>). Only ever decrease.</summary>
    public static readonly DocumentSizeAllowance[] Sizes =
    [
    ];

    /// <summary>Same sentences placed in two documents on purpose (<c>Arch.Docs.NoDuplicateSentences</c>). The word is the first 30 characters of the sentence.</summary>
    public static readonly DocumentException[] DuplicateSentences =
    [
    ];

    /// <summary>Uses of 「未実装」 that are not marks (<c>Arch.Docs.UnimplementedMarked</c>).</summary>
    public static readonly DocumentException[] Unimplemented =
    [
        new("docs/ja/concepts/ubiquitous-language.md", "未実装", "Rule on how to write the column 「実装」 of the glossary"),
    ];

    /// <summary>Pairs that write each other as the authority but divide the topics (<c>Arch.Docs.AuthorityNotCircular</c>). The word is the other document.</summary>
    public static readonly DocumentException[] Authorities =
    [
    ];

    /// <summary>Words of the table 「使わない語」 that a document has to write (<c>Arch.Docs.PlainWording</c>).</summary>
    public static readonly DocumentException[] PlainWording =
    [
    ];

    /// <summary>Line numbers, absolute paths, dates and other spellings of words (<c>Arch.Docs.NoForbiddenForms</c>).</summary>
    public static readonly DocumentException[] ForbiddenForms =
    [
        new("dev/tools/UiProbe/README.md", "C:/Program", "Default install location of Chrome"),
        new("dev/unity/README.md", @"C:\Program", "Default install location of Unity"),
        new("dev/unity/README.md", "C:/Program", "Default install location of Unity"),
    ];
}
