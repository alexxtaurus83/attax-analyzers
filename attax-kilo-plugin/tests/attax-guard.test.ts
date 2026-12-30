import test from "node:test"
import assert from "node:assert/strict"
import { mkdtempSync, mkdirSync, writeFileSync, rmSync } from "node:fs"
import { tmpdir } from "node:os"
import path from "node:path"
import type { PluginInput } from "@kilocode/plugin"
import guard, { scanAttax, symbolsInPattern, missingPlanMarkers, isAttaxLintPath, loadAttaxGuardConfig } from "../attax-guard.ts"

const VALID_PLAN_HEADER = [
  "> **Before implementing, read `AGENTS.md` (project root) and follow it.**",
  ">",
  "> **Required for this plan (all mandatory):**",
  "> - **`AGENTS.md`**: sections that apply: Work Tiers",
  "> - **`codegraphcontext`**: impact analysis: checked",
  "> - **`unity-cli`**: verification: EditMode",
  "> - **`mmvc-unity`**: rules: checked",
  "> - **`zengram-mcp`**: memories consulted: none",
  "> - **`docs`**: docs/PLANNING.md",
].join("\n")

test("stripped rules (ATTAX001, ATTAX003, ATTAX005-007, ATTAX011, UNITY001, UNITY005) are not blocked pre-mutation", async () => {
  const f = await fixture(); try {
    await f.gatherContext()
    const samples = [
      `using SavableObservable;\npublic class MatchDataModel : BaseObservableDataModel {\n  public ObservableVariable<int> Score;\n}\n`,
      `using UnityEngine;\nusing SavableObservable;\n[RequireComponent(typeof(AudioSource))]\npublic class FooPresenter : BaseObservablePresenter<FooDataModel> {}\n`,
      `using DG.Tweening;\npublic class FooFx {\n  void Animate(Tween t) { t.SetLink(null).OnKill(() => {}).Play(); }\n}\n`,
      `using SavableObservable;\npublic class MenuPresenter : BaseObservablePresenter<MenuDataModel> {\n  protected override void InitializePresenter() { base.InitializePresenter(); var r = Services.Get<ResourceStoreService>(); }\n  [ObservableHandler("x", InvokeOnBind = true)]\n  void OnX() { var r = Services.Get<JsonDataStoreService>(); }\n}\n`,
      `using UnityEngine;\npublic class Spawner : MonoBehaviour {\n  void Spawn(GameObject p, Transform tr) { p?.SetActive(true); var x = tr?.position; Instantiate(p); if (Input.GetKeyDown(KeyCode.Escape)) {} }\n}\n`,
    ]
    for (const content of samples) {
      assert.equal(scanAttax(content).length, 0, content)
      await f.before("write", { filePath: "Assets/Scripts/Allowed.cs", content })
    }
    for (const filePath of ["Assets/Editor/Example.cs", "Assets/Tests/Example.cs", "Packages/local/Example.cs"]) {
      await f.before("write", { filePath, content: "class C { void F(GameObject go) { go?.SetActive(true); } }" })
    }
  } finally { f.close() }
})

test("ATTAX010 blocks only new standalone scripts within Assets/Scripts", async () => {
  const f = await fixture(); try {
    for (const filePath of ["Assets/Scripts/helper.ps1", "Assets/Scripts/nested/helper.py", "Assets\\Scripts\\helper.ts"]) await assert.rejects(f.before("write", { filePath, content: "" }), /ATTAX010/)
    for (const filePath of ["helper.ps1", "Assets/Editor/helper.py", ".kilo/command/tool.md", "Assets/Scripts/New.cs", "Assets/Scripts/note.txt"]) {
      if (filePath.endsWith(".cs")) await f.gatherContext()
      await f.before("write", { filePath, content: "class Fine {}" })
    }
    writeFileSync(path.join(f.root, "Assets/Scripts/existing.py"), "old\n")
    await f.before("write", { filePath: "Assets/Scripts/existing.py", content: "new" })
    await assert.rejects(f.before("apply_patch", { patchText: "*** Begin Patch\n*** Add File: Assets/Scripts/new.py\n+pass\n*** End Patch" }), /ATTAX010/)
    await assert.rejects(f.before("patch", { patch: "*** Begin Patch\n*** Update File: Assets/Scripts/existing.py\n*** Move to: Assets/Scripts/moved.py\n@@\n-old\n+old\n*** End Patch" }), /ATTAX010/)
  } finally { f.close() }
})

