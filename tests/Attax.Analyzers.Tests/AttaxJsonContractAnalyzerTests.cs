using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Attax.Analyzers.Rules;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;

namespace Attax.Analyzers.Tests;

[TestFixture]
public class AttaxJsonContractAnalyzerTests
{
    private const string Stubs = @"
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Newtonsoft.Json
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface)]
    public sealed class JsonObjectAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class JsonIgnoreAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class JsonPropertyAttribute : Attribute {}
    public static class JsonConvert
    {
        public static string SerializeObject(object value) => """";
        public static T DeserializeObject<T>(string json) => default;
        public static object DeserializeObject(string json, Type type) => null;
    }
}

namespace Newtonsoft.Json.Linq
{
    public class JToken
    {
        public T ToObject<T>() => default;
        public object ToObject(Type objectType) => null;
    }
    public class JObject : JToken
    {
        public static JObject Parse(string json) => new JObject();
    }
}

namespace Microsoft.AspNetCore.SignalR.Client
{
    public class HubConnection {}
    public static class HubConnectionExtensions
    {
        public static Task<TResult> InvokeAsync<TResult>(this HubConnection connection, string methodName, object arg1, CancellationToken cancellationToken = default) => Task.FromResult<TResult>(default);
        public static IDisposable On<T>(this HubConnection connection, string methodName, Action<T> handler) => null;
    }
}
";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        string assemblyName = "Game.Unity",
        string filePath = "Assets/Scripts/Sample.cs")
    {
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(Stubs, path: "Stubs.cs"),
            CSharpSyntaxTree.ParseText(source, path: filePath)
        };

        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        };

        var runtimeDir = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var sysRuntime = System.IO.Path.Combine(runtimeDir, "System.Runtime.dll");
        if (System.IO.File.Exists(sysRuntime))
            references.Add(MetadataReference.CreateFromFile(sysRuntime));

        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AttaxJsonContractAnalyzer());
        var opts = new CompilationWithAnalyzersOptions(
            TestConfigHelper.CreateAnalyzerOptions(),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: false);
        return await compilation.WithAnalyzers(analyzers, opts).GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    public async Task UnmarkedPoco_ReportsAttax013()
    {
        var diags = await AnalyzeAsync(@"
using Newtonsoft.Json;
public sealed class UnmarkedDto { public int Score { get; set; } }
public static class Caller
{
    public static UnmarkedDto Load(string json) => JsonConvert.DeserializeObject<UnmarkedDto>(json);
    public static string Save(UnmarkedDto dto) => JsonConvert.SerializeObject(dto);
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX013"), Is.EqualTo(2));
        Assert.That(diags.All(d => d.Severity == DiagnosticSeverity.Error), Is.True);
    }

    [Test]
    public async Task NestedUnmarkedPoco_ReportsAttax013()
    {
        var diags = await AnalyzeAsync(@"
using System.Collections.Generic;
using Newtonsoft.Json;
[JsonObject] public sealed class RootDto { public List<ChildDto> Items { get; set; } }
public sealed class ChildDto { public string Name { get; set; } }
public static class Caller
{
    public static RootDto Load(string json) => JsonConvert.DeserializeObject<RootDto>(json);
}
");
        var hits = diags.Where(d => d.Id == "ATTAX013").ToList();
        Assert.That(hits.Count, Is.EqualTo(1));
        Assert.That(hits[0].GetMessage(), Does.Contain("ChildDto"));
    }

    [Test]
    public async Task MarkedPoco_ReportsZeroDiagnostics()
    {
        var diags = await AnalyzeAsync(@"
using Newtonsoft.Json;
[JsonObject] public sealed class MarkedRoot { public MarkedChild Child { get; set; } [JsonIgnore] public IgnoredDto Skip { get; set; } }
[JsonObject] public sealed class MarkedChild { public int Value; }
public sealed class IgnoredDto { public int X; }
public static class Caller
{
    public static MarkedRoot Load(string json) => JsonConvert.DeserializeObject<MarkedRoot>(json);
    public static string Save(MarkedRoot root) => JsonConvert.SerializeObject(root);
}
");
        Assert.That(diags.Where(d => d.Id == "ATTAX013"), Is.Empty);
    }

    [Test]
    public async Task JObjectToObject_ReportsAttax013()
    {
        var diags = await AnalyzeAsync(@"
using Newtonsoft.Json.Linq;
public sealed class TutorialDto { public string Id { get; set; } }
public static class Caller
{
    public static TutorialDto Load(string json) => JObject.Parse(json).ToObject<TutorialDto>();
}
");
        Assert.That(diags.Count(d => d.Id == "ATTAX013"), Is.EqualTo(1));
    }

    [Test]
    public async Task ExternalAndPrimitiveTypes_AreIgnored()
    {
        var diags = await AnalyzeAsync(@"
using System.Collections.Generic;
using Newtonsoft.Json;
public static class Caller
{
    public static string[] LoadStrings(string json) => JsonConvert.DeserializeObject<string[]>(json);
    public static Dictionary<string, int> LoadMap(string json) => JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
}
");
        Assert.That(diags.Where(d => d.Id == "ATTAX013"), Is.Empty);
    }

    [Test]
    public async Task HubConnectionCalls_CheckTypeArgsAndArguments()
    {
        var diags = await AnalyzeAsync(@"
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
public sealed class RequestDto { public int Id { get; set; } }
public sealed class ResponseDto { public bool Ok { get; set; } }
public sealed class EventDto { public string Message { get; set; } }
public static class Caller
{
    public static Task<ResponseDto> Call(HubConnection conn, RequestDto req) => conn.InvokeAsync<ResponseDto>(""Send"", req);
    public static void Listen(HubConnection conn) => conn.On<EventDto>(""Evt"", _ => {});
}
");
        var hits = diags.Where(d => d.Id == "ATTAX013").Select(d => d.GetMessage()).ToList();
        Assert.That(hits.Count, Is.EqualTo(3));
        Assert.That(hits.Any(m => m.Contains("ResponseDto")), Is.True);
        Assert.That(hits.Any(m => m.Contains("RequestDto")), Is.True);
        Assert.That(hits.Any(m => m.Contains("EventDto")), Is.True);
    }
}
