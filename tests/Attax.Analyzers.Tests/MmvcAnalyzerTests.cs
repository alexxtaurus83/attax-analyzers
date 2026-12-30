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
public class MmvcAnalyzerTests
{
    private const string Stubs = @"
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class Object
    {
        public static T FindObjectOfType<T>() where T : Object => null;
    }
    public class Component : Object
    {
        public T GetComponent<T>() => default;
    }
    public class MonoBehaviour : Component {}
    public class GameObject : Object {}
    [AttributeUsage(AttributeTargets.Field)]
    public class SerializeField : Attribute {}
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class RequireComponent : Attribute
    {
        public RequireComponent(Type requiredComponent) {}
    }
    public class RuntimeInitializeOnLoadMethodAttribute : Attribute {}
}

namespace UnityEngine.UI
{
    public class Button {}
    public class Slider {}
}

namespace UnityEngine.Scripting
{
    public class PreserveAttribute : Attribute {}
}

namespace SavableObservable
{
    public interface ISharedSingleton {}
    public class ObservableVariable<T> { public T Value { get; set; } public bool Set(T value) => true; }
    public sealed class ObservableEvent<T> { public void Fire(T value) {} }
    public interface IMmvcEvent {}
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class EventHandlerAttribute : UnityEngine.Scripting.PreserveAttribute {}
    [AttributeUsage(AttributeTargets.All)]
    public sealed class AllowNullGuardAttribute : Attribute { public AllowNullGuardAttribute(string reason) {} }
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public class NonSavedAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Field)]
    public class NotifyOnSameValueAttribute : Attribute {}
    public class ObservableList<T> { public List<T> Value { get; } = new(); public void Add(T item) {} public T this[int index] { get => Value[index]; set {} } }
    public abstract class BaseObservableDataModel : UnityEngine.MonoBehaviour
    {
        protected virtual void Awake() {}
        protected virtual void OnDestroy() {}
        protected virtual void Reset() {}
        protected virtual void OnValidate() {}
    }
    public interface IObservablePresenter {}
    public abstract class BaseObservablePresenter<M> : UnityEngine.MonoBehaviour, IObservablePresenter where M : BaseObservableDataModel
    {
        protected virtual void InitializePresenter() {}
        protected virtual void Awake() {}
        protected virtual void OnDestroy() {}
        public M GetModel() => null;
    }
    public abstract class BaseLogic : UnityEngine.MonoBehaviour, ISharedSingleton
    {
        protected virtual void Awake() {}
        protected virtual void OnDestroy() {}
    }
    public abstract class BaseLogic<M, P> : BaseLogic
        where M : BaseObservableDataModel
        where P : BaseObservablePresenter<M>
    {
        public M GetModel() => null;
    }
    public abstract class ObservablePresenterWithLogic<M, LO> : BaseObservablePresenter<M>
        where M : BaseObservableDataModel
        where LO : BaseLogic
    {
        protected LO GetLogic() => null;
    }
    public abstract class LoaderWithModel<M> : UnityEngine.MonoBehaviour where M : BaseObservableDataModel { public M GetModel() => null; }
    public static class Services
    {
        public static T Get<T>() => default;
        public static M GetModel<M>() where M : BaseObservableDataModel => default;
        public static void Publish<TEvent>(in TEvent evt) where TEvent : struct, IMmvcEvent {}
        public static IDisposable Subscribe<TEvent>(UnityEngine.Component subscriber, Action<TEvent> handler) where TEvent : struct, IMmvcEvent => null;
    }
    [AttributeUsage(AttributeTargets.Field)]
    public class AutoBindAttribute : Attribute
    {
        public string Command { get; set; }
        public AutoBindAttribute(string fieldName) {}
    }
    [AttributeUsage(AttributeTargets.Method)]
    public class ObservableHandlerAttribute : Attribute
    {
        public bool InvokeOnBind { get; set; }
        public ObservableHandlerAttribute(string fieldName) {}
    }
    [AttributeUsage(AttributeTargets.Field)]
    public class ClickCommandAttribute : Attribute
    {
        public ClickCommandAttribute(string methodName) {}
    }
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Field)]
    public class AutoStaticsCleanupAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Field)]
    public class NoAutoStaticsCleanupAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property)]
    public class StaticByDesignAttribute : Attribute { public StaticByDesignAttribute(string reason) {} }
}
";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source, string assemblyName = "TestGameAssembly")
    {
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(Stubs),
            CSharpSyntaxTree.ParseText(source)
        };

        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(List<>).Assembly.Location),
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
            new MmvcClassDeclarationAnalyzer(),
            new MmvcMemberAndInvocationAnalyzer(),
            new MmvcEventAndNullGuardAnalyzer());

        // Analyzer exceptions fail the test instead of being swallowed as AD0001.
        var exceptions = new List<string>();
        var options = new CompilationWithAnalyzersOptions(
            TestConfigHelper.CreateAnalyzerOptions(),
            (ex, analyzer, _) => { lock (exceptions) exceptions.Add($"{analyzer.GetType().Name}: {ex}"); },
            concurrentAnalysis: false,
            logAnalyzerExecutionTime: false);
        var withAnalyzers = compilation.WithAnalyzers(analyzers, options);
        var result = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        Assert.That(exceptions, Is.Empty, string.Join("\n", exceptions));
        return result;
    }

    [Test]
    public void ConfigExclusion_SkipsSavableObservableProject()
    {
        Assert.That(AttaxConfig.TryParse(TestConfigHelper.DefaultConfigJson, out var cfg, out var err), Is.True, err);
        Assert.That(cfg!.Projects.IsMatch("com.evialdev.savableobservable.Runtime.csproj"), Is.False);
        Assert.That(cfg.Projects.IsMatch("TestGameAssembly.csproj"), Is.True);
    }

    [Test]
    public async Task Mmvc001_FlagsModelOrPresenterImplementingISharedSingleton()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class BadModel : BaseObservableDataModel, ISharedSingleton { public int x; }
