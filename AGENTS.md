# Agent Instructions

If `AGENTS.local.md` exists, read it too: it holds the author's private setup.

## Map

| Path | What it is |
|---|---|
| `src/Attax.Analyzers/` | The rules (`netstandard2.0`), the settings file (`AttaxConfig.cs`) and the rules written in JSON (`CustomRules.cs`, `Rules/CustomRuleAnalyzer.cs`) |
| `src/Attax.AnalyzerCli/` | The command-line checker |
| `tests/Attax.Analyzers.Tests/` | NUnit tests |
| `samples/` | `quick-start` (JSON rules), `plugin-rule` (a rule in a DLL), templates for a Unity game |
| `attax-kilo-plugin/` | Example guard for Kilo Code, tested on its own |
| `docs/` | `RULES.md` (built-in rules), `CUSTOM_RULES.md` (rules in JSON) |

## Rules

1. No name of a game, folder or library inside `src/Attax.Analyzers/`. What differs between projects belongs in `attax-analyzer.json`.
2. A new settings key goes into `AttaxConfig.cs`, `attax-analyzer.schema.json`, the README and a test. A wrong value gives an error that names the key; it is never ignored.
3. A new built-in rule needs an ID in `DiagnosticIds.cs`, advice in `RuleRecommendations.cs`, a line in `docs/RULES.md`, and tests with code that breaks the rule and code that does not.
4. An ID is never reused for another rule.
5. Existing settings files must keep working.
6. `attax-guard.ts` stays one file without relative imports, because Kilo loads single files.

## Check your work

```shell
dotnet test Attax.Analyzers.slnx
dotnet restore samples/quick-start
dotnet run --project src/Attax.AnalyzerCli -- --config samples/quick-start/attax-analyzer.json
cd attax-kilo-plugin && npm ci && npm test && npm run typecheck
```

The sample must report 6 findings: `TEAM001` 1, `TEAM002` 2, `TEAM003` 2, `TEAM004` 1.
