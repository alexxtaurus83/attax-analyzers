using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Attax.Analyzers.Tests;

internal static class TestConfigHelper
{
    public const string DefaultConfigJson = """
    {
      "schemaVersion": 1,
      "projects": {
        "include": ["*.csproj"],
        "exclude": ["com.evialdev.savableobservable*", "*.Tests.csproj", "*TestContracts.csproj"]
      },
      "scopes": [
        { "rules": ["ATTAX*", "UNITY*", "MMVC*", "TATTAX*"], "include": ["**"] }
      ],
      "libraries": {
        "tween": ["DG.Tweening.Tween"],
        "textComponent": ["TMPro.TMP_Text"],
        "json": [
          "Newtonsoft.Json.JsonConvert",
          "Newtonsoft.Json.Linq.JToken",
          "Newtonsoft.Json.JsonObjectAttribute",
          "Newtonsoft.Json.JsonIgnoreAttribute",
          "Newtonsoft.Json.JsonPropertyAttribute"
        ],
        "signalR": ["Microsoft.AspNetCore.SignalR.Client.HubConnectionExtensions"]
      }
    }
    """;

    public static AnalyzerOptions CreateAnalyzerOptions(string? json = null, string path = "attax-analyzer.json")
    {
        var text = new InMemoryAdditionalText(path, json ?? DefaultConfigJson);
        return new AnalyzerOptions(ImmutableArray.Create<AdditionalText>(text));
    }

    private sealed class InMemoryAdditionalText : AdditionalText
    {
        private readonly SourceText _text;

        public InMemoryAdditionalText(string path, string content)
        {
            Path = path;
            _text = SourceText.From(content);
        }

        public override string Path { get; }

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
