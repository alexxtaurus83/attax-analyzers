using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Attax.Analyzers;
using Attax.Analyzers.Rules;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

namespace Attax.AnalyzerCli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Any(a => a is "-h" or "--help"))
        {
            PrintHelp();
            return 0;
        }

        if (!MSBuildLocator.IsRegistered)
        {
            MSBuildLocator.RegisterDefaults();
        }

        return await RunAsync(args);
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var options = ParseArgs(args);
        if (options is null)
        {
            return 2;
        }

        if (!File.Exists(options.ConfigPath))
        {
            Console.Error.WriteLine($"ERROR: Config file not found: {options.ConfigPath}");
            return 2;
        }

        string configJson;
        try
        {
            configJson = await File.ReadAllTextAsync(options.ConfigPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: Could not read config file '{options.ConfigPath}': {ex.Message}");
            return 2;
        }

        var configDir = Path.GetDirectoryName(options.ConfigPath) ?? options.ProjectRoot;
        if (!AttaxConfig.TryParse(configJson, out var config, out var configError, configDir) || config is null)
        {
            Console.Error.WriteLine($"ERROR: Invalid config file '{options.ConfigPath}': {configError}");
            return 2;
        }

        if (!Directory.Exists(options.ProjectRoot))
        {
            Console.Error.WriteLine($"ERROR: Target directory not found: {options.ProjectRoot}");
            return 2;
        }

        var csprojFiles = ResolveTargetProjects(options.ProjectRoot, config, options.AllProjects);
        if (csprojFiles.Count == 0)
        {
            Console.Error.WriteLine($"ERROR: No target .csproj files matched in {options.ProjectRoot}");
            return 2;
        }

        var isJson = string.Equals(options.Format, "json", StringComparison.OrdinalIgnoreCase);
        var stopwatch = Stopwatch.StartNew();
        if (!TryLoadRuleSets(config, configDir, out var ruleSets, out var loadError))
        {
            Console.Error.WriteLine($"ERROR: {loadError}");
            return 2;
        }
        var guidance = new RuleRecommendations(config.CustomRules, ruleSets.SelectMany(rs => rs.Analyzers).SelectMany(a => a.SupportedDiagnostics));
        if (ruleSets.Count == 0)
        {
            Console.Error.WriteLine("ERROR: No DiagnosticAnalyzer instances could be loaded.");
            return 2;
        }

        var allSupportedRuleIds = ruleSets
            .SelectMany(rs => rs.Analyzers)
            .SelectMany(a => a.SupportedDiagnostics)
            .Select(d => d.Id)
            .Where(id => IsTargetRule(id, options.RuleFilters))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rulesWithoutScope = allSupportedRuleIds
            .Where(id => !config.HasScope(id))
            .ToList();

        var workspaceWarnings = new List<string>();
        var findings = new List<Finding>();
        HashSet<string> seenKeys = [with(StringComparer.Ordinal)];
        var scannedProjects = new List<string>();
        var scopeFileSets = allSupportedRuleIds.ToDictionary(
            id => id,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var resolvedLibraryRoles = AttaxLibrariesConfig.KnownRoles.ToDictionary(
            role => role,
            _ => false,
            StringComparer.Ordinal);

        var unknownNames = config.CustomRules
            .Where(r => IsTargetRule(r.Id, options.RuleFilters) && config.HasScope(r.Id))
            .SelectMany(r => r.CheckableNames().Select(name => (RuleId: r.Id, Name: name)))
            .ToHashSet();

        var configAdditionalPath = Path.Combine(configDir, AttaxConfig.ConfigFileName);
        var configAdditionalText = new FileAdditionalText(configAdditionalPath, configJson);

        if (!isJson)
        {
            Console.WriteLine($"Config : {options.ConfigPath}");
            Console.WriteLine($"Target : {options.ProjectRoot}");
            Console.WriteLine($"Scopes : {config.Scopes.Length} entr{(config.Scopes.Length == 1 ? "y" : "ies")}");
        }

        using var workspace = MSBuildWorkspace.Create();
        workspace.WorkspaceFailed += (_, e) =>
        {
            if (e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                workspaceWarnings.Add(e.Diagnostic.Message);
            }
        };

        for (var projIndex = 0; projIndex < csprojFiles.Count; projIndex++)
        {
            var fullCsprojPath = Path.GetFullPath(csprojFiles[projIndex]);
            var csprojName = Path.GetFileName(fullCsprojPath);
            if (!isJson)
            {
                Console.WriteLine($"[{projIndex + 1}/{csprojFiles.Count}] Loading {csprojName}...");
            }

            var project = workspace.CurrentSolution.Projects
                .FirstOrDefault(p => string.Equals(p.FilePath, fullCsprojPath, StringComparison.OrdinalIgnoreCase))
                ?? await workspace.OpenProjectAsync(fullCsprojPath);
            scannedProjects.Add(project.Name);

            var compileWatch = Stopwatch.StartNew();
            var compilation = await project.GetCompilationAsync();
            compileWatch.Stop();

            if (compilation is null)
            {
                workspaceWarnings.Add($"Could not build compilation for {project.Name}.");
                if (!isJson)
                {
                    Console.WriteLine($"      Skipped {project.Name}: failed to build compilation.");
                }
                continue;
            }

            // Track resolved library roles across compilations
            foreach (var role in AttaxLibrariesConfig.KnownRoles)
            {
                if (resolvedLibraryRoles[role])
                    continue;
                foreach (var metaName in config.Libraries.GetRole(role))
                {
                    if (compilation.GetTypeByMetadataName(metaName) is not null)
                    {
                        resolvedLibraryRoles[role] = true;
                        break;
                    }
                }
            }

            unknownNames.RemoveWhere(n => CustomRuleNames.Exists(compilation, n.Name));

            // Track per-rule in-scope files for --explain-scope
            var projectFiles = compilation.SyntaxTrees
                .Select(t => t.FilePath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Select(p => GlobMatcher.NormalizePath(Path.GetRelativePath(options.ProjectRoot, p)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (options.ExplainScope)
            {
                foreach (var ruleId in allSupportedRuleIds)
                {
                    foreach (var rel in projectFiles)
                    {
                        if (config.IsInScope(ruleId, rel))
                        {
                            scopeFileSets[ruleId].Add(rel);
                        }
                    }
                }
                continue;
            }

            if (!isJson)
            {
                Console.WriteLine($"      Compiled {project.Name} ({compilation.SyntaxTrees.Count()} files) in {compileWatch.Elapsed.TotalSeconds:F2}s");
            }

            var additionalFiles = project.AnalyzerOptions.AdditionalFiles
                .Where(f => !string.Equals(Path.GetFileName(f.Path), AttaxConfig.ConfigFileName, StringComparison.OrdinalIgnoreCase))
                .Append(configAdditionalText)
                .ToImmutableArray();

            var mergedAnalyzerOptions = new AnalyzerOptions(
                additionalFiles,
                project.AnalyzerOptions.AnalyzerConfigOptionsProvider);

            var analyzerOptions = new CompilationWithAnalyzersOptions(
                options: mergedAnalyzerOptions,
                onAnalyzerException: (ex, analyzer, diagnostic) =>
                {
                    workspaceWarnings.Add($"Analyzer {analyzer.GetType().Name} threw on {project.Name}: {ex.Message}");
                },
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false);

            foreach (var ruleSet in ruleSets)
            {
                if (!isJson)
                {
                    Console.WriteLine($"      Starting {ruleSet.Name} rule set ({ruleSet.AssemblyLabel}):");
                }

                foreach (var analyzer in ruleSet.Analyzers)
                {
                    var supportedIds = analyzer.SupportedDiagnostics
                        .Select(d => d.Id)
                        .Where(id => IsTargetRule(id, options.RuleFilters) && config.HasScope(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (supportedIds.Count == 0)
                    {
                        continue;
                    }

                    if (!isJson)
                    {
                        Console.Write($"        - Checking {analyzer.GetType().Name} ({string.Join(", ", supportedIds)})... ");
                    }

                    var analyzerWatch = Stopwatch.StartNew();
                    var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer), analyzerOptions);
                    var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
                    analyzerWatch.Stop();

                    var addedCount = 0;
                    foreach (var diagnostic in diagnostics)
                    {
                        if (diagnostic.IsSuppressed || !IsTargetRule(diagnostic.Id, options.RuleFilters))
                        {
                            continue;
                        }

                        var span = diagnostic.Location.GetMappedLineSpan();
                        var fullPath = span.Path ?? string.Empty;
                        var relPath = string.IsNullOrEmpty(fullPath)
                            ? "<no-file>"
                            : Path.GetRelativePath(options.ProjectRoot, fullPath);

                        if (relPath == "<no-file>")
                        {
                            if (!config.HasScope(diagnostic.Id))
                                continue;
                        }
                        else if (!config.IsInScope(diagnostic.Id, relPath))
                        {
                            continue;
                        }

                        var line = span.StartLinePosition.Line + 1;
                        var col = span.StartLinePosition.Character + 1;
                        var message = diagnostic.GetMessage();

                        var dedupKey = $"{diagnostic.Id}|{relPath}|{line}|{col}|{message}";
                        if (!seenKeys.Add(dedupKey))
                        {
                            continue;
                        }

                        addedCount++;
                        findings.Add(new Finding(
                            Id: diagnostic.Id,
                            Title: diagnostic.Descriptor.Title.ToString(),
                            Category: diagnostic.Descriptor.Category,
                            Severity: diagnostic.Severity.ToString(),
                            ProjectName: project.Name,
                            RelativePath: relPath,
                            Line: line,
                            Column: col,
                            Message: message));
                    }

                    if (!isJson)
                    {
                        Console.WriteLine($"{addedCount} finding(s) ({analyzerWatch.Elapsed.TotalSeconds:F2}s)");
                    }
                }
            }
        }

        stopwatch.Stop();

        var unresolvedRoles = resolvedLibraryRoles
            .Where(kv => !kv.Value && !config.Libraries.GetRole(kv.Key).IsEmpty)
            .Select(kv => kv.Key)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        var unresolvedNames = unknownNames
            .Select(n => $"{n.RuleId}: {n.Name}")
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        if (options.ExplainScope)
        {
            if (isJson)
            {
                var payload = new
                {
                    config = options.ConfigPath,
                    target = options.ProjectRoot,
                    projects = scannedProjects,
                    rulesWithoutScope,
                    unresolvedLibraryRoles = unresolvedRoles,
                    unresolvedNames,
                    scopes = allSupportedRuleIds.ToDictionary(
                        id => id,
                        id => scopeFileSets[id].Count,
                        StringComparer.OrdinalIgnoreCase)
                };
                Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                Console.WriteLine();
                if (rulesWithoutScope.Count > 0)
                {
                    Console.WriteLine($"Rules switched off (no scope): {string.Join(", ", rulesWithoutScope)}");
                    Console.WriteLine();
                }
                Console.WriteLine("Scope Summary (source files in scope per rule):");
                foreach (var ruleId in allSupportedRuleIds)
                {
                    Console.WriteLine($"  {ruleId,-12} {scopeFileSets[ruleId].Count,5} file(s)");
                }
                if (unresolvedRoles.Count > 0)
                {
                    Console.WriteLine($"Unresolved library roles (no type found in any scanned project): {string.Join(", ", unresolvedRoles)}");
                }
                PrintUnresolvedNames(unresolvedNames);
            }
            return 0;
        }

        if (!isJson)
        {
            Console.WriteLine();
        }

        if (isJson)
        {
            PrintJsonReport(options, guidance, scannedProjects, findings, workspaceWarnings, rulesWithoutScope, unresolvedRoles, unresolvedNames, stopwatch.Elapsed);
        }
        else
        {
            PrintTextReport(options, guidance, scannedProjects, findings, workspaceWarnings, rulesWithoutScope, unresolvedRoles, unresolvedNames, stopwatch.Elapsed);
        }

        if (options.FailOnFindings && findings.Count > 0)
        {
            return 1;
        }

        return 0;
    }

    private static bool TryLoadRuleSets(AttaxConfig config, string configDir, out List<RuleSetInfo> result, out string? error)
    {
        error = null;
        result = [];
        var analyzers = CreateAnalyzers(typeof(DiagnosticIds).Assembly);

        var mmvcAnalyzers = analyzers
            .Where(a => a.GetType().Name.StartsWith("Mmvc", StringComparison.Ordinal))
            .ToList();
        var attaxAnalyzers = analyzers
            .Where(a => !a.GetType().Name.StartsWith("Mmvc", StringComparison.Ordinal))
            .ToList();

        if (mmvcAnalyzers.Count > 0)
        {
            result.Add(new RuleSetInfo("MMVC", "Attax.Analyzers", mmvcAnalyzers));
        }

        if (attaxAnalyzers.Count > 0)
        {
            result.Add(new RuleSetInfo("Attax", "Attax.Analyzers", attaxAnalyzers));
        }

        if (!config.CustomRules.IsEmpty)
        {
            result.Add(new RuleSetInfo("Custom", AttaxConfig.ConfigFileName, [new CustomRuleAnalyzer(config.CustomRules)]));
        }

        foreach (var relative in config.AnalyzerPaths)
        {
            var path = Path.GetFullPath(Path.Combine(configDir, relative));
            if (!File.Exists(path))
            {
                error = $"Analyzer DLL not found: {path} (from 'analyzers' in {AttaxConfig.ConfigFileName}).";
                return false;
            }
            try
            {
                var plugin = CreateAnalyzers(Assembly.LoadFrom(path));
                if (plugin.Count == 0)
                {
                    error = $"No public DiagnosticAnalyzer with a parameterless constructor in {path}.";
                    return false;
                }
                result.Add(new RuleSetInfo(Path.GetFileNameWithoutExtension(path), Path.GetFileName(path), plugin));
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or ReflectionTypeLoadException or TargetInvocationException)
            {
                error = $"Could not load analyzer DLL {path}: {ex.Message}";
                return false;
            }
        }

        // Two rule sets with the same ID would make scopes and exceptions ambiguous.
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ruleSet in result)
        {
            foreach (var id in ruleSet.Analyzers.SelectMany(a => a.SupportedDiagnostics).Select(d => d.Id).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!owners.TryAdd(id, ruleSet.Name) && owners[id] != ruleSet.Name)
                {
                    error = $"Rule ID '{id}' is defined twice: in {owners[id]} and in {ruleSet.Name}. Rename one of them.";
                    return false;
                }
            }
        }

        return true;
    }

    private static List<DiagnosticAnalyzer> CreateAnalyzers(Assembly assembly) =>
        assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToList();

    private static List<string> ResolveTargetProjects(string projectRoot, AttaxConfig config, bool allProjects)
    {
        // Unity keeps its .csproj files in the project root. A pattern with a slash ("src/**/*.csproj") looks into subfolders too.
        var deep = config.Projects.Include.Any(g => g.Pattern.Contains('/'));
        return EnumerateProjects(projectRoot, deep)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                var relative = GlobMatcher.NormalizePath(Path.GetRelativePath(projectRoot, path));
                if (config.Projects.Exclude.Any(g => g.IsMatch(name) || g.IsMatch(relative)))
                {
                    return false;
                }
                return allProjects || config.Projects.Include.Any(g => g.IsMatch(relative));
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> EnumerateProjects(string directory, bool deep)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.csproj"))
        {
            yield return file;
        }
        if (!deep)
        {
            yield break;
        }
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || name is "bin" or "obj" or "node_modules" or "Library" or "Temp")
            {
                continue;
            }
            foreach (var file in EnumerateProjects(child, deep))
            {
                yield return file;
            }
        }
    }

    private static bool IsTargetRule(string id, List<string> filters)
    {
        if (filters.Count == 0)
        {
            return true;
        }

        return filters.Any(f => id.StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    private static void PrintUnresolvedNames(List<string> unresolvedNames)
    {
        if (unresolvedNames.Count > 0)
        {
            Console.WriteLine($"WARNING: names in customRules that no scanned project knows (a typo?): {string.Join(", ", unresolvedNames)}");
        }
    }

    private static void PrintTextReport(
        CliOptions options,
        RuleRecommendations recommendations,
        List<string> scannedProjects,
        List<Finding> findings,
        List<string> workspaceWarnings,
        List<string> rulesWithoutScope,
        List<string> unresolvedRoles,
        List<string> unresolvedNames,
        TimeSpan elapsed)
    {
        Console.WriteLine("================================================================================");
        Console.WriteLine("Attax.Analyzers Report");
        Console.WriteLine("================================================================================");
        Console.WriteLine($"Config   : {options.ConfigPath}");
        Console.WriteLine($"Target   : {options.ProjectRoot}");
        Console.WriteLine($"Projects : {string.Join(", ", scannedProjects)}");
        Console.WriteLine($"Duration : {elapsed.TotalSeconds:F2}s");
        Console.WriteLine($"Findings : {findings.Count}");

        if (rulesWithoutScope.Count > 0)
        {
            Console.WriteLine($"Rules switched off (no scope): {rulesWithoutScope.Count}, listed by --explain-scope");
        }

        if (unresolvedRoles.Count > 0)
        {
            Console.WriteLine($"Unresolved library roles: {string.Join(", ", unresolvedRoles)}");
        }
        PrintUnresolvedNames(unresolvedNames);

        if (workspaceWarnings.Count > 0)
        {
            Console.WriteLine($"MSBuild Warnings: {workspaceWarnings.Count} (first: {workspaceWarnings[0]})");
        }

        if (findings.Count == 0)
        {
            Console.WriteLine();
            Console.WriteLine("PASS: 0 analyzer findings.");
            return;
        }

        var testingCount = findings.Count(f => f.Category.StartsWith("Attax.Testing", StringComparison.OrdinalIgnoreCase));
        var reliabilityCount = findings.Count(f => !f.Category.StartsWith("Attax.Testing", StringComparison.OrdinalIgnoreCase) && f.Category.EndsWith("Reliability", StringComparison.OrdinalIgnoreCase));
        var archCount = findings.Count - reliabilityCount - testingCount;
        var affectedFiles = findings.Select(f => f.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        Console.WriteLine($"Breakdown: {reliabilityCount} Reliability, {archCount} Architecture/Maintainability, {testingCount} Testing across {affectedFiles} file(s)");
        Console.WriteLine();

        var groups = findings
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var first = group.First();
            var guidance = recommendations.Get(group.Key);

            Console.WriteLine($"[{group.Key}] {first.Title} ({first.Category}) — {group.Count()} finding(s)");
            Console.WriteLine($"  How to fix : {guidance.WhatToDo}");
            Console.WriteLine($"  Suppression: {guidance.Suppression}");

            foreach (var item in group.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Line).ThenBy(f => f.Column))
            {
                Console.WriteLine($"    - {item.RelativePath}({item.Line},{item.Column}): {item.Message}");
            }

            Console.WriteLine();
        }

        Console.WriteLine("================================================================================");
        Console.WriteLine($"Summary: {findings.Count} finding(s) in {affectedFiles} file(s). Fix per recommendations above or suppress only when intentional.");
    }

    private static void PrintJsonReport(
        CliOptions options,
        RuleRecommendations recommendations,
        List<string> scannedProjects,
        List<Finding> findings,
        List<string> workspaceWarnings,
        List<string> rulesWithoutScope,
        List<string> unresolvedRoles,
        List<string> unresolvedNames,
        TimeSpan elapsed)
    {
        var payload = new
        {
            config = options.ConfigPath,
            target = options.ProjectRoot,
            projects = scannedProjects,
            rulesWithoutScope,
            unresolvedLibraryRoles = unresolvedRoles,
            unresolvedNames,
            durationSeconds = Math.Round(elapsed.TotalSeconds, 2),
            totalFindings = findings.Count,
            workspaceWarnings,
            rules = findings
                .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var first = g.First();
                    var guidance = recommendations.Get(g.Key);
                    return new
                    {
                        id = g.Key,
                        title = first.Title,
                        category = first.Category,
                        count = g.Count(),
                        howToFix = guidance.WhatToDo,
                        suppression = guidance.Suppression,
                        locations = g.Select(x => new
                        {
                            file = x.RelativePath,
                            line = x.Line,
                            column = x.Column,
                            project = x.ProjectName,
                            message = x.Message,
                        }),
                    };
                }),
        };

        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static CliOptions? ParseArgs(string[] args)
    {
        string? configPath = null;
        string? projectRoot = null;
        var allProjects = false;
        var failOnFindings = false;
        var explainScope = false;
        var format = "text";
        var ruleFilters = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--project" when i + 1 < args.Length:
                    projectRoot = args[++i];
                    break;
                case "--all-projects":
                    allProjects = true;
                    break;
                case "--fail-on-findings":
                    failOnFindings = true;
                    break;
                case "--explain-scope":
                    explainScope = true;
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i];
                    break;
                case "--rule" when i + 1 < args.Length:
                    ruleFilters.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                default:
                    if (!arg.StartsWith("-", StringComparison.Ordinal) && projectRoot is null)
                    {
                        projectRoot = arg;
                    }
                    else
                    {
                        Console.Error.WriteLine($"Unknown or incomplete argument: {arg}");
                        PrintHelp();
                        return null;
                    }
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(configPath))
        {
            Console.Error.WriteLine("ERROR: Missing required argument '--config <path>'.");
            PrintHelp();
            return null;
        }

        var fullConfigPath = Path.GetFullPath(configPath);
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            projectRoot = Path.GetDirectoryName(fullConfigPath) ?? Directory.GetCurrentDirectory();
        }

        return new CliOptions(
            fullConfigPath,
            Path.GetFullPath(projectRoot),
            allProjects,
            failOnFindings,
            explainScope,
            format,
            ruleFilters);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Attax.AnalyzerCli — checks C# projects against the rules in attax-analyzer.json

            Usage:
              dotnet run --project src/Attax.AnalyzerCli -- --config <path/to/attax-analyzer.json> [options]

            Options:
              --config <path>       Required path to attax-analyzer.json configuration file (exit 2 if missing/invalid)
              --project <path>      Folder with the .csproj files (default: folder containing --config)
              --all-projects        Scan all non-excluded .csproj files (ignore projects.include, still apply projects.exclude)
              --explain-scope       Print the number of source files in scope per rule and exit 0
              --rule <id[,id...]>   Filter to specific rule IDs or prefixes (e.g. --rule TEAM,UNITY001)
              --format <text|json>  Output format (default: text)
              --fail-on-findings    Exit with code 1 if anything is reported (default: exit 0)
              -h, --help            Show this help
            """);
    }

    private sealed class FileAdditionalText : AdditionalText
    {
        private readonly SourceText _text;

        public FileAdditionalText(string path, string content)
        {
            Path = path;
            _text = SourceText.From(content);
        }

        public override string Path { get; }

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    private sealed record CliOptions(
        string ConfigPath,
        string ProjectRoot,
        bool AllProjects,
        bool FailOnFindings,
        bool ExplainScope,
        string Format,
        List<string> RuleFilters);

    private sealed record RuleSetInfo(
        string Name,
        string AssemblyLabel,
        List<DiagnosticAnalyzer> Analyzers);

    private sealed record Finding(
        string Id,
        string Title,
        string Category,
        string Severity,
        string ProjectName,
        string RelativePath,
        int Line,
        int Column,
        string Message);
}