let call = 0
async function fixture(envMode?: string, guardConfig?: unknown) {
  const prev = process.env.ATTAX_GUARD_MODE
  if (envMode !== undefined) process.env.ATTAX_GUARD_MODE = envMode
  else delete process.env.ATTAX_GUARD_MODE

  const root = mkdtempSync(path.join(tmpdir(), "attax-guard-"))
  mkdirSync(path.join(root, "Assets/Scripts"), { recursive: true })
  mkdirSync(path.join(root, ".kilo/plans"), { recursive: true })
  if (guardConfig !== undefined) {
    mkdirSync(path.join(root, "Packages"), { recursive: true })
    writeFileSync(path.join(root, "Packages/manifest.json"), "{}")
    const raw = typeof guardConfig === "string" ? guardConfig : JSON.stringify(guardConfig)
    writeFileSync(path.join(root, ".kilo/attax-guard.json"), raw)
  }
  const hooks = await guard.server({ directory: root, worktree: root } as PluginInput)

  const before = async (tool: string, args: unknown, sessionID = "parent") =>
    hooks["tool.execute.before"]?.({ tool, sessionID, callID: String(++call) }, { args })
  const after = async (tool: string, args: unknown, output: string, sessionID = "parent") => {
    const res = { title: "", output, metadata: {} }
    await hooks["tool.execute.after"]?.({ tool, args, sessionID, callID: String(call) }, res)
    return res.output
  }
  const gatherContext = async (sessionID = "parent", query = "MyClass") => {
    await before("brain_search", { query, client_id: "attax-unity" }, sessionID)
    await before("find_code", { query }, sessionID)
  }
  const close = () => {
    if (prev !== undefined) process.env.ATTAX_GUARD_MODE = prev
    else delete process.env.ATTAX_GUARD_MODE
    rmSync(root, { recursive: true, force: true })
  }
  return { root, hooks, before, after, gatherContext, close }
}

test("context gate blocks plan and C# writes until Zengram and CGC are queried", async () => {
  const f = await fixture()
  try {
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/Foo.cs", content: "class Foo {}" }), /Zengram recall.*CodeGraphContext/s)
    await f.before("brain_search", { query: "foo" })
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/Foo.cs", content: "class Foo {}" }), /CodeGraphContext/)
    await f.before("find_code", { query: "Foo" })
    await f.before("write", { filePath: "Assets/Scripts/Foo.cs", content: "class Foo {}" })
  } finally {
    f.close()
  }
})

test("child sessions inherit parent Zengram and CGC context; execute Code Mode counts", async () => {
  const f = await fixture()
  try {
    await f.hooks.event?.({ event: { type: "session.created", properties: { info: { id: "child", parentID: "parent" } } } as never })
    await f.before("execute", { code: 'await tools.zengram.brain_search({ query: "x" }); await tools.CodeGraphContext.find_code({ query: "Foo" })' }, "parent")
    await f.before("write", { filePath: "Assets/Scripts/Foo.cs", content: "class Foo {}" }, "child")
  } finally {
    f.close()
  }
})

test("plan gate rejects missing header on write and warns on edit", async () => {
  const f = await fixture()
  try {
    await f.gatherContext()
    await assert.rejects(f.before("write", { filePath: ".kilo/plans/test.md", content: "# Plan\nNo header" }), /Plan rejected/)
    await f.before("write", { filePath: ".kilo/plans/test.md", content: VALID_PLAN_HEADER + "\n# Plan" })

    writeFileSync(path.join(f.root, ".kilo/plans/bad-edit.md"), "# Plan\nIncomplete\n")
    await f.before("edit", { filePath: ".kilo/plans/bad-edit.md", oldString: "Incomplete", newString: "Still incomplete" })
    const out = await f.after("edit", { filePath: ".kilo/plans/bad-edit.md", oldString: "Incomplete", newString: "Still incomplete" }, "edited")
    assert.match(out, /WARNING:.*missing these plan header items/)
    assert.equal(missingPlanMarkers(VALID_PLAN_HEADER).length, 0)
  } finally {
    f.close()
  }
})

