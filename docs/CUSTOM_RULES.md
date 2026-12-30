# Rules in JSON

A rule goes into `customRules` of `attax-analyzer.json`. It needs an ID, a title, and one of two parts: `ban` or `require`. Then add its ID to `scopes`, otherwise the rule is off.

| Key | Meaning |
|---|---|
| `id` | Letters, digits and `_`, for example `TEAM001`. It must not repeat the ID of another rule |
| `title` | Heading in the report |
| `message` | Text of each finding. Default: the title |
| `fix` | What to do instead, shown once per rule |
| `severity` | `error`, `warning` (default) or `info`. It is only a label: `--fail-on-findings` counts all three |
| `ban` | What must not be used |
| `require` | What a declared type must have |
| `in` | Check only here |
| `except` | Do not check here |

## Names

`*` stands for any text. Upper and lower case matter.

| Pattern | Compared with | Finds |
|---|---|---|
| `GetComponent*` | the short name, because it has no dot | `GetComponent`, `GetComponentInChildren` of any class |
| `System.DateTime.Now` | the full name | only this property |
| `System.Linq.*` | the full name | everything in this namespace |
| `UnityEngine.GameObject.new` | the full name | the constructor |

Leave out type parameters: `System.Collections.Generic.List`, not `List<T>`. A nested class is written with a dot: `Outer.Inner`. A method belongs to the class that declares it: for `transform.GetComponent` the full name is `UnityEngine.Component.GetComponent`.

## `ban`

- `members`: methods, properties, fields, events and constructors. A method that overrides a banned method counts too. Uses inside `nameof` do not.
- `types`: types whose name is written in the code: fields, parameters, `new`, base classes, attributes. A type hidden behind `var` is not seen, and a `using` line alone is not reported.

```json
{
  "id": "TEAM010",
  "title": "Core does not know the UI",
  "message": "{type} uses {symbol}",
  "ban": { "types": ["Game.Ui.*", "UnityEngine.UI.*"] },
  "in": { "types": ["Game.Core.*"] }
}
```

## `require`

- `name`: the name of the type must fit one of the patterns.
- `inherit`: the type must derive from or implement all of these.
- `attributes`: the type must have all of these. `Serializable` and `SerializableAttribute` are the same.

```json
{
  "id": "TEAM020",
  "title": "Saved types are marked",
  "require": { "name": ["*Save"], "attributes": ["System.Serializable"] },
  "in": { "inherit": ["Game.ISaved"], "kinds": ["class", "struct"] }
}
```

## `in` and `except`

| Key | The code is inside a type that… |
|---|---|
| `types` | has one of these names |
| `inherit` | derives from or implements one of these |
| `attributes` | has one of these attributes |
| `kinds` | is a `class`, `struct`, `interface`, `enum` or `record` |
| `methods` | …and in a method or property with one of these names (`new` is a constructor). Only with `ban` |

All the given keys must fit. Inside one key any entry is enough. With `ban`, code in a nested type also counts as code of the outer type, and a lambda counts as part of its method.

## Text of a message

| Placeholder | Becomes |
|---|---|
| `{symbol}` | what was found: `DateTime.Now`, `ShopScreen` |
| `{type}` | the type the code is in |
| `{member}` | the method or property the code is in |
| `{missing}` | for `require`: what the type lacks. Added at the end if you leave it out |

## When JSON is not enough

A JSON rule looks at names. For the shape of the code ("an empty `catch`", "a subscription without an unsubscribe") write a normal Roslyn analyzer and list its DLL in `analyzers`. [samples/plugin-rule](../samples/plugin-rule) has a complete one of about 45 lines:

```shell
dotnet build samples/plugin-rule/TeamRules.csproj
dotnet restore samples/plugin-rule/demo
dotnet run --project src/Attax.AnalyzerCli -- --config samples/plugin-rule/attax-analyzer.json
```

The class needs a constructor without parameters, and its rule IDs need an entry in `scopes`.
