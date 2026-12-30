using Attax.Analyzers;
using Microsoft.CodeAnalysis;

namespace Attax.AnalyzerCli;

internal sealed record RuleGuidance(string WhatToDo, string Suppression);

/// <summary>How to fix a finding and how to allow an exception: the texts below for the built-in rules, the config or the DLL for the rest.</summary>
internal sealed class RuleRecommendations
{
    private readonly Dictionary<string, RuleGuidance> _added = new(StringComparer.OrdinalIgnoreCase);

    public RuleRecommendations(IEnumerable<CustomRule> customRules, IEnumerable<DiagnosticDescriptor> descriptors)
    {
        foreach (var rule in customRules)
        {
            _added[rule.Id] = new RuleGuidance(rule.Fix ?? "See the message.", AllowComment(rule.Id));
        }
        foreach (var descriptor in descriptors)
        {
            var text = descriptor.Description.ToString();
            _added.TryAdd(descriptor.Id, new RuleGuidance(
                string.IsNullOrWhiteSpace(text) ? descriptor.Title.ToString() : text,
                $"#pragma warning disable {descriptor.Id}"));
        }
    }

    private static string AllowComment(string ruleId) => $"// attax-analyzer: allow {ruleId} (or #pragma warning disable {ruleId})";

    private static readonly Dictionary<string, RuleGuidance> GuidanceById = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MMVC001"] = new(
            "Remove ISharedSingleton from the Model, Presenter, or service interface. Register only concrete *Logic (BaseLogic<M, P>) or *Service (MonoBehaviour) classes.",
            "No suppression — architectural invariant."),
        ["MMVC002"] = new(
            "Replace Services.Get<Model>() with Services.GetModel<Model>(), and replace Services.Get<Presenter>() with Services.Get<Logic>() (or observe the Model via Services.GetModel<M>()).",
            "No suppression — architectural invariant."),
        ["MMVC003"] = new(
            "Remove the Presenter reference, field, construction, or lookup from Logic/Service/helper code. Communicate through the Model (ObservableVariable/ObservableList) or Logic methods instead.",
            "No suppression — MMVC boundary."),
        ["MMVC004"] = new(
            "Call base.InitializePresenter(); as the very first executable statement inside InitializePresenter().",
            "No suppression — lifecycle invariant."),
        ["MMVC006"] = new(
            "Convert the static method/property into an instance member on a shared *Service/*Logic reached via Services.Get<T>(). If truly stateless/edit-time by design, add [StaticByDesign(\"reason\")].",
            "[StaticByDesign(\"reason\")] or // mmvc-guard: allow MMVC006"),
        ["MMVC007"] = new(
            "Replace '?.' / '?[]' on UnityEngine.Object with an explicit '!= null' check (e.g. 'if (obj != null) obj.Foo();' or 'obj != null ? obj.transform : null') or implicit bool check ('if (obj)').",
            "// mmvc-guard: allow MMVC007"),
        ["MMVC008"] = new(
            "Rename concrete BaseLogic subclasses to end with '*Logic', and standalone ISharedSingleton MonoBehaviours (without BaseLogic) to end with '*Service'.",
            "No suppression — naming convention."),
        ["MMVC009"] = new(
            "Change Awake/OnDestroy/Reset/OnValidate to 'protected override void ...()' and call 'base.<Method>();' inside it.",
            "No suppression — lifecycle invariant."),
        ["MMVC010"] = new(
            "Remove [RequireComponent(typeof(...))] for Model, Logic, or Loader from the Presenter. BaseLogic provisions its Model and Presenter automatically.",
            "No suppression — BaseLogic owns provisioning."),
        ["MMVC011"] = new(
            "Fix the [AutoBind] / [ObservableHandler] target field name on Model M, and align the handler/command signature with (), (T), or (T, T).",
            "No suppression — binding contract."),
        ["MMVC012"] = new(
            "Ensure [ClickCommand(\"Method\")] is on a UnityEngine.UI.Button field without [AutoBind], and that Logic defines a synchronous 'public void Method()' decorated with [UnityEngine.Scripting.Preserve].",
            "No suppression — binding contract."),
        ["MMVC013"] = new(
            "Use ObservableList<T> methods (Add, Remove, Clear, Insert, RemoveAt, list[i] = val) instead of mutating .Value directly so observers receive notifications.",
            "No suppression — observable notification invariant."),
        ["MMVC014"] = new(
            "Delete the empty Model/Presenter class. Use a plain MonoBehaviour *Service (ISharedSingleton) instead of a dummy MMVC trio.",
            "No suppression — avoid dummy trios."),
        ["MMVC015"] = new(
            "Because Domain Reload is disabled in Fast Play Mode, decorate mutable static fields with [AutoStaticsCleanup] (and mark the enclosing class and outer types 'partial') or [NoAutoStaticsCleanup] if intentionally persistent.",
            "[AutoStaticsCleanup] or [NoAutoStaticsCleanup]"),
        ["MMVC016"] = new(
            "Publish events only from Logic or *Service classes; Presenters may only subscribe ([EventHandler] or Services.Subscribe); Models neither publish nor subscribe. [EventHandler] methods must be 'void M(TEvent e)' (or 'in TEvent') where TEvent is a struct implementing IMmvcEvent.",
            "// mmvc-guard: allow MMVC016 (call sites only)"),
        ["MMVC017"] = new(
            "Remove the null check on GetModel(), Services.Get<T>(), Services.GetModel<M>() or [SerializeField] results and call them directly so a missing reference throws. Mark a genuinely optional service class, field or method with [AllowNullGuard(\"reason\")]. Delete EnsureFieldsInitialized() after GetModel().",
            "[AllowNullGuard(\"reason\")] or // mmvc-guard: allow MMVC017; teardown methods are exempt"),
        ["MMVC018"] = new(
            "Replace 'if (x.Value != v) { x.Value = v; ... }' or 'if (x.Value == v) return; x.Value = v;' with 'if (!x.Set(v)) return; ...'.",
            "// mmvc-guard: allow MMVC018"),
        ["MMVC019"] = new(
            "Replace the [NonSaved] counter token ([NotifyOnSameValue] or 'Value++') with 'public ObservableEvent<T> name = new ObservableEvent<T>();', call name.Fire(payload) in Logic and keep the Presenter's [ObservableHandler] (0 or 1 parameter, no InvokeOnBind).",
            "// mmvc-guard: allow MMVC019"),
        ["MMVC020"] = new(
            "Replace string literal field/method names in [AutoBind], [ObservableHandler], and [ClickCommand] (including Command = ...) with nameof(...).",
            "// mmvc-guard: allow MMVC020"),
        ["MMVC021"] = new(
            "Move direct model field writes and ObservableVariable/ObservableList mutations out of the Presenter into its Logic class.",
            "// mmvc-guard: allow MMVC021"),

        ["ATTAX001"] = new(
            "Add [NonSaved] to public ObservableVariable<T> / ObservableList<T> fields on transient models; persisted models should carry [SuppressMessage(\"Attax\", \"ATTAX001\", Justification = \"...\")].",
            "[SuppressMessage(\"Attax\", \"ATTAX001\", Justification = \"...\")] or #pragma warning disable ATTAX001"),
        ["ATTAX002"] = new(
            "Replace Find*, GetComponent*, TryGetComponent, or AddComponent with a [SerializeField] field wired in the Inspector/CLI, Services.Get<T>() for singletons, or the project's typed pool/spawner APIs.",
            "[SuppressMessage(\"Attax\", \"ATTAX002\", Justification = \"...\")] or // attax-analyzer: allow ATTAX002"),
        ["ATTAX003"] = new(
            "Remove [RequireComponent(typeof(ISharedSingleton))] (resolve via Services.Get<T>() instead) and remove [RequireComponent] from Presenters.",
            "[SuppressMessage(\"Attax\", \"ATTAX003\", Justification = \"...\")] or #pragma warning disable ATTAX003"),
        ["ATTAX004"] = new(
            "Move tween library calls out of Logic/Presenter into dedicated animation or FX helper classes, triggered via a Model request observable.",
            "[SuppressMessage(\"Attax\", \"ATTAX004\", Justification = \"...\")] or // attax-analyzer: allow ATTAX004"),
        ["ATTAX005"] = new(
            "Replace direct .Play() or .SetLink() on tweens/sequences with the project's tween run helper (e.g. .Run(owner)).",
            "[SuppressMessage(\"Attax\", \"ATTAX005\", Justification = \"...\")] or // attax-analyzer: allow ATTAX005"),
        ["ATTAX006"] = new(
            "Replace raw .OnKill(...) on tweens with a chaining helper or tween handle tracker so existing kill callbacks are not overwritten.",
            "[SuppressMessage(\"Attax\", \"ATTAX006\", Justification = \"...\")] or // attax-analyzer: allow ATTAX006"),
        ["ATTAX007"] = new(
            "Do not resolve [AvoidInPresenterInit] services in Presenter InitializePresenter/Awake/OnEnable or InvokeOnBind=true handlers; resolve at use time or in Logic.Start.",
            "[SuppressMessage(\"Attax\", \"ATTAX007\", Justification = \"...\")] or #pragma warning disable ATTAX007"),
        ["ATTAX008"] = new(
            "Move methods out of the *DataModel class into its corresponding *Logic or *Service class (only EnsureFieldsInitialized, OnValidate, and OnDestroy overrides are allowed).",
            "[SuppressMessage(\"Attax\", \"ATTAX008\", Justification = \"...\")] or #pragma warning disable ATTAX008"),
        ["ATTAX009"] = new(
            "Remove the Presenter reference/resolution/call from this non-Presenter type; communicate via Model observables or Logic.",
            "[SuppressMessage(\"Attax\", \"ATTAX009\", Justification = \"...\")] or #pragma warning disable ATTAX009"),
        ["ATTAX012"] = new(
            "Move the user-visible string literal into localization tables and resolve it via the localization service.",
            "[SuppressMessage(\"Attax\", \"ATTAX012\", Justification = \"...\")] (field-level honoured) or // attax-analyzer: allow ATTAX012"),
        ["ATTAX013"] = new(
            "Add [JsonObject] to the serialized/deserialized contract type and its nested member types so the JSON contract is explicit.",
            "[SuppressMessage(\"Attax\", \"ATTAX013\", Justification = \"...\")] or // attax-analyzer: allow ATTAX013"),

        ["TATTAX001"] = new(
            "Replace Thread.Sleep, Task.Delay, WaitForSeconds, or WaitForSecondsRealtime with a bounded condition wait (e.g. WaitUntil / polling with timeout).",
            "[SuppressMessage(\"Attax\", \"TATTAX001\", Justification = \"...\")] or // attax-analyzer: allow TATTAX001"),
        ["TATTAX002"] = new(
            "Use a sandbox/scope helper instead of mutating UnityEngine.PlayerPrefs directly in tests.",
            "[SuppressMessage(\"Attax\", \"TATTAX002\", Justification = \"...\")] or // attax-analyzer: allow TATTAX002"),
        ["TATTAX003"] = new(
            "Remove Time.timeScale / DOTween.timeScale mutations in tests; use test-local settings or a fast profile helper instead.",
            "[SuppressMessage(\"Attax\", \"TATTAX003\", Justification = \"...\")] or // attax-analyzer: allow TATTAX003"),
        ["TATTAX004"] = new(
            "Use a scoped service-registration helper in EditMode tests so ServiceLocator state is restored on disposal.",
            "[SuppressMessage(\"Attax\", \"TATTAX004\", Justification = \"...\")] or // attax-analyzer: allow TATTAX004"),
        ["TATTAX005"] = new(
            "Replace '?.' / '?[]' on UnityEngine.Object with an explicit '!= null' check or Assert.IsNotNull(...) in tests.",
            "// attax-analyzer: allow TATTAX005 (or // mmvc-guard: allow MMVC007)"),
        ["TATTAX006"] = new(
            "Replace Services.Get<Model>() with Services.GetModel<Model>(), and Services.Get<Presenter>() with Services.Get<Logic>().",
            "[SuppressMessage(\"Attax\", \"TATTAX006\", Justification = \"...\")] or // attax-analyzer: allow TATTAX006"),
        ["TATTAX007"] = new(
            "Use ObservableList<T> methods (Add, Remove, Clear, list[i] = val) instead of mutating .Value directly in tests.",
            "[SuppressMessage(\"Attax\", \"TATTAX007\", Justification = \"...\")] or // attax-analyzer: allow TATTAX007"),

        ["UNITY001"] = new(
            "Use the project's object pool service instead of calling UnityEngine.Object.Instantiate directly.",
            "[SuppressMessage(\"Attax\", \"UNITY001\", Justification = \"...\")] or // attax-analyzer: allow UNITY001"),
        ["UNITY002"] = new(
            "Add explicit fixed-arity overloads (0/1/2 parameters) or pass an explicit array instead of allocating an implicit params array.",
            "// attax-analyzer: allow UNITY002 (or #pragma warning disable UNITY002)"),
        ["UNITY003"] = new(
            "Replace UnityEngine.Object.name reads with GetEntityId().ToString(), GetType().Name, or pass the object as the Unity log context argument.",
            "// attax-analyzer: allow UNITY003 (or #pragma warning disable UNITY003)"),
        ["UNITY004"] = new(
            "Call .ToString() on value types before string interpolation/formatting/concatenation, and use '==' instead of Enum.Equals(object).",
            "// attax-analyzer: allow UNITY004 (or #pragma warning disable UNITY004)"),
        ["UNITY005"] = new(
            "Migrate legacy UnityEngine.Input calls to the Unity Input System, or suppress when legacy input is intentionally retained.",
            "// attax-analyzer: allow UNITY005 (or #pragma warning disable UNITY005)"),
        ["UNITY006"] = new(
            "Replace Task.Wait/WaitAll/WaitAny, GetAwaiter().GetResult(), or unguarded Task<T>.Result with async/await (Awaitable) or frame-based IsCompleted polling.",
            "// attax-analyzer: allow UNITY006 (or #pragma warning disable UNITY006)"),
    };

    public RuleGuidance Get(string ruleId) =>
        GuidanceById.TryGetValue(ruleId, out var builtIn) ? builtIn
        : _added.TryGetValue(ruleId, out var added) ? added
        : new RuleGuidance("See the message.", $"#pragma warning disable {ruleId}");
}