test("grep gate rejects C# symbol searches until CGC queried for that symbol", async () => {
  const f = await fixture()
  try {
    await assert.rejects(f.before("grep", { pattern: "AtaxxMatchFlowService", path: "Assets/Scripts" }), /grep rejected/)
    await assert.rejects(f.before("grep", { pattern: "AtaxxMatchFlowService" }), /grep rejected/)
    await assert.rejects(f.before("grep", { pattern: "AtaxxMatchFlowService", path: "Assets" }), /grep rejected/)
    await assert.rejects(f.before("grep", { pattern: "AtaxxMatchFlowService", include: "*.{cs,asmdef}" }), /grep rejected/)
    for (const pat of [": BaseLogic", "<FooPresenter>", "Services.Get<FooPresenter>()", "[SerializeField]", "bool TryGetValue(", "[Ff]ooService"]) {
      await assert.rejects(f.before("grep", { pattern: pat, path: "Assets/Scripts" }), /grep rejected/, pat)
    }

    // Non-symbol text, non-.cs extensions, and non-code folders are allowed
    await f.before("grep", { pattern: "Domain Reload", include: "*.cs" })
    await f.before("grep", { pattern: "TODO: fix", include: "*.cs" })
    await f.before("grep", { pattern: "// attax-analyzer: allow ATTAX002", include: "*.cs" })
    await f.before("grep", { pattern: '"AtaxxMatchFlowService"', include: "*.cs" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService", include: "*.unity" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService", include: "*.csproj" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService", path: "Assets/Scenes" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService", path: "docs" })

    // Querying CGC unlocks that symbol
    await f.before("find_code", { query: "AtaxxMatchFlowService" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService", path: "Assets/Scripts" })
    await f.before("grep", { pattern: "AtaxxMatchFlowService" })
    assert.deepEqual(symbolsInPattern("class Foo | Bar_1"), ["Foo", "Bar_1"])
    assert.deepEqual(symbolsInPattern("Services.Get<FooPresenter>()"), ["Services.Get", "FooPresenter"])
    assert.equal(symbolsInPattern("Domain Reload"), null)
    assert.equal(symbolsInPattern("TODO: fix"), null)
  } finally {
    f.close()
  }
})

test("shell search gate catches rg, grep, findstr, Select-String, pipelines, wrappers, and inline scripts while allowing valid uses", async () => {
  const f = await fixture()
  try {
    mkdirSync(path.join(f.root, "Assets/Scenes"), { recursive: true })
    const blocked = [
      "rg -n AtaxxMatchFlowService",
      "rg -n AtaxxMatchFlowService Assets/Scripts",
      "rg -t cs AtaxxMatchFlowService",
      'rg -g "*.cs" -e AtaxxMatchFlowService',
      "git grep AtaxxMatchFlowService",
      "findstr /s AtaxxMatchFlowService Assets\\Scripts\\*.cs",
      "Select-String -Path Assets/Scripts/*.cs -Pattern AtaxxMatchFlowService",
      "sls AtaxxMatchFlowService Assets\\Scripts",
      "Get-ChildItem -Path Assets/Scripts -Recurse -Filter *.cs | Select-String AtaxxMatchFlowService",
      "gci -r *.cs | % { Get-Content $_ | Select-String AtaxxMatchFlowService }",
      "Get-ChildItem Assets/Scripts -r *.cs | Where-Object { (Get-Content $_ -Raw) -match 'AtaxxMatchFlowService' }",
      "foreach ($f in Get-ChildItem -r Assets/Scripts *.cs) { Select-String AtaxxMatchFlowService $f }",
      "fd -e cs | xargs rg -n AtaxxMatchFlowService",
      'pwsh -NoProfile -Command "rg -n \\"AtaxxMatchFlowService\\" Assets/Scripts"',
      'python -c "import pathlib, re; [p for p in pathlib.Path(\'Assets/Scripts\').rglob(\'*.cs\') if re.search(\'AtaxxMatchFlowService\', p.read_text())]"',
      "cgc list; rg -n AtaxxMatchFlowService",
      "rg -n AtaxxMatchFlowService; cgc find AtaxxMatchFlowService",
    ]
    for (const command of blocked) {
      await assert.rejects(f.before("bash", { command }), /rejected/, command)
    }
    await assert.rejects(f.before("background_process", { action: "monitor", command: "rg -n AtaxxMatchFlowService Assets/Scripts" }), /rejected/)

    // Allowed shell commands (stdout pipe filters, non-C# targets, filename listing, non-symbol phrases)
    const allowed = [
      'dotnet test Attax.Analyzers.slnx | Select-String "Failed"',
      "git log --oneline -20 | rg AtaxxMatchFlowService",
      "rg -n AtaxxMatchFlowService Assets/Scenes",
      'rg -n -g "*.unity" AtaxxMatchFlowService',
      'rg -n -g "!*.cs" AtaxxMatchFlowService',
      "rg -n -t md AtaxxMatchFlowService",
      "rg --files Assets/Scripts",
      'rg -n "Domain Reload" Assets/Scripts',
      "Select-String -Path Assets/Prefabs/*.prefab -Pattern AtaxxMatchFlowService",
      "cd Assets/Scenes && rg -n AtaxxMatchFlowService",
      "cgc find AtaxxMatchFlowService; rg -n AtaxxMatchFlowService",
    ]
    for (const command of allowed) {
      await f.before("bash", { command })
    }
  } finally {
    f.close()
  }
})

test("ATTAX002: Find* and GetComponent* blocked on local receivers unless suppressed", async () => {
  const f = await fixture()
  try {
    await f.gatherContext()
    const bad = `using UnityEngine;\nusing SavableObservable;\npublic class FooLogic : BaseLogic {\n  void Start() { var x = GetComponent<Transform>(); }\n}\n`
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/FooLogic.cs", content: bad }), /ATTAX002/)

    const localExempt = `using UnityEngine;\nusing SavableObservable;\npublic class FooLogic : BaseLogic {\n  void Spawn() { var go = new GameObject(); var c = go.GetComponent<Transform>(); }\n}\n`
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/FooLogic.cs", content: localExempt }), /ATTAX002/)

    const suppressed = `using UnityEngine;\nusing SavableObservable;\npublic class FooLogic : BaseLogic {\n  // attax-analyzer: allow ATTAX002\n  void Start() { var x = GetComponent<Transform>(); }\n}\n`
    await f.before("write", { filePath: "Assets/Scripts/FooLogic.cs", content: suppressed })
  } finally {
    f.close()
  }
})

test("ATTAX002 covers helpers, structs, local receivers, editor methods and honours [SuppressMessage]", () => {
  for (const source of [
    'class Helper { void Go() { var go = Make(); go.GetComponent<X>(); } }',
    'struct Helper { void Go() { target.AddComponent<X>(); } }',
    'class Helper { X Value => target.GetComponent<X>(); }',
    'class Helper {\n#if UNITY_EDITOR\n void Reset() { GetComponent<X>(); }\n#endif\n}',
    'class GameObjectPoolService : ISharedSingleton { void GetComponentCached() { go.GetComponent<X>(); } }',
  ]) assert.ok(scanAttax(source).some((d) => d.rule === "ATTAX002"), source)
  assert.equal(scanAttax('class Helper { void Go() { transform.parent.Find("child"); transform.GetChild(0).Find("child"); } }').filter((d) => d.rule === "ATTAX002").length, 2)
  assert.equal(scanAttax('class Helper { Transform value = GameObject.Find("root").transform.Find("child"); }').filter((d) => d.rule === "ATTAX002").length, 2)
  assert.equal(scanAttax('class Pool { [SuppressMessage("Attax", "ATTAX002", Justification = "bridge")] void GetComponentCached() { go.GetComponent<X>(); } }').filter((d) => d.rule === "ATTAX002").length, 0)
  assert.equal(scanAttax('[SuppressMessage("Attax", "ATTAX002:bridge")]\npublic static partial class Pool { void Go() { go.GetComponent<X>(); } }').filter((d) => d.rule === "ATTAX002").length, 0)
  // Method-level SuppressMessage must not leak to sibling methods.
  assert.equal(scanAttax('class Pool { [SuppressMessage("Attax", "ATTAX002")] void Ok() { go.GetComponent<X>(); } void Bad() { go.GetComponent<X>(); } }').filter((d) => d.rule === "ATTAX002").length, 1)
})

test("ATTAX009 detects syntactic presenter references and member access", () => {
  const source = 'struct Registry { FooPresenter field; void Run(FooPresenter p) { p.Show(); var x = Services.Get<FooPresenter>(); } }'
  assert.ok(scanAttax(source).filter((d) => d.rule === "ATTAX009").length >= 3)
  assert.equal(scanAttax('class FooPresenter : BaseObservablePresenter<M> { FooPresenter other; void Run() { other.Show(); } }').filter((d) => d.rule === "ATTAX009").length, 0)
  assert.equal(scanAttax('class Registry { string text = "FooPresenter"; /* FooPresenter p; */ }').filter((d) => d.rule === "ATTAX009").length, 0)
})

test("ATTAX002 recognises Transform.Find in methods, editor code, properties and initializers", () => {
  for (const source of [
    'class Helper { void Go() { transform.Find("child"); } }',
    'class Helper { Transform root; void Go() { root.Find("child"); } }',
    'struct Helper { void Go(UnityEngine.Transform root) { root.Find("child"); } }',
    'class Helper { void Go() { Transform local = transform; local.Find("child"); } }',
    'class Helper { void Go() { var local = gameObject.transform; local.Find("child"); } }',
    'class Helper { void Go() { transform.parent.Find("child"); transform.GetChild(0).Find("child"); } }',
    'class Helper { Transform Value => transform.Find("child"); }',
    'class Helper { Transform Value { get { return transform.Find("child"); } } }',
    'class Helper { Transform value = GameObject.Find("root").transform.Find("child"); }',
    'class Helper {\n#if UNITY_EDITOR\n void Reset() { transform.Find("child"); }\n#endif\n}',
  ]) assert.ok(scanAttax(source).some((d) => d.rule === "ATTAX002"), source)
  assert.equal(scanAttax('class Helper { void Go(List<int> items) { items.Find(x => x > 0); } }').filter((d) => d.rule === "ATTAX002").length, 0)
  assert.equal(scanAttax('class Helper { void Go() { /* transform.Find("x") */ var s = "transform.Find()"; } }').filter((d) => d.rule === "ATTAX002").length, 0)
})

test("ATTAX009 scans property initializers, nested owners and members declared after use", () => {
  for (const source of [
    'class Registry { FooPresenter Item { get; set; } }',
    'struct Registry { object Item => Services.Get<FooPresenter>(); }',
    'class Registry { object Item = Services.Get<FooPresenter>(); }',
    'class Registry { void Go() { view.Show(); } FooPresenter view; }',
    'class Outer { struct Inner { FooPresenter view; } }',
  ]) assert.ok(scanAttax(source).some((d) => d.rule === "ATTAX009"), source)
  const ds = scanAttax('class Registry { void Go() { view.Show(); } FooPresenter view; }').filter((d) => d.rule === "ATTAX009")
  assert.ok(ds.some((d) => d.message.includes("member 'Show'")))
})

test("ATTAX004: DOTween rules in Logic and Presenter", async () => {
  const f = await fixture()
  try {
    await f.gatherContext()
    const attax004 = `using DG.Tweening;\nusing SavableObservable;\npublic class FooPresenter : BaseObservablePresenter<FooDataModel> {\n  void Show() { DOTween.Sequence(); }\n}\n`
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/FooPresenter.cs", content: attax004 }), /ATTAX004/)

    const allowedFx = `using DG.Tweening;\npublic class FooFx {\n  void Animate(Tween t) { t.SetLink(null).OnKill(() => {}).Play(); DOTween.Sequence().Play(); }\n}\n`
    await f.before("write", { filePath: "Assets/Scripts/FooFx.cs", content: allowedFx })
  } finally {
    f.close()
  }
})

test("ATTAX008: Methods on BaseObservableDataModel blocked except lifecycle overrides", async () => {
  const f = await fixture()
  try {
    await f.gatherContext()
    const bad = `using SavableObservable;\npublic class MatchDataModel : BaseObservableDataModel {\n  public void ResetScore() {}\n}\n`
    await assert.rejects(f.before("write", { filePath: "Assets/Scripts/MatchDataModel.cs", content: bad }), /ATTAX008/)

    const good = `using SavableObservable;\npublic class MatchDataModel : BaseObservableDataModel {\n  protected override void EnsureFieldsInitialized() {}\n  protected override void OnValidate() {}\n  protected override void OnDestroy() {}\n}\n`
    await f.before("write", { filePath: "Assets/Scripts/MatchDataModel.cs", content: good })
  } finally {
    f.close()
  }
})

test("baseline violations survive unrelated edits; test files are excluded", async () => {
  const f = await fixture()
  try {
    await f.gatherContext()
    const target = path.join(f.root, "Assets/Scripts/LegacyModel.cs")
    const legacy = `using SavableObservable;\npublic class LegacyModel : BaseObservableDataModel {\n  public void OldHelper() {}\n}\n`
    writeFileSync(target, legacy)

    // Unrelated edit preserves baseline and emits warning rather than blocking
    await f.before("edit", { filePath: "Assets/Scripts/LegacyModel.cs", oldString: "public void OldHelper() {}", newString: "public void OldHelper() { /* ok */ }" })
    const out = await f.after("edit", { filePath: "Assets/Scripts/LegacyModel.cs", oldString: "public void OldHelper() {}", newString: "public void OldHelper() { /* ok */ }" }, "ok")
    assert.match(out, /Existing violation \(not blocked\):.*ATTAX008/)

    // Adding a second method is blocked
    await assert.rejects(
      f.before("edit", { filePath: "Assets/Scripts/LegacyModel.cs", oldString: "public void OldHelper() {}\n}", newString: "public void OldHelper() {}\n  public void NewMethod() {}\n}" }),
      /ATTAX008/,
    )

    // Test files are excluded from ATTAX002/004/008/009
    assert.equal(isAttaxLintPath("Assets/Tests/EditMode/FooTests.cs"), false)
    await f.before("write", { filePath: "Assets/Tests/EditMode/FooTests.cs", content: legacy })
  } finally {
    f.close()
  }
})

test("warn and off modes behave as expected", async () => {
  const warnF = await fixture("warn")
  try {
    await warnF.before("bash", { command: "rg -n AtaxxMatchFlowService Assets/Scripts" })
    const searchOut = await warnF.after("bash", { command: "rg -n AtaxxMatchFlowService Assets/Scripts" }, "ok")
    assert.match(searchOut, /bash \(rg\) rejected/)

    await warnF.before("write", { filePath: "Assets/Scripts/Bad.cs", content: `using SavableObservable;\npublic class BadModel : BaseObservableDataModel { public void X() {} }\n` })
    const out = await warnF.after("write", { filePath: "Assets/Scripts/Bad.cs" }, "written")
    assert.match(out, /Code write blocked until context is gathered/)
    assert.match(out, /ATTAX008/)
  } finally {
    warnF.close()
  }

  const offF = await fixture("off")
  try {
    await offF.before("bash", { command: "rg -n AtaxxMatchFlowService Assets/Scripts" })
    await offF.before("write", { filePath: "Assets/Scripts/Bad.cs", content: `using SavableObservable;\npublic class BadModel : BaseObservableDataModel { public void X() {} }\n` })
    assert.equal(scanAttax("").length, 0)
  } finally {
    offF.close()
  }
})

test("config loader: absent uses defaults, invalid logs once and uses defaults", async () => {
  const absent = mkdtempSync(path.join(tmpdir(), "attax-guard-cfg-"))
  try {
    const res = loadAttaxGuardConfig(absent)
    assert.equal(res.error, undefined)
    assert.equal(res.config.scriptsRoot, "Assets/Scripts")
    assert.equal(res.config.mode, "enforce")
  } finally {
    rmSync(absent, { recursive: true, force: true })
  }

  const origErr = console.error
  const logged: string[] = []
  console.error = (...args: unknown[]) => { logged.push(args.map(String).join(" ")) }
  const bad = await fixture(undefined, "{not valid json")
  try {
    assert.equal(logged.length, 1)
    assert.match(logged[0], /Failed to parse.*Using built-in defaults/)
    await bad.gatherContext()
    await assert.rejects(bad.before("write", { filePath: "Assets/Scripts/Bad.ps1", content: "" }), /ATTAX010/)
  } finally {
    console.error = origErr
    bad.close()
  }
})

test("config overrides: custom scriptsRoot, excludedDirectories, and rule off", async () => {
  const f = await fixture(undefined, {
    mode: "enforce",
    scriptsRoot: "Assets/GameCode",
    excludedDirectories: ["Library", "Generated"],
    rules: { ATTAX008: "off", ATTAX010: "error" },
  })
  try {
    await f.gatherContext()
    // ATTAX010 uses custom scriptsRoot
    await assert.rejects(f.before("write", { filePath: "Assets/GameCode/tool.py", content: "" }), /ATTAX010/)
    await f.before("write", { filePath: "Assets/Scripts/tool.py", content: "" })

    // excludedDirectories skips lint
    await f.before("write", {
      filePath: "Assets/GameCode/Generated/Gen.cs",
      content: "class Gen { void F() { GetComponent<Transform>(); } }",
    })

    // rule ATTAX008 set to off does not block
    await f.before("write", {
      filePath: "Assets/GameCode/MyDataModel.cs",
      content: "using SavableObservable;\npublic class MyDataModel : BaseObservableDataModel { public void Helper() {} }",
    })

    // ATTAX002 still enforced
    await assert.rejects(
      f.before("write", {
        filePath: "Assets/GameCode/Bad.cs",
        content: "class Bad { void F() { GetComponent<Transform>(); } }",
      }),
      /ATTAX002/,
    )
  } finally {
    f.close()
  }
})

test("gates: each one can be switched off, plan header and memory hint can be replaced", async () => {
  const noContext = "using UnityEngine;\npublic class A : MonoBehaviour {}\n"
  const off = await fixture(undefined, { gates: { plan: false, memory: false, codeGraph: false, search: false } })
  try {
    await off.before("write", { filePath: "Assets/Scripts/A.cs", content: noContext })
    await off.before("write", { filePath: ".kilo/plans/p.md", content: "# any plan" })
    await off.before("grep", { pattern: "AtaxxMatchFlowService", path: "Assets/Scripts" })
    // The code rules do not depend on the gates.
    await assert.rejects(off.before("write", { filePath: "Assets/Scripts/B.cs", content: "class B { void F() { GetComponent<Transform>(); } }" }), /ATTAX002/)
  } finally { off.close() }

  const graphOnly = await fixture(undefined, { gates: { memory: false } })
  try {
    await assert.rejects(graphOnly.before("write", { filePath: "Assets/Scripts/A.cs", content: noContext }), (e: Error) => /CodeGraphContext/.test(e.message) && !/Zengram/.test(e.message))
  } finally { graphOnly.close() }

  const custom = await fixture(undefined, { gates: { codeGraph: false }, memoryHint: "ask the wiki first", planMarkers: ["## Goal", "## Tests"] })
  try {
    await assert.rejects(custom.before("write", { filePath: "Assets/Scripts/A.cs", content: noContext }), /ask the wiki first/)
    await custom.gatherContext()
    await assert.rejects(custom.before("write", { filePath: ".kilo/plans/p.md", content: "## Goal\n" }), /Missing: ## Tests/)
    await custom.before("write", { filePath: ".kilo/plans/p.md", content: "## Goal\n## Tests\n" })
  } finally { custom.close() }
})

test("gates: a wrong key falls back to the defaults", () => {
  const root = mkdtempSync(path.join(tmpdir(), "attax-guard-"))
  try {
    writeFileSync(path.join(root, "bad.json"), JSON.stringify({ gates: { memry: false } }))
    const loaded = loadAttaxGuardConfig(root, "bad.json")
    assert.match(loaded.error ?? "", /'gates' takes plan, memory, codeGraph, search/)
    assert.equal(loaded.config.gates.memory, true)
  } finally { rmSync(root, { recursive: true, force: true }) }
})
