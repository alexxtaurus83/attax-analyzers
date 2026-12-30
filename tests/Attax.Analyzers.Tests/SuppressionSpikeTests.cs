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
public class SuppressionSpikeTests
{
    private const string Stubs = @"
using System;
using System.Diagnostics.CodeAnalysis;

namespace UnityEngine
{
    public class Object {}
    public class Component : Object
    {
        public T GetComponent<T>() => default;
    }
    public class MonoBehaviour : Component {}
    public class GameObject : Object
    {
        public T GetComponent<T>() => default;
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class RequireComponent : Attribute { public RequireComponent(Type t) {} }
}

namespace SavableObservable
{
    public interface ISharedSingleton {}
    public class NonSavedAttribute : Attribute {}
    public class ObservableVariable<T> { public T Value { get; set; } }
    public abstract class BaseObservableDataModel : UnityEngine.MonoBehaviour {}
}

public class SomeSingleton : UnityEngine.MonoBehaviour, SavableObservable.ISharedSingleton {}
";

    private static List<MetadataReference> BaseReferences()
    {
        var refs = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        };
        var runtimeDir = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var dll in new[] { "System.Runtime.dll", "System.Diagnostics.Debug.dll" })
        {
            var p = System.IO.Path.Combine(runtimeDir, dll);
            if (System.IO.File.Exists(p))
                refs.Add(MetadataReference.CreateFromFile(p));
        }
        return refs;
    }

    private static async Task<ImmutableArray<Diagnostic>> RunWithOptionsAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        string assemblyName = "Game.Unity",
        bool reportSuppressed = false)
    {
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(Stubs, path: "Stubs.cs"),
            CSharpSyntaxTree.ParseText(source, path: "Sample.cs")
        };

        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            BaseReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var opts = new CompilationWithAnalyzersOptions(
            options: TestConfigHelper.CreateAnalyzerOptions(),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: reportSuppressed);

        return await compilation
            .WithAnalyzers(ImmutableArray.Create(analyzer), opts)
            .GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    public async Task Spike_SuppressMessage_OnType_And_OnMethod_AreHonoured()
    {
        var source = @"
using System.Diagnostics.CodeAnalysis;
using UnityEngine;

[SuppressMessage(""Attax"", ""ATTAX002"", Justification = ""type level"")]
public class TypeSuppressed : MonoBehaviour
{
    void Go(GameObject go) { go.GetComponent<Component>(); }
}

public class MethodSuppressed : MonoBehaviour
{
    [SuppressMessage(""Attax"", ""ATTAX002"", Justification = ""method level"")]
    void Suppressed(GameObject go) { go.GetComponent<Component>(); }

    void Unsuppressed(GameObject go) { go.GetComponent<Component>(); }
}
";
        var active = await RunWithOptionsAsync(source, new AttaxModelAndArchitectureAnalyzer(), reportSuppressed: false);
        var active002 = active.Where(d => d.Id == "ATTAX002" && !d.IsSuppressed).ToList();
        Assert.That(active002.Count, Is.EqualTo(1), "Expected only Unsuppressed() to report ATTAX002");

        var all = await RunWithOptionsAsync(source, new AttaxModelAndArchitectureAnalyzer(), reportSuppressed: true);
        Assert.That(all.Count(d => d.Id == "ATTAX002" && d.IsSuppressed), Is.EqualTo(2));
    }

    [Test]
    public async Task Spike_SuppressMessage_OnType_CoversAttributeUsageDiagnostic_Attax003()
    {
        var source = @"
using System.Diagnostics.CodeAnalysis;
using UnityEngine;

[SuppressMessage(""Attax"", ""ATTAX003"", Justification = ""owns required singleton"")]
[RequireComponent(typeof(SomeSingleton))]
public class AllowedHost : MonoBehaviour {}

[RequireComponent(typeof(SomeSingleton))]
public class DisallowedHost : MonoBehaviour {}
";
        var active = await RunWithOptionsAsync(source, new AttaxModelAndArchitectureAnalyzer(), reportSuppressed: false);
        var active003 = active.Where(d => d.Id == "ATTAX003" && !d.IsSuppressed).ToList();
        Assert.That(active003.Count, Is.EqualTo(1), $"Got: {string.Join("; ", active003.Select(d => d.GetMessage()))}");
        Assert.That(active003[0].GetMessage(), Does.Contain("DisallowedHost"));
    }

    [Test]
    public async Task Spike_AssemblyLevel_GlobalSuppressions_Work()
    {
        var source = @"
using System.Diagnostics.CodeAnalysis;
using UnityEngine;

[assembly: SuppressMessage(""Attax"", ""ATTAX002"", Scope = ""member"", Target = ""~M:GlobalTarget.Go(UnityEngine.GameObject)"", Justification = ""global"")]

public class GlobalTarget : MonoBehaviour
{
    public void Go(GameObject go) { go.GetComponent<Component>(); }
}

public class UnsuppressedTarget : MonoBehaviour
{
    public void Go(GameObject go) { go.GetComponent<Component>(); }
}
";
        var active = await RunWithOptionsAsync(source, new AttaxModelAndArchitectureAnalyzer(), reportSuppressed: false);
        var active002 = active.Where(d => d.Id == "ATTAX002" && !d.IsSuppressed).ToList();
        Assert.That(active002.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task Spike_SuppressMessage_OnField_HonouredViaCustomHelper_Attax012()
    {
        var source = @"
using System.Diagnostics.CodeAnalysis;
using SavableObservable;

public class MyModel : BaseObservableDataModel
{
    [SuppressMessage(""Attax"", ""ATTAX012"", Justification = ""technical token"")]
    [NonSaved]
    public ObservableVariable<string> customToken = new();

    [NonSaved]
    public ObservableVariable<string> proseField = new();
}

public class Writer
{
    public void Run(MyModel m)
    {
        m.customToken.Value = ""some-technical-token"";
        m.proseField.Value = ""Hardcoded prose"";
    }
}
";
        var active = await RunWithOptionsAsync(source, new AttaxLocalizationAnalyzer(), reportSuppressed: false);
        var active012 = active.Where(d => d.Id == "ATTAX012" && !d.IsSuppressed).ToList();
        // Custom SuppressionHelper.IsSuppressedOnSymbol suppresses customToken while proseField still fires.
        Assert.That(active012.Count, Is.EqualTo(1));
        Assert.That(active012[0].GetMessage(), Does.Contain("Hardcoded prose"));
    }

    [Test]
    public async Task Spike_CrossAssembly_MarkerAttribute_VisibleBySimpleName()
    {
        var markerSource = @"
using System;
[AttributeUsage(AttributeTargets.Class)]
public sealed class AvoidInPresenterInitAttribute : Attribute {}

[AvoidInPresenterInit]
public class MarkerTargetService {}
";
        var markerComp = CSharpCompilation.Create(
            "BaseAssembly",
            new[] { CSharpSyntaxTree.ParseText(markerSource, path: "Markers.cs") },
            BaseReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var consumerSource = @"
public class Consumer
{
    public void Use(MarkerTargetService s) {}
}
";
        var consumerComp = CSharpCompilation.Create(
            "Game.Unity",
            new[] { CSharpSyntaxTree.ParseText(consumerSource, path: "Consumer.cs") },
            BaseReferences().Append(markerComp.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var targetType = consumerComp.GetTypeByMetadataName("MarkerTargetService");
        Assert.That(targetType, Is.Not.Null);
        Assert.That(SuppressionHelper.HasAttribute(targetType!, null, "AvoidInPresenterInit"), Is.True);
    }
}
