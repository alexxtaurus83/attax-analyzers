# attax-guard: an example guard for Kilo Code

A plugin for [Kilo Code](https://kilo.ai/) that looks at every tool call of an AI agent before it runs, and refuses the ones that break a rule. The agent gets the reason at once and fixes the call.

It is one TypeScript file, `attax-guard.ts`. I use it in my Unity game together with [mmvc-guard](https://github.com/alexxtaurus83/unity-savableobservable/tree/main/mmvc-kilo-plugin). Copy it and change it for your project.

## Install

1. Copy `attax-guard.ts` to `.kilo/plugin/` of your project.
2. Copy `attax-guard.example.json` to `.kilo/attax-guard.json`.
3. Restart Kilo.

## What it checks

**Code rules.** Checked on the text of the edit, only for `.cs` files under `scriptsRoot`. An old violation in the file does not block an unrelated edit, a new one does.

| Rule | What it refuses |
|---|---|
| `ATTAX002` | `Find*`, `GetComponent*`, `AddComponent` |
| `ATTAX004` | DOTween calls in `*Logic` and `*Presenter` classes |
| `ATTAX008` | Methods in data models |
| `ATTAX009` | A class that is not a presenter uses a presenter |
| `ATTAX010` | New scripts (`.py`, `.ps1`, `.js`…) between the game code |

**Gates.** They watch how the agent works. The example settings switch them off, because they need tools you may not have. Without a settings file they are on.

| Gate | What it demands |
|---|---|
| `plan` | A plan in `.kilo/plans/` starts with the required header. Set your own with `planMarkers` |
| `memory` | Before the first edit the agent has asked the project memory ([Zengram](https://github.com/ZenSystemAI/Zengram)) |
| `codeGraph` | Before the first edit the agent has asked the code graph ([CodeGraphContext](https://github.com/CodeGraphContext/CodeGraphContext)) |
| `search` | A text search for a class name is refused until the graph has been asked for it |

## Settings

`.kilo/attax-guard.json`, or another path in the variable `ATTAX_GUARD_CONFIG`:

| Key | Meaning |
|---|---|
| `mode` | `enforce` refuses, `warn` only adds a note for the agent, `off` does nothing. The variable `ATTAX_GUARD_MODE` wins over it |
| `scriptsRoot` | Folder with the game code, default `Assets/Scripts` |
| `excludedDirectories`, `nonCodeDirectories` | Folders to skip in the code rules and in the search gate |
| `gates` | `true` or `false` for each gate |
| `planMarkers` | Texts a plan must have in its first 60 lines |
| `memoryHint` | What to tell an agent that has not asked the memory |
| `rules` | `error`, `warn` or `off` for each rule |

A mistake in the file is reported once, and the defaults apply.

## Limits

The guard reads text; it does not understand C#. It can miss a violation behind an alias, `var` or a base class from another file, and it can mistake a class of yours with a similar name for a presenter. That is why it knows only five rules, and why everything else is left to [Attax.Analyzers](../README.md), which sees real types.

An exception is written the same way as for the analyzers: `// attax-analyzer: allow ATTAX002`, `#pragma warning disable ATTAX002`, or `[SuppressMessage("Attax", "ATTAX002", Justification = "...")]`.

## Tests

```shell
npm ci
npm test
npm run typecheck
```
