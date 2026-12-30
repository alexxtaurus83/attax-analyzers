using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Attax.Analyzers;

/// <summary>
/// A name pattern of a custom rule. <c>*</c> stands for any text. A pattern without a dot is compared with the short name,
/// a pattern with a dot is compared with the full name (<c>Namespace.Type</c> or <c>Namespace.Type.Member</c>). Case matters.
/// </summary>
public sealed class NamePattern
{
    private readonly Regex _regex;
    private readonly bool _fullName;

    public string Pattern { get; }

    public NamePattern(string pattern)
    {
        Pattern = pattern.Trim();
        _fullName = Pattern.IndexOf('.') >= 0;
        _regex = new Regex(
            "^" + Regex.Escape(Pattern).Replace("\\*", ".*") + "$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public bool IsMatch(string fullName, string shortName) => _regex.IsMatch(_fullName ? fullName : shortName);

    /// <summary>
    /// The part of the pattern that must exist in the code for the rule to work, or null when it cannot be checked.
    /// <c>UnityEngine.Debug.Log*</c> gives <c>UnityEngine.Debug</c>.
    /// </summary>
    public string? CheckableName
    {
        get
        {
            if (!_fullName)
                return null;
            var star = Pattern.IndexOf('*');
            if (star < 0)
                return Pattern;
            var dot = Pattern.LastIndexOf('.', star);
            return dot > 0 ? Pattern.Substring(0, dot) : null;
        }
    }
}

/// <summary>Describes types, and for bans also members, by name, base type, attribute or kind. Every given key must match.</summary>
public sealed class CustomRuleFilter
{
    public static readonly ImmutableArray<string> KnownKinds = ImmutableArray.Create("class", "struct", "interface", "enum", "record");

    public ImmutableArray<NamePattern> Types { get; }
    public ImmutableArray<NamePattern> Inherit { get; }
    public ImmutableArray<NamePattern> Attributes { get; }
    public ImmutableArray<NamePattern> Methods { get; }
    public ImmutableArray<string> Kinds { get; }

    public CustomRuleFilter(
        ImmutableArray<NamePattern> types,
        ImmutableArray<NamePattern> inherit,
        ImmutableArray<NamePattern> attributes,
        ImmutableArray<NamePattern> methods,
        ImmutableArray<string> kinds)
    {
        Types = types;
        Inherit = inherit;
        Attributes = attributes;
        Methods = methods;
        Kinds = kinds;
    }

    /// <summary>True when the type itself or a type it is nested in fits, and the member name fits as well.</summary>
    public bool IsMatch(INamedTypeSymbol? type, string? memberName)
    {
        if (!Methods.IsEmpty && (memberName == null || !Methods.Any(m => m.IsMatch(memberName, memberName))))
            return false;

        for (var current = type; current != null; current = current.ContainingType)
        {
            if (IsTypeMatch(current))
                return true;
        }
        return false;
    }

    public bool IsTypeMatch(INamedTypeSymbol type) =>
        (Types.IsEmpty || Types.Any(p => CustomRuleNames.IsMatch(p, type))) &&
        (Inherit.IsEmpty || Inherit.Any(p => CustomRuleNames.Inherits(type, p))) &&
        (Attributes.IsEmpty || Attributes.Any(p => CustomRuleNames.HasAttribute(type, p))) &&
        (Kinds.IsEmpty || Kinds.Any(k => IsKind(type, k)));

    private static bool IsKind(INamedTypeSymbol type, string kind) => kind switch
    {
        "class" => type.TypeKind == TypeKind.Class,
        "struct" => type.TypeKind == TypeKind.Struct,
        "interface" => type.TypeKind == TypeKind.Interface,
        "enum" => type.TypeKind == TypeKind.Enum,
        "record" => type.IsRecord,
        _ => false
    };
}

/// <summary>What must not be used.</summary>
public sealed class CustomRuleBan
{
    public ImmutableArray<NamePattern> Members { get; }
    public ImmutableArray<NamePattern> Types { get; }

    public CustomRuleBan(ImmutableArray<NamePattern> members, ImmutableArray<NamePattern> types)
    {
        Members = members;
        Types = types;
    }
}

/// <summary>What a declared type must have.</summary>
public sealed class CustomRuleRequirement
{
    public ImmutableArray<NamePattern> Name { get; }
    public ImmutableArray<NamePattern> Inherit { get; }
    public ImmutableArray<NamePattern> Attributes { get; }

    public CustomRuleRequirement(
        ImmutableArray<NamePattern> name,
        ImmutableArray<NamePattern> inherit,
        ImmutableArray<NamePattern> attributes)
    {
        Name = name;
        Inherit = inherit;
        Attributes = attributes;
    }
}

/// <summary>One entry of <c>customRules</c>: a rule written in JSON, without C# code.</summary>
public sealed class CustomRule
{
    public const string Category = "Custom";

    private static readonly Regex IdFormat = new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly string[] RuleKeys = { "id", "title", "message", "fix", "severity", "ban", "require", "in", "except" };
    private static readonly string[] FilterKeys = { "types", "inherit", "attributes", "methods", "kinds" };
    private static readonly string[] BanKeys = { "members", "types" };
    private static readonly string[] RequireKeys = { "name", "inherit", "attributes" };

    public string Id { get; }
    public string Title { get; }
    public string Message { get; }
    public string? Fix { get; }
    public CustomRuleBan? Ban { get; }
    public CustomRuleRequirement? Require { get; }
    public CustomRuleFilter? In { get; }
    public CustomRuleFilter? Except { get; }
    public DiagnosticDescriptor Descriptor { get; }

    private CustomRule(
        string id,
        string title,
        string message,
        string? fix,
        DiagnosticSeverity severity,
        CustomRuleBan? ban,
        CustomRuleRequirement? require,
        CustomRuleFilter? @in,
        CustomRuleFilter? except)
    {
        Id = id;
        Title = title;
        Message = message;
        Fix = fix;
        Ban = ban;
        Require = require;
        In = @in;
        Except = except;
#pragma warning disable RS2008 // Rules from a config file have no release tracking
        Descriptor = new DiagnosticDescriptor(id, title, "{0}", Category, severity, isEnabledByDefault: true, description: fix);
#pragma warning restore RS2008
    }

    /// <summary>True when code in this type and member is checked by the rule.</summary>
    public bool Applies(INamedTypeSymbol? type, string? memberName) =>
        (In == null || In.IsMatch(type, memberName)) &&
        (Except == null || !Except.IsMatch(type, memberName));

    /// <summary>Names that must exist in the scanned code. A name that does not is nearly always a typo.</summary>
    public IEnumerable<string> CheckableNames()
    {
        IEnumerable<NamePattern> patterns = Enumerable.Empty<NamePattern>();
        if (Ban != null)
            patterns = patterns.Concat(Ban.Members).Concat(Ban.Types);
        if (Require != null)
            patterns = patterns.Concat(Require.Inherit).Concat(Require.Attributes);
        foreach (var filter in new[] { In, Except })
        {
            if (filter != null)
                patterns = patterns.Concat(filter.Types).Concat(filter.Inherit).Concat(filter.Attributes);
        }
        return patterns.Select(p => p.CheckableName).Where(n => n != null).Select(n => n!).Distinct(StringComparer.Ordinal);
    }

    internal static bool TryParseAll(JsonElement elem, out ImmutableArray<CustomRule> rules, out string? error)
    {
        rules = ImmutableArray<CustomRule>.Empty;
        if (elem.ValueKind != JsonValueKind.Array)
        {
            error = $"Key 'customRules' in {AttaxConfig.ConfigFileName} must be an array.";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<CustomRule>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idx = 0;
        foreach (var item in elem.EnumerateArray())
        {
            var path = $"customRules[{idx++}]";
            if (!TryParse(item, path, out var rule, out error))
                return false;
            if (!ids.Add(rule!.Id))
            {
                error = $"Duplicate rule ID '{rule.Id}' in '{path}'.";
                return false;
            }
            builder.Add(rule);
        }

        rules = builder.ToImmutable();
        error = null;
        return true;
    }

    private static bool TryParse(JsonElement elem, string path, out CustomRule? rule, out string? error)
    {
        rule = null;
        if (!CheckKeys(elem, path, RuleKeys, out error))
            return false;

        if (!TryGetString(elem, path, "id", required: true, out var id, out error) ||
            !TryGetString(elem, path, "title", required: true, out var title, out error) ||
            !TryGetString(elem, path, "message", required: false, out var message, out error) ||
            !TryGetString(elem, path, "fix", required: false, out var fix, out error) ||
            !TryGetString(elem, path, "severity", required: false, out var severityName, out error))
        {
            return false;
        }

        if (!IdFormat.IsMatch(id!))
        {
            error = $"Invalid rule ID '{id}' in '{path}.id': use letters, digits and '_', starting with a letter.";
            return false;
        }

        DiagnosticSeverity severity;
        switch (severityName)
        {
            case null: case "warning": severity = DiagnosticSeverity.Warning; break;
            case "error": severity = DiagnosticSeverity.Error; break;
            case "info": severity = DiagnosticSeverity.Info; break;
            default:
                error = $"Invalid '{path}.severity' value '{severityName}': use error, warning or info.";
                return false;
        }

        var hasBan = elem.TryGetProperty("ban", out var banElem);
        var hasRequire = elem.TryGetProperty("require", out var requireElem);
        if (hasBan == hasRequire)
        {
            error = $"Rule '{id}' in '{path}' needs either 'ban' or 'require', and not both.";
            return false;
        }

        CustomRuleBan? ban = null;
        CustomRuleRequirement? require = null;
        if (hasBan)
        {
            if (!CheckKeys(banElem, $"{path}.ban", BanKeys, out error) ||
                !TryGetPatterns(banElem, $"{path}.ban", "members", out var members, out error) ||
                !TryGetPatterns(banElem, $"{path}.ban", "types", out var types, out error))
            {
                return false;
            }
            if (members.IsEmpty && types.IsEmpty)
            {
                error = $"Key '{path}.ban' needs 'members' or 'types'.";
                return false;
            }
            ban = new CustomRuleBan(members, types);
        }
        else
        {
            if (!CheckKeys(requireElem, $"{path}.require", RequireKeys, out error) ||
                !TryGetPatterns(requireElem, $"{path}.require", "name", out var name, out error) ||
                !TryGetPatterns(requireElem, $"{path}.require", "inherit", out var inherit, out error) ||
                !TryGetPatterns(requireElem, $"{path}.require", "attributes", out var attributes, out error))
            {
                return false;
            }
            if (name.IsEmpty && inherit.IsEmpty && attributes.IsEmpty)
            {
                error = $"Key '{path}.require' needs 'name', 'inherit' or 'attributes'.";
                return false;
            }
            require = new CustomRuleRequirement(name, inherit, attributes);
        }

        if (!TryGetFilter(elem, path, "in", out var inFilter, out error) ||
            !TryGetFilter(elem, path, "except", out var exceptFilter, out error))
        {
            return false;
        }
        if (require != null && ((inFilter != null && !inFilter.Methods.IsEmpty) || (exceptFilter != null && !exceptFilter.Methods.IsEmpty)))
        {
            error = $"Rule '{id}' in '{path}': 'methods' works only with 'ban', because 'require' checks types.";
            return false;
        }

        rule = new CustomRule(id!, title!, message ?? title!, fix, severity, ban, require, inFilter, exceptFilter);
        return true;
    }

    private static bool TryGetFilter(JsonElement parent, string path, string key, out CustomRuleFilter? filter, out string? error)
    {
        filter = null;
        error = null;
        if (!parent.TryGetProperty(key, out var elem))
            return true;

        path = $"{path}.{key}";
        if (!CheckKeys(elem, path, FilterKeys, out error) ||
            !TryGetPatterns(elem, path, "types", out var types, out error) ||
            !TryGetPatterns(elem, path, "inherit", out var inherit, out error) ||
            !TryGetPatterns(elem, path, "attributes", out var attributes, out error) ||
            !TryGetPatterns(elem, path, "methods", out var methods, out error))
        {
            return false;
        }

        var kinds = ImmutableArray<string>.Empty;
        if (elem.TryGetProperty("kinds", out var kindsElem))
        {
            if (!AttaxConfig.TryParseStringArray(kindsElem, $"{path}.kinds", out kinds, out error))
                return false;
            var unknown = kinds.FirstOrDefault(k => !CustomRuleFilter.KnownKinds.Contains(k));
            if (unknown != null)
            {
                error = $"Unknown kind '{unknown}' in '{path}.kinds'. Allowed: {string.Join(", ", CustomRuleFilter.KnownKinds)}.";
                return false;
            }
        }

        if (types.IsEmpty && inherit.IsEmpty && attributes.IsEmpty && methods.IsEmpty && kinds.IsEmpty)
        {
            error = $"Key '{path}' is empty. Remove it or give at least one of: {string.Join(", ", FilterKeys)}.";
            return false;
        }

        filter = new CustomRuleFilter(types, inherit, attributes, methods, kinds);
        return true;
    }

    private static bool TryGetPatterns(JsonElement parent, string path, string key, out ImmutableArray<NamePattern> patterns, out string? error)
    {
        patterns = ImmutableArray<NamePattern>.Empty;
        error = null;
        if (!parent.TryGetProperty(key, out var elem))
            return true;
        if (!AttaxConfig.TryParseStringArray(elem, $"{path}.{key}", out var values, out error))
            return false;
        patterns = values.Select(v => new NamePattern(v)).ToImmutableArray();
        return true;
    }

    private static bool TryGetString(JsonElement parent, string path, string key, bool required, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (!parent.TryGetProperty(key, out var elem))
        {
            if (required)
                error = $"Missing required key '{path}.{key}' in {AttaxConfig.ConfigFileName}.";
            return !required;
        }
        if (elem.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(elem.GetString()))
        {
            error = $"Key '{path}.{key}' in {AttaxConfig.ConfigFileName} must be a non-empty string.";
            return false;
        }
        value = elem.GetString();
        return true;
    }

    private static bool CheckKeys(JsonElement elem, string path, string[] allowed, out string? error)
    {
        error = null;
        if (elem.ValueKind != JsonValueKind.Object)
        {
            error = $"Key '{path}' in {AttaxConfig.ConfigFileName} must be an object.";
            return false;
        }
        foreach (var prop in elem.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name, StringComparer.Ordinal))
            {
                error = $"Unknown key '{path}.{prop.Name}' in {AttaxConfig.ConfigFileName}. Allowed: {string.Join(", ", allowed)}.";
                return false;
            }
        }
        return true;
    }
}

/// <summary>Name lookups shared by the custom rules.</summary>
public static class CustomRuleNames
{
    /// <summary>The name used for constructors in patterns: <c>UnityEngine.GameObject.new</c>.</summary>
    public const string Constructor = "new";

