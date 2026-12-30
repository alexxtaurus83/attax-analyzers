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
public class AttaxAnalyzerTests
{
    private const string Stubs = @"
using System;

namespace UnityEngine
{
    public class Object
    {
        public string name { get; set; }
        public static T Instantiate<T>(T original) where T : Object => null;
        public static T Instantiate<T>(T original, Transform parent) where T : Object => null;
        public static T FindObjectOfType<T>() where T : Object => null;
        public static T[] FindObjectsByType<T>() where T : Object => null;
    }
    public enum KeyCode { Escape }
    public static class Input
    {
        public static bool GetKeyDown(KeyCode key) => false;
        public static bool anyKeyDown => false;
    }
    public class GameObject : Object
    {
        public static GameObject Find(string name) => null;
        public static GameObject FindWithTag(string tag) => null;
        public static GameObject FindGameObjectWithTag(string tag) => null;
        public static GameObject[] FindGameObjectsWithTag(string tag) => null;
        public T GetComponent<T>() => default;
        public T AddComponent<T>() where T : Component => default;
    }
    public class Component : Object
    {
        public T GetComponent<T>() => default;
    }
    public class Transform : Component {}
    public class MonoBehaviour : Component {}
    public class WaitForSeconds { public WaitForSeconds(float s) {} }
    public class WaitForSecondsRealtime { public WaitForSecondsRealtime(float s) {} }
    public static class PlayerPrefs
    {
        public static void SetInt(string k, int v) {}
        public static void DeleteKey(string k) {}
        public static void Save() {}
    }
    public static class Time { public static float timeScale { get; set; } }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class RequireComponent : Attribute { public RequireComponent(Type t) {} }
}

namespace SavableObservable
{
    public interface ISharedSingleton {}
    public class NonSavedAttribute : Attribute {}
    public class ObservableVariable<T> { public T Value { get; set; } }
    public class ObservableList<T>
    {
        public System.Collections.Generic.List<T> Value { get; } = new();
        public void Add(T item) => Value.Add(item);
    }
    public abstract class BaseObservableDataModel : UnityEngine.MonoBehaviour
    {
        protected virtual void EnsureFieldsInitialized() {}
        protected virtual void OnValidate() {}
        protected virtual void OnDestroy() {}
    }
    public interface IObservablePresenter {}
    public abstract class BaseObservablePresenter<M> : UnityEngine.MonoBehaviour, IObservablePresenter where M : BaseObservableDataModel
    {
        protected virtual void InitializePresenter() {}
    }
    public abstract class BaseLogic : UnityEngine.MonoBehaviour, ISharedSingleton {}
    public abstract class BaseLogic<M, P> : BaseLogic where M : BaseObservableDataModel where P : BaseObservablePresenter<M> {}
    public static class Services
    {
        public static T Get<T>() => default;
        public static M GetModel<M>() where M : BaseObservableDataModel => default;
        public static void TryRegister(object s) {}
        public static void Unregister(object s) {}
    }
    [AttributeUsage(AttributeTargets.Method)]
    public class ObservableHandlerAttribute : Attribute { public bool InvokeOnBind { get; set; } public ObservableHandlerAttribute(string f) {} }
}

namespace DG.Tweening
{
    public class Tween {}
    public static class TweenExtensions
    {
        public static Tween Play(this Tween t) => t;
        public static Tween SetLink(this Tween t, object go) => t;
        public static Tween OnKill(this Tween t, Action cb) => t;
    }
    public static class DOTween
    {
        public static float timeScale { get; set; }
        public static Tween Sequence() => new Tween();
    }
}

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class LocalizedTextAttribute : Attribute {}
[AttributeUsage(AttributeTargets.Class)]
public sealed class AvoidInPresenterInitAttribute : Attribute {}

[AvoidInPresenterInit]
public class ResourceStoreService : UnityEngine.MonoBehaviour, SavableObservable.ISharedSingleton {}
[AvoidInPresenterInit]
public class JsonDataStoreService : UnityEngine.MonoBehaviour, SavableObservable.ISharedSingleton {}
";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        string assemblyName = "Game.Unity",
        string[]? preprocessorSymbols = null,
        string? configJson = null)
    {
        var parseOptions = preprocessorSymbols is { Length: > 0 }
            ? CSharpParseOptions.Default.WithPreprocessorSymbols(preprocessorSymbols)
            : CSharpParseOptions.Default;

        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(Stubs, parseOptions, path: "Stubs.cs"),
            CSharpSyntaxTree.ParseText(source, parseOptions, path: "Assets/Scripts/Sample.cs")
        };

        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        };

        var runtimeDir = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var sysRuntime = System.IO.Path.Combine(runtimeDir, "System.Runtime.dll");
        if (System.IO.File.Exists(sysRuntime))
            references.Add(MetadataReference.CreateFromFile(sysRuntime));

        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new AttaxModelAndArchitectureAnalyzer(),
            new AttaxAnimationAndLifecycleAnalyzer(),
            new AttaxLocalizationAnalyzer(),
            new AttaxTestAnalyzer(),
            new AttaxUnityPerformanceAnalyzer());

        var opts = new CompilationWithAnalyzersOptions(
            TestConfigHelper.CreateAnalyzerOptions(configJson),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: false);

        var diags = await compilation.WithAnalyzers(analyzers, opts).GetAnalyzerDiagnosticsAsync();
        return diags.Where(d => !d.IsSuppressed).ToImmutableArray();
    }

    [Test]
    public async Task Attax001_And_Attax008_CheckModels()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using SavableObservable;
