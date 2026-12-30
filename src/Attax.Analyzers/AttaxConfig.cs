using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Attax.Analyzers;

public sealed class AttaxProjectSelection
{
    public ImmutableArray<GlobMatcher> Include { get; }
    public ImmutableArray<GlobMatcher> Exclude { get; }

    public AttaxProjectSelection(ImmutableArray<GlobMatcher> include, ImmutableArray<GlobMatcher> exclude)
    {
        Include = include;
        Exclude = exclude;
    }

    public bool IsMatch(string fileName)
    {
        if (Exclude.Any(g => g.IsMatch(fileName)))
            return false;

        return Include.Any(g => g.IsMatch(fileName));
    }
}

public sealed class AttaxScopeEntry
{
    public ImmutableArray<string> Rules { get; }
    public ImmutableArray<GlobMatcher> Include { get; }
    public ImmutableArray<GlobMatcher> Exclude { get; }

    public AttaxScopeEntry(
        ImmutableArray<string> rules,
        ImmutableArray<GlobMatcher> include,
        ImmutableArray<GlobMatcher> exclude)
    {
        Rules = rules;
        Include = include;
        Exclude = exclude;
    }

    public bool MatchesRule(string ruleId, out bool isExact)
    {
        isExact = false;
        var matched = false;
        foreach (var pattern in Rules)
        {
            if (pattern.EndsWith("*", StringComparison.Ordinal))
            {
                var prefix = pattern.Substring(0, pattern.Length - 1);
                if (ruleId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                }
            }
            else if (string.Equals(pattern, ruleId, StringComparison.OrdinalIgnoreCase))
            {
                isExact = true;
                return true;
            }
        }
        return matched;
    }
}

public sealed class AttaxLibrariesConfig
{
    public const string RoleTween = "tween";
    public const string RoleTextComponent = "textComponent";
    public const string RoleJson = "json";
    public const string RoleSignalR = "signalR";

    public static readonly ImmutableArray<string> KnownRoles = ImmutableArray.Create(
        RoleTween,
        RoleTextComponent,
        RoleJson,
        RoleSignalR);

    public ImmutableArray<string> Tween { get; }
    public ImmutableArray<string> TextComponent { get; }
    public ImmutableArray<string> Json { get; }
    public ImmutableArray<string> SignalR { get; }

    public AttaxLibrariesConfig(
        ImmutableArray<string> tween,
        ImmutableArray<string> textComponent,
        ImmutableArray<string> json,
        ImmutableArray<string> signalR)
    {
        Tween = tween;
        TextComponent = textComponent;
        Json = json;
        SignalR = signalR;
    }

    public ImmutableArray<string> GetRole(string role) => role switch
    {
        RoleTween => Tween,
        RoleTextComponent => TextComponent,
        RoleJson => Json,
        RoleSignalR => SignalR,
        _ => ImmutableArray<string>.Empty
    };
}

public sealed class AttaxConfig
{
    public const string ConfigFileName = "attax-analyzer.json";
    public const int SupportedSchemaVersion = 1;

    private static readonly string[] RootKeys = { "$schema", "schemaVersion", "projects", "scopes", "libraries", "customRules", "analyzers" };

    public int SchemaVersion { get; }
    public string? ConfigDirectory { get; }
    public AttaxProjectSelection Projects { get; }
    public ImmutableArray<AttaxScopeEntry> Scopes { get; }
    public AttaxLibrariesConfig Libraries { get; }

    /// <summary>Rules written in the config file itself.</summary>
    public ImmutableArray<CustomRule> CustomRules { get; }

    /// <summary>Paths of extra analyzer DLLs, relative to the config file.</summary>
    public ImmutableArray<string> AnalyzerPaths { get; }

    private AttaxConfig(
        int schemaVersion,
        string? configDirectory,
        AttaxProjectSelection projects,
        ImmutableArray<AttaxScopeEntry> scopes,
        AttaxLibrariesConfig libraries,
        ImmutableArray<CustomRule> customRules,
        ImmutableArray<string> analyzerPaths)
    {
        SchemaVersion = schemaVersion;
        ConfigDirectory = configDirectory;
        Projects = projects;
        Scopes = scopes;
        Libraries = libraries;
        CustomRules = customRules;
        AnalyzerPaths = analyzerPaths;
    }

