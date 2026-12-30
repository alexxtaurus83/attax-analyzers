# Built-in rules

44 rules in four sets. Switch on what you need in `scopes`. The IDs `ATTAX010`, `ATTAX011` and `MMVC005` are not used here: `ATTAX010` belongs to the [Kilo plugin](../attax-kilo-plugin), the other two are retired.

## UNITY: memory and smoothness

Work in any Unity project.

| Rule | Severity | What it says | Exception |
|---|---|---|---|
| `UNITY001` | Warning | Avoid `UnityEngine.Object.Instantiate` in runtime code; use the project's object pool service | `[SuppressMessage("Attax", "UNITY001")]` or `// attax-analyzer: allow UNITY001` |
| `UNITY002` | Warning | Avoid implicit `params` array allocations for calls within the same assembly | `// attax-analyzer: allow UNITY002` |
| `UNITY003` | Warning | Avoid reading `UnityEngine.Object.name` in runtime code (writes are exempt) | `// attax-analyzer: allow UNITY003` |
| `UNITY004` | Warning | Avoid value-type boxing (conversions and non-constant value-type interpolations) in runtime code (note: `box` IL on unconstrained `T != null` checks is not covered) | `// attax-analyzer: allow UNITY004` |
| `UNITY005` | Warning | Legacy `UnityEngine.Input` API calls flagged for migration tracking | `// attax-analyzer: allow UNITY005` |
| `UNITY006` | Warning | Avoid synchronous Task waits (`Wait`, `WaitAll`, `WaitAny`, `GetAwaiter().GetResult()`, unguarded `Task<T>.Result`) in runtime code | `// attax-analyzer: allow UNITY006` |

## ATTAX: architecture of a game