    private static readonly SymbolDisplayFormat FullNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None);

    public static string FullName(INamedTypeSymbol type) => type.OriginalDefinition.ToDisplayString(FullNameFormat);

    public static string MemberName(ISymbol member) =>
        member is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } ? Constructor
        : member is IMethodSymbol { AssociatedSymbol: { } owner } ? owner.Name
        : member.Name;

    public static bool IsMatch(NamePattern pattern, INamedTypeSymbol type) => pattern.IsMatch(FullName(type), type.Name);

    public static bool Inherits(INamedTypeSymbol type, NamePattern pattern)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
        {
            if (IsMatch(pattern, current))
                return true;
        }
        return type.AllInterfaces.Any(i => IsMatch(pattern, i));
    }

    public static bool HasAttribute(INamedTypeSymbol type, NamePattern pattern)
    {
        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is not { } cls)
                continue;
            if (IsMatch(pattern, cls))
                return true;
            const string suffix = "Attribute";
            var full = FullName(cls);
            if (cls.Name.EndsWith(suffix, StringComparison.Ordinal) &&
                pattern.IsMatch(full.Substring(0, full.Length - suffix.Length), cls.Name.Substring(0, cls.Name.Length - suffix.Length)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>True when a namespace, type or member with this full name is visible in the compilation.</summary>
    public static bool Exists(Compilation compilation, string fullName)
    {
        IEnumerable<INamespaceOrTypeSymbol> level = new INamespaceOrTypeSymbol[] { compilation.GlobalNamespace };
        var parts = fullName.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var last = i == parts.Length - 1;
            var next = new List<INamespaceOrTypeSymbol>();
            foreach (var parent in level)
            {
                if (last && part == Constructor && parent is INamedTypeSymbol)
                    return true;
                var members = parent.GetMembers(part).Concat(parent.GetMembers(part + "Attribute"));
                foreach (var member in members)
                {
                    if (last)
                        return true;
                    if (member is INamespaceOrTypeSymbol container)
                        next.Add(container);
                }
            }
            if (next.Count == 0)
                return false;
            level = next;
        }
        return false;
    }
}