public class TransientDataModel : BaseObservableDataModel
{
    public ObservableVariable<int> missingNonSaved;
    [NonSaved] public ObservableVariable<int> okField;
    public void BadMethod() {}
    protected override void OnValidate() { base.OnValidate(); }
}
[SuppressMessage(""Attax"", ""ATTAX001"", Justification = ""persisted"")]
public class PersistedWithAnnotationDataModel : BaseObservableDataModel
{
    public ObservableVariable<int> persisted;
}
public class PlayerSettingsDataModel : BaseObservableDataModel
{
    public ObservableVariable<int> noLongerExemptByName;
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX001"), Is.EqualTo(2));
        Assert.That(diags.Count(d => d.Id == "ATTAX008"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax002_And_Attax003_CheckGetComponentAndRequireComponent()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
using UnityEngine;
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
[RequireComponent(typeof(ResourceStoreService))]
public class MyPresenter : BaseObservablePresenter<MyModel>
{
    void Test()
    {
        var r = GetComponent<ResourceStoreService>();
        var ok = GetComponent<ResourceStoreService>(); // attax-analyzer: allow ATTAX002
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX002"), Is.EqualTo(1));
        Assert.That(diags.Count(d => d.Id == "ATTAX003"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax004_005_006_CheckDoTweenRules()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
using DG.Tweening;
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
public class MyPresenter : BaseObservablePresenter<MyModel>
{
    void Animate()
    {
        DOTween.Sequence().Play().OnKill(() => {});
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX004"), Is.EqualTo(3));
        Assert.That(diags.Count(d => d.Id == "ATTAX005"), Is.EqualTo(1));
        Assert.That(diags.Count(d => d.Id == "ATTAX006"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax007_FlagsResourceStoreInInitializePresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
public class MyPresenter : BaseObservablePresenter<MyModel>
{
    protected override void InitializePresenter()
    {
        base.InitializePresenter();
        var s = Services.Get<ResourceStoreService>();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX007"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax002_Strict_FlagsHelpersLocalsAndAddComponent_RequiresSuppressionOnPoolBridge()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using SavableObservable;
using UnityEngine;
public class HelperFx
{
    public void Run(GameObject go)
    {
        var c = go.GetComponent<Transform>();
        go.AddComponent<Transform>();
    }
}
public class GameObjectPoolService : MonoBehaviour, ISharedSingleton
{
    [SuppressMessage(""Attax"", ""ATTAX002"", Justification = ""Addressables bridge"")]
    private T GetComponentCached<T>(GameObject go) where T : Component => go.GetComponent<T>();

    public T UnannotatedBridge<T>(GameObject go) where T : Component => go.GetComponent<T>();
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX002"), Is.EqualTo(3));
        Assert.That(diags.Where(d => d.Id == "ATTAX002").Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1),
            Is.EquivalentTo(new[] { 9, 10, 18 }));
    }

    [Test]
    public async Task Attax003_FlagsSingletonRequireComponent_UnlessSuppressed()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using UnityEngine;
[RequireComponent(typeof(ResourceStoreService))]
public class SharedScriptsService : MonoBehaviour {}

[SuppressMessage(""Attax"", ""ATTAX003"", Justification = ""owns sibling singleton"")]
[RequireComponent(typeof(ResourceStoreService))]
public class AnnotatedHost : MonoBehaviour {}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX003"), Is.EqualTo(1));
        Assert.That(diags.Single(d => d.Id == "ATTAX003").GetMessage(), Does.Contain("SharedScriptsService"));
    }

    [Test]
    public async Task Attax005_006_FlagTweenExtensions_UnlessSuppressed()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using DG.Tweening;
public class DOTweenExtensions
{
    public void Bad(Tween t) { t.Play().OnKill(() => {}); }
    [SuppressMessage(""Attax"", ""ATTAX005"", Justification = ""helper"")]
    [SuppressMessage(""Attax"", ""ATTAX006"", Justification = ""helper"")]
    public void Good(Tween t) { t.Play().OnKill(() => {}); }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX005"), Is.EqualTo(1));
        Assert.That(diags.Count(d => d.Id == "ATTAX006"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax007_UsesAvoidInPresenterInitMarker_AndRespectsSuppressMessage()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using SavableObservable;
public class UnmarkedStore : UnityEngine.MonoBehaviour, ISharedSingleton {}
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
public class PlayerChipPresenter : BaseObservablePresenter<MyModel>
{
    protected override void InitializePresenter()
    {
        base.InitializePresenter();
        var flagged = Services.Get<ResourceStoreService>();
        var ok = Services.Get<UnmarkedStore>();
    }
}
public class SuppressedPresenter : BaseObservablePresenter<MyModel>
{
    [SuppressMessage(""Attax"", ""ATTAX007"", Justification = ""known late init"")]
    protected override void InitializePresenter()
    {
        base.InitializePresenter();
        var ok = Services.Get<ResourceStoreService>();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX007"), Is.EqualTo(1));
        Assert.That(diags.Single(d => d.Id == "ATTAX007").GetMessage(), Does.Contain("PlayerChipPresenter"));
    }

    [Test]
    public async Task Attax009_FlagsNonPresenterAccessingPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
public class MyPresenter : BaseObservablePresenter<MyModel> { public void Ping() {} }
public static class PresenterRegistry
{
    private static MyPresenter _cached;
    public static void Call(MyPresenter p)
    {
        MyPresenter local = p;
        local.Ping();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX009"), Is.EqualTo(4));
    }

    [Test]
    public async Task Attax009_FlagsPresenterInConstructorAndIndexer()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { [NonSaved] public ObservableVariable<int> x; }
public class MyPresenter : BaseObservablePresenter<MyModel> {}
public class Holder
{
    public Holder(MyPresenter p) {}
    public int this[MyPresenter p] => 0;
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX009"), Is.EqualTo(2));
    }

    [Test]
    public async Task Attax002_IgnoresListFind_FlagsUnityFindMethods()
    {
        var diags = await AnalyzeAsync(@"
using System.Collections.Generic;
using UnityEngine;
public class Searcher
{
    public void Run(List<int> items)
    {
        var found = items.Find(x => x > 0);
        var a = GameObject.Find(""Player"");
        var b = GameObject.FindWithTag(""Player"");
        var c = GameObject.FindGameObjectsWithTag(""Enemy"");
        var d = Object.FindObjectsByType<Transform>();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX002"), Is.EqualTo(4));
    }

    [Test]
    public async Task Attax002_FlagsGetComponentInsideUnityEditorBlock()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class EditorOnlyCaller : MonoBehaviour
{
#if UNITY_EDITOR
    private void Reset()
    {
        var t = GetComponent<Transform>();
    }
#endif
}
", preprocessorSymbols: new[] { "UNITY_EDITOR" });
        Assert.That(diags.Count(d => d.Id == "ATTAX002"), Is.EqualTo(1));
    }

    [Test]
    public async Task Tattax001_To_007_FlagViolationsInCompilation_AndRespectAnnotations()
    {
        const string source = @"
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using DG.Tweening;
using SavableObservable;
using UnityEngine;

public class MyModel : BaseObservableDataModel
{
    [NonSaved] public ObservableList<int> items;
}
public class MyPresenter : BaseObservablePresenter<MyModel> {}
public class MyLogic : BaseLogic<MyModel, MyPresenter> {}

public class BadTests
{
    public async Task Run(GameObject go, MyModel m)
    {
        Thread.Sleep(10);
        await Task.Delay(10);
        var w1 = new WaitForSeconds(1f);
        var w2 = new WaitForSecondsRealtime(1f);

        PlayerPrefs.SetInt(""k"", 1);
        Time.timeScale = 2f;
        DOTween.timeScale = 2f;

        var svc = new MyLogic();
        Services.TryRegister(svc);
        Services.Unregister(svc);

        var name = go?.name;
        var m2 = Services.Get<MyModel>();
        var p2 = Services.Get<MyPresenter>();
        m.items.Value.Add(42);
        m.items.Value[0] = 99;
    }
}

public class TestServiceScope
{
    public void Unannotated(MyLogic svc)
    {
        Services.TryRegister(svc);
    }

    [SuppressMessage(""Attax"", ""TATTAX004"", Justification = ""scope helper"")]
    public void Annotated(MyLogic svc)
    {
        Services.TryRegister(svc);
        Services.Unregister(svc);
    }
}

public class PrefsSandbox
{
    public void Unannotated() => PlayerPrefs.DeleteKey(""k"");

    [SuppressMessage(""Attax"", ""TATTAX002"", Justification = ""sandbox helper"")]
    public void Annotated() => PlayerPrefs.DeleteKey(""k"");
}
";

        var testDiags = await AnalyzeAsync(source, assemblyName: "Game.EditModeTests");
        Assert.That(testDiags.Count(d => d.Id == "TATTAX001"), Is.EqualTo(4));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX002"), Is.EqualTo(2));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX003"), Is.EqualTo(2));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX004"), Is.EqualTo(3));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX005"), Is.EqualTo(1));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX006"), Is.EqualTo(2));
        Assert.That(testDiags.Count(d => d.Id == "TATTAX007"), Is.EqualTo(2));
    }

    [Test]
    public async Task Tattax005_FlagsCoalesceOnUnityObjectInTests()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class Poco { }
public class EditorHelper
{
    GameObject cached;
    public GameObject Pick(GameObject a, GameObject b, Poco p, Poco q)
    {
        cached ??= a;
        var ok = p ?? q;
        var flagged = a ?? b;
        var allowed = a ?? b; // attax-analyzer: allow TATTAX005
        return flagged;
    }
}
", assemblyName: "Game.EditModeTests");
        Assert.That(diags.Count(d => d.Id == "TATTAX005"), Is.EqualTo(2));
    }

    [Test]
    public async Task EditorAssembly_IsAnalyzedByAttaxTestAnalyzer()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class EditorHelper
{
    public string GetName(GameObject go) => go?.name;
}
", assemblyName: "Assembly-CSharp-Editor");
        Assert.That(diags.Count(d => d.Id == "TATTAX005"), Is.EqualTo(1));
    }

    [Test]
    public async Task Unity001_FlagsInstantiate_RequiresSuppressionOnPoolService()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using SavableObservable;
using UnityEngine;
public class Spawner : MonoBehaviour
{
    public void Spawn(GameObject prefab, Transform parent)
    {
        var a = Instantiate(prefab);
        var b = Object.Instantiate<GameObject>(prefab, parent);
        var c = Instantiate(prefab); // attax-analyzer: allow UNITY001
    }
}
public class UnannotatedPool : MonoBehaviour, ISharedSingleton
{
    public void PreCreate(GameObject prefab) { Instantiate(prefab); }
}
[SuppressMessage(""Attax"", ""UNITY001"", Justification = ""pool owns instantiation"")]
public class AnnotatedPool : MonoBehaviour, ISharedSingleton
{
    public void PreCreate(GameObject prefab) { Instantiate(prefab); }
}
");
        Assert.That(diags.Count(d => d.Id == "UNITY001"), Is.EqualTo(3));
    }

    [Test]
    public async Task Unity002_FlagsLocalParamsAllocation_IgnoresExplicitArrayAndExternalParams()
    {
        var diags = await AnalyzeAsync(@"
using System;
public class ParamsCaller
{
    private void LocalParams(params object[] args) {}
    public void Run()
    {
        LocalParams(1, ""two"");
        LocalParams(new object[] { ""a"", ""b"" });
        LocalParams(""suppressed""); // attax-analyzer: allow UNITY002
        var s = string.Format(""{0} {1}"", ""a"", ""b"");
    }
}
");
        Assert.That(diags.Count(d => d.Id == "UNITY002"), Is.EqualTo(1));
    }

    [Test]
    public async Task Unity003_FlagsObjectNameReads_IgnoresWritesAndAllowsSuppression()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class NameReader
{
    public string ReadAndWrite(GameObject go)
    {
        go.name = ""Assigned"";
        var read = go.name;
        var ok = go.name; // attax-analyzer: allow UNITY003
        return read + ok;
    }
}
");
        Assert.That(diags.Count(d => d.Id == "UNITY003"), Is.EqualTo(1));
    }

    [Test]
    public async Task Unity004_FlagsBoxingAndInterpolation_IgnoresToStringAndEnumEqualityOperator()
    {
        var diags = await AnalyzeAsync(@"
public enum ColorSide { Blue, Red }
public class BoxingSamples
{
    public void Run(int count, ColorSide a, ColorSide b)
    {
        var f = string.Format(""{0}"", count);
        var i = $""count={count}"";
        var e = a.Equals(b);
        var ok1 = $""count={count.ToString()}"";
        var ok2 = a == b;
        var ok3 = $""const={42}"";
        var ok4 = $""suppressed={count}""; // attax-analyzer: allow UNITY004
    }
}
");
        Assert.That(diags.Count(d => d.Id == "UNITY004"), Is.EqualTo(3));
    }

    [Test]
    public async Task Unity005_FlagsLegacyInput_AllowsSuppression()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class InputWatcher : MonoBehaviour
{
    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) {}
        if (Input.anyKeyDown) {} // attax-analyzer: allow UNITY005
    }
}
");
        Assert.That(diags.Count(d => d.Id == "UNITY005"), Is.EqualTo(1));
    }

    [Test]
    public async Task UnityRules_AnalyzeAllConfiguredCompilations()
    {
        const string src = @"
public class BoxSample
{
    public string Format(int n) => $""{n}"";
}
";
        Assert.That((await AnalyzeAsync(src, "Game.Online")).Count(d => d.Id == "UNITY004"), Is.EqualTo(1));
        Assert.That((await AnalyzeAsync(src, "Base.LoadPipeline")).Count(d => d.Id == "UNITY004"), Is.EqualTo(1));
        Assert.That((await AnalyzeAsync(src, "Game.ML")).Count(d => d.Id == "UNITY004"), Is.EqualTo(1));
    }

    [Test]
    public async Task Attax012_UsesLocalizedTextMarker_FieldLevelSuppressMessage_AndNoLocHeuristic()
    {
        var diags = await AnalyzeAsync(@"
using System.Diagnostics.CodeAnalysis;
using TMPro;
using SavableObservable;

namespace TMPro
{
    public class TMP_Text { public string text { get; set; } }
    public class TextMeshProUGUI : TMP_Text {}
}

public static class ConfirmSpec
{
    public static object Info([LocalizedText] string title, [LocalizedText] string message, string tag = null) => null;
}

public class DialogSpec
{
    [LocalizedText] public string Title { get; set; }
    public string InternalId { get; set; }
}

public class SampleUiLogic
{
    public ObservableVariable<string> statusText = new();
    [SuppressMessage(""Attax"", ""ATTAX012"", Justification = ""technical url"")]
    public ObservableVariable<string> serverUrlOverride = new();
    public TextMeshProUGUI label;

    public void Run(bool hasLoc)
    {
        label.text = ""Hardcoded label"";
        statusText.Value = $""Player {1} joined"";
        serverUrlOverride.Value = ""localhost-dev"";
        ConfirmSpec.Info(""Alert"", ""Something broke"", ""internal-tag"");
        _ = new DialogSpec { Title = ""Hardcoded title"", InternalId = ""not-prose-target"" };
        statusText.Value = hasLoc ? GetLoc() : ""Fallback""; // loc heuristic removed -> flagged
        label.text = ""DebugTag""; // attax-analyzer: allow ATTAX012
        label.text = ""0%"";
        label.text = string.Empty;
    }

    private string GetLoc() => """";
}
", "Game.Unity");
        Assert.That(diags.Count(d => d.Id == "ATTAX012"), Is.EqualTo(6), string.Join("\n", diags.Where(d => d.Id == "ATTAX012").Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Unity006_FlagsSynchronousTaskWaits_AllowsIsCompletedGuardAndSuppression()
    {
        var diags = await AnalyzeAsync(@"
using System.Threading.Tasks;
public class SyncWaitSamples
{
    public void Bad(Task t, Task<int> typed)
    {
        t.Wait();
        Task.WaitAll(t);
        Task.WaitAny(t);
        var a = typed.GetAwaiter().GetResult();
        var b = typed.Result;
    }

    public int Allowed(Task<int> typed)
    {
        typed.Wait(); // attax-analyzer: allow UNITY006
        if (typed.IsCompleted) return typed.Result;
        return 0;
    }
}
", "Game.Unity");
        Assert.That(diags.Count(d => d.Id == "UNITY006"), Is.EqualTo(5), string.Join("\n", diags.Select(d => d.GetMessage())));
    }
}