    public static bool TryLoad(
        AnalyzerOptions? options,
        out AttaxConfig? config,
        out string? error,
        CancellationToken cancellationToken = default)
    {
        config = null;
        error = null;

        if (options == null)
            return false;

        AdditionalText? configFile = null;
        foreach (var file in options.AdditionalFiles)
        {
            var name = Path.GetFileName(file.Path);
            if (string.Equals(name, ConfigFileName, StringComparison.OrdinalIgnoreCase))
            {
                configFile = file;
                break;
            }
        }

        if (configFile == null)
            return false;

        var sourceText = configFile.GetText(cancellationToken);
        if (sourceText == null)
        {
            error = $"Could not read '{configFile.Path}'.";
            return false;
        }

        var configDir = Path.GetDirectoryName(configFile.Path);
        return TryParse(sourceText.ToString(), out config, out error, string.IsNullOrEmpty(configDir) ? null : configDir);
    }

    public static bool TryParse(string json, out AttaxConfig? config, out string? error, string? configDirectory = null)
    {
        config = null;
        error = null;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON in {ConfigFileName}: {ex.Message}";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"{ConfigFileName} root must be a JSON object.";
                return false;
            }

            foreach (var prop in root.EnumerateObject())
            {
                if (!RootKeys.Contains(prop.Name, StringComparer.Ordinal))
                {
                    error = $"Unknown key '{prop.Name}' in {ConfigFileName}. Allowed: {string.Join(", ", RootKeys)}.";
                    return false;
                }
            }

            if (!root.TryGetProperty("schemaVersion", out var versionProp))
            {
                error = $"Missing required key 'schemaVersion' in {ConfigFileName}.";
                return false;
            }
            if (versionProp.ValueKind != JsonValueKind.Number || !versionProp.TryGetInt32(out var version) || version != SupportedSchemaVersion)
            {
                error = $"Unsupported or invalid 'schemaVersion' in {ConfigFileName}. Expected {SupportedSchemaVersion}.";
                return false;
            }

            if (!TryParseProjects(root, out var projects, out error))
                return false;

            if (!TryParseScopes(root, out var scopes, out error))
                return false;

            if (!TryParseLibraries(root, out var libraries, out error))
                return false;

            var customRules = ImmutableArray<CustomRule>.Empty;
            if (root.TryGetProperty("customRules", out var customProp) && !CustomRule.TryParseAll(customProp, out customRules, out error))
                return false;

            var analyzerPaths = ImmutableArray<string>.Empty;
            if (root.TryGetProperty("analyzers", out var analyzersProp) &&
                !TryParseStringArray(analyzersProp, "analyzers", out analyzerPaths, out error))
            {
                return false;
            }

