using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Attax.Analyzers.Rules;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace Attax.Analyzers.Tests;

[TestFixture]
public class CustomRuleTests
{
    private const string Library = """
        namespace Engine
        {
            public static class Log { public static void Info(string s) {} public static void Warn(string s) {} public static int Level { get; set; } }
            public class Behaviour { public T Get<T>() => default; public virtual void Tick() {} }
            public class Thing { public Thing() {} public Thing(int x) {} public static event System.Action Changed; public int size; }
            public sealed class MarkAttribute : System.Attribute {}
            public interface ISave {}
        }
        namespace Ui { public class Window { public class Button {} } public class List<T> {} }
        """;

    private static string Config(string rule) => $$"""
        { "schemaVersion": 1, "projects": { "include": ["*.csproj"] }, "scopes": [{ "rules": ["*"], "include": ["**"] }], "customRules": [{{rule}}] }
        """;

    private static AttaxConfig Parse(string rule)
    {
        Assert.That(AttaxConfig.TryParse(Config(rule), out var config, out var error), Is.True, error);
        return config!;
    }

    private static CSharpCompilation Compile(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(System.IO.Path.PathSeparator)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(
            "Test",
            new[] { CSharpSyntaxTree.ParseText(source, path: "Code.cs"), CSharpSyntaxTree.ParseText(Library, path: "Library.cs") },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        return compilation;
    }

    /// <summary>Lines of Code.cs (from 1) on which the rule reports, with messages.</summary>
    private static async Task<List<(int Line, string Message)>> Run(string rule, string source)
    {
        var analyzer = new CustomRuleAnalyzer(Parse(rule).CustomRules);
        var found = await Compile(source).WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer)).GetAnalyzerDiagnosticsAsync();
        Assert.That(found.Where(d => d.Id == "AD0001"), Is.Empty, "the analyzer threw");
        return found
            .Where(d => d.Location.SourceTree?.FilePath == "Code.cs")
            .Select(d => (d.Location.GetLineSpan().StartLinePosition.Line + 1, d.GetMessage()))
            .OrderBy(d => d.Item1)
            .ToList();
    }

    private static async Task<int[]> Lines(string rule, string source) => (await Run(rule, source)).Select(d => d.Line).ToArray();

    [Test]
    public async Task Ban_Members_FindsCallsPropertiesEventsFieldsAndConstructors()
    {
        const string source = """
            using Engine;
            class A {
                void M() {
                    Log.Info("x");
                    Log.Warn("x");
                    Log.Level = 3;
                    var t = new Thing(1);
                    Thing.Changed += null;
                    t.size = 1;
                    System.Action<string> f = Log.Info;
                }
            }
            """;
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Log.*"] } }""", source), Is.EqualTo(new[] { 4, 5, 6, 10 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Log.Info"] } }""", source), Is.EqualTo(new[] { 4, 10 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Thing.new"] } }""", source), Is.EqualTo(new[] { 7 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Thing.Changed", "size"] } }""", source), Is.EqualTo(new[] { 8, 9 }));
    }

    [Test]
    public async Task Ban_Members_FindsInheritedAndOverriddenMembers_AndExtensionMethods()
    {
        const string source = """
            using Engine;
            using System.Linq;
            class A : Behaviour {
                public override void Tick() { base.Tick(); }
                void M(int[] xs) {
                    Get<A>();
                    this.Tick();
                    xs.Select(x => x)
                      .ToList();
                }
            }
            """;
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Behaviour.Get"] } }""", source), Is.EqualTo(new[] { 6 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Behaviour.Tick"] } }""", source), Is.EqualTo(new[] { 4, 7 }));
        // The report points at the banned name, also in the middle of a chain.
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["System.Linq.Enumerable.ToList"] } }""", source), Is.EqualTo(new[] { 9 }));
    }

    [Test]
    public async Task Ban_In_And_Except_NarrowByMethodTypeAndBase()
    {
        const string source = """
            using Engine;
            class PlayerView : Behaviour {
                void Update() {
                    Get<int>();
                    System.Action a = () => Get<int>();
                    void Local() { Get<int>(); }
                }
                void Start() { Get<int>(); }
                int Prop => Get<int>();
                class Nested { void Update() { new Behaviour().Get<int>(); } }
            }
            class Other { void Update() { new Behaviour().Get<int>(); } }
            """;
        const string ban = "\"ban\": { \"members\": [\"Engine.Behaviour.Get\"] }";
        Assert.That(await Lines($$"""{ "id": "T1", "title": "t", {{ban}}, "in": { "methods": ["Update"] } }""", source), Is.EqualTo(new[] { 4, 5, 6, 10, 12 }));
        Assert.That(await Lines($$"""{ "id": "T1", "title": "t", {{ban}}, "in": { "methods": ["Prop"] } }""", source), Is.EqualTo(new[] { 9 }));
        Assert.That(await Lines($$"""{ "id": "T1", "title": "t", {{ban}}, "in": { "types": ["*View"], "methods": ["Up*"] } }""", source), Is.EqualTo(new[] { 4, 5, 6, 10 }));
        Assert.That(await Lines($$"""{ "id": "T1", "title": "t", {{ban}}, "except": { "inherit": ["Engine.Behaviour"] } }""", source), Is.EqualTo(new[] { 12 }));
    }

    [Test]
    public async Task Ban_Types_FindsWrittenNames_NotUsingsVarOrNameof()
    {
        const string source = """
            using Ui;
            using B = Ui.Window.Button;
            class CoreService : Window {
                Ui.Window.Button b;
                List<int> list;
                object M() { var w = new Window(); return nameof(Window); }
                /// <see cref="Window"/>
                Window[] P => null;
            }
            class Screen { Window w; }
            """;
        Assert.That(
            await Lines("""{ "id": "T1", "title": "t", "ban": { "types": ["Ui.*"] }, "in": { "types": ["Core*"] } }""", source),
            Is.EqualTo(new[] { 3, 4, 4, 5, 6, 8 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "types": ["Button"] } }""", source), Is.EqualTo(new[] { 4 }));
    }

    [Test]
    public async Task Ban_Types_FindsAttributes()
    {
        const string source = "[Engine.Mark] class A {}";
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "types": ["Engine.MarkAttribute"] } }""", source), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public async Task Require_ChecksNameBaseAndAttribute()
    {
        const string source = """
            using Engine;
            class PlayerData : ISave {}
            [Mark] class PlayerSave : ISave {}
            [Mark] struct Wrong : ISave {}
            class Free {}
            interface Bad {}
            """;
        const string saves = "\"in\": { \"inherit\": [\"Engine.ISave\"] }";
        var names = await Run($$"""{ "id": "T1", "title": "t", "message": "{type} is a save", "require": { "name": ["*Save", "*State"] }, {{saves}} }""", source);
        Assert.That(names.Select(n => n.Line), Is.EqualTo(new[] { 2, 4 }));
        Assert.That(names[0].Message, Is.EqualTo("PlayerData is a save ('PlayerData' needs a name like *Save or *State)"));

        Assert.That(await Lines($$"""{ "id": "T1", "title": "t", "require": { "attributes": ["Mark"] }, {{saves}} }""", source), Is.EqualTo(new[] { 2 }));
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "require": { "inherit": ["ISave"] }, "in": { "attributes": ["Engine.Mark"] } }""", source), Is.Empty);
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "require": { "name": ["I*"] }, "in": { "kinds": ["interface"] } }""", source), Is.EqualTo(new[] { 6 }));
    }

    [Test]
    public async Task Message_FillsPlaceholders()
    {
        var found = await Run(
            """{ "id": "T1", "title": "t", "message": "{symbol} in {type}.{member}", "ban": { "members": ["Engine.Log.Info"] } }""",
            "class A { void M() { Engine.Log.Info(\"{0}\"); } }");
        Assert.That(found.Single().Message, Is.EqualTo("Log.Info in A.M"));
    }

    [Test]
    public async Task AllowComment_AndPragma_AndSuppressMessage_AreHonoured()
    {
        const string source = """
            using Engine;
            using System.Diagnostics.CodeAnalysis;
            class A {
                void M() {
                    Log.Info("1"); // attax-analyzer: allow T1 start-up
                    // attax-analyzer: allow T1 start-up
                    Log.Info("2");
            #pragma warning disable T1
                    Log.Info("3");
            #pragma warning restore T1
                    Log.Info("4");
                    Log.Info("5"); // attax-analyzer: allow T2
                }
                [SuppressMessage("Custom", "T1", Justification = "test")]
                void N() { Log.Info("6"); }
            }
            """;
        Assert.That(await Lines("""{ "id": "T1", "title": "t", "ban": { "members": ["Engine.Log.*"] } }""", source), Is.EqualTo(new[] { 11, 12 }));
    }

    [Test]
    public void Severity_IsTakenFromTheConfig()
    {
        static DiagnosticSeverity Of(string extra) =>
            Parse($$"""{ "id": "T1", "title": "t"{{extra}}, "ban": { "members": ["X"] } }""").CustomRules.Single().Descriptor.DefaultSeverity;
        Assert.That(Of(""), Is.EqualTo(DiagnosticSeverity.Warning));
        Assert.That(Of(""", "severity": "error" """), Is.EqualTo(DiagnosticSeverity.Error));
        Assert.That(Of(""", "severity": "info" """), Is.EqualTo(DiagnosticSeverity.Info));
    }

    [TestCase("""{ "title": "t", "ban": { "members": ["X"] } }""", "customRules[0].id")]
    [TestCase("""{ "id": "1T", "title": "t", "ban": { "members": ["X"] } }""", "Invalid rule ID")]
    [TestCase("""{ "id": "T1", "title": "t" }""", "either 'ban' or 'require'")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": { "members": ["X"] }, "require": { "name": ["X"] } }""", "either 'ban' or 'require'")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": {} }""", "needs 'members' or 'types'")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": { "member": ["X"] } }""", "Unknown key 'customRules[0].ban.member'")]
    [TestCase("""{ "id": "T1", "title": "t", "severity": "high", "ban": { "members": ["X"] } }""", "severity")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": { "members": ["X"] }, "in": {} }""", "is empty")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": { "members": ["X"] }, "in": { "kinds": ["klass"] } }""", "Unknown kind")]
    [TestCase("""{ "id": "T1", "title": "t", "require": { "name": ["X"] }, "in": { "methods": ["M"] } }""", "only with 'ban'")]
    [TestCase("""{ "id": "T1", "title": "t", "ban": { "members": ["X"] } }, { "id": "t1", "title": "t", "ban": { "members": ["X"] } }""", "Duplicate")]
    public void BadRule_GivesAClearError(string rule, string expected)
    {
        Assert.That(AttaxConfig.TryParse(Config(rule), out _, out var error), Is.False);
        Assert.That(error, Does.Contain(expected));
    }

    [Test]
    public void UnknownRootKey_IsAnError_AndLibrariesIsOptional()
    {
        const string start = """{ "schemaVersion": 1, "projects": { "include": ["*"] }, "scopes": []""";
        Assert.That(AttaxConfig.TryParse(start + ", \"customRule\": [] }", out _, out var error), Is.False);
        Assert.That(error, Does.Contain("customRule"));
        Assert.That(AttaxConfig.TryParse(start + " }", out var config, out _), Is.True);
        Assert.That(config!.Libraries.Tween, Is.Empty);
        Assert.That(config.CustomRules, Is.Empty);
    }

    [TestCase("Engine.Log", true)]
    [TestCase("Engine.Log.Info", true)]
    [TestCase("Engine.Thing.new", true)]
    [TestCase("Engine.Mark", true)]
    [TestCase("Ui.List", true)]
    [TestCase("Ui.Window.Button", true)]
    [TestCase("System.Linq", true)]
    [TestCase("Engine.Lgo", false)]
    [TestCase("Engine.Log.Inf", false)]
    public void Exists_FindsTypos(string name, bool expected) =>
        Assert.That(CustomRuleNames.Exists(Compile("class A {}"), name), Is.EqualTo(expected));

    [TestCase("Engine.Log.*", "Engine.Log")]
    [TestCase("Engine.Log.Inf*", "Engine.Log")]
    [TestCase("Engine.Log.Info", "Engine.Log.Info")]
    [TestCase("*Service", null)]
    [TestCase("Info", null)]
    [TestCase("*.Log.Info", null)]
    public void CheckableName_IsThePartBeforeTheStar(string pattern, string? expected) =>
        Assert.That(new NamePattern(pattern).CheckableName, Is.EqualTo(expected));
}