`ATTAX002`, `005`, `006`, `013` and the text-component part of `012` work in any Unity project, once `libraries` names your tween, text and JSON types. The others work only together with [savable-observable](https://github.com/alexxtaurus83/unity-savableobservable).

| Rule | Severity | What it says | Exception |
|---|---|---|---|
| `ATTAX001` | Warning | Transient `BaseObservableDataModel` fields must be marked `[NonSaved]` | `[SuppressMessage("Attax", "ATTAX001")]` on persisted model or `#pragma warning disable ATTAX001` |
| `ATTAX002` | Warning | Do not use `Find*`, `GetComponent*`, `TryGetComponent`, or `AddComponent` | `[SuppressMessage("Attax", "ATTAX002")]` or `// attax-analyzer: allow ATTAX002` |
| `ATTAX003` | Warning | `[RequireComponent]` allowed only on shared singletons for same-GameObject helpers | `[SuppressMessage("Attax", "ATTAX003")]` or `#pragma warning disable ATTAX003` |
| `ATTAX004` | Warning | Tween library calls (configured via `libraries.tween`) belong in animation/FX classes, not Logic or Presenters | `[SuppressMessage("Attax", "ATTAX004")]` or `// attax-analyzer: allow ATTAX004` |
| `ATTAX005` | Warning | Avoid direct `.Play()` or `.SetLink()` on tweens; use the project's run helper | `[SuppressMessage("Attax", "ATTAX005")]` or `// attax-analyzer: allow ATTAX005` |
| `ATTAX006` | Warning | Avoid raw `.OnKill()` on tweens; use a chaining helper or handle tracker | `[SuppressMessage("Attax", "ATTAX006")]` or `// attax-analyzer: allow ATTAX006` |
| `ATTAX007` | Warning | Presenters must not resolve `[AvoidInPresenterInit]` services in `InitializePresenter`, `Awake`, `OnEnable`, or `InvokeOnBind` handlers | `[SuppressMessage("Attax", "ATTAX007")]` or `#pragma warning disable ATTAX007` |
| `ATTAX008` | Warning | Data models (`*DataModel`) must not contain methods | `[SuppressMessage("Attax", "ATTAX008")]` or `#pragma warning disable ATTAX008` |
| `ATTAX009` | Warning | Non-Presenter types must not reference, resolve, or call a Presenter | `[SuppressMessage("Attax", "ATTAX009")]` or `#pragma warning disable ATTAX009` |
| `ATTAX012` | Warning | User-visible UI strings (`libraries.textComponent` `.text`, `ObservableVariable<string>`, `[LocalizedText]` params/properties/fields) must go through localization | `[SuppressMessage("Attax", "ATTAX012")]` (also on the field) or `// attax-analyzer: allow ATTAX012` |
| `ATTAX013` | Error | JSON (`libraries.json`) and SignalR (`libraries.signalR`) contract types must carry `[JsonObject]` | `[SuppressMessage("Attax", "ATTAX013")]` or `// attax-analyzer: allow ATTAX013` |

## TATTAX: tests

`TATTAX001`, `002`, `003` and `005` work in any Unity project. The others need savable-observable.

| Rule | Severity | What it says | Exception |
|---|---|---|---|
| `TATTAX001` | Warning | Tests must not use fixed sleeps (`Thread.Sleep`, `Task.Delay`, `WaitForSeconds`, `WaitForSecondsRealtime`) | `[SuppressMessage("Attax", "TATTAX001")]` or `// attax-analyzer: allow TATTAX001` |
| `TATTAX002` | Warning | Tests must not mutate `PlayerPrefs` directly | `[SuppressMessage("Attax", "TATTAX002")]` or `// attax-analyzer: allow TATTAX002` |
| `TATTAX003` | Warning | Tests must not mutate global `Time.timeScale` or `DOTween.timeScale` | `[SuppressMessage("Attax", "TATTAX003")]` or `// attax-analyzer: allow TATTAX003` |
| `TATTAX004` | Warning | EditMode tests must use a service scope helper instead of raw `Services.TryRegister`/`Unregister` | `[SuppressMessage("Attax", "TATTAX004")]` or `// attax-analyzer: allow TATTAX004` |
| `TATTAX005` | Warning | Do not use `?.` or `?[]` on `UnityEngine.Object` in tests | `// attax-analyzer: allow TATTAX005` |
| `TATTAX006` | Warning | Tests must not call `Services.Get<Model>()` or `Services.Get<Presenter>()` | `[SuppressMessage("Attax", "TATTAX006")]` or `// attax-analyzer: allow TATTAX006` |
| `TATTAX007` | Warning | Tests must not mutate `ObservableList<T>.Value` directly | `[SuppressMessage("Attax", "TATTAX007")]` or `// attax-analyzer: allow TATTAX007` |

## MMVC: the framework

Silent in a project without [savable-observable](https://github.com/alexxtaurus83/unity-savableobservable).

| Rule | Severity | What it says | Exception |
|---|---|---|---|
| `MMVC001` | Warning | Model, Presenter, or Service interface must not implement `ISharedSingleton` | No exceptions |
| `MMVC002` | Warning | `Services.Get<T>()` must not resolve a Model or Presenter | No exceptions |
| `MMVC003` | Warning | Non-Presenter types must not reference, construct, or look up a Presenter | No exceptions |
| `MMVC004` | Warning | `InitializePresenter()` override must call `base.InitializePresenter()` first | No exceptions |
| `MMVC006` | Warning | No public/internal static methods or properties on `ISharedSingleton` or resolving `Services.Get` | `[StaticByDesign("reason")]` or `// mmvc-guard: allow MMVC006` |
| `MMVC007` | Warning | Do not use null propagation (`?.`) on `UnityEngine.Object` types | `// mmvc-guard: allow MMVC007` |
| `MMVC008` | Warning | Shared singleton naming convention (`*Logic` vs `*Service`) | No exceptions |
| `MMVC009` | Warning | MMVC lifecycle methods (`Awake`, `OnDestroy`, `Reset`, `OnValidate`) must override and call `base` | No exceptions |
| `MMVC010` | Warning | Presenters must not use `[RequireComponent]` for Model, Logic, or Loader | No exceptions |
| `MMVC011` | Warning | `[AutoBind]` and `[ObservableHandler]` target field and signature validation (`ObservableEvent<T>` handlers: `()` or `(T)`, no `InvokeOnBind`) | No exceptions |
| `MMVC012` | Warning | `[ClickCommand]` validation and `[Preserve]` check | No exceptions |
| `MMVC013` | Warning | Do not mutate `ObservableList<T>.Value` directly | No exceptions |
| `MMVC014` | Warning | No dummy/empty Model or Presenter classes | No exceptions |
| `MMVC015` | Warning | Fast Play Mode static field safety (`[AutoStaticsCleanup]` in `partial` class or `[NoAutoStaticsCleanup]`) | `[AutoStaticsCleanup]` / `[NoAutoStaticsCleanup]` |
| `MMVC016` | Error | Event bus roles (Presenter must not `Services.Publish`; Model neither publishes, subscribes nor declares `[EventHandler]`) and `[EventHandler]` signature `void M(TEvent)`, `TEvent : struct, IMmvcEvent` | `// mmvc-guard: allow MMVC016` (call sites) |
| `MMVC017` | Error | No null guard (`==`/`!=` null, `is [not] null`, `?.`, `??`) on `GetModel()`, `Services.Get<T>()`, `Services.GetModel<M>()` results (inline, locals, fields assigned from them) or `[SerializeField]` `UnityEngine.Object` fields; redundant `EnsureFieldsInitialized()` after `GetModel()`. Teardown (`OnDisable`/`OnDestroy`/`OnApplicationQuit`) exempt | `[AllowNullGuard("reason")]` (type, field, member, class) or `// mmvc-guard: allow MMVC017` |
| `MMVC018` | Info | Compare-then-assign on `ObservableVariable<T>.Value`; use `Set(v)` | `// mmvc-guard: allow MMVC018` |
| `MMVC019` | Info | `[NonSaved] ObservableVariable<int\|long\|uint>` counter trigger on a model (marked `[NotifyOnSameValue]` or incremented via `.Value++` / `.Value += 1` anywhere in the compilation; reported once per field); use `ObservableEvent<T>` | `// mmvc-guard: allow MMVC019` |
| `MMVC020` | Warning | Binding attribute names (`[AutoBind]`, `[ObservableHandler]`, `[ClickCommand]`, `Command = ...`) must use `nameof(...)` instead of string literals | `// mmvc-guard: allow MMVC020` |
| `MMVC021` | Warning | Presenters must not directly mutate model fields/properties or `ObservableVariable`/`ObservableList` state | `// mmvc-guard: allow MMVC021` |

## Marker attributes

Two rules need to know something only your code can tell. Copy [samples/AttaxAnalyzerMarkers.cs](../samples/AttaxAnalyzerMarkers.cs) into the project:

- `[LocalizedText]` on a parameter, property or field: this text must come from the translation tables (`ATTAX012`).
- `[AvoidInPresenterInit]` on a class: presenters must not ask for this service while they start (`ATTAX007`).

They are matched by name, so there is nothing to reference.
