using Microsoft.CodeAnalysis;

namespace Attax.Analyzers;

public static class DiagnosticIds
{
    public const string CategoryReliability = "Attax.Reliability";
    public const string CategoryArchitecture = "Attax.Architecture";
    public const string CategoryTestingReliability = "Attax.Testing.Reliability";
    public const string CategoryMmvcReliability = "MMVC.Reliability";
    public const string CategoryMmvcMaintainability = "MMVC.Maintainability";

    public const string Mmvc001Id = "MMVC001";
    public const string Mmvc002Id = "MMVC002";
    public const string Mmvc003Id = "MMVC003";
    public const string Mmvc004Id = "MMVC004";
    public const string Mmvc006Id = "MMVC006";
    public const string Mmvc007Id = "MMVC007";
    public const string Mmvc008Id = "MMVC008";
    public const string Mmvc009Id = "MMVC009";
    public const string Mmvc010Id = "MMVC010";
    public const string Mmvc011Id = "MMVC011";
    public const string Mmvc012Id = "MMVC012";
    public const string Mmvc013Id = "MMVC013";
    public const string Mmvc014Id = "MMVC014";
    public const string Mmvc015Id = "MMVC015";
    public const string Mmvc016Id = "MMVC016";
    public const string Mmvc017Id = "MMVC017";
    public const string Mmvc018Id = "MMVC018";
    public const string Mmvc019Id = "MMVC019";
    public const string Mmvc020Id = "MMVC020";
    public const string Mmvc021Id = "MMVC021";

    public const string Attax001Id = "ATTAX001";
    public const string Attax002Id = "ATTAX002";
    public const string Attax003Id = "ATTAX003";
    public const string Attax004Id = "ATTAX004";
    public const string Attax005Id = "ATTAX005";
    public const string Attax006Id = "ATTAX006";
    public const string Attax007Id = "ATTAX007";
    public const string Attax008Id = "ATTAX008";
    public const string Attax009Id = "ATTAX009";
    public const string Attax012Id = "ATTAX012";
    public const string Attax013Id = "ATTAX013";

    public const string Tattax001Id = "TATTAX001";
    public const string Tattax002Id = "TATTAX002";
    public const string Tattax003Id = "TATTAX003";
    public const string Tattax004Id = "TATTAX004";
    public const string Tattax005Id = "TATTAX005";
    public const string Tattax006Id = "TATTAX006";
    public const string Tattax007Id = "TATTAX007";

    public const string Unity001Id = "UNITY001";
    public const string Unity002Id = "UNITY002";
    public const string Unity003Id = "UNITY003";
    public const string Unity004Id = "UNITY004";
    public const string Unity005Id = "UNITY005";
    public const string Unity006Id = "UNITY006";

    public static readonly DiagnosticDescriptor Attax001 = new(
        id: Attax001Id,
        title: "Transient BaseObservableDataModel fields must be marked [NonSaved]",
        messageFormat: "Field '{0}.{1}' on transient model must be marked [NonSaved]",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "All public ObservableVariable<T> and ObservableList<T> fields on non-persisted models must carry [NonSaved].");

    public static readonly DiagnosticDescriptor Attax002 = new(
        id: Attax002Id,
        title: "Do not use Find*, GetComponent*, TryGetComponent, or AddComponent",
        messageFormat: "Do not use '{0}' to locate or add components; declare serialized fields and use typed pools/prefabs",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "All component references must be wired in the Inspector/CLI or acquired via the project's typed pool/spawner APIs, never discovered via Find*, GetComponent*, TryGetComponent, or AddComponent.");

    public static readonly DiagnosticDescriptor Attax003 = new(
        id: Attax003Id,
        title: "[RequireComponent] allowed only on shared singletons for same-GameObject helpers",
        messageFormat: "[RequireComponent(typeof({0}))] is not allowed on '{1}'",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "[RequireComponent] must not reference another ISharedSingleton (unless suppressed) and must not be placed on Presenters.");

