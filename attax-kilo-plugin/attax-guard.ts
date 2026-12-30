/**
 * attax-guard: enforces a plan header, the "CodeGraphContext, not grep" rule,
 * ATTAX010 standalone script creation gate, and pre-mutation lexical linting for high-signal
 * Attax.Analyzers architectural rules (ATTAX002, ATTAX004, ATTAX008, ATTAX009).
 *
 * 1. Plan gate: a plan file (.kilo/plans/*.md or the global Kilo plans folder) must contain the
 *    "Required for this plan" header (or the texts in config `planMarkers`). Writes without it are rejected; edits that
 *    leave it incomplete get a warning appended to the tool result.
 * 2. Context gate: before the first write to a plan or to C# code in a session, the agent must
 *    have queried Zengram (brain_search/query/briefing/reflect/entities) and CodeGraphContext
 *    (find_code/analyze_code_relationships/execute_cypher_query, or `cgc find|analyze|query`).
 *    Child sessions (subagents) inherit what their parent already did.
 * 3. Direct code search gate: `grep` and shell/PowerShell search commands (`rg`, `grep`, `git grep`,
 *    `ag`, `ack`, `findstr`, `Select-String`/`sls`, and `Get-ChildItem`/`Get-Content` search pipelines)
 *    searching for a C# symbol name in C# code (including omitted path/glob that covers source folders)
 *    are rejected with the CodeGraphContext call to use instead. Allowed once the session (or a parent)
 *    has already queried CodeGraphContext for that name, so a stale or empty graph never blocks work.
 *    Text that is not a symbol (strings, phrases, regexes, YAML, scene/prefab data, other file types,
 *    and folders outside C# source folders) and stdout pipe filters (e.g. `dotnet test | Select-String`)
 *    are never blocked.
 * 4. ATTAX010 gate: blocks creating new standalone tooling scripts under Assets/Scripts.
 * 5. Analyzer sync gate (ATTAX002, ATTAX004, ATTAX008, ATTAX009): pre-mutation lexical check on
 *    Assets/Scripts/*.cs (excluding Tests, Library, Temp, obj, PackageCache, .kilo/temp) blocking newly
 *    introduced architectural violations while permitting unchanged baseline violations with a warning.
 *    (Remaining ATTAX*, TATTAX*, UNITY*, and MMVC* rules are enforced by Attax.AnalyzerCli.)
 *
 * Calls made through the `execute` (Code Mode) tool count too: `tools.CodeGraphContext.*` and
 * `tools.zengram.*` inside its `code` argument are recognised.
 *
 * Config: .kilo/attax-guard.json under the project root (or env ATTAX_GUARD_CONFIG).
 * Every gate has a switch in config `gates`: plan, memory, codeGraph, search.
 * Built-in defaults apply when absent or invalid (invalid config is logged once).
 * Mode: config `mode` (default "enforce"), overridden by env ATTAX_GUARD_MODE = enforce | warn | off.
 */
import type { Plugin } from "@kilocode/plugin"
import { existsSync, readFileSync, realpathSync, statSync } from "node:fs"
import { dirname, basename, extname, isAbsolute, join, relative, resolve, sep } from "node:path"

type Stats = { parent?: string; zengram: number; cgc: number; cgcTerms: Set<string> }
export type AttaxDiagnostic = { rule: string; identity: string; line: number; message: string }
type Change = { from: string; to: string; before: string; after: string }
export type GuardMode = "enforce" | "warn" | "off"
export type RuleSeverity = "error" | "warn" | "off"
export type GateName = "plan" | "memory" | "codeGraph" | "search"
export type AttaxGuardConfig = {
  mode: GuardMode
  scriptsRoot: string
  excludedDirectories: string[]
  nonCodeDirectories: string[]
  rules: Record<string, RuleSeverity>
  gates: Record<GateName, boolean>
  /** Texts a plan must contain in its first 60 lines; empty = the built-in header. */
  planMarkers: string[]
  /** How to ask the project memory, shown when the memory gate rejects a write. */
  memoryHint: string
}

export const DEFAULT_CONFIG: AttaxGuardConfig = {
  mode: "enforce",
  scriptsRoot: "Assets/Scripts",
  excludedDirectories: ["Library", "Temp", "obj", "PackageCache", ".kilo/temp"],
  nonCodeDirectories: [],
  rules: {
    ATTAX002: "error",
    ATTAX004: "error",
    ATTAX008: "error",
    ATTAX009: "error",
    ATTAX010: "error",
  },
  gates: { plan: true, memory: true, codeGraph: true, search: true },
  planMarkers: [],
  memoryHint: 'brain_search with the "client_id" of this project (format "index"), see AGENTS.md',
}

const KNOWN_GUARD_RULES = new Set(["ATTAX002", "ATTAX004", "ATTAX008", "ATTAX009", "ATTAX010"])
const VALID_MODES = new Set<GuardMode>(["enforce", "warn", "off"])
const VALID_SEVERITIES = new Set<RuleSeverity>(["error", "warn", "off"])

const findUnityRoot = (startDir: string): string => {
  let cur = resolve(startDir)
  for (;;) {
    if (existsSync(join(cur, "Packages", "manifest.json"))) return cur
    const parent = dirname(cur)
    if (parent === cur) return resolve(startDir)
    cur = parent
  }
}

export function loadAttaxGuardConfig(
  root: string,
  configPathOverride?: string,
): { config: AttaxGuardConfig; error?: string; path: string } {
  const unityRoot = findUnityRoot(root)
  const rawOverride = configPathOverride ?? process.env.ATTAX_GUARD_CONFIG
  const cfgPath = rawOverride && rawOverride.trim()
    ? resolve(root, rawOverride.trim())
    : join(unityRoot, ".kilo", "attax-guard.json")

  const cloneDefaults = (): AttaxGuardConfig => ({
    mode: DEFAULT_CONFIG.mode,
    scriptsRoot: DEFAULT_CONFIG.scriptsRoot,
    excludedDirectories: [...DEFAULT_CONFIG.excludedDirectories],
    nonCodeDirectories: [...DEFAULT_CONFIG.nonCodeDirectories],
    rules: { ...DEFAULT_CONFIG.rules },
    gates: { ...DEFAULT_CONFIG.gates },
    planMarkers: [...DEFAULT_CONFIG.planMarkers],
    memoryHint: DEFAULT_CONFIG.memoryHint,
  })

  if (!existsSync(cfgPath)) {
    return { config: cloneDefaults(), path: cfgPath }
  }

  let parsed: unknown
  try {
    parsed = JSON.parse(readFileSync(cfgPath, "utf8"))
  } catch (err) {
    return {
      config: cloneDefaults(),
      error: `Failed to parse ${cfgPath}: ${err instanceof Error ? err.message : String(err)}`,
      path: cfgPath,
    }
  }

  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
    return {
      config: cloneDefaults(),
      error: `Invalid ${cfgPath}: expected a JSON object.`,
      path: cfgPath,
    }
  }

  const obj = parsed as Record<string, unknown>
  const cfg = cloneDefaults()

  if (obj.mode !== undefined) {
    if (typeof obj.mode === "string" && VALID_MODES.has(obj.mode.toLowerCase() as GuardMode)) {
      cfg.mode = obj.mode.toLowerCase() as GuardMode
    } else {
      return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'mode' must be enforce | warn | off.`, path: cfgPath }
    }
  }

  if (obj.scriptsRoot !== undefined) {
    if (typeof obj.scriptsRoot === "string" && obj.scriptsRoot.trim()) {
      cfg.scriptsRoot = obj.scriptsRoot.trim().replace(/\\/g, "/").replace(/^\/+|\/+$/g, "")
    } else {
      return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'scriptsRoot' must be a non-empty string.`, path: cfgPath }
    }
  }

  for (const key of ["excludedDirectories", "nonCodeDirectories"] as const) {
    if (obj[key] !== undefined) {
      if (Array.isArray(obj[key]) && (obj[key] as unknown[]).every((v) => typeof v === "string")) {
        cfg[key] = (obj[key] as string[]).map((s) => s.trim().replace(/\\/g, "/").replace(/^\/+|\/+$/g, "")).filter(Boolean)
      } else {
        return { config: cloneDefaults(), error: `Invalid ${cfgPath}: '${key}' must be an array of strings.`, path: cfgPath }
      }
    }
  }

  if (obj.gates !== undefined) {
    if (!obj.gates || typeof obj.gates !== "object" || Array.isArray(obj.gates)) {
      return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'gates' must be an object.`, path: cfgPath }
    }
    for (const [k, v] of Object.entries(obj.gates as Record<string, unknown>)) {
      if (!Object.hasOwn(DEFAULT_CONFIG.gates, k) || typeof v !== "boolean") {
        return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'gates' takes ${Object.keys(DEFAULT_CONFIG.gates).join(", ")} with true or false.`, path: cfgPath }
      }
      cfg.gates[k as GateName] = v
    }
  }

  if (obj.planMarkers !== undefined) {
    if (Array.isArray(obj.planMarkers) && obj.planMarkers.every((v) => typeof v === "string" && v.trim())) {
      cfg.planMarkers = obj.planMarkers as string[]
    } else {
      return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'planMarkers' must be an array of non-empty strings.`, path: cfgPath }
    }
  }

  if (obj.memoryHint !== undefined) {
    if (typeof obj.memoryHint === "string" && obj.memoryHint.trim()) cfg.memoryHint = obj.memoryHint.trim()
    else return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'memoryHint' must be a non-empty string.`, path: cfgPath }
  }

  if (obj.rules !== undefined) {
    if (!obj.rules || typeof obj.rules !== "object" || Array.isArray(obj.rules)) {
      return { config: cloneDefaults(), error: `Invalid ${cfgPath}: 'rules' must be an object.`, path: cfgPath }
    }
    for (const [k, v] of Object.entries(obj.rules as Record<string, unknown>)) {
      const ruleKey = k.toUpperCase()
      if (!KNOWN_GUARD_RULES.has(ruleKey)) {
        return { config: cloneDefaults(), error: `Invalid ${cfgPath}: unknown rule '${k}'.`, path: cfgPath }
      }
      if (typeof v !== "string" || !VALID_SEVERITIES.has(v.toLowerCase() as RuleSeverity)) {
        return { config: cloneDefaults(), error: `Invalid ${cfgPath}: rule '${k}' must be error | warn | off.`, path: cfgPath }
      }
      cfg.rules[ruleKey] = v.toLowerCase() as RuleSeverity
    }
  }

  return { config: cfg, path: cfgPath }
}