public interface IBadService : ISharedSingleton {}
");
        Assert.That(diags.Count(d => d.Id == "MMVC001"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc002_FlagsServicesGetForModelOrPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { public int x; }
public class MyPresenter : BaseObservablePresenter<MyModel> { public void Render() {} }
public class CallerService : UnityEngine.MonoBehaviour, ISharedSingleton
{
    void Test()
    {
        var m = Services.Get<MyModel>();
        var p = Services.Get<MyPresenter>();
        var ok = Services.GetModel<MyModel>();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC002"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc003_FlagsLogicReferencingPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { public int x; }
public class MyPresenter : BaseObservablePresenter<MyModel> { public void Render() {} }
public class MyLogic : BaseLogic<MyModel, MyPresenter>
{
    private MyPresenter _p;
    void Test() { var p = GetComponent<MyPresenter>(); _p.Render(); }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC003"), Is.GreaterThanOrEqualTo(3));
    }

    [Test]
    public async Task Mmvc004_FlagsInitializePresenterWithoutBaseFirst()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { public int x; }
public class BadPresenter : BaseObservablePresenter<MyModel>
{
    protected override void InitializePresenter()
    {
        int x = 1;
        base.InitializePresenter();
    }
}
public class GoodPresenter : BaseObservablePresenter<MyModel>
{
    protected override void InitializePresenter()
    {
        base.InitializePresenter();
        int x = 1;
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC004"), Is.EqualTo(1));
    }

    [Test]
    public async Task Mmvc006_FlagsStaticOnSingletonAndAllowsStaticByDesign()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyService : UnityEngine.MonoBehaviour, ISharedSingleton
{
    public static void Bad() {}
    [StaticByDesign(""ok"")]
    public static void Good() {}
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC006"), Is.EqualTo(1));
    }

    [Test]
    public async Task Mmvc007_FlagsNullPropagationOnUnityObject_AllowsCommentAndPoco()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class Poco { public string Name; }
public class TestMono : MonoBehaviour
{
    void Test(MonoBehaviour m, Poco p)
    {
        var a = m?.name;
        var b = m?.name; // mmvc-guard: allow MMVC007
        var c = p?.Name;
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC007"), Is.EqualTo(1));
    }

    [Test]
    public async Task Mmvc007_FlagsCoalesceOnUnityObject_AllowsCommentAndPoco()
    {
        var diags = await AnalyzeAsync(@"
using UnityEngine;
public class Poco { public string Name; }
public class TestMono : MonoBehaviour
{
    GameObject cached;
    void Test(GameObject a, GameObject b, Poco p, Poco q)
    {
        var x = a ?? b;
        cached ??= a;
        var z = p ?? q;
        var y = a ?? b; // mmvc-guard: allow MMVC007
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC007"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc008_FlagsBadSingletonNames()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel { public int x; }
public class MyPresenter : BaseObservablePresenter<MyModel> { public void Render() {} }
public class MyBadController : BaseLogic<MyModel, MyPresenter> {}
public class MyBadHelper : UnityEngine.MonoBehaviour, ISharedSingleton {}
public class GoodLogic : BaseLogic<MyModel, MyPresenter> {}
public class GoodService : UnityEngine.MonoBehaviour, ISharedSingleton {}
");
        Assert.That(diags.Count(d => d.Id == "MMVC008"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc009_FlagsLifecycleHidingOrMissingBase()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel
{
    public int x;
    void Awake() {}
    protected override void OnDestroy() {}
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC009"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc010_FlagsRequireComponentForModelLogicLoaderOnPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
using UnityEngine;
public class MyModel : BaseObservableDataModel { public int x; }
[RequireComponent(typeof(MyModel))]
public class MyPresenter : BaseObservablePresenter<MyModel> { public void Render() {} }
");
        Assert.That(diags.Count(d => d.Id == "MMVC010"), Is.EqualTo(1));
    }

    [Test]
    public async Task Mmvc011_And_Mmvc012_ValidateBindingsAndClickCommands()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
using UnityEngine.UI;
using UnityEngine.Scripting;
public class MyModel : BaseObservableDataModel
{
    public ObservableVariable<float> volume;
}
public class MyLogic : BaseLogic<MyModel, MyPresenter>
{
    public void SetVolume(float v) {}
    public void OnMissingPreserve() {}
    [Preserve] public void OnGoodClick() {}
}
public class MyPresenter : ObservablePresenterWithLogic<MyModel, MyLogic>
{
    [AutoBind(nameof(MyModel.volume), Command = nameof(MyLogic.SetVolume))]
    private Slider _slider;
    [AutoBind(""missingField"")]
    private Slider _badSlider;
    [ClickCommand(nameof(MyLogic.OnMissingPreserve))]
    private Button _badBtn;
    [ClickCommand(nameof(MyLogic.OnGoodClick))]
    private Button _goodBtn;
    [ObservableHandler(nameof(MyModel.volume))]
    private void OnVolChanged(float v) {}
    [ObservableHandler(nameof(MyModel.volume))]
    private void OnVolBad(float v) { GetLogic(); }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC011"), Is.EqualTo(1));
        Assert.That(diags.Count(d => d.Id == "MMVC012"), Is.EqualTo(1));
    }

    [Test]
    public async Task Mmvc013_FlagsDirectObservableListValueMutation()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class TestMono : UnityEngine.MonoBehaviour
{
    void Test(ObservableList<int> list)
    {
        list.Value.Add(1);
        list.Value[0] = 2;
        list.Add(3);
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC013"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc014_FlagsEmptyModelOrPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class EmptyModel : BaseObservableDataModel {}
public class EmptyPresenter : BaseObservablePresenter<EmptyModel> {}
");
        Assert.That(diags.Count(d => d.Id == "MMVC014"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc015_FlagsMutableStaticAndNonPartialAutoCleanup()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class BadStatics
{
    private static int _counter;
    [AutoStaticsCleanup] private static int _needsPartial;
}
public partial class GoodStatics
{
    [AutoStaticsCleanup] private static int _ok;
    [NoAutoStaticsCleanup] private static int _ok2;
    private const int ConstVal = 1;
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC015"), Is.EqualTo(2));
    }

    [Test]
    public async Task Mmvc003_FlagsNonPresenterServiceOrHelperReferencingPresenter()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel {}
public class MyPresenter : BaseObservablePresenter<MyModel>
{
    public void Ping() {}
}
public class HelperRegistry
{
    private MyPresenter _cached;
    public void Call(MyPresenter p)
    {
        MyPresenter local = p;
        local.Ping();
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC003"), Is.EqualTo(4));
    }

    [Test]
    public async Task Mmvc003_FlagsPresenterInConstructorAndIndexer()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MyModel : BaseObservableDataModel {}
public class MyPresenter : BaseObservablePresenter<MyModel> {}
public class Holder
{
    public Holder(MyPresenter p) {}
    public int this[MyPresenter p] => 0;
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC003"), Is.EqualTo(2));
    }

    private const string EventUnit = @"
using System;
using SavableObservable;
public readonly struct Ping : IMmvcEvent { public readonly int Value; }
public struct NotAnEvent { }
public class UnitModel : BaseObservableDataModel { public ObservableVariable<int> score; }
public class UnitPresenter : BaseObservablePresenter<UnitModel> { public int seen; }
public class UnitLogic : BaseLogic<UnitModel, UnitPresenter> { }
";

    [Test]
    public async Task Mmvc016_FlagsPresenterPublishAndModelBusUse_AllowsLogicAndServices()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class BusPresenter : BaseObservablePresenter<UnitModel>
{
    [EventHandler] void OnPing(Ping e) {}
    void Bad() { Services.Publish(new Ping()); }
    void Ok() { Services.Subscribe<Ping>(this, _ => {}); }
}
public class BusModel : BaseObservableDataModel
{
    public ObservableVariable<int> x;
    [EventHandler] void OnPing(Ping e) {}
    void Bad() { Services.Publish(new Ping()); Services.Subscribe<Ping>(this, _ => {}); }
}
public class BusLogic : BaseLogic<UnitModel, UnitPresenter>
{
    [EventHandler] void OnPing(in Ping e) {}
    void Ok() { Services.Publish(new Ping()); Services.Subscribe<Ping>(this, _ => {}); }
}
public class BusService : UnityEngine.MonoBehaviour, ISharedSingleton
{
    void Ok() { Services.Publish(new Ping()); }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC016"), Is.EqualTo(4), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc016_FlagsInvalidEventHandlerSignatures()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class HandlerService : UnityEngine.MonoBehaviour, ISharedSingleton
{
    [EventHandler] void Good(Ping e) {}
    [EventHandler] int Returns(Ping e) => 0;
    [EventHandler] void TwoArgs(Ping a, Ping b) {}
    [EventHandler] void WrongType(NotAnEvent e) {}
    [EventHandler] void ByRef(ref Ping e) {}
    [EventHandler] static void Static(Ping e) {}
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC016"), Is.EqualTo(5), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc017_FlagsNullGuardsOnRequiredReferences()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class OtherService : UnityEngine.MonoBehaviour, ISharedSingleton { public void Run() {} }
public class GuardLogic : BaseLogic<UnitModel, UnitPresenter>
{
    [UnityEngine.SerializeField] private UnityEngine.GameObject target;
    private OtherService _cached;

    void Awake2() { _cached = Services.Get<OtherService>(); }

    void Bad()
    {
        var svc = Services.Get<OtherService>();
        if (svc != null) svc.Run();
        var model = GetModel();
        if (model == null) return;
        if (Services.GetModel<UnitModel>() is null) return;
        if (target == null) return;
        if (_cached != null) _cached.Run();
        var other = Services.Get<OtherService>() ?? null;
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC017"), Is.EqualTo(6), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc017_AllowsTeardownAttributeCommentAndNonRequiredChecks()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
[AllowNullGuard(""platform adapter may be missing"")]
public class OptionalService : UnityEngine.MonoBehaviour, ISharedSingleton { public void Run() {} }
public class OtherService : UnityEngine.MonoBehaviour, ISharedSingleton { public void Run() {} }
public class GuardLogic : BaseLogic<UnitModel, UnitPresenter>
{
    [UnityEngine.SerializeField, AllowNullGuard(""optional banner"")] private UnityEngine.GameObject banner;
    [UnityEngine.SerializeField] private int count;
    private UnityEngine.GameObject[] pooled;

    void Ok(UnityEngine.GameObject arg)
    {
        var optional = Services.Get<OptionalService>();
        if (optional != null) optional.Run();
        if (banner != null) {}
        if (arg != null) {}
        if (pooled[0] != null) {}
        var svc = Services.Get<OtherService>();
        if (svc != null) svc.Run(); // mmvc-guard: allow MMVC017
    }

    [AllowNullGuard(""startup without a loading screen"")]
    void OkMethod() { var s = Services.Get<OtherService>(); if (s != null) s.Run(); }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        var svc = Services.Get<OtherService>();
        if (svc != null) svc.Run();
    }

    void OnDisable() { if (Services.Get<OtherService>() != null) {} }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC017"), Is.EqualTo(0), string.Join("\n", diags.Where(d => d.Id == "MMVC017").Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc017_FlagsRedundantEnsureFieldsInitializedAfterGetModel()
    {
        var diags = await AnalyzeAsync(EventUnit.Replace(
            "public class UnitModel : BaseObservableDataModel { public ObservableVariable<int> score; }",
            "public class UnitModel : BaseObservableDataModel { public ObservableVariable<int> score; public void EnsureFieldsInitialized() {} }") + @"
public class InitLogic : BaseLogic<UnitModel, UnitPresenter>
{
    void Bad()
    {
        var model = GetModel();
        model.EnsureFieldsInitialized();
        GetModel().EnsureFieldsInitialized();
    }
    void Ok(UnitModel fresh) { fresh.EnsureFieldsInitialized(); }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC017"), Is.EqualTo(2), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc018_FlagsCompareThenAssign()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class SetLogic : BaseLogic<UnitModel, UnitPresenter>
{
    private int _saved;
    void BadNotEquals(UnitModel m, int v) { if (m.score.Value != v) { m.score.Value = v; _saved++; } }
    void BadEarlyReturn(UnitModel m, int v) { if (m.score.Value == v) return; m.score.Value = v; _saved++; }
    void BadChained(UnitModel m, int v) { if (m != null && m.score.Value != v) m.score.Value = v; }
    void OkDifferentValue(UnitModel m, int v) { if (m.score.Value != v) m.score.Value = v + 1; }
    void OkWithElse(UnitModel m, int v) { if (m.score.Value != v) m.score.Value = v; else _saved++; }
    void OkSet(UnitModel m, int v) { if (!m.score.Set(v)) return; _saved++; }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC018"), Is.EqualTo(3), string.Join("\n", diags.Select(d => d.GetMessage())));
        Assert.That(diags.First(d => d.Id == "MMVC018").Severity, Is.EqualTo(DiagnosticSeverity.Info));
    }

    [Test]
    public async Task Mmvc019_FlagsCounterTriggerFields()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class TriggerModel : BaseObservableDataModel
{
    [NonSaved, NotifyOnSameValue] public ObservableVariable<int> refreshToken;
    [NonSaved][NotifyOnSameValue] public ObservableVariable<long> eventToken;
    [NonSaved] public ObservableVariable<int> transientCount;
    [NotifyOnSameValue] public ObservableVariable<int> savedRefresh;
    [NonSaved, NotifyOnSameValue] public ObservableVariable<string> label;
    public ObservableEvent<int> scored;
}
public class NotAModel { [NonSaved, NotifyOnSameValue] public ObservableVariable<int> token; }
");
        Assert.That(diags.Count(d => d.Id == "MMVC019"), Is.EqualTo(2), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task ReviewRegressions_StringCompoundAssign_NoCrash_PatternsAndMmvc018Exclusions()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class OtherService : UnityEngine.MonoBehaviour, ISharedSingleton { public void Run() {} }
public class FlagModel : BaseObservableDataModel { [NotifyOnSameValue] public ObservableVariable<int> pulse; }
public class FlagPresenter : BaseObservablePresenter<FlagModel> {}
public class ReviewLogic : BaseLogic<FlagModel, FlagPresenter>
{
    private OtherService _svc;
    private string _text = """";
    void Strings() { _text += ""x""; }
    void Patterns()
    {
        var a = Services.Get<OtherService>();
        if (a is { }) a.Run();
        if (a is OtherService typed) typed.Run();
        _svc ??= Services.Get<OtherService>();
    }
    void Mmvc018(FlagModel m, UnitModel u, int v, bool flag)
    {
        if (m.pulse.Value != v) m.pulse.Value = v;
        if (u.score.Value != v && flag) u.score.Value = v;
        if (u.score.Value != v) { flag = true; u.score.Value = v; }
        if ((u.score).Value != v) (u.score).Value = v;
    }
}
");
        // 'a is { }' is a guard; 'is OtherService typed' is a type test; '_svc ??=' is a lazy cache (field not assigned from a required source elsewhere).
        Assert.That(diags.Count(d => d.Id == "MMVC017"), Is.EqualTo(1), string.Join("\n", diags.Where(d => d.Id == "MMVC017").Select(d => d.GetMessage())));
        // Only the parenthesized receiver case: [NotifyOnSameValue], comparison not last in &&, assignment not first are skipped.
        Assert.That(diags.Count(d => d.Id == "MMVC018"), Is.EqualTo(1), string.Join("\n", diags.Where(d => d.Id == "MMVC018").Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc019_FlagsIncrementedNonSavedCounters_OncePerField()
    {
        var diags = await AnalyzeAsync(EventUnit + @"
public class TokenModel : BaseObservableDataModel
{
    [NonSaved] public ObservableVariable<int> eventToken;
    [NonSaved] public ObservableVariable<int> resetToken;
    [NonSaved] public ObservableVariable<int> score;
    public ObservableVariable<int> savedCounter;
}
public class TokenPresenter : BaseObservablePresenter<TokenModel> {}
public class TokenLogic : BaseLogic<TokenModel, TokenPresenter>
{
    void Fire()
    {
        var m = GetModel();
        m.eventToken.Value++;
        m.eventToken.Value++;
        GetModel().resetToken.Value += 1;
        m.score.Value += 5;
        m.savedCounter.Value++;
    }
}
");
        var hits = diags.Where(d => d.Id == "MMVC019").Select(d => d.GetMessage()).ToList();
        Assert.That(hits.Count, Is.EqualTo(2), string.Join("\n", hits));
        Assert.That(hits.Any(m => m.Contains("eventToken")) && hits.Any(m => m.Contains("resetToken")), string.Join("\n", hits));
    }

    [Test]
    public async Task Mmvc011_AcceptsObservableEventHandlers_AndRejectsInvokeOnBind()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class EvModel : BaseObservableDataModel { public ObservableEvent<int> scored; }
public class EvPresenter : BaseObservablePresenter<EvModel>
{
    [ObservableHandler(nameof(EvModel.scored))] void OnScored(int v) {}
    [ObservableHandler(nameof(EvModel.scored))] void OnScoredNoArgs() {}
    [ObservableHandler(nameof(EvModel.scored))] void OnScoredWrong(string v) {}
    [ObservableHandler(nameof(EvModel.scored), InvokeOnBind = true)] void OnScoredReplay(int v) {}
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC011"), Is.EqualTo(2), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc020_FlagsStringLiteralBindingNames_AllowsNameof()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
using UnityEngine.UI;
using UnityEngine.Scripting;
public class BindModel : BaseObservableDataModel
{
    public ObservableVariable<float> volume;
}
public class BindLogic : BaseLogic<BindModel, BindPresenter>
{
    public void SetVolume(float v) {}
    [Preserve] public void OnClick() {}
}
public class BindPresenter : ObservablePresenterWithLogic<BindModel, BindLogic>
{
    [AutoBind(""volume"", Command = ""SetVolume"")]
    private Slider _badSlider;
    [ClickCommand(""OnClick"")]
    private Button _badBtn;
    [ObservableHandler(""volume"", InvokeOnBind = true)]
    private void OnBad(float v) {}

    [AutoBind(nameof(BindModel.volume), Command = nameof(BindLogic.SetVolume))]
    private Slider _goodSlider;
    [ClickCommand(nameof(BindLogic.OnClick))]
    private Button _goodBtn;
    [ObservableHandler(nameof(BindModel.volume), InvokeOnBind = true)]
    private void OnGood(float v) {}
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC020"), Is.EqualTo(4), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public async Task Mmvc021_FlagsPresenterDirectModelMutations_AllowsLogicAndEventFire()
    {
        var diags = await AnalyzeAsync(@"
using SavableObservable;
public class MutModel : BaseObservableDataModel
{
    public ObservableVariable<int> score = new();
    public ObservableList<int> items = new();
    public ObservableEvent<int> reported = new();
    public bool plainFlag;
}
public class MutPresenter : BaseObservablePresenter<MutModel>
{
    void Bad()
    {
        var m = GetModel();
        m.plainFlag = true;
        m.score.Value = 1;
        m.score.Set(2);
        m.items.Add(3);
        m.items[0] = 4;
    }
    void Allowed()
    {
        var m = GetModel();
        m.reported.Fire(1);
        m.plainFlag = false; // mmvc-guard: allow MMVC021
    }
}
public class MutLogic : BaseLogic<MutModel, MutPresenter>
{
    void Good()
    {
        var m = GetModel();
        m.plainFlag = true;
        m.score.Set(2);
        m.items.Add(3);
    }
}
");
        Assert.That(diags.Count(d => d.Id == "MMVC021"), Is.EqualTo(5), string.Join("\n", diags.Select(d => d.GetMessage())));
    }

    [Test]
    public void EditorPath_IsExcludedByScopeConfig()
    {
        var json = """
        {
          "schemaVersion": 1,
          "projects": { "include": ["*.csproj"] },
          "scopes": [ { "rules": ["MMVC*"], "include": ["Assets/Scripts/**"], "exclude": ["**/Editor/**"] } ],
          "libraries": {}
        }
        """;
        Assert.That(AttaxConfig.TryParse(json, out var cfg, out var err), Is.True, err);
        Assert.That(cfg!.IsInScope("MMVC007", "Assets/Scripts/Editor/EditorScript.cs"), Is.False);
        Assert.That(cfg.IsInScope("MMVC007", "Assets/Scripts/Runtime/GameScript.cs"), Is.True);
    }
}