            config = new AttaxConfig(version, configDirectory, projects!, scopes, libraries!, customRules, analyzerPaths);
            return true;
        }
    }

    public bool TryGetRelativePath(string fullPath, out string relativePath)
    {
        relativePath = string.Empty;
        if (string.IsNullOrEmpty(fullPath))
            return false;

        if (string.IsNullOrEmpty(ConfigDirectory))
        {
            relativePath = GlobMatcher.NormalizePath(fullPath);
            return true;
        }

        var normRoot = ConfigDirectory!.Replace('\\', '/').TrimEnd('/') + "/";
        var normFile = fullPath.Replace('\\', '/');
        if (!normFile.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        relativePath = normFile.Substring(normRoot.Length);
        return true;
    }

    /// <summary>
    /// True if <paramref name="ruleId"/> has at least one matching scope entry that provides positive <c>include</c> globs.
    /// </summary>
    public bool HasScope(string ruleId)
    {
        foreach (var entry in Scopes)
        {
            if (entry.MatchesRule(ruleId, out _) && !entry.Include.IsEmpty)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluates whether <paramref name="relativePath"/> is in scope for <paramref name="ruleId"/>.
    /// Rules:
    /// 1. Exact rule ID entries with non-empty <c>include</c> override wildcard entries (both <c>include</c> and <c>exclude</c>).
    /// 2. Exact rule ID entries with only <c>exclude</c> refine wildcard entries by unioning their <c>exclude</c> globs.
    /// 3. Within the winning set, <c>exclude</c> always wins over <c>include</c>.
    /// 4. If no matching entry provides any <c>include</c> glob, the rule runs nowhere (returns false).
    /// </summary>
    public bool IsInScope(string ruleId, string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
            return false;

        var normalized = GlobMatcher.NormalizePath(relativePath);
        var exactIncludes = new List<GlobMatcher>();
        var exactExcludes = new List<GlobMatcher>();
        var wildcardIncludes = new List<GlobMatcher>();
        var wildcardExcludes = new List<GlobMatcher>();

        foreach (var entry in Scopes)
        {
            if (!entry.MatchesRule(ruleId, out var isExact))
                continue;

            if (isExact)
            {
                if (!entry.Include.IsEmpty)
                    exactIncludes.AddRange(entry.Include);
                if (!entry.Exclude.IsEmpty)
                    exactExcludes.AddRange(entry.Exclude);
            }
            else
            {
                if (!entry.Include.IsEmpty)
                    wildcardIncludes.AddRange(entry.Include);
                if (!entry.Exclude.IsEmpty)
                    wildcardExcludes.AddRange(entry.Exclude);
            }
        }

        List<GlobMatcher> activeIncludes;
        List<GlobMatcher> activeExcludes;
        if (exactIncludes.Count > 0)
        {
            activeIncludes = exactIncludes;
            activeExcludes = exactExcludes;
        }
        else
        {
            activeIncludes = wildcardIncludes;
            activeExcludes = new List<GlobMatcher>(wildcardExcludes.Count + exactExcludes.Count);
            activeExcludes.AddRange(wildcardExcludes);
            activeExcludes.AddRange(exactExcludes);
        }

        if (activeIncludes.Count == 0)
            return false;

        if (activeExcludes.Any(g => g.IsMatch(normalized)))
            return false;

        return activeIncludes.Any(g => g.IsMatch(normalized));
    }

    private static bool TryParseProjects(JsonElement root, out AttaxProjectSelection? projects, out string? error)
    {
        projects = null;
        if (!root.TryGetProperty("projects", out var projectsProp))
        {
            error = $"Missing required key 'projects' in {ConfigFileName}.";
            return false;
        }
        if (projectsProp.ValueKind != JsonValueKind.Object)
        {
            error = $"Key 'projects' in {ConfigFileName} must be an object.";
            return false;
        }

        if (!projectsProp.TryGetProperty("include", out var includeProp))
        {
            error = $"Missing required key 'projects.include' in {ConfigFileName}.";
            return false;
        }
        if (!TryParseGlobs(includeProp, "projects.include", out var includeGlobs, out error) || includeGlobs.IsEmpty)
        {
            if (error == null)
                error = $"Key 'projects.include' in {ConfigFileName} must contain at least one glob pattern.";
            return false;
        }

        var excludeGlobs = ImmutableArray<GlobMatcher>.Empty;
        if (projectsProp.TryGetProperty("exclude", out var excludeProp))
        {
            if (!TryParseGlobs(excludeProp, "projects.exclude", out excludeGlobs, out error))
                return false;
        }

        projects = new AttaxProjectSelection(includeGlobs, excludeGlobs);
        return true;
    }

    private static bool TryParseScopes(JsonElement root, out ImmutableArray<AttaxScopeEntry> scopes, out string? error)
    {
        scopes = ImmutableArray<AttaxScopeEntry>.Empty;
        if (!root.TryGetProperty("scopes", out var scopesProp))
        {
            error = $"Missing required key 'scopes' in {ConfigFileName}.";
            return false;
        }
        if (scopesProp.ValueKind != JsonValueKind.Array)
        {
            error = $"Key 'scopes' in {ConfigFileName} must be an array.";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<AttaxScopeEntry>();
        var idx = 0;
        foreach (var item in scopesProp.EnumerateArray())
        {
            var path = $"scopes[{idx}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = $"Entry '{path}' in {ConfigFileName} must be an object.";
                return false;
            }

            if (!item.TryGetProperty("rules", out var rulesProp))
            {
                error = $"Missing required key '{path}.rules' in {ConfigFileName}.";
                return false;
            }
            if (!TryParseStringArray(rulesProp, $"{path}.rules", out var rules, out error) || rules.IsEmpty)
            {
                if (error == null)
                    error = $"Key '{path}.rules' in {ConfigFileName} must contain at least one rule ID or prefix pattern.";
                return false;
            }

            foreach (var r in rules)
            {
                var starIndex = r.IndexOf('*');
                if (starIndex >= 0 && starIndex != r.Length - 1)
                {
                    error = $"Invalid rule pattern '{r}' in '{path}.rules': only a trailing '*' wildcard is supported.";
                    return false;
                }
            }

            var includeGlobs = ImmutableArray<GlobMatcher>.Empty;
            if (item.TryGetProperty("include", out var includeProp))
            {
                if (!TryParseGlobs(includeProp, $"{path}.include", out includeGlobs, out error))
                    return false;
            }

            var excludeGlobs = ImmutableArray<GlobMatcher>.Empty;
            if (item.TryGetProperty("exclude", out var excludeProp))
            {
                if (!TryParseGlobs(excludeProp, $"{path}.exclude", out excludeGlobs, out error))
                    return false;
            }

            builder.Add(new AttaxScopeEntry(rules, includeGlobs, excludeGlobs));
            idx++;
        }

        scopes = builder.ToImmutable();
        error = null;
        return true;
    }

    private static bool TryParseLibraries(JsonElement root, out AttaxLibrariesConfig? libraries, out string? error)
    {
        libraries = null;
        if (!root.TryGetProperty("libraries", out var libsProp))
        {
            var none = ImmutableArray<string>.Empty;
            libraries = new AttaxLibrariesConfig(none, none, none, none);
            error = null;
            return true;
        }
        if (libsProp.ValueKind != JsonValueKind.Object)
        {
            error = $"Key 'libraries' in {ConfigFileName} must be an object.";
            return false;
        }

        var map = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
        foreach (var prop in libsProp.EnumerateObject())
        {
            if (!AttaxLibrariesConfig.KnownRoles.Contains(prop.Name, StringComparer.Ordinal))
            {
                error = $"Unknown library role key 'libraries.{prop.Name}' in {ConfigFileName}. Allowed roles: {string.Join(", ", AttaxLibrariesConfig.KnownRoles)}.";
                return false;
            }

            if (!TryParseStringArray(prop.Value, $"libraries.{prop.Name}", out var names, out error))
                return false;

            map[prop.Name] = names;
        }

        ImmutableArray<string> Get(string role) =>
            map.TryGetValue(role, out var arr) ? arr : ImmutableArray<string>.Empty;

        libraries = new AttaxLibrariesConfig(
            tween: Get(AttaxLibrariesConfig.RoleTween),
            textComponent: Get(AttaxLibrariesConfig.RoleTextComponent),
            json: Get(AttaxLibrariesConfig.RoleJson),
            signalR: Get(AttaxLibrariesConfig.RoleSignalR));

        error = null;
        return true;
    }

    private static bool TryParseGlobs(JsonElement elem, string keyPath, out ImmutableArray<GlobMatcher> matchers, out string? error)
    {
        matchers = ImmutableArray<GlobMatcher>.Empty;
        if (!TryParseStringArray(elem, keyPath, out var rawPatterns, out error))
            return false;

        var builder = ImmutableArray.CreateBuilder<GlobMatcher>(rawPatterns.Length);
        foreach (var raw in rawPatterns)
        {
            if (!GlobMatcher.TryParse(raw, out var matcher, out var globErr))
            {
                error = $"Invalid glob in '{keyPath}': {globErr}";
                return false;
            }
            builder.Add(matcher!);
        }

        matchers = builder.ToImmutable();
        error = null;
        return true;
    }

    internal static bool TryParseStringArray(JsonElement elem, string keyPath, out ImmutableArray<string> values, out string? error)
    {
        values = ImmutableArray<string>.Empty;
        error = null;

        if (elem.ValueKind != JsonValueKind.Array)
        {
            error = $"Key '{keyPath}' in {ConfigFileName} must be an array of strings.";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var item in elem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"Key '{keyPath}' in {ConfigFileName} must contain only strings.";
                return false;
            }
            var str = item.GetString();
            if (string.IsNullOrWhiteSpace(str))
            {
                error = $"Key '{keyPath}' in {ConfigFileName} must not contain empty or whitespace strings.";
                return false;
            }
            builder.Add(str!);
        }

        values = builder.ToImmutable();
        return true;
    }
}