const ZENGRAM = /brain_(search|query|briefing|reflect|entities|research)$/
const CGC_TOOL = /(find_code|analyze_code_relationships|execute_cypher_query|find_dead_code|get_repository_stats)$/
const CODEMODE_CGC = /tools\.CodeGraphContext\.(find_code|analyze_code_relationships|execute_cypher_query|find_dead_code|get_repository_stats)\b/
const CODEMODE_ZENGRAM = /tools\.zengram\.brain_(search|query|briefing|reflect|entities|research)\b/
const WRITE_TOOLS = new Set(["write", "edit", "multiedit", "apply_patch", "patch"])
const SCRIPT_EXTENSIONS = new Set([".ps1", ".psm1", ".psd1", ".sh", ".bash", ".zsh", ".fish", ".cmd", ".bat", ".py", ".pyw", ".js", ".mjs", ".cjs", ".ts", ".mts", ".cts", ".tsx", ".jsx", ".lua", ".rb", ".pl", ".ipynb", ".csx"])

/** C# keywords and modifiers that surround a symbol in declaration searches ("class Foo"). */
const CS_KEYWORDS = new Set([
  "class", "struct", "interface", "enum", "record", "delegate", "void",
  "public", "private", "protected", "internal", "static", "new",
  "abstract", "override", "virtual", "partial", "sealed", "readonly", "async",
  "event", "namespace", "using", "const", "var", "get", "set", "init",
  "bool", "byte", "sbyte", "char", "decimal", "double", "float",
  "int", "uint", "long", "ulong", "short", "ushort", "object", "string",
  "dynamic", "nint", "nuint", "ref", "out", "in", "params", "where", "unsafe", "extern", "volatile",
])

export const PLAN_MARKERS: Array<[string, RegExp]> = [
  ["AGENTS.md pointer ('Before implementing, read `AGENTS.md`')", /Before implementing, read `AGENTS\.md`/],
  ["`codegraphcontext` line", /\*\*`codegraphcontext`\*\*\s*:/],
  ["`unity-cli` line", /\*\*`unity-cli`\*\*\s*:/],
  ["`mmvc-unity` line", /\*\*`mmvc-unity`\*\*\s*:/],
  ["`zengram-mcp` line", /\*\*`zengram-mcp`\*\*\s*:/],
  ["`docs` line", /\*\*`docs`\*\*\s*:/],
]

export function isPlanPath(p: string): boolean {
  const n = p.replace(/\\/g, "/").toLowerCase()
  return n.endsWith(".md") && (n.includes("/.kilo/plans/") || n.startsWith(".kilo/plans/") || n.includes("/kilo/plans/"))
}

export function isCodePath(p: string): boolean {
  const n = p.replace(/\\/g, "/").toLowerCase()
  return n.endsWith(".cs") && !n.includes("/library/") && !n.includes("/packagecache/")
}

const escapeRegExp = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")

export function isAttaxLintPath(p: string, root?: string, config?: Pick<AttaxGuardConfig, "scriptsRoot" | "excludedDirectories">): boolean {
  const rel = root ? relative(root, resolve(root, p)) : p
  const n = rel.replace(/\\/g, "/").toLowerCase()
  if (!n.endsWith(".cs")) return false
  const excluded = (config?.excludedDirectories ?? DEFAULT_CONFIG.excludedDirectories).map((d) => d.toLowerCase())
  for (const dir of excluded) {
    if (!dir) continue
    if (n.startsWith(`${dir}/`) || n.includes(`/${dir}/`)) return false
  }
  if (n.includes("/tests/") || n.startsWith("tests/") || n.endsWith("tests.cs")) return false
  const scriptsRoot = (config?.scriptsRoot ?? DEFAULT_CONFIG.scriptsRoot).toLowerCase().replace(/^\/+|\/+$/g, "")
  if (!scriptsRoot) return false
  return n.includes(`/${scriptsRoot}/`) || n.startsWith(`${scriptsRoot}/`)
}

/** Returns the missing header items; only the first 60 lines count, so the header must come first. */
/** Header items a plan lacks. `custom` texts replace the built-in header. */
export function missingPlanMarkers(text: string, custom: string[] = []): string[] {
  const head = text.split(/\r?\n/).slice(0, 60).join("\n")
  if (custom.length) return custom.filter((marker) => !head.includes(marker))
  return PLAN_MARKERS.filter(([, re]) => !re.test(head)).map(([name]) => name)
}

/** File paths touched by a write-like tool call. */
export function targetPaths(tool: string, args: any): string[] {
  if (!args) return []
  if (typeof args.filePath === "string") return [args.filePath]
  if (typeof args.path === "string") return [args.path]
  const patch: string = args.patchText ?? args.patch ?? args.input ?? ""
  if (typeof patch !== "string") return []
  return [...patch.matchAll(/^\*\*\* (?:Add|Update|Delete) File: (.+)$/gm)].map((m) => m[1].trim())
}

/** Lower-case identifiers (and their dotted parts) found in free text, for the CGC "already tried" check. */
export function termsOf(text: string): string[] {
  return (text.match(/[A-Za-z_][A-Za-z0-9_]*/g) ?? []).map((t) => t.toLowerCase())
}

/**
 * If a grep/search pattern is a search for C# symbol names, returns those names; otherwise null.
 * A symbol search is: alternatives separated by `|` (and optional C# syntax delimiters `:`, `<`, `>`,
 * `=`, `(`, `)`, `[`, `]`, `;`, `,`), where each non-empty chunk is a single identifier (optionally dotted,
 * optionally wrapped in \b, or preceded by C# keywords/types such as `class Foo` or `bool TryGet`), and
 * each identifier looks like a symbol (mixed case, or contains a digit or an underscore).
 * Phrases ("Domain Reload"), generic words ("error"), quoted strings, and other punctuation return null.
 */
export function symbolsInPattern(pattern: string): string[] | null {
  const normalized = pattern
    .replace(/\[([A-Za-z])([A-Za-z])\]/g, (m, a, b) => (a.toLowerCase() === b.toLowerCase() ? a : m))
    .replace(/\\[bBsSwWdD][+*?]?/g, " ")
    .replace(/\\\./g, ".")
    .replace(/\\([()[\]{}<>])/g, " ")
  const names: string[] = []
  for (const alt of normalized.split("|")) {
    const trimmedAlt = alt.trim()
    if (!trimmedAlt) return null
    const chunks = trimmedAlt.split(/[:<>=\[\]()^$?*+;,]+/).map((c) => c.trim()).filter(Boolean)
    if (!chunks.length) continue
    for (const chunk of chunks) {
      const tokens = chunk.split(/\s+/).filter((t) => t && !CS_KEYWORDS.has(t.toLowerCase()))
      if (!tokens.length) continue
      if (tokens.length !== 1) return null
      const name = tokens[0].replace(/^\.+|\.+$/g, "")
      if (!/^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$/.test(name)) return null
      // Plain words ("error") and all-caps markers ("TODO") are text; symbols are mixed case or contain _ or a digit.
      if (!(/[A-Z]/.test(name) && /[a-z]/.test(name)) && !/[_0-9]/.test(name)) return null
      names.push(name)
    }
  }
  return names.length ? names : null
}

const NON_CODE_DIRS = new Set([
  "docs", ".kilo", ".git", "node_modules", "library", "temp", "obj", "logs", "usersettings",
  "projectsettings", "packages", "tools", "builds", "build",
  "assets/scenes", "assets/prefabs", "assets/localization", "assets/sprites",
  "assets/fonts", "assets/shaders", "assets/settings", "assets/resources",
  "assets/addressableassetsdata", "assets/boardshapes", "assets/texts",
  "assets/textmesh pro", "assets/_recovery", "assets/audio", "assets/materials",
  "assets/textures", "assets/animations", "assets/animators", "assets/models",
  "assets/externaldependencymanager",
])
const CODE_DIRS = ["assets/scripts", "assets/tests", "assets/samples", "assets/editor", "assets/plugins", "src", "tests"]
const NON_CS_FILE_EXTENSIONS = new Set([
  ".unity", ".prefab", ".asset", ".meta", ".mat", ".md", ".markdown", ".json", ".yaml", ".yml",
  ".xml", ".txt", ".asmdef", ".asmref", ".csproj", ".slnx", ".sln", ".ps1", ".psm1", ".psd1",
  ".sh", ".bash", ".zsh", ".cmd", ".bat", ".py", ".ts", ".mts", ".cts", ".tsx", ".js", ".mjs",
  ".cjs", ".jsx", ".shader", ".hlsl", ".cginc", ".uss", ".uxml", ".csv", ".sql", ".log",
  ".png", ".jpg", ".jpeg", ".gif", ".webp", ".wav", ".mp3", ".ogg", ".onnx", ".preset",
  ".ttf", ".otf", ".dll", ".csx", ".toml", ".ini", ".cfg", ".html", ".css", ".scss",
])

