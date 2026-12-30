using NUnit.Framework;

namespace Attax.Analyzers.Tests;

[TestFixture]
public class AttaxConfigTests
{
    private const string ValidJson = """
    {
      "schemaVersion": 1,
      "projects": {
        "include": ["*.csproj"],
        "exclude": ["com.evialdev.savableobservable*", "*.Tests.csproj", "*TestContracts.csproj"]
      },
      "scopes": [
        { "rules": ["ATTAX*", "UNITY*"], "include": ["Assets/Scripts/**"], "exclude": ["**/Editor/**"] },
        { "rules": ["MMVC*"], "include": ["Assets/Scripts/**"] },
        { "rules": ["TATTAX*"], "include": ["Assets/Tests/**", "Assets/Editor/PlaytestDriver/**"] },
        { "rules": ["TATTAX004"], "include": ["Assets/Tests/EditMode/**"] },
        { "rules": ["ATTAX012"], "exclude": ["**/MenuBackground/**", "**/DevSettings/**"] }
      ],
      "libraries": {
        "tween": ["DG.Tweening.Tween"],
        "textComponent": ["TMPro.TMP_Text"],
        "json": [
          "Newtonsoft.Json.JsonConvert",
          "Newtonsoft.Json.Linq.JToken",
          "Newtonsoft.Json.JsonObjectAttribute"
        ],
        "signalR": ["Microsoft.AspNetCore.SignalR.Client.HubConnectionExtensions"]
      }
    }
    """;

    [Test]
    public void Parse_ValidConfig_SucceedsAndMatchesScopes()
    {
        Assert.That(AttaxConfig.TryParse(ValidJson, out var cfg, out var err), Is.True, err);
        Assert.That(cfg, Is.Not.Null);
        Assert.That(cfg!.SchemaVersion, Is.EqualTo(1));

        // Projects
        Assert.That(cfg.Projects.IsMatch("Game.Unity.csproj"), Is.True);
        Assert.That(cfg.Projects.IsMatch("com.evialdev.savableobservable.csproj"), Is.False);
        Assert.That(cfg.Projects.IsMatch("Foo.Tests.csproj"), Is.False);
        Assert.That(cfg.Projects.IsMatch("FooTestContracts.csproj"), Is.False);
        Assert.That(cfg.Projects.IsMatch("Other.txt"), Is.False);

        // Wildcard scopes + exclude precedence
        Assert.That(cfg.IsInScope("ATTAX002", "Assets/Scripts/Foo/Bar.cs"), Is.True);
        Assert.That(cfg.IsInScope("ATTAX002", "Assets/Scripts/Foo/Editor/Tool.cs"), Is.False);
        Assert.That(cfg.IsInScope("UNITY001", "Assets/Scripts/Base/Pool.cs"), Is.True);
        Assert.That(cfg.IsInScope("UNITY001", "Assets/Tests/EditMode/T.cs"), Is.False);

        // Exact rule with exclude-only inherits wildcard include and unions excludes
        Assert.That(cfg.IsInScope("ATTAX012", "Assets/Scripts/UI/Panel.cs"), Is.True);
        Assert.That(cfg.IsInScope("ATTAX012", "Assets/Scripts/Editor/E.cs"), Is.False);
        Assert.That(cfg.IsInScope("ATTAX012", "Assets/Scripts/MenuBackground/Bg.cs"), Is.False);
        Assert.That(cfg.IsInScope("ATTAX012", "Assets/Scripts/DevSettings/Dev.cs"), Is.False);

        // Exact rule with include narrows wildcard include
        Assert.That(cfg.IsInScope("TATTAX001", "Assets/Tests/PlayMode/P.cs"), Is.True);
        Assert.That(cfg.IsInScope("TATTAX001", "Assets/Editor/PlaytestDriver/D.cs"), Is.True);
        Assert.That(cfg.IsInScope("TATTAX004", "Assets/Tests/EditMode/E.cs"), Is.True);
        Assert.That(cfg.IsInScope("TATTAX004", "Assets/Tests/PlayMode/P.cs"), Is.False);
        Assert.That(cfg.IsInScope("TATTAX004", "Assets/Editor/PlaytestDriver/D.cs"), Is.False);

        // Unmatched rule
        Assert.That(cfg.HasScope("OTHER001"), Is.False);
        Assert.That(cfg.IsInScope("OTHER001", "Assets/Scripts/Foo.cs"), Is.False);

        // Libraries
        Assert.That(cfg.Libraries.Tween, Is.EqualTo(new[] { "DG.Tweening.Tween" }));
        Assert.That(cfg.Libraries.TextComponent, Is.EqualTo(new[] { "TMPro.TMP_Text" }));
        Assert.That(cfg.Libraries.Json.Length, Is.EqualTo(3));
        Assert.That(cfg.Libraries.SignalR, Is.EqualTo(new[] { "Microsoft.AspNetCore.SignalR.Client.HubConnectionExtensions" }));
    }

