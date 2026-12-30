# Attax.Analyzers

A command-line checker for C# projects. It runs Roslyn rules and prints what they found. The rules can come from three places:

1. **Your JSON file.** "Nobody calls `DateTime.Now`", "no LINQ in `Update`", "Core does not use the UI", "every save type is named `*Save`". No C# needed.
2. **Your own DLL**, or any published Roslyn analyzer, for example [Microsoft.Unity.Analyzers](https://github.com/microsoft/Microsoft.Unity.Analyzers).
3. **The 44 built-in rules** for Unity games, written for [Merge Conflict](https://evialdev.itch.io/merge-conflict).

One settings file says which rule works in which folder. A rule without a folder is off, so nothing surprises you on the first run.

I wrote it to keep AI agents inside the architecture of my game. A rule in a text file can be ignored; a failed check cannot. It works for people just as well.

## Try it

You need the [.NET SDK 11](https://dotnet.microsoft.com/download).

```shell
git clone https://github.com/alexxtaurus83/attax-analyzers
cd attax-analyzers
dotnet restore samples/quick-start
dotnet run --project src/Attax.AnalyzerCli -- --config samples/quick-start/attax-analyzer.json
```

The sample breaks four small rules on purpose:

```text
[TEAM001] Ask SystemClock for the time (Custom) — 1 finding(s)
  How to fix : Take SystemClock in the constructor, then a test can move the time.
  Suppression: // attax-analyzer: allow TEAM001 (or #pragma warning disable TEAM001)
    - Shop.cs(13,46): PriceService.IsSaleOpen reads DateTime.Now
```

## Use it in your project

Put `attax-analyzer.json` next to your `.csproj` files. In Unity that is the project root, after the Editor has generated them.

```json
{
  "schemaVersion": 1,
  "projects": { "include": ["*.csproj"], "exclude": ["*.Tests.csproj"] },
  "scopes": [
    { "rules": ["TEAM*", "UNITY*"], "include": ["Assets/Scripts/**"], "exclude": ["**/Editor/**"] }
  ],
  "customRules": [
    {
      "id": "TEAM001",
      "title": "No component lookup in Update",
      "message": "{symbol} runs on every frame in {type}",
      "fix": "Keep the reference in a [SerializeField] field.",
      "ban": { "members": ["GetComponent*"] },
      "in": { "methods": ["Update", "LateUpdate", "FixedUpdate"] }
    }
  ]
}
```

```shell
dotnet run --project <path to attax-analyzers>/src/Attax.AnalyzerCli -- --config attax-analyzer.json --fail-on-findings
```

| Key | What it does |
|---|---|
| `projects` | Which `.csproj` files to read. `*.csproj` looks only in the root, `src/**/*.csproj` looks into subfolders too |
| `scopes` | Which rule works in which folders. `TEAM*` means all rules that start with `TEAM`. An entry with the exact ID wins over an entry with a star, `exclude` wins over `include` |
| `customRules` | Your rules in JSON: [docs/CUSTOM_RULES.md](docs/CUSTOM_RULES.md) |
| `analyzers` | Paths of analyzer DLLs, relative to the settings file. Their code runs on your machine, so list only DLLs you trust |
| `libraries` | Only for some built-in rules: which types are your tween, text, JSON and SignalR types |

[attax-analyzer.schema.json](attax-analyzer.schema.json) gives hints and checks in the editor. [samples/attax-analyzer.sample.json](samples/attax-analyzer.sample.json) is a starting point for a Unity game.

### Command line

| Option | Meaning |
|---|---|
| `--config <path>` | The settings file, required |
| `--project <path>` | Folder with the `.csproj` files. Default: the folder of the settings file |
| `--rule <id[,id]>` | Run only these rules or prefixes |
| `--explain-scope` | Show how many files each rule covers, and which rules are off |
| `--format json` | Output for scripts |
| `--fail-on-findings` | Exit with 1 if anything was found |
| `--all-projects` | Ignore `projects.include` |

Exit code 2 means a mistake in the settings. A misspelled class name in a JSON rule would make the rule silently useless, so names that no project knows are reported as a warning.

### Exceptions

```csharp
var stamp = DateTime.Now; // attax-analyzer: allow TEAM001 only a log line
```

The comment works on the same line or on the line above. `#pragma warning disable TEAM001` and `[SuppressMessage("...", "TEAM001", Justification = "...")]` work too.

## Built-in rules

| Set | Rules | What it watches | Works without my framework |
|---|---|---|---|
| `UNITY` | 6 | Allocations, pooling, blocking the main thread | Yes |
| `ATTAX` | 11 | Component lookup, tweens, localization, JSON types, models without methods | Partly |
| `TATTAX` | 7 | Tests: fixed sleeps, `PlayerPrefs`, `timeScale` | Partly |
| `MMVC` | 20 | Correct use of [savable-observable](https://github.com/alexxtaurus83/unity-savableobservable) | No |

The full list is in [docs/RULES.md](docs/RULES.md).

## Example: a guard for Kilo Code

[attax-kilo-plugin](attax-kilo-plugin) is a plugin for [Kilo Code](https://kilo.ai/) that stops an AI agent *before* it writes a file. It checks five of the clearest rules on the text of the edit and can also demand that the agent asks the project memory or the code graph first. Take it as an example for your own guard.

## How it works

The checker opens the projects through MSBuild, so rules see types and calls, not text. It does not build anything into your game and does not change your code. It has no part that runs inside the IDE: I run it once, at the end of the work, and any finding means that the work is not done.

## Tests

```shell
dotnet test Attax.Analyzers.slnx
cd attax-kilo-plugin && npm ci && npm test
```

## License

[MIT](LICENSE)