function filterMatchesCSharp(filter: string): "yes" | "no" | "neutral" {
  const f = filter.trim().toLowerCase()
  if (!f) return "neutral"
  if (f === "*" || f === "*.*" || f === "**/*") return "neutral"
  if (f.startsWith("type:")) {
    const t = f.slice(5)
    return t === "cs" || t === "csharp" ? "yes" : "no"
  }
  if (f.startsWith("!type:")) {
    const t = f.slice(6)
    return t === "cs" || t === "csharp" ? "no" : "neutral"
  }
  if (f.startsWith("!")) {
    const inner = f.slice(1)
    if (/(?:^|[/*.{,])cs(?![a-z0-9_])/.test(inner)) return "no"
    return "neutral"
  }
  if (/(?:\*\.|\.|[,{]\s*)cs(?![a-z0-9_])/.test(f)) return "yes"
  // Any explicit extension or brace glob without cs excludes .cs
  if (/\.([a-z0-9_*]+|\{[^}]+\})/i.test(f)) return "no"
  return "neutral"
}

function normalizeTargetRel(rawPath: string, root?: string, cwd?: string): { rel: string; outsideRoot: boolean; abs?: string } {
  const clean = rawPath.trim()
  if (!root) {
    let n = clean.replace(/\\/g, "/").toLowerCase().replace(/^\.\//, "").replace(/\/+$/, "")
    const assetsIdx = n.indexOf("/assets/")
    if (assetsIdx >= 0) n = n.slice(assetsIdx + 1)
    else if (/^[a-z]:\//.test(n)) {
      const m = n.match(/\/(src|tests|docs|\.kilo|packages|library|temp|obj|projectsettings)(?:\/|$)/)
      if (m?.index !== undefined) n = n.slice(m.index + 1)
    }
    return { rel: n || ".", outsideRoot: false }
  }
  const base = cwd ? resolve(root, cwd) : root
  const abs = resolve(base, clean)
  const r = relative(root, abs).replace(/\\/g, "/").toLowerCase()
  const outsideRoot = r === ".." || r.startsWith("../") || isAbsolute(r)
  return { rel: r === "" ? "." : r.replace(/\/+$/, ""), outsideRoot, abs }
}

function pathTargetsCSharp(rawPath: string, root?: string, cwd?: string): boolean {
  const { rel, outsideRoot, abs } = normalizeTargetRel(rawPath, root, cwd)
  if (outsideRoot) return false
  if (/(^|\/)(library|packagecache|temp|obj|\.git|node_modules)(\/|$)/.test(rel)) return false
  const ext = extname(rel)
  if (ext) {
    let isDir = false
    if (abs && existsSync(abs)) {
      try { isDir = statSync(abs).isDirectory() } catch { isDir = false }
    }
    if (!isDir) {
      if (ext === ".cs") return true
      if (NON_CS_FILE_EXTENSIONS.has(ext)) return false
    }
  }
  if (rel === "." || rel === "assets") return true
  if (CODE_DIRS.some((d) => rel === d || rel.startsWith(`${d}/`))) return true
  if (NON_CODE_DIRS.has(rel) || [...NON_CODE_DIRS].some((d) => rel.startsWith(`${d}/`))) return false
  // Any other directory directly under Assets/ (not in NON_CODE_DIRS) could hold C# scripts
  if (rel.startsWith("assets/")) return true
  return false
}

/**
 * True when a search call targets C# source code:
 * - explicit include/glob/type matches `.cs` (unless excluded or under Library/PackageCache), OR
 * - no non-`.cs` extension filter is active AND target path(s) (or omitted path / cwd) cover C# source folders.
 */
export function targetsCSharp(args: any, root?: string, cwd?: string): boolean {
  const rawIncludes: string[] = []
  if (typeof args?.include === "string" && args.include.trim()) rawIncludes.push(args.include)
  if (Array.isArray(args?.includes)) {
    for (const i of args.includes) if (typeof i === "string" && i.trim()) rawIncludes.push(i)
  }
  const rawPaths: string[] = []
  if (typeof args?.path === "string" && args.path.trim()) rawPaths.push(args.path)
  if (Array.isArray(args?.paths)) {
    for (const p of args.paths) if (typeof p === "string" && p.trim()) rawPaths.push(p)
  }

  const paths: string[] = []
  for (const p of rawPaths) {
    if (/[*?]/.test(p)) {
      const norm = p.replace(/\\/g, "/")
      const slash = norm.lastIndexOf("/")
      if (slash >= 0) {
        const dirPart = norm.slice(0, slash)
        const globPart = norm.slice(slash + 1)
        if (dirPart && !/[*?]/.test(dirPart)) paths.push(dirPart)
        if (globPart) rawIncludes.push(globPart)
      } else {
        rawIncludes.push(norm)
      }
    } else {
      paths.push(p)
    }
  }

  let hasExplicitPositiveInclude = false
  let positiveMatchesCs = false
  for (const inc of rawIncludes) {
    const verdict = filterMatchesCSharp(inc)
    if (verdict === "no" && inc.startsWith("!")) return false
    if (!inc.startsWith("!") && verdict !== "neutral") {
      hasExplicitPositiveInclude = true
      if (verdict === "yes") positiveMatchesCs = true
    }
  }
  if (hasExplicitPositiveInclude && !positiveMatchesCs) return false

  if (paths.length) return paths.some((p) => pathTargetsCSharp(p, root, cwd))
  if (positiveMatchesCs) return true
  return pathTargetsCSharp(".", root, cwd)
}

type ShellToken = { text: string; raw: string; quoted: boolean; op?: ";" | "&&" | "||" | "|" | "\n" }
type SearchSpec = { tool: string; patterns: string[]; paths: string[]; includes: string[]; raw: string }
type ShellEvent =
  | { type: "cgc"; text: string }
  | { type: "search"; search: SearchSpec; cwd: string }

function tokenizeShell(command: string): ShellToken[] {
  const tokens: ShellToken[] = []
  let i = 0
  let parenDepth = 0
  let braceDepth = 0
  const len = command.length

  while (i < len) {
    const ch = command[i]
    if (ch === " " || ch === "\t" || ch === "\r") { i++; continue }
    if (ch === "\n") {
      if (parenDepth === 0 && braceDepth === 0) tokens.push({ text: "\n", raw: "\n", quoted: false, op: "\n" })
      i++; continue
    }
    if (parenDepth === 0 && braceDepth === 0) {
      if (ch === ";") { tokens.push({ text: ";", raw: ";", quoted: false, op: ";" }); i++; continue }
      if (ch === "&" && command[i + 1] === "&") { tokens.push({ text: "&&", raw: "&&", quoted: false, op: "&&" }); i += 2; continue }
      if (ch === "|" && command[i + 1] === "|") { tokens.push({ text: "||", raw: "||", quoted: false, op: "||" }); i += 2; continue }
      if (ch === "|") { tokens.push({ text: "|", raw: "|", quoted: false, op: "|" }); i++; continue }
    }

    const tokStart = i
    let text = ""
    let quoted = false
    while (i < len) {
      const c = command[i]
      if (parenDepth === 0 && braceDepth === 0 && (c === " " || c === "\t" || c === "\r" || c === "\n" || c === ";" || c === "|" || (c === "&" && command[i + 1] === "&"))) break
      if (c === "'") {
        if (parenDepth === 0 && braceDepth === 0) quoted = true
        i++
        while (i < len) {
          if (command[i] === "'" && command[i + 1] === "'") { text += "'"; i += 2; continue }
          if (command[i] === "'") { i++; break }
          text += command[i++]
        }
        continue
      }
      if (c === '"') {
        if (parenDepth === 0 && braceDepth === 0) quoted = true
        i++
        while (i < len) {
          if (command[i] === "`" && i + 1 < len) { text += command[i + 1]; i += 2; continue }
          if (command[i] === "\\" && command[i + 1] === '"') { text += '"'; i += 2; continue }
          if (command[i] === '"') { i++; break }
          text += command[i++]
        }
        continue
      }
      if (c === "`" && i + 1 < len) { text += command[i + 1]; i += 2; continue }
      if (c === "(") parenDepth++
      else if (c === ")" && parenDepth > 0) parenDepth--
      else if (c === "{") braceDepth++
      else if (c === "}" && braceDepth > 0) braceDepth--
      text += c
      i++
    }
    if (text || quoted) tokens.push({ text, raw: command.slice(tokStart, i), quoted })
  }
  return tokens
}

function splitShellStatements(tokens: ShellToken[]): ShellToken[][][] {
  const statements: ShellToken[][][] = []
  let stages: ShellToken[][] = []
  let cur: ShellToken[] = []
  for (const t of tokens) {
    if (t.op === ";" || t.op === "&&" || t.op === "||" || t.op === "\n") {
      if (cur.length) stages.push(cur)
      if (stages.length) statements.push(stages)
      stages = []; cur = []
    } else if (t.op === "|") {
      if (cur.length) stages.push(cur)
      cur = []
    } else {
      cur.push(t)
    }
  }
  if (cur.length) stages.push(cur)
  if (stages.length) statements.push(stages)
  return statements
}

function normalizeCmdName(token: string): string {
  const base = token.replace(/\\/g, "/").split("/").pop() ?? token
  return base.replace(/\.(exe|cmd|bat|ps1)$/i, "").toLowerCase()
}

function stripStagePrefix(stage: ShellToken[]): { cmd: string; args: ShellToken[]; viaXargs: boolean } {
  let idx = 0
  let viaXargs = false
  while (idx < stage.length) {
    const t = stage[idx]
    if (!t.quoted && (t.text === "&" || t.text === "." || /^[A-Za-z_]\w*=/.test(t.text))) { idx++; continue }
    if (!t.quoted && normalizeCmdName(t.text) === "xargs") {
      viaXargs = true
      idx++
      const xargsValueFlags = new Set(["-n", "-P", "-I", "-L", "-s", "-d", "-E", "-a"])
      while (idx < stage.length && stage[idx].text.startsWith("-")) {
        const f = stage[idx].text
        idx++
        if (xargsValueFlags.has(f) && idx < stage.length) idx++
      }
      continue
    }
    break
  }
  if (idx >= stage.length) return { cmd: "", args: [], viaXargs }
  return { cmd: normalizeCmdName(stage[idx].text), args: stage.slice(idx + 1), viaXargs }
}

const RG_VALUE_FLAGS = new Set([
  "-A", "-B", "-C", "--context", "--after-context", "--before-context",
  "-m", "--max-count", "--max-depth", "-j", "--threads", "--color", "--colors",
  "--encoding", "-E", "--sort", "--sortr", "--path-separator", "--engine",
  "--pre", "--pre-glob", "-M", "--max-columns", "--field-context-separator",
  "--field-match-separator", "--replace", "-r", "--exclude", "--exclude-dir",
  "--exclude-from", "--label", "--ignore-file", "--type-add", "--type-clear",
])

function splitCommaItems(val: string, quoted: boolean): string[] {
  return quoted ? [val] : val.split(",").map((v) => v.trim()).filter(Boolean)
}

function parseGrepLikeArgs(tool: string, args: ShellToken[], root?: string): { patterns: string[]; paths: string[]; includes: string[]; isListingOnly: boolean; hasExplicitFilterOrPath: boolean } {
  const patterns: string[] = []
  const paths: string[] = []
  const includes: string[] = []
  const positionals: string[] = []
  let hasPatternFlag = false
  let isListingOnly = false
  let afterDashDash = false

  for (let i = 0; i < args.length; i++) {
    const t = args[i]
    const v = t.text
    if (!afterDashDash && !t.quoted && v === "--") { afterDashDash = true; continue }
    if (!afterDashDash && !t.quoted && v.startsWith("-") && v.length > 1) {
      if (v === "--files" || v === "--type-list") { isListingOnly = true; continue }
      const eq = v.indexOf("=")
      const flag = eq >= 0 ? v.slice(0, eq) : v
      const eqVal = eq >= 0 ? v.slice(eq + 1) : undefined

      if (flag === "-e" || flag === "--regexp") {
        hasPatternFlag = true
        const val = eqVal ?? args[++i]?.text
        if (val !== undefined) patterns.push(val)
        continue
      }
      if (flag === "-f" || flag === "--file") {
        hasPatternFlag = true
        const val = eqVal ?? args[++i]?.text
        if (val && root) {
          const p = resolve(root, val)
          if (existsSync(p)) {
            try {
              const lines = readFileSync(p, "utf8").split(/\r?\n/).map((l) => l.trim()).filter(Boolean).slice(0, 100)
              patterns.push(...lines)
            } catch { /* ignore unreadable pattern file */ }
          }
        }
        continue
      }
      if (flag === "-g" || flag === "--glob" || flag === "--iglob" || flag === "--include") {
        const val = eqVal ?? args[++i]?.text
        if (val !== undefined) includes.push(val)
        continue
      }
      if (flag === "-t" || flag === "--type") {
        const val = eqVal ?? args[++i]?.text
        if (val !== undefined) includes.push(`type:${val}`)
        continue
      }
      if (flag === "-T" || flag === "--type-not") {
        const val = eqVal ?? args[++i]?.text
        if (val !== undefined) includes.push(`!type:${val}`)
        continue
      }
      if (RG_VALUE_FLAGS.has(flag)) {
        if (eqVal === undefined && i + 1 < args.length) i++
        continue
      }
      // Short flags like -ne Foo, -eFoo, -g*.cs, -tcs, -Tcs
      if (!flag.startsWith("--") && flag.length >= 2) {
        const rest = flag.slice(1)
        const valIdx = rest.search(/[efgtTABCmrMjE]/)
        if (valIdx >= 0) {
          const ch = rest[valIdx]
          const attached = rest.slice(valIdx + 1)
          const val = attached || args[++i]?.text
          if (val !== undefined) {
            if (ch === "e") { hasPatternFlag = true; patterns.push(val) }
            else if (ch === "g") includes.push(val)
            else if (ch === "t") includes.push(`type:${val}`)
            else if (ch === "T") includes.push(`!type:${val}`)
          }
        }
      }
      continue
    }
    positionals.push(v)
  }

  let idx = 0
  if (!hasPatternFlag && !isListingOnly && positionals.length > 0) {
    patterns.push(positionals[idx++])
  }
  while (idx < positionals.length) paths.push(positionals[idx++])
  return { patterns, paths, includes, isListingOnly, hasExplicitFilterOrPath: paths.length > 0 || includes.length > 0 }
}

function parseFindstrArgs(args: ShellToken[]): { patterns: string[]; paths: string[]; includes: string[]; hasExplicitFilterOrPath: boolean } {
  const patterns: string[] = []
  const paths: string[] = []
  const includes: string[] = []
  const positionals: string[] = []
  let hasPatternFlag = false

  for (let i = 0; i < args.length; i++) {
    const t = args[i]
    const v = t.text
    if (!t.quoted && (v.startsWith("/") || (v.startsWith("-") && v.length === 2))) {
      const upper = v.slice(1).toUpperCase()
      if (upper.startsWith("C:")) { hasPatternFlag = true; patterns.push(v.slice(3)); continue }
      if (upper === "C" && i + 1 < args.length) { hasPatternFlag = true; patterns.push(args[++i].text); continue }
      if (upper.startsWith("G:") || upper.startsWith("F:")) { hasPatternFlag = upper.startsWith("G:"); continue }
      if ((upper === "G" || upper === "F" || upper === "D" || upper === "A") && i + 1 < args.length) { i++; continue }
      continue
    }
    positionals.push(v)
  }
  let idx = 0
  if (!hasPatternFlag && positionals.length > 0) patterns.push(positionals[idx++])
  while (idx < positionals.length) paths.push(positionals[idx++])
  return { patterns, paths, includes, hasExplicitFilterOrPath: paths.length > 0 || includes.length > 0 }
}

function parseSelectStringArgs(args: ShellToken[]): { patterns: string[]; paths: string[]; includes: string[]; hasExplicitFilterOrPath: boolean } {
  const patterns: string[] = []
  const paths: string[] = []
  const includes: string[] = []
  const positionals: string[] = []

  for (let i = 0; i < args.length; i++) {
    const t = args[i]
    const v = t.text
    if (!t.quoted && v.startsWith("-") && v.length > 1) {
      const low = v.toLowerCase()
      if ("-pattern".startsWith(low) && low.length >= 4 && i + 1 < args.length) {
        const next = args[++i]
        patterns.push(...splitCommaItems(next.text, next.quoted))
        continue
      }
      if (("-path".startsWith(low) || "-literalpath".startsWith(low)) && low.length >= 4 && i + 1 < args.length) {
        const next = args[++i]
        paths.push(...splitCommaItems(next.text, next.quoted))
        continue
      }
      if ("-include".startsWith(low) && low.length >= 4 && i + 1 < args.length) {
        const next = args[++i]
        includes.push(...splitCommaItems(next.text, next.quoted))
        continue
      }
      if ((("-context".startsWith(low) || "-encoding".startsWith(low) || "-exclude".startsWith(low) || "-culture".startsWith(low)) && low.length >= 4) && i + 1 < args.length) {
        i++
        continue
      }
      continue
    }
    positionals.push(...splitCommaItems(v, t.quoted))
  }
  if (patterns.length === 0 && positionals.length > 0) patterns.push(positionals.shift()!)
  paths.push(...positionals)
  return { patterns, paths, includes, hasExplicitFilterOrPath: paths.length > 0 || includes.length > 0 }
}

function parseProducerStage(cmd: string, args: ShellToken[]): { isProducer: boolean; paths: string[]; includes: string[] } {
  const paths: string[] = []
  const includes: string[] = []
  const isGci = ["get-childitem", "gci", "dir", "ls", "get-content", "gc", "cat", "type"].includes(cmd)
  if (isGci) {
    for (let i = 0; i < args.length; i++) {
      const t = args[i]
      const v = t.text
      if (!t.quoted && v.startsWith("-")) {
        const low = v.toLowerCase()
        if (("-path".startsWith(low) || "-literalpath".startsWith(low)) && low.length >= 4 && i + 1 < args.length) {
          const next = args[++i]
          paths.push(...splitCommaItems(next.text, next.quoted))
          continue
        }
        if (("-filter".startsWith(low) || "-include".startsWith(low)) && low.length >= 4 && i + 1 < args.length) {
          const next = args[++i]
          includes.push(...splitCommaItems(next.text, next.quoted))
          continue
        }
        if (("-exclude".startsWith(low) || "-depth".startsWith(low) || "-encoding".startsWith(low) || "-totalcount".startsWith(low) || "-tail".startsWith(low) || "-head".startsWith(low)) && low.length >= 4 && i + 1 < args.length) {
          i++; continue
        }
        continue
      }
      if (v.startsWith("*") || v.includes("*.") || v.includes("?")) includes.push(v)
      else paths.push(v)
    }
    return { isProducer: true, paths, includes }
  }
  if (cmd === "fd") {
    for (let i = 0; i < args.length; i++) {
      const v = args[i].text
      if ((v === "-e" || v === "--extension") && i + 1 < args.length) { includes.push(`*.${args[++i].text}`); continue }
      if (!v.startsWith("-")) {
        if (paths.length === 0 && !existsSync(v)) continue
        paths.push(v)
      }
    }
    return { isProducer: true, paths, includes }
  }
  if (cmd === "find") {
    for (let i = 0; i < args.length; i++) {
      const v = args[i].text
      if ((v === "-name" || v === "-iname") && i + 1 < args.length) { includes.push(args[++i].text); continue }
      if (!v.startsWith("-") && !["(", ")", "!", "-o", "-a"].includes(v)) paths.push(v)
    }
    return { isProducer: true, paths, includes }
  }
  if (cmd === "git" && args[0]?.text.toLowerCase() === "ls-files") {
    for (const t of args.slice(1)) if (!t.text.startsWith("-")) paths.push(t.text)
    return { isProducer: true, paths, includes }
  }
  if (cmd === "rg" && args.some((a) => !a.quoted && a.text === "--files")) {
    const parsed = parseGrepLikeArgs("rg", args)
    return { isProducer: true, paths: parsed.paths, includes: parsed.includes }
  }
  const joined = [cmd, ...args.map((a) => a.text)].join(" ")
  if (/(?:directory\]?::(?:getfiles|enumeratefiles))/i.test(joined)) {
    const quotedArgs = args.filter((a) => a.quoted).map((a) => a.text)
    for (const q of quotedArgs) {
      if (q.includes("*")) includes.push(q)
      else paths.push(q)
    }
    return { isProducer: true, paths, includes }
  }
  return { isProducer: false, paths, includes }
}

function extractInlineScriptPatterns(rawText: string): string[] {
  const out: string[] = []
  for (const m of rawText.matchAll(/-(?:c|i)?(?:match|like)\s+(?:'((?:[^']|'')+)'|"([^"]+)"|([^\s;|)}]+))/gi)) {
    out.push((m[1] ?? m[2] ?? m[3] ?? "").replace(/''/g, "'"))
  }
  for (const m of rawText.matchAll(/\.(?:Contains|IndexOf)\(\s*(?:'((?:[^']|'')+)'|"([^"]+)")/g)) {
    out.push((m[1] ?? m[2] ?? "").replace(/''/g, "'"))
  }
  for (const m of rawText.matchAll(/\[regex\]::(?:Is)?Match(?:es)?\([^,]+,\s*(?:'((?:[^']|'')+)'|"([^"]+)")/gi)) {
    out.push((m[1] ?? m[2] ?? "").replace(/''/g, "'"))
  }
  return out.filter(Boolean)
}

function unwrapSubshellCommand(cmd: string, args: ShellToken[]): string | null {
  if (["pwsh", "powershell"].includes(cmd)) {
    for (let i = 0; i < args.length; i++) {
      const low = args[i].text.toLowerCase()
      if ((low === "-command" || low === "-c") && i + 1 < args.length) return args[i + 1].text
      if ((low === "-encodedcommand" || low === "-enc") && i + 1 < args.length) {
        try { return Buffer.from(args[i + 1].text, "base64").toString("utf16le") } catch { return null }
      }
    }
    const last = args.findLast((a) => !a.text.startsWith("-"))
    return last ? last.text : null
  }
  if (cmd === "cmd") {
    for (let i = 0; i < args.length; i++) {
      const low = args[i].text.toLowerCase()
      if ((low === "/c" || low === "/k") && i + 1 < args.length) {
        return args.slice(i + 1).map((a) => a.text).join(" ")
      }
    }
  }
  if (["bash", "sh", "zsh"].includes(cmd)) {
    for (let i = 0; i < args.length; i++) {
      if ((args[i].text === "-c" || args[i].text === "-lc") && i + 1 < args.length) return args[i + 1].text
    }
  }
  return null
}

function extractInlineCodeSearch(cmd: string, args: ShellToken[]): SearchSpec | null {
  if (!["python", "python3", "py", "node"].includes(cmd)) return null
  const flag = cmd === "node" ? ["-e", "--eval", "-p", "--print"] : ["-c"]
  let code: string | null = null
  for (let i = 0; i < args.length; i++) {
    if (flag.includes(args[i].text) && i + 1 < args.length) { code = args[i + 1].text; break }
  }
  if (!code) return null
  const walksFiles = /\b(rglob|glob|walk|iglob|readdir|readdirSync|scandir|EnumerateFiles|GetFiles|read_text|readFileSync|open)\b/i.test(code)
  const matchesContent = /\b(re\.(?:search|findall|finditer|match|compile)|match|search|includes|indexOf|in\s+line)\b/i.test(code)
  const touchesCs = /(\*\.cs\b|\.cs['"]|assets[\\/]+scripts)/i.test(code)
  if (!walksFiles || !matchesContent || !touchesCs) return null

  const patterns: string[] = []
  for (const m of code.matchAll(/['"]([^'"\r\n]{2,120})['"]/g)) {
    const lit = m[1]
    if (/(\*\.cs|assets[\\/]+scripts|utf-?8)/i.test(lit)) continue
    if (symbolsInPattern(lit)) patterns.push(lit)
  }
  if (!patterns.length) return null
  return { tool: `${cmd} ${flag[0]}`, patterns, paths: [], includes: ["*.cs"], raw: code }
}

function extractShellEvents(command: string, root: string, initialCwd: string): ShellEvent[] {
  const events: ShellEvent[] = []
  let cwd = initialCwd
  const statements = splitShellStatements(tokenizeShell(command))

  for (const stages of statements) {
    if (!stages.length) continue
    const first = stripStagePrefix(stages[0])

    if (["cd", "set-location", "sl", "push-location", "pushd"].includes(first.cmd)) {
      const target = first.args.find((a) => !a.text.startsWith("-"))?.text
      if (target) cwd = resolve(cwd, target)
      continue
    }

    if (first.cmd === "cgc" && first.args[0] && /^(find|analyze|query|stats|list)$/i.test(first.args[0].text)) {
      events.push({ type: "cgc", text: stages.map((st) => st.map((t) => t.text).join(" ")).join(" | ") })
      continue
    }

    let producer: { paths: string[]; includes: string[] } | null = null
    for (let sIdx = 0; sIdx < stages.length; sIdx++) {
      const stage = stages[sIdx]
      const rawStage = stage.map((t) => t.raw).join(" ")

      // Scan any $(...) / (...) / {...} subexpressions inside the stage (e.g. `$(rg -n Foo)` or `foreach ($f in gci *.cs) { sls Foo $f }`)
      for (const tok of stage) {
        if (tok.quoted) continue
        const r = tok.raw.trim()
        let sub: string | null = null
        if (r.startsWith("$(") && r.endsWith(")")) sub = r.slice(2, -1)
        else if ((r.startsWith("(") && r.endsWith(")")) || (r.startsWith("{") && r.endsWith("}"))) sub = r.slice(1, -1)
        if (!sub) continue
        // For PowerShell `foreach ($f in <producer>)`, inspect the `<producer>` expression after ` in `
        const inMatch = /^\s*\$[A-Za-z_]\w*\s+in\s+([\s\S]+)$/i.exec(sub)
        if (inMatch) {
          const innerToks = tokenizeShell(inMatch[1])
          const innerFirst = stripStagePrefix(innerToks)
          const p = parseProducerStage(innerFirst.cmd, innerFirst.args)
          if (p.isProducer) producer = { paths: p.paths.filter((x) => !x.startsWith("$")), includes: p.includes }
        }
        const subEvents = extractShellEvents(sub, root, cwd)
        for (const ev of subEvents) {
          if (ev.type === "search" && producer && !ev.search.paths.length && !ev.search.includes.length) {
            ev.search.paths = producer.paths
            ev.search.includes = producer.includes
          }
          events.push(ev)
        }
        if (producer) {
          const inlinePats = extractInlineScriptPatterns(sub)
          if (inlinePats.length) {
            events.push({
              type: "search",
              search: { tool: first.cmd || "scriptblock", patterns: inlinePats, paths: producer.paths, includes: producer.includes, raw: sub },
              cwd,
            })
          }
        }
      }

      const { cmd, args, viaXargs } = stripStagePrefix(stage)
      if (!cmd) continue

      const inner = unwrapSubshellCommand(cmd, args)
      if (inner) {
        events.push(...extractShellEvents(inner, root, cwd))
        continue
      }

      const inlineCodeSearch = extractInlineCodeSearch(cmd, args)
      if (inlineCodeSearch) {
        events.push({ type: "search", search: inlineCodeSearch, cwd })
        continue
      }

      const effectiveCmd = cmd === "git" && args[0]?.text.toLowerCase() === "grep" ? "git grep" : cmd
      const effectiveArgs = effectiveCmd === "git grep" ? args.slice(1) : args

      if (["rg", "grep", "egrep", "fgrep", "ag", "ack", "git grep"].includes(effectiveCmd)) {
        const parsed = parseGrepLikeArgs(effectiveCmd, effectiveArgs, cwd)
        if (parsed.isListingOnly) {
          producer = { paths: parsed.paths.filter((p) => !p.startsWith("$")), includes: parsed.includes }
          continue
        }
        if (sIdx > 0 && !parsed.hasExplicitFilterOrPath && !viaXargs) {
          if (!producer) continue // filtering stdout of non-file command (e.g. dotnet test | rg)
        }
        const concretePaths = parsed.paths.filter((p) => !p.startsWith("$"))
        events.push({
          type: "search",
          search: {
            tool: effectiveCmd,
            patterns: parsed.patterns,
            paths: concretePaths.length ? concretePaths : (producer?.paths ?? []),
            includes: parsed.includes.length ? parsed.includes : (producer?.includes ?? []),
            raw: rawStage,
          },
          cwd,
        })
        continue
      }

      if (effectiveCmd === "findstr") {
        const parsed = parseFindstrArgs(effectiveArgs)
        if (sIdx > 0 && !parsed.hasExplicitFilterOrPath && !viaXargs && !producer) continue
        const concretePaths = parsed.paths.filter((p) => !p.startsWith("$"))
        events.push({
          type: "search",
          search: {
            tool: "findstr",
            patterns: parsed.patterns,
            paths: concretePaths.length ? concretePaths : (producer?.paths ?? []),
            includes: parsed.includes.length ? parsed.includes : (producer?.includes ?? []),
            raw: rawStage,
          },
          cwd,
        })
        continue
      }

      if (effectiveCmd === "select-string" || effectiveCmd === "sls") {
        const parsed = parseSelectStringArgs(effectiveArgs)
        if (sIdx > 0 && !parsed.hasExplicitFilterOrPath && !producer) continue
        const concretePaths = parsed.paths.filter((p) => !p.startsWith("$"))
        events.push({
          type: "search",
          search: {
            tool: effectiveCmd,
            patterns: parsed.patterns,
            paths: concretePaths.length ? concretePaths : (producer?.paths ?? []),
            includes: parsed.includes.length ? parsed.includes : (producer?.includes ?? []),
            raw: rawStage,
          },
          cwd,
        })
        continue
      }

      const prod = parseProducerStage(cmd, args)
      if (prod.isProducer) {
        const concretePaths = prod.paths.filter((p) => !p.startsWith("$"))
        producer = {
          paths: concretePaths.length ? concretePaths : (producer?.paths ?? []),
          includes: prod.includes.length ? prod.includes : (producer?.includes ?? []),
        }
        const inlinePats = extractInlineScriptPatterns(rawStage)
        if (inlinePats.length) {
          events.push({
            type: "search",
            search: { tool: cmd, patterns: inlinePats, paths: producer.paths, includes: producer.includes, raw: rawStage },
            cwd,
          })
        }
        continue
      }

      if (producer && ["where-object", "where", "?", "foreach-object", "foreach", "%"].includes(cmd)) {
        const hasBlock = stage.some((t) => !t.quoted && t.raw.trim().startsWith("{"))
        if (!hasBlock) {
          const inlinePats = extractInlineScriptPatterns(rawStage)
          if (inlinePats.length) {
            events.push({
              type: "search",
              search: { tool: cmd, patterns: inlinePats, paths: producer.paths, includes: producer.includes, raw: rawStage },
              cwd,
            })
          }
        }
      }
    }
  }
  return events
}

const ALLOWED_MODEL_METHODS = new Set(["EnsureFieldsInitialized", "OnValidate", "OnDestroy"])
const FIND_METHODS = new Set(["FindObjectOfType", "FindObjectsOfType", "FindFirstObjectByType", "FindAnyObjectByType", "FindObjectsByType", "Find", "FindWithTag", "FindGameObjectWithTag", "FindGameObjectsWithTag"])
const GET_COMPONENT_METHODS = new Set([
  "GetComponent", "GetComponents", "GetComponentInChildren", "GetComponentsInChildren",
  "GetComponentInParent", "GetComponentsInParent", "TryGetComponent", "AddComponent",
])

/**
 * Conservative lexical scanner for Attax.Analyzers (ATTAX002, ATTAX004, ATTAX008, ATTAX009).
 * Comments and string literals are masked before scanning.
 */
export function scanAttax(source: string): AttaxDiagnostic[] {
  if (!source) return []
  const masked = source.split("")
  const erase = (start: number, end: number) => {
    for (let n = start; n < end; n++) if (source[n] !== "\n" && source[n] !== "\r") masked[n] = " "
  }
  const literal = (start: number): number => {
    let p = start
    while (source[p] === "$" || source[p] === "@") p++
    if (source[p] !== '"' && !(p === start && source[p] === "'")) return start
    const quote = source[p]
    const verbatim = source.slice(start, p).includes("@")
    const interpolated = source.slice(start, p).includes("$")
    let quotes = 1
    while (source[p + quotes] === '"' && quote === '"') quotes++
    if (quotes >= 3) {
      const end = source.indexOf('"'.repeat(quotes), p + quotes)
      return end < 0 ? source.length : end + quotes
    }
    p++
    while (p < source.length) {
      if (!verbatim && source[p] === "\\") { p += 2; continue }
      if (source[p] === quote) {
        if (verbatim && source[p + 1] === '"') { p += 2; continue }
        return p + 1
      }
      if (interpolated && source[p] === "{" && source[p + 1] === "{") { p += 2; continue }
      if (interpolated && source[p] === "{") {
        let depth = 1
        p++
        while (p < source.length && depth) {
          if (source.startsWith("//", p)) { const end = source.indexOf("\n", p); p = end < 0 ? source.length : end; continue }
          if (source.startsWith("/*", p)) { const end = source.indexOf("*/", p + 2); p = end < 0 ? source.length : end + 2; continue }
          const end = literal(p)
          if (end !== p) { p = end; continue }
          if (source[p] === "{") depth++
          if (source[p] === "}") depth--
          p++
        }
        continue
      }
      p++
    }
    return source.length
  }
  for (let p = 0; p < source.length;) {
    if (source.startsWith("//", p)) {
      const end = source.indexOf("\n", p)
      const next = end < 0 ? source.length : end
      erase(p, next)
      p = next
      continue
    }
    if (source.startsWith("/*", p)) {
      const end = source.indexOf("*/", p + 2)
      const next = end < 0 ? source.length : end + 2
      erase(p, next)
      p = next
      continue
    }
    const end = literal(p)
    if (end !== p) { erase(p, end); p = end } else p++
  }

  const lines = source.split(/\r?\n/)
  const lineOf = (pos: number) => source.slice(0, pos).split("\n").length
  const pragmaDisabled = (line: number, rule: string): boolean => {
    let disabled = false
    for (let i = 0; i < line - 1 && i < lines.length; i++) {
      const l = lines[i]
      if (new RegExp(`#pragma\\s+warning\\s+disable\\b.*\\b${rule}\\b`).test(l)) disabled = true
      if (new RegExp(`#pragma\\s+warning\\s+restore\\b.*\\b${rule}\\b`).test(l)) disabled = false
    }
    return disabled
  }
  const isSuppressed = (line: number, rule: string): boolean => {
    if (pragmaDisabled(line, rule)) return true
    const marker = new RegExp(`attax-analyzer:\\s*allow\\s+${rule}\\b`, "i")
    const cur = lines[line - 1] ?? ""
    const prev = line >= 2 ? (lines[line - 2] ?? "") : ""
    return marker.test(cur) || marker.test(prev)
  }

  const code = masked.join("")
  const tokens = [...code.matchAll(/@?[A-Za-z_]\w*|::|=>|[^\s]/g)].map((m) => ({ value: m[0], position: m.index! }))
  const pairs = new Map<number, number>()
  const stack: number[] = []
  for (let i = 0; i < tokens.length; i++) {
    const v = tokens[i].value
    if (v === "{" || v === "(" || v === "[") stack.push(i)
    if (v === "}" || v === ")" || v === "]") {
      const start = stack.pop()
      if (start !== undefined && ({ "{": "}", "(": ")", "[": "]" } as Record<string, string>)[tokens[start].value] === v) {
        pairs.set(start, i)
        pairs.set(i, start)
      }
    }
  }
  if (stack.length) return []

  const CLASS_MODIFIERS = new Set(["public", "private", "protected", "internal", "static", "sealed", "abstract", "partial", "new", "unsafe", "readonly", "ref", "file"])
  const attrRangeHasSuppress = (openIdx: number, closeIdx: number, rule: string): boolean => {
    const raw = source.slice(tokens[openIdx].position, tokens[closeIdx].position + 1)
    if (!/\bSuppressMessage(?:Attribute)?\s*\(/i.test(raw)) return false
    return new RegExp(`["']${escapeRegExp(rule)}(?::[^"']*)?["']`, "i").test(raw)
  }
  const hasTypeSuppress = (declKeywordIdx: number, rule: string): boolean => {
    let idx = declKeywordIdx - 1
    while (idx >= 0 && CLASS_MODIFIERS.has(tokens[idx].value)) idx--
    while (idx >= 0 && tokens[idx].value === "]" && pairs.has(idx)) {
      const openIdx = pairs.get(idx)!
      if (attrRangeHasSuppress(openIdx, idx, rule)) return true
      idx = openIdx - 1
    }
    return false
  }
  const hasMemberSuppress = (memberStartIdx: number, rule: string): boolean => {
    let idx = memberStartIdx
    while (idx < tokens.length && tokens[idx].value === "[" && pairs.has(idx)) {
      const closeIdx = pairs.get(idx)!
      if (attrRangeHasSuppress(idx, closeIdx, rule)) return true
      idx = closeIdx + 1
    }
    return false
  }

  const diagnostics: AttaxDiagnostic[] = []
  let activeTypeSuppress = new Set<string>()
  let activeMemberSuppress = new Set<string>()
  const report = (rule: string, identity: string, pos: number, message: string) => {
    const line = lineOf(pos)
    if (activeTypeSuppress.has(rule) || activeMemberSuppress.has(rule) || isSuppressed(line, rule)) return
    diagnostics.push({ rule, identity: `${rule}/${identity}`, line, message })
  }

  const hasDoTween = /\busing\s+DG\.Tweening\s*;|\bDG\.Tweening\./.test(code)
  const values = (a: number, b: number) => tokens.slice(a, b).map((t) => t.value).join("")

  type ClassDecl = {
    name: string
    start: number
    open: number
    close: number
    isModel: boolean
    isPresenter: boolean
    isLogic: boolean
    isSingleton: boolean
  }
  const classes: ClassDecl[] = []
  for (let i = 0; i < tokens.length; i++) {
    if (!["class", "struct"].includes(tokens[i].value) || !/^@?[A-Za-z_]\w*$/.test(tokens[i + 1]?.value ?? "")) continue
    let open = i + 2
    while (open < tokens.length && tokens[open].value !== "{" && tokens[open].value !== ";") open++
    const close = pairs.get(open)
    if (close === undefined || tokens[open].value !== "{") continue

    const bases: string[] = []
    let colon = i + 2
    let generic = 0
    while (colon < open) {
      if (tokens[colon].value === "<") generic++
      if (tokens[colon].value === ">") generic--
      if (tokens[colon].value === ":" && generic === 0) break
      colon++
    }
    if (colon < open) {
      let start = colon + 1
      generic = 0
      for (let n = start; n <= open; n++) {
        if (tokens[n]?.value === "<") generic++
        if (tokens[n]?.value === ">") generic--
        if (n === open || (generic === 0 && (tokens[n].value === "," || tokens[n].value === "where"))) {
          bases.push(values(start, n))
          start = n + 1
          if (tokens[n]?.value === "where") break
        }
      }
    }

    const baseHeads = bases.map((b) => b.split("<")[0].replace(/^global::/, "").split(".").at(-1) ?? "")
    const isModel = baseHeads.includes("BaseObservableDataModel")
    const isPresenter = baseHeads.includes("BaseObservablePresenter") || baseHeads.includes("ObservablePresenterWithLogic") || baseHeads.includes("IObservablePresenter")
    const isLogic = baseHeads.includes("BaseLogic")
    const isSingleton = isLogic || baseHeads.includes("ISharedSingleton")

    classes.push({
      name: tokens[i + 1].value,
      start: i,
      open,
      close,
      isModel,
      isPresenter,
      isLogic,
      isSingleton,
    })
  }

  for (const cls of classes) {
    activeTypeSuppress = new Set([...KNOWN_GUARD_RULES].filter((r) => hasTypeSuppress(cls.start, r)))
    activeMemberSuppress = new Set()
    const inNestedType = (t: number) => classes.some((nested) => nested !== cls && nested.start <= t && t <= nested.close && nested.start > cls.start && nested.close < cls.close)
    const transforms = new Set(["transform"])
    for (let t = cls.open + 1; t < cls.close; t++) {
      if (inNestedType(t)) continue
      if (["Transform", "RectTransform"].includes(tokens[t].value) && /^@?[A-Za-z_]\w*$/.test(tokens[t + 1]?.value ?? "")) transforms.add(tokens[t + 1].value)
      if (tokens[t].value === "var" && tokens[t + 2]?.value === "=" && (transforms.has(tokens[t + 3]?.value) || tokens[t + 5]?.value === "transform")) transforms.add(tokens[t + 1].value)
    }
    const isLookup = (t: number) => {
      const val = tokens[t].value
      if (!(FIND_METHODS.has(val) || GET_COMPONENT_METHODS.has(val)) || !["(", "<"].includes(tokens[t + 1]?.value ?? "")) return false
      if (!["Find", "FindWithTag", "FindGameObjectWithTag", "FindGameObjectsWithTag"].includes(val)) return true
      const receiver = tokens[t - 1]?.value === "." ? tokens[t - 2]?.value : undefined
      if (receiver === "GameObject") return true
      if (val !== "Find") return false
      return receiver !== undefined && (transforms.has(receiver) || ["parent", "root"].includes(receiver) || (receiver === ")" && (() => {
        const open = pairs.get(t - 2)
        return open !== undefined && tokens[open - 1]?.value === "GetChild"
      })()))
    }
    // The scanner has no semantic model: recognise presenter names and explicitly typed receivers only.
    if (!cls.isPresenter) {
      const receivers = new Set<string>()
      for (let t = cls.open + 1; t < cls.close; t++) {
        if (!inNestedType(t) && /^(?:IObservablePresenter|\w+Presenter)$/.test(tokens[t].value) && /^@?[A-Za-z_]\w*$/.test(tokens[t + 1]?.value ?? "")) receivers.add(tokens[t + 1].value)
      }
      for (let t = cls.open + 1; t < cls.close; t++) {
        if (inNestedType(t)) continue
        const val = tokens[t].value
        if (/^(?:IObservablePresenter|\w+Presenter)$/.test(val)) {
          report("ATTAX009", `${cls.name}.${val}`, tokens[t].position, `Non-Presenter '${cls.name}' must not reference Presenter '${val}'.`)
        }
        if (receivers.has(val) && tokens[t + 1]?.value === "." && /^@?[A-Za-z_]\w*$/.test(tokens[t + 2]?.value ?? "")) {
          report("ATTAX009", `${cls.name}.${val}.${tokens[t + 2].value}`, tokens[t].position, `Non-Presenter '${cls.name}' must not access Presenter member '${tokens[t + 2].value}'.`)
        }
      }
    }

    // Collect top-level members inside the class body
    let cursor = cls.open + 1
    while (cursor < cls.close) {
      // Skip nested type declarations
      if (tokens[cursor].value === "class" || tokens[cursor].value === "struct" || tokens[cursor].value === "interface" || tokens[cursor].value === "enum") {
        let n = cursor + 1
        while (n < cls.close && tokens[n].value !== "{" && tokens[n].value !== ";") n++
        if (tokens[n]?.value === "{" && pairs.has(n)) cursor = pairs.get(n)! + 1
        else cursor = n + 1
        continue
      }

      // Find the end of the current member (either ';' or matching '}' of a block, or '=>' followed by ';')
      const memberStart = cursor
      let parenAt = -1
      let braceAt = -1
      let semiAt = -1
      let parenDepth = 0
      for (let n = memberStart; n < cls.close; n++) {
        const v = tokens[n].value
        if (v === "(") { if (parenAt === -1 && parenDepth === 0) parenAt = n; parenDepth++ }
        else if (v === ")") parenDepth--
        else if (v === "{" && parenDepth === 0) { braceAt = n; break }
        else if (v === ";" && parenDepth === 0) { semiAt = n; break }
      }

      const memberEnd = braceAt !== -1 ? (pairs.get(braceAt) ?? braceAt) : (semiAt !== -1 ? semiAt : cls.close - 1)

      // Determine if this member is a method (has '(' before '{' or '=' or ';' at depth 0, and isn't a field/property initializer)
      const beforeBrace = braceAt !== -1 ? braceAt : memberEnd
      let eqIndex = -1
      let arrowIndex = -1
      let pDepth = 0
      for (let n = memberStart; n < beforeBrace; n++) {
        const v = tokens[n].value
        if (v === "(" || v === "[" || v === "<") pDepth++
        else if (v === ")" || v === "]" || v === ">") pDepth--
        else if (pDepth === 0 && v === "=" && eqIndex === -1) eqIndex = n
        else if (pDepth === 0 && v === "=>" && arrowIndex === -1) arrowIndex = n
      }
      const isMethod = parenAt !== -1 && (eqIndex === -1 || parenAt < eqIndex) && (arrowIndex === -1 || parenAt < arrowIndex)
      activeMemberSuppress = new Set([...KNOWN_GUARD_RULES].filter((r) => hasMemberSuppress(memberStart, r)))

      // Initializers and property bodies are not methods but can also perform component lookup calls.
      if (!isMethod) {
        for (let t = memberStart; t <= memberEnd; t++) {
          const val = tokens[t].value
          if (inNestedType(t)) continue
          if (isLookup(t)) {
            report("ATTAX002", `${cls.name}.member.${val}`, tokens[t].position, `Do not use '${val}' to locate required references; declare a serialized field and assign it in the Inspector.`)
          }
        }
      }

      // ATTAX008: Methods on *DataModel / BaseObservableDataModel
      if (cls.isModel && isMethod) {
        let attrEnd = memberStart
        while (attrEnd < parenAt && tokens[attrEnd].value === "[" && pairs.has(attrEnd)) {
          attrEnd = pairs.get(attrEnd)! + 1
        }
        const methodName = tokens[parenAt - 1]?.value ?? ""
        const isConstructor = methodName === cls.name
        if (!isConstructor && methodName && !ALLOWED_MODEL_METHODS.has(methodName)) {
          report("ATTAX008", `${cls.name}.${methodName}`, tokens[parenAt - 1].position, `Data model '${cls.name}' must not declare method '${methodName}()'; move logic into Logic or Service.`)
        }
      }

      // Method-body checks (ATTAX002, ATTAX004)
      if (isMethod) {
        const methodName = tokens[parenAt - 1]?.value ?? ""
        const bodyStart = braceAt !== -1 ? braceAt : (arrowIndex !== -1 ? arrowIndex : memberEnd)

        for (let t = bodyStart; t <= memberEnd; t++) {
          const val = tokens[t].value

          // ATTAX002: component lookup in any class or struct (exempt via [SuppressMessage], #pragma, or allow comment).
          if (!inNestedType(t) && isLookup(t)) {
            report("ATTAX002", `${cls.name}.${methodName}.${val}`, tokens[t].position, `Do not use '${val}' to locate required references; declare a serialized field and assign it in the Inspector.`)
          }

          // ATTAX004: DG.Tweening calls inside Logic or Presenter
          if (hasDoTween) {
            const isDoTweenCall =
              (val === "DOTween" && tokens[t + 1]?.value === ".") ||
              (tokens[t - 1]?.value === "." && /^DO[A-Z]\w*$/.test(val) && (tokens[t + 1]?.value === "(" || tokens[t + 1]?.value === "<"))

            if (isDoTweenCall && (cls.isLogic || cls.isPresenter)) {
              const callName = val === "DOTween" ? (tokens[t + 2]?.value ?? "DOTween") : val
              report("ATTAX004", `${cls.name}.${methodName}.${callName}`, tokens[t].position, `DG.Tweening call '${callName}' belongs in animation/FX classes, not '${cls.name}'.`)
            }
          }
        }
      }

      cursor = memberEnd + 1
    }
  }

  return diagnostics
}

const replaceText = (source: string, edit: Record<string, unknown>) => {
  if (typeof edit.oldString !== "string" || typeof edit.newString !== "string" || !edit.oldString) throw new Error("edit requires nonempty oldString and newString")
  const count = source.split(edit.oldString).length - 1
  if (!count || (count !== 1 && edit.replaceAll !== true)) throw new Error("edit text is missing or ambiguous; provide exact unique oldString or replaceAll")
  return edit.replaceAll === true ? source.split(edit.oldString).join(edit.newString) : source.replace(edit.oldString, () => String(edit.newString))
}

const reconstructChanges = (root: string, tool: string, args: Record<string, any>, config?: AttaxGuardConfig): Change[] => {
  const readText = (file: string) => (existsSync(file) ? readFileSync(file, "utf8") : "")
  if (tool === "write" || tool === "edit" || tool === "multiedit") {
    if (typeof args.filePath !== "string") return []
    const file = resolve(root, args.filePath)
    if (!isAttaxLintPath(file, root, config)) return []
    const before = readText(file)
    if (tool === "write") {
      if (typeof args.content !== "string") return []
      return [{ from: file, to: file, before, after: args.content }]
    }
    if (!existsSync(file)) return []
    const edits = tool === "multiedit" ? args.edits : [args]
    if (!Array.isArray(edits) || !edits.length) return []
    return [{ from: file, to: file, before, after: edits.reduce((s, e) => replaceText(s, e), before) }]
  }
  const patch = args.patchText ?? args.patch ?? args.input
  if (typeof patch !== "string") return []
  const lines = patch.replace(/\r\n/g, "\n").split("\n")
  if (lines[0] !== "*** Begin Patch" || !lines.includes("*** End Patch")) return []
  const changes: Change[] = []
  let i = 1
  while (i < lines.length && lines[i] !== "*** End Patch") {
    const header = /^\*\*\* (Add|Update|Delete) File: (.+)$/.exec(lines[i++])
    if (!header) return []
    const from = resolve(root, header[2])
    let to = from
    if (lines[i]?.startsWith("*** Move to: ")) to = resolve(root, lines[i++].slice(13))
    const start = i
    while (i < lines.length && !/^\*\*\* (?:Add|Update|Delete) File: |^\*\*\* End Patch$/.test(lines[i])) i++
    const body = lines.slice(start, i)
    if (!isAttaxLintPath(from, root, config) && !isAttaxLintPath(to, root, config)) continue
    const before = readText(from)
    if (header[1] === "Add") {
      changes.push({ from, to, before: "", after: body.map((line) => line.slice(1)).join("\n") + "\n" })
      continue
    }
    if (header[1] === "Delete") {
      changes.push({ from, to, before, after: "" })
      continue
    }
    if (!existsSync(from)) return []
    const original = before.replace(/\r\n/g, "\n").split("\n")
    if (original.at(-1) === "") original.pop()
    const result: string[] = []
    let cursor = 0
    let b = 0
    while (b < body.length) {
      if (!/^@@(?: |$)/.test(body[b])) return []
      const anchor = body[b++].slice(2).trim()
      if (anchor) {
        const locations = original.map((line, n) => (line === anchor && n >= cursor ? n : -1)).filter((n) => n >= 0)
        if (locations.length !== 1) return []
        result.push(...original.slice(cursor, locations[0] + 1))
        cursor = locations[0] + 1
      }
      const old: string[] = []
      const next: string[] = []
      while (b < body.length && !body[b].startsWith("@@")) {
        const line = body[b++]
        if (line === "*** End of File") continue
        if (!/^[ +\-]/.test(line)) return []
        if (line[0] !== "+") old.push(line.slice(1))
        if (line[0] !== "-") next.push(line.slice(1))
      }
      if (!old.length) return []
      const positions: number[] = []
      for (let n = cursor; n <= original.length - old.length; n++) if (old.every((line, j) => original[n + j] === line)) positions.push(n)
      if (positions.length !== 1) return []
      result.push(...original.slice(cursor, positions[0]), ...next)
      cursor = positions[0] + old.length
    }
    result.push(...original.slice(cursor))
    changes.push({ from, to, before, after: result.join("\n") + "\n" })
  }
  return changes
}

const AttaxGuard: Plugin = async ({ worktree, directory }, options?: unknown) => {
  const root = realpathSync(worktree || directory)
  const optionConfigPath =
    options && typeof options === "object" && typeof (options as Record<string, unknown>).configPath === "string"
      ? ((options as Record<string, unknown>).configPath as string)
      : undefined
  const loaded = loadAttaxGuardConfig(root, optionConfigPath)
  const config = loaded.config
  if (loaded.error) {
    console.error(`[attax-guard] ${loaded.error} Using built-in defaults.`)
  }
  const envMode = process.env.ATTAX_GUARD_MODE?.toLowerCase()
  const mode: GuardMode = envMode && VALID_MODES.has(envMode as GuardMode) ? (envMode as GuardMode) : config.mode
  const canonical = (file: string): string => {
    let ancestor = resolve(root, file.replace(/[\\/]/g, sep))
    const tail: string[] = []
    while (!existsSync(ancestor)) {
      const parent = dirname(ancestor)
      if (parent === ancestor) break
      tail.unshift(basename(ancestor)); ancestor = parent
    }
    return join(existsSync(ancestor) ? realpathSync(ancestor) : ancestor, ...tail)
  }
  const scriptsRoot = canonical(config.scriptsRoot)
  const ruleSeverity = (rule: string): RuleSeverity => config.rules[rule] ?? "error"
  const extraNonCodeDirs = config.nonCodeDirectories.map((d) => d.toLowerCase())
  const isExtraNonCodePath = (rawPath: string, cwd?: string): boolean => {
    if (!extraNonCodeDirs.length) return false
    const { rel, outsideRoot } = normalizeTargetRel(rawPath, root, cwd)
    if (outsideRoot) return false
    return extraNonCodeDirs.some((d) => rel === d || rel.startsWith(`${d}/`))
  }
  const under = (parent: string, file: string) => {
    const rel = relative(parent, file)
    return rel !== "" && rel !== ".." && !rel.startsWith(`..${sep}`) && !isAbsolute(rel)
  }
  const sessions = new Map<string, Stats>()
  const warnings = new Map<string, string[]>()

  const get = (id: string): Stats => {
    let s = sessions.get(id)
    if (!s) {
      s = { zengram: 0, cgc: 0, cgcTerms: new Set() }
      sessions.set(id, s)
    }
    return s
  }
  const chain = (id: string): Stats[] => {
    const out: Stats[] = []
    for (let s: Stats | undefined = get(id), d = 0; s && d < 10; s = s.parent ? sessions.get(s.parent) : undefined, d++) out.push(s)
    return out
  }
  // A subagent counts as prepared if it or any ancestor queried the tools.
  const used = (id: string, key: "zengram" | "cgc"): boolean => chain(id).some((s) => s[key] > 0)
  const triedCgc = (id: string, term: string): boolean => chain(id).some((s) => s.cgcTerms.has(term))
  const noteCgc = (s: Stats, ...texts: string[]) => {
    s.cgc++
    for (const t of texts) for (const term of termsOf(t)) s.cgcTerms.add(term)
  }
  const stringArgs = (args: any): string[] => Object.values(args ?? {}).filter((v): v is string => typeof v === "string")

  return {
    event: async ({ event }: { event: any }) => {
      if (event?.type !== "session.created" && event?.type !== "session.updated") return
      const info = event.properties?.info
      if (info?.id && info.parentID) get(info.id).parent = info.parentID
    },

    "tool.execute.before": async (input, output) => {
      const s = get(input.sessionID)
      const tool = input.tool
      const args = output.args ?? {}

      const searchRejectMessage = (label: string, patternText: string, untried: string[]) => {
        const n = untried[0]
        return (
          `[attax-guard] ${label} rejected: "${patternText}" is a search for the C# symbol ${untried.map((x) => `"${x}"`).join(", ")}. ` +
          `Use CodeGraphContext instead:\n` +
          `- definition / usages:  find_code { query: "${n}" }\n` +
          `- callers / callees:    analyze_code_relationships { query_type: "find_callers" | "find_callees", target: "${n}" }\n` +
          `- subclasses / overrides: analyze_code_relationships { query_type: "class_hierarchy" | "overrides", target: "${n}" }\n` +
          `If CodeGraphContext finds nothing (stale graph: add_code_to_graph or \`cgc update .\`), query it once for this name; search is then allowed. ` +
          `Direct search stays allowed for strings, phrases, regexes, YAML, scene/prefab data, other file types, stdout pipe filters, and folders outside C# source folders.`
        )
      }

      const checkPattern = (label: string, patternText: string, searchArgs: { paths?: string[]; includes?: string[]; path?: string; include?: string }, cwd?: string, searchNotes?: string[]) => {
        if (mode === "off" || !config.gates.search) return
        if (searchArgs.path && isExtraNonCodePath(searchArgs.path, cwd)) return
        if (searchArgs.paths?.length && searchArgs.paths.every((p) => isExtraNonCodePath(p, cwd))) return
        if (!targetsCSharp(searchArgs, root, cwd)) return
        const names = symbolsInPattern(patternText)
        if (!names) return
        const untried = names.filter((n) => !n.toLowerCase().split(".").every((part) => triedCgc(input.sessionID, part)))
        if (!untried.length) return
        const msg = searchRejectMessage(label, patternText, untried)
        if (mode === "enforce") throw new Error(msg)
        searchNotes?.push(msg)
      }

      const searchNotes: string[] = []

      // Count on "before" so an unreachable server does not lock the agent out.
      if (ZENGRAM.test(tool)) s.zengram++
      else if (CGC_TOOL.test(tool)) noteCgc(s, ...stringArgs(args))
      else if (tool === "execute") {
        const script = String(args.code ?? "")
        if (CODEMODE_ZENGRAM.test(script)) s.zengram++
        if (CODEMODE_CGC.test(script)) noteCgc(s, script)
      } else if (tool === "grep" && typeof args.pattern === "string") {
        checkPattern("grep", args.pattern, args, root, searchNotes)
      } else if (tool === "bash" || (tool === "background_process" && ["start", "monitor"].includes(String(args.action ?? "")))) {
        const command = String(args.command ?? "")
        const initialCwd = typeof args.workdir === "string" && args.workdir.trim() ? resolve(root, args.workdir) : root
        for (const ev of extractShellEvents(command, root, initialCwd)) {
          if (ev.type === "cgc") {
            if (tool === "bash") noteCgc(s, ev.text)
          } else {
            for (const pat of ev.search.patterns) {
              checkPattern(`${tool} (${ev.search.tool})`, pat, { paths: ev.search.paths, includes: ev.search.includes }, ev.cwd, searchNotes)
            }
          }
        }
      }

      if (searchNotes.length) warnings.set(input.callID, searchNotes.slice(0, 12))

      if (!WRITE_TOOLS.has(tool) || mode === "off") return
      const notes: string[] = []
      const destinations: string[] = []
      if (tool === "write" && typeof args.filePath === "string") destinations.push(args.filePath)
      const patch = args.patchText ?? args.patch ?? args.input
      if (["apply_patch", "patch"].includes(tool) && typeof patch === "string") {
        for (const match of patch.matchAll(/^\*\*\* (?:Add File|Move to): (.+)\r?$/gm)) destinations.push(match[1].trimEnd())
      }
      const attax010Severity = ruleSeverity("ATTAX010")
      if (attax010Severity !== "off") {
        for (const destination of destinations) {
          const file = canonical(destination)
          if (!under(scriptsRoot, file) || existsSync(file) || !SCRIPT_EXTENSIONS.has(extname(file).toLowerCase())) continue
          const message = `[attax-guard] ATTAX010 ${file}: creation of a standalone script under ${config.scriptsRoot} is prohibited. Put temporary support scripts outside the project or in .kilo/temp; obtain operator approval for permanent tooling.`
          if (mode === "enforce" && attax010Severity === "error") throw new Error(message)
          notes.push(message)
        }
      }
      const paths = targetPaths(tool, args)
      const plan = paths.some(isPlanPath)
      const csharp = paths.some(isCodePath) || (typeof patch === "string" && /^\*\*\* Move to: .*\.cs\s*$/im.test(patch))
      if (!plan && !csharp) { if (notes.length) warnings.set(input.callID, notes); return }

      const missing: string[] = []
      if (config.gates.memory && !used(input.sessionID, "zengram"))
        missing.push(`Zengram recall: ${config.memoryHint}`)
      if (config.gates.codeGraph && !used(input.sessionID, "cgc"))
        missing.push("CodeGraphContext impact analysis: find_code / analyze_code_relationships (callers, callees, class_hierarchy) on the symbols you change")
      if (missing.length) {
        const msg = `[attax-guard] ${plan ? "Plan" : "Code"} write blocked until context is gathered:\n- ${missing.join("\n- ")}\nRun these first, then retry. Use them instead of grep and broad file reading.`
        if (mode === "enforce") throw new Error(msg)
        notes.push(msg)
      }

      if (plan && config.gates.plan && typeof args.content === "string") {
        const lack = missingPlanMarkers(args.content, config.planMarkers)
        if (lack.length) {
          const msg = `[attax-guard] Plan rejected: the required header must be in the first 60 lines. Missing: ${lack.join("; ")}. Write N/A: <reason> for a line that does not apply; do not drop it.`
          if (mode === "enforce") throw new Error(msg)
          notes.push(msg)
        }
      }

      if (csharp) {
        let changes: Change[] = []
        try {
          changes = reconstructChanges(root, tool, args, config)
        } catch {
          changes = []
        }
        for (const change of changes) {
          const baseline = new Map<string, number>()
          const scanFile = (file: string, text: string) =>
            isAttaxLintPath(file, root, config) ? scanAttax(text).filter((d) => ruleSeverity(d.rule) !== "off") : []
          for (const d of scanFile(change.from, change.before)) {
            baseline.set(d.identity, (baseline.get(d.identity) ?? 0) + 1)
          }
          const introduced: string[] = []
          for (const d of scanFile(change.to, change.after)) {
            const lineMsg = `[attax-guard] ${d.rule} ${change.to}:${d.line}: ${d.message}`
            const count = baseline.get(d.identity) ?? 0
            if (count > 0) {
              baseline.set(d.identity, count - 1)
              notes.push(`Existing violation (not blocked): ${lineMsg}`)
            } else if (mode === "enforce" && ruleSeverity(d.rule) === "error") {
              introduced.push(lineMsg)
            } else {
              notes.push(lineMsg)
            }
          }
          if (introduced.length) throw new Error(introduced.join("\n"))
        }
      }

      if (notes.length) warnings.set(input.callID, notes.slice(0, 12))
    },

    "tool.execute.after": async (input, output) => {
      if (mode === "off") return
      const notes = warnings.get(input.callID)
      if (notes) {
        output.output += `\n\n${notes.join("\n")}`
        warnings.delete(input.callID)
      }
      if (!config.gates.plan || !WRITE_TOOLS.has(input.tool) || typeof input.args?.content === "string") return
      for (const p of targetPaths(input.tool, input.args).filter(isPlanPath)) {
        const full = /^[a-zA-Z]:|^[\\/]/.test(p) ? p : join(root, p)
        if (!existsSync(full)) continue
        const lack = missingPlanMarkers(readFileSync(full, "utf8"), config.planMarkers)
        if (lack.length) {
          output.output += `\n\n[attax-guard] WARNING: ${p} is missing these plan header items: ${lack.join("; ")}. Add them before finishing the plan.`
        }
      }
    },
  }
}

export default { id: "attax-guard", server: AttaxGuard }