    [TestCase("schemaVersion")]
    [TestCase("projects")]
    [TestCase("scopes")]
    public void Parse_MissingRequiredKey_FailsNamingKey(string missingKey)
    {
        var json = missingKey switch
        {
            "schemaVersion" => """{ "projects": { "include": ["*.csproj"] }, "scopes": [], "libraries": {} }""",
            "projects" => """{ "schemaVersion": 1, "scopes": [], "libraries": {} }""",
            "scopes" => """{ "schemaVersion": 1, "projects": { "include": ["*.csproj"] }, "libraries": {} }""",
            _ => "{}"
        };

        Assert.That(AttaxConfig.TryParse(json, out _, out var err), Is.False);
        Assert.That(err, Does.Contain(missingKey));
    }

    [Test]
    public void Parse_UnknownLibraryRole_Fails()
    {
        var json = """
        {
          "schemaVersion": 1,
          "projects": { "include": ["*.csproj"] },
          "scopes": [],
          "libraries": { "bogusRole": ["Foo.Bar"] }
        }
        """;

        Assert.That(AttaxConfig.TryParse(json, out _, out var err), Is.False);
        Assert.That(err, Does.Contain("bogusRole"));
    }

    [Test]
    public void Parse_BadGlob_Fails()
    {
        var json = """
        {
          "schemaVersion": 1,
          "projects": { "include": ["***"] },
          "scopes": [],
          "libraries": {}
        }
        """;

        Assert.That(AttaxConfig.TryParse(json, out _, out var err), Is.False);
        Assert.That(err, Does.Contain("projects.include"));
    }

    [Test]
    public void Parse_MiddleWildcardInRulePattern_Fails()
    {
        var json = """
        {
          "schemaVersion": 1,
          "projects": { "include": ["*.csproj"] },
          "scopes": [ { "rules": ["AT*01"], "include": ["Assets/**"] } ],
          "libraries": {}
        }
        """;

        Assert.That(AttaxConfig.TryParse(json, out _, out var err), Is.False);
        Assert.That(err, Does.Contain("AT*01"));
    }

    [TestCase("Assets/Scripts/**", "Assets/Scripts/A.cs", true)]
    [TestCase("Assets/Scripts/**", "Assets/Scripts/Sub/Deep/A.cs", true)]
    [TestCase("Assets/Scripts/**", "assets\\scripts\\sub\\a.cs", true)]
    [TestCase("Assets/Scripts/**", "Assets/Tests/A.cs", false)]
    [TestCase("**/Editor/**", "Assets/Editor/A.cs", true)]
    [TestCase("**/Editor/**", "Assets/Scripts/Editor/A.cs", true)]
    [TestCase("**/Editor/**", "Assets/Scripts/EditorTools/A.cs", false)]
    [TestCase("*.csproj", "Game.Unity.csproj", true)]
    [TestCase("*.csproj", "sub/Game.Unity.csproj", false)]
    [TestCase("Foo?.cs", "Foo1.cs", true)]
    [TestCase("Foo?.cs", "Foo12.cs", false)]
    public void GlobMatcher_Matrix(string pattern, string path, bool expected)
    {
        Assert.That(GlobMatcher.TryParse(pattern, out var matcher, out var err), Is.True, err);
        Assert.That(matcher!.IsMatch(path), Is.EqualTo(expected), $"pattern='{pattern}' path='{path}'");
    }
}