    public static readonly DiagnosticDescriptor Attax004 = new(
        id: Attax004Id,
        title: "Tween code belongs in animation/FX classes, not Logic or Presenters",
        messageFormat: "Tween call '{0}' belongs in animation/FX classes, not '{1}'",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Keep tween logic in dedicated animation or FX helper classes, not in Logic or Presenter classes.");

    public static readonly DiagnosticDescriptor Attax005 = new(
        id: Attax005Id,
        title: "Start tweens through the project's run helper instead of .Play() or .SetLink()",
        messageFormat: "Use the project's tween run helper instead of direct '.{0}()' on tweens",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Use the project's tween extension helper (e.g. .Run(owner)) so tweens are tracked, linked, and cleaned up consistently.");

    public static readonly DiagnosticDescriptor Attax006 = new(
        id: Attax006Id,
        title: "Do not call raw .OnKill() on tweens; use a chaining helper or handle tracker",
        messageFormat: "Do not call raw '.OnKill()' on tweens; use a chaining helper or handle tracker",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Raw .OnKill() overwrites the previous OnKill callback. Use a chaining helper or tween handle tracker instead.");

    public static readonly DiagnosticDescriptor Attax007 = new(
        id: Attax007Id,
        title: "Presenters must not resolve [AvoidInPresenterInit] services in InitializePresenter, Awake, or OnEnable",
        messageFormat: "Presenter '{0}' must not resolve '{1}' inside '{2}()'; stores may not be populated yet when presenters bind",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Presenters bind before startup services may finish initializing [AvoidInPresenterInit] stores. Resolve at use time or in Logic.Start.");

    public static readonly DiagnosticDescriptor Attax008 = new(
        id: Attax008Id,
        title: "Data models (*DataModel) must not contain methods",
        messageFormat: "Data model '{0}' must not declare method '{1}()'; move logic into the corresponding Logic or Service class",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Data models hold observable state only; only EnsureFieldsInitialized(), OnValidate(), and OnDestroy() overrides are permitted.");

    public static readonly DiagnosticDescriptor Attax009 = new(
        id: Attax009Id,
        title: "Non-Presenter types must not reference, resolve, or call a Presenter",
        messageFormat: "Non-Presenter type '{0}' must not reference, resolve, or call Presenter '{1}'",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Only Presenters may reference or invoke Presenter types; Logic, Services, FX helpers, structs, and registries must communicate through Models and Logic.");

    public static readonly DiagnosticDescriptor Attax012 = new(
        id: Attax012Id,
        title: "User-visible UI strings must go through localization",
        messageFormat: "Hardcoded UI string literal {0} assigned to '{1}'; move it to localization tables and resolve via the localization service",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Runtime assignments of literal English/prose strings to text components, ObservableVariable<string>, or [LocalizedText] parameters/properties bypass localization. Mark intentional non-localized text with [SuppressMessage(\"Attax\", \"ATTAX012\")] or // attax-analyzer: allow ATTAX012.");

    public static readonly DiagnosticDescriptor Attax013 = new(
        id: Attax013Id,
        title: "JSON and SignalR contract types must be annotated with [JsonObject]",
        messageFormat: "Type '{0}' is used in '{1}' without [Newtonsoft.Json.JsonObject]; add [JsonObject] so the JSON contract is explicit",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Types serialized or deserialized via Newtonsoft.Json (JsonConvert, JToken/JObject.ToObject) or SignalR HubConnection calls must carry [JsonObject] (including nested member types) so the JSON contract is explicit.");

    public static readonly DiagnosticDescriptor Tattax001 = new(
        id: Tattax001Id,
        title: "Tests must not use fixed sleeps (Thread.Sleep, Task.Delay, WaitForSeconds)",
        messageFormat: "Do not use fixed sleep '{0}' in tests; use bounded condition waits instead",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A fixed sleep is slow when the machine is fast and flaky when it is slow. Wait for a condition with a time limit instead.");

    public static readonly DiagnosticDescriptor Tattax002 = new(
        id: Tattax002Id,
        title: "Tests must not mutate PlayerPrefs directly",
        messageFormat: "Do not call 'PlayerPrefs.{0}' directly in tests; use a sandbox helper that restores the saved values",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A test that writes PlayerPrefs overwrites the real saves on this machine. Use a sandbox helper that restores them.");

    public static readonly DiagnosticDescriptor Tattax003 = new(
        id: Tattax003Id,
        title: "Tests must not mutate global Time.timeScale or DOTween.timeScale",
        messageFormat: "Do not mutate '{0}.timeScale' in tests; use test-local settings",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A global time scale that a test leaves behind changes every test after it.");

    public static readonly DiagnosticDescriptor Tattax004 = new(
        id: Tattax004Id,
        title: "EditMode tests must use a service scope helper instead of raw Services.TryRegister/Unregister",
        messageFormat: "Use a service scope helper instead of calling 'Services.{0}' directly in EditMode tests",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A disposable scope restores the registered services after the test, a direct call leaves them changed.");

    public static readonly DiagnosticDescriptor Tattax005 = new(
        id: Tattax005Id,
        title: "Do not use null propagation (?.) on UnityEngine.Object types in tests",
        messageFormat: "Do not use '?.' or '?[]' on UnityEngine.Object '{0}' in tests; use '!= null' or Assert.IsNotNull",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Unity overrides == null for destroyed UnityEngine.Object instances, which '?.' bypasses (MMVC007 equivalent for tests).");

    public static readonly DiagnosticDescriptor Tattax006 = new(
        id: Tattax006Id,
        title: "Tests must not call Services.Get<Model>() or Services.Get<Presenter>()",
        messageFormat: "Do not call Services.Get<{0}>() in tests; use Services.GetModel<M>() or Services.Get<Logic>()",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Models are resolved via Services.GetModel<M>() and Presenters are not registered in ServiceLocator (MMVC002 equivalent for tests).");

    public static readonly DiagnosticDescriptor Tattax007 = new(
        id: Tattax007Id,
        title: "Tests must not mutate ObservableList<T>.Value directly",
        messageFormat: "Do not mutate 'ObservableList<T>.Value' directly in tests; use ObservableList<T> methods",
        category: CategoryTestingReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Mutating .Value directly skips change notifications (MMVC013 equivalent for tests).");

    public static readonly DiagnosticDescriptor Unity001 = new(
        id: Unity001Id,
        title: "Avoid UnityEngine.Object.Instantiate in runtime code",
        messageFormat: "Avoid UnityEngine.Object.{0} in runtime code; use the project's pool service instead",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Runtime prefab instantiation should go through the project's object pool service.");

    public static readonly DiagnosticDescriptor Unity002 = new(
        id: Unity002Id,
        title: "Avoid params array allocation in runtime code",
        messageFormat: "Call to '{0}' allocates an implicit params array; add fixed-arity overloads or pass an explicit array",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Calling a method with a params parameter without an explicit array allocates an array at each call site.");

    public static readonly DiagnosticDescriptor Unity003 = new(
        id: Unity003Id,
        title: "Avoid reading UnityEngine.Object.name in runtime code",
        messageFormat: "Avoid reading '{0}.name' in runtime code (allocates a managed string); use GetEntityId(), GetType().Name, or pass the object as log context",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Reading UnityEngine.Object.name marshals and allocates a new string from native memory.");

    public static readonly DiagnosticDescriptor Unity004 = new(
        id: Unity004Id,
        title: "Avoid value-type boxing in runtime code",
        messageFormat: "Value type '{0}' is boxed; call .ToString() before string interpolation/formatting or use '==' for enums",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Boxing value types allocates on the managed heap and triggers GC.");

    public static readonly DiagnosticDescriptor Unity005 = new(
        id: Unity005Id,
        title: "Legacy UnityEngine.Input API used in runtime code",
        messageFormat: "Legacy 'UnityEngine.Input.{0}' API used; migrate to the Input System or suppress with '// attax-analyzer: allow UNITY005'",
        category: CategoryArchitecture,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Legacy UnityEngine.Input calls are flagged for migration tracking unless explicitly allowed.");

    public static readonly DiagnosticDescriptor Unity006 = new(
        id: Unity006Id,
        title: "Avoid synchronous Task waits on Unity execution paths",
        messageFormat: "Avoid synchronous Task wait '{0}' in runtime code; await asynchronously or poll IsCompleted across frames instead",
        category: CategoryReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Blocking the Unity main thread with Task.Wait, Task.WaitAll, Task.WaitAny, GetAwaiter().GetResult(), or unguarded Task<T>.Result can freeze frames or deadlock.");

    public static readonly DiagnosticDescriptor Mmvc001 = new(
        id: Mmvc001Id,
        title: "Model, Presenter, or Service interface must not implement ISharedSingleton",
        messageFormat: "Type '{0}' must not implement ISharedSingleton",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Models, Presenters, and service interfaces must not implement or inherit ISharedSingleton. Only concrete Logic and Service classes register as shared singletons.");

    public static readonly DiagnosticDescriptor Mmvc002 = new(
        id: Mmvc002Id,
        title: "Services.Get<T>() must not resolve a Model or Presenter",
        messageFormat: "Services.Get<{0}>() must not resolve a Model or Presenter; use Services.GetModel<M>() or Services.Get<Logic>()",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Presenters and Models are not registered as Services. Use Services.GetModel<M>() for models or Services.Get<Logic>() for logic.");

    public static readonly DiagnosticDescriptor Mmvc003 = new(
        id: Mmvc003Id,
        title: "Non-Presenter types must not reference, construct, or look up a Presenter",
        messageFormat: "Non-Presenter type '{0}' must not reference, construct, or look up Presenter '{1}'",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Non-Presenter types (Logic, Services, helpers, structs, and registries) must not reference, store, construct, or invoke a Presenter directly.");

    public static readonly DiagnosticDescriptor Mmvc004 = new(
        id: Mmvc004Id,
        title: "InitializePresenter() override must call base.InitializePresenter() first",
        messageFormat: "'{0}.InitializePresenter()' must call base.InitializePresenter() as its first executable statement",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Presenters must call base.InitializePresenter() first so MMVC binding and lifecycle initialization run in order.");

    public static readonly DiagnosticDescriptor Mmvc006 = new(
        id: Mmvc006Id,
        title: "No public/internal static methods or properties on ISharedSingleton or resolving Services.Get",
        messageFormat: "Static member '{0}' on '{1}' violates the single-access-path rule; use an instance member on a service or mark with [StaticByDesign]",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Public or internal static methods/properties are disallowed on ISharedSingleton types and on classes whose body resolves Services.Get/GetModel.");

    public static readonly DiagnosticDescriptor Mmvc007 = new(
        id: Mmvc007Id,
        title: "Do not use null propagation (?.) on UnityEngine.Object types",
        messageFormat: "Do not use null propagation (?.) on UnityEngine.Object type '{0}'; use explicit '!= null' or implicit bool check",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Unity overrides operator ==/!= on UnityEngine.Object for destroyed native objects, which C# null propagation (?.) bypasses.");

    public static readonly DiagnosticDescriptor Mmvc008 = new(
        id: Mmvc008Id,
        title: "Shared singleton naming convention (*Logic vs *Service)",
        messageFormat: "Shared singleton '{0}' {1}",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Concrete BaseLogic subclasses must end with 'Logic', and standalone ISharedSingleton MonoBehaviours must end with 'Service'.");

    public static readonly DiagnosticDescriptor Mmvc009 = new(
        id: Mmvc009Id,
        title: "MMVC lifecycle methods must override and call base",
        messageFormat: "Lifecycle method '{0}.{1}()' {2}",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Awake, OnDestroy, Reset, and OnValidate on BaseLogic, BaseObservablePresenter, and BaseObservableDataModel subclasses must override and invoke base.");

    public static readonly DiagnosticDescriptor Mmvc010 = new(
        id: Mmvc010Id,
        title: "Presenters must not use [RequireComponent] for Model, Logic, or Loader",
        messageFormat: "Presenter '{0}' must not use [RequireComponent(typeof({1}))] for Model, Logic, or Loader",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "BaseLogic provisions its Model and Presenter; Presenters must not declare [RequireComponent] for Model, Logic, or Loader.");

    public static readonly DiagnosticDescriptor Mmvc011 = new(
        id: Mmvc011Id,
        title: "[AutoBind] and [ObservableHandler] target field and signature validation",
        messageFormat: "{0}",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Validates that [AutoBind] and [ObservableHandler] reference valid observable fields on the Presenter's Model, match expected handler/command signatures, and do not mutate Logic state inside [ObservableHandler].");

    public static readonly DiagnosticDescriptor Mmvc012 = new(
        id: Mmvc012Id,
        title: "[ClickCommand] validation and [Preserve] check",
        messageFormat: "{0}",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Validates that [ClickCommand] is placed on a Button field without [AutoBind] and targets a public void() method on Logic decorated with [Preserve].");

    public static readonly DiagnosticDescriptor Mmvc013 = new(
        id: Mmvc013Id,
        title: "Do not mutate ObservableList<T>.Value directly",
        messageFormat: "Do not mutate ObservableList<T>.Value directly; use ObservableList<T> methods (Add, Remove, Clear, Insert, RemoveAt, indexer) so observers are notified",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Mutating ObservableList<T>.Value bypasses change notifications.");

    public static readonly DiagnosticDescriptor Mmvc014 = new(
        id: Mmvc014Id,
        title: "No dummy/empty Model or Presenter classes",
        messageFormat: "Concrete {0} '{1}' is empty and has no declared members",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Do not create empty Model or Presenter classes just to complete an MMVC trio or obtain a singleton.");

    public static readonly DiagnosticDescriptor Mmvc015 = new(
        id: Mmvc015Id,
        title: "Fast Play Mode static field safety",
        messageFormat: "{0}",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "When Domain Reload is disabled, mutable static fields must be decorated with [AutoStaticsCleanup] (in a partial class) or [NoAutoStaticsCleanup].");

    public static readonly DiagnosticDescriptor Mmvc016 = new(
        id: Mmvc016Id,
        title: "Event bus roles and [EventHandler] signature",
        messageFormat: "{0}",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Logic and services may publish and subscribe to the MMVC event bus; presenters may only subscribe; models do neither. An [EventHandler] method must be 'void M(TEvent e)' where TEvent is a struct implementing IMmvcEvent.");

    public static readonly DiagnosticDescriptor Mmvc017 = new(
        id: Mmvc017Id,
        title: "Do not null-check required references",
        messageFormat: "{0}",
        category: CategoryMmvcReliability,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Results of GetModel(), Services.Get<T>(), Services.GetModel<M>() and [SerializeField] UnityEngine.Object fields are required: a missing reference must throw, not be skipped. Teardown methods are exempt; mark optional references with [AllowNullGuard(\"reason\")]. Calling EnsureFieldsInitialized() on a model obtained through GetModel() is redundant.");

    public static readonly DiagnosticDescriptor Mmvc018 = new(
        id: Mmvc018Id,
        title: "Use ObservableVariable<T>.Set instead of compare-then-assign",
        messageFormat: "Use '{0}.Set({1})' instead of comparing and assigning '{0}.Value'; Set returns false when the value is unchanged",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "ObservableVariable<T>.Set(value) assigns, notifies and returns true only when the value changed, so a separate equality check before the assignment is redundant.");

    public static readonly DiagnosticDescriptor Mmvc019 = new(
        id: Mmvc019Id,
        title: "Use ObservableEvent<T> for counter triggers",
        messageFormat: "'{0}.{1}' is a [NonSaved] {2} counter used as a trigger; use ObservableEvent<T> and Fire(...) instead",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "One-shot notifications from Logic to its Presenter should use ObservableEvent<T>, which is never saved and never replayed on bind, instead of a [NonSaved] ObservableVariable<int|long|uint> that is marked [NotifyOnSameValue] or incremented through '.Value++' / '.Value += 1'.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor Mmvc020 = new(
        id: Mmvc020Id,
        title: "Binding attribute names must use nameof(...)",
        messageFormat: "[{0}] on '{1}.{2}' must use nameof(...) instead of a string literal for '{3}'",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Use nameof(Model.field) or nameof(Logic.Method) in [AutoBind], [ObservableHandler], and [ClickCommand] so bindings stay refactor-safe.");

    public static readonly DiagnosticDescriptor Mmvc021 = new(
        id: Mmvc021Id,
        title: "Presenters must not directly mutate model state",
        messageFormat: "Presenter '{0}' must not directly mutate model member '{1}'; route state changes through Logic",
        category: CategoryMmvcMaintainability,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Presenters render model state and forward input/commands to Logic; they must not directly assign model fields/properties or mutate ObservableVariable/ObservableList state.");
}
