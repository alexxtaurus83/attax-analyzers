using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

/// <summary>
/// Runs the rules written in <c>customRules</c> of the config file. It has no parameterless constructor on purpose: the rule IDs
/// are known only after the config is read, so the scanner creates it with the parsed rules.
/// </summary>
#pragma warning disable RS1001 // The scanner creates this analyzer itself; a compiler host must not discover it
public sealed class CustomRuleAnalyzer : DiagnosticAnalyzer
#pragma warning restore RS1001
{
    private readonly ImmutableArray<CustomRule> _memberBans;
    private readonly ImmutableArray<CustomRule> _typeBans;
    private readonly ImmutableArray<CustomRule> _requirements;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }

    public CustomRuleAnalyzer(ImmutableArray<CustomRule> rules)
    {
        SupportedDiagnostics = rules.Select(r => r.Descriptor).ToImmutableArray();
        _memberBans = rules.Where(r => r.Ban != null && !r.Ban.Members.IsEmpty).ToImmutableArray();
        _typeBans = rules.Where(r => r.Ban != null && !r.Ban.Types.IsEmpty).ToImmutableArray();
        _requirements = rules.Where(r => r.Require != null).ToImmutableArray();
    }

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        if (!_memberBans.IsEmpty)
        {
            context.RegisterOperationAction(
                AnalyzeMember,
                OperationKind.Invocation,
                OperationKind.ObjectCreation,
                OperationKind.PropertyReference,
                OperationKind.FieldReference,
                OperationKind.EventReference,
                OperationKind.MethodReference);
        }
        if (!_typeBans.IsEmpty)
            context.RegisterSyntaxNodeAction(AnalyzeTypeName, SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        if (!_requirements.IsEmpty)
            context.RegisterSymbolAction(AnalyzeDeclaration, SymbolKind.NamedType);
    }

    private void AnalyzeMember(OperationAnalysisContext ctx)
    {
        ISymbol? member = ctx.Operation switch
        {
            IInvocationOperation inv => inv.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            IMemberReferenceOperation reference => reference.Member,
            _ => null
        };
        if (member?.ContainingType == null || member is IMethodSymbol { MethodKind: MethodKind.LocalFunction })
            return;
        if (IsInsideNameof(ctx.Operation))
            return;

        var (type, memberName) = Context(ctx.ContainingSymbol);
        var node = NameNode(ctx.Operation.Syntax);
        foreach (var rule in _memberBans)
        {
            if (!rule.Ban!.Members.Any(p => MatchesMember(p, member)) || !rule.Applies(type, memberName))
                continue;
            if (SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, rule.Id) || SuppressionHelper.HasAllowComment(node, rule.Id))
                continue;
            ctx.ReportDiagnostic(Diagnostic.Create(
                rule.Descriptor,
                node.GetLocation(),
                Format(rule, member.ContainingType.Name + "." + CustomRuleNames.MemberName(member), type, memberName, string.Empty)));
        }
    }

    private void AnalyzeTypeName(SyntaxNodeAnalysisContext ctx)
    {
        var node = ctx.Node;
        if (node is IdentifierNameSyntax { IsVar: true } || node.IsPartOfStructuredTrivia())
            return;
        if (node.Ancestors().Any(a => a is UsingDirectiveSyntax || IsNameof(a, ctx.SemanticModel)))
            return;

        var symbol = ctx.SemanticModel.GetSymbolInfo(node, ctx.CancellationToken).Symbol;
        // The name in [Something] resolves to the constructor of the attribute.
        var used = symbol as INamedTypeSymbol ??
                   (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor ? ctor.ContainingType : null);
        if (used == null)
            return;

        var (type, memberName) = Context(ctx.ContainingSymbol);
        foreach (var rule in _typeBans)
        {
            if (!rule.Ban!.Types.Any(p => CustomRuleNames.IsMatch(p, used)) || !rule.Applies(type, memberName))
                continue;
            if (SuppressionHelper.HasAllowComment(node, rule.Id))
                continue;
            ctx.ReportDiagnostic(Diagnostic.Create(
                rule.Descriptor,
                node.GetLocation(),
                Format(rule, used.Name, type, memberName, string.Empty)));
        }
    }

    private void AnalyzeDeclaration(SymbolAnalysisContext ctx)
    {
        var type = (INamedTypeSymbol)ctx.Symbol;
        if (type.IsImplicitlyDeclared || type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum))
            return;

        foreach (var rule in _requirements)
        {
            if ((rule.In != null && !rule.In.IsTypeMatch(type)) || (rule.Except != null && rule.Except.IsTypeMatch(type)))
                continue;

            var missing = Missing(rule.Require!, type);
            if (missing.Count == 0)
                continue;
            if (type.DeclaringSyntaxReferences.Any(r => SuppressionHelper.HasAllowComment(r.GetSyntax(ctx.CancellationToken), rule.Id)))
                continue;
            ctx.ReportDiagnostic(Diagnostic.Create(
                rule.Descriptor,
                type.Locations.FirstOrDefault() ?? Location.None,
                Format(rule, type.Name, type, null, string.Join("; ", missing))));
        }
    }

    private static List<string> Missing(CustomRuleRequirement require, INamedTypeSymbol type)
    {
        var missing = new List<string>();
        if (!require.Name.IsEmpty && !require.Name.Any(p => CustomRuleNames.IsMatch(p, type)))
            missing.Add("a name like " + string.Join(" or ", require.Name.Select(p => p.Pattern)));
        missing.AddRange(require.Inherit.Where(p => !CustomRuleNames.Inherits(type, p)).Select(p => "base type " + p.Pattern));
        missing.AddRange(require.Attributes.Where(p => !CustomRuleNames.HasAttribute(type, p)).Select(p => $"attribute [{p.Pattern}]"));
        return missing;
    }

    private static bool MatchesMember(NamePattern pattern, ISymbol member)
    {
        var name = CustomRuleNames.MemberName(member);
        for (var current = member; current != null; current = Overridden(current))
        {
            if (pattern.IsMatch(CustomRuleNames.FullName(current.ContainingType) + "." + name, name))
                return true;
        }
        return false;
    }

    private static ISymbol? Overridden(ISymbol member) => member switch
    {
        IMethodSymbol m => m.OverriddenMethod,
        IPropertySymbol p => p.OverriddenProperty,
        IEventSymbol e => e.OverriddenEvent,
        _ => null
    };

    /// <summary>The type and the member the code stands in. Lambdas and local functions count as part of their method.</summary>
    private static (INamedTypeSymbol? Type, string? Member) Context(ISymbol? symbol)
    {
        while (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
            symbol = symbol.ContainingSymbol;
        return symbol switch
        {
            INamedTypeSymbol type => (type, null),
            null => (null, null),
            _ => (symbol.ContainingType, CustomRuleNames.MemberName(symbol))
        };
    }

    /// <summary>In a chain of calls the report points at the banned name, not at the start of the chain.</summary>
    private static SyntaxNode NameNode(SyntaxNode node)
    {
        if (node is InvocationExpressionSyntax inv)
            node = inv.Expression;
        return node switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            _ => node
        };
    }

    private static bool IsInsideNameof(IOperation operation)
    {
        for (var current = operation.Parent; current != null; current = current.Parent)
        {
            if (current is INameOfOperation)
                return true;
        }
        return false;
    }

    private static bool IsNameof(SyntaxNode node, SemanticModel model) =>
        node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } inv &&
        model.GetOperation(inv) is INameOfOperation;

    private static string Format(CustomRule rule, string symbol, INamedTypeSymbol? type, string? member, string missing)
    {
        var text = rule.Message
            .Replace("{symbol}", symbol)
            .Replace("{type}", type?.Name ?? string.Empty)
            .Replace("{member}", member ?? string.Empty)
            .Replace("{missing}", missing);
        return missing.Length > 0 && rule.Message.IndexOf("{missing}", StringComparison.Ordinal) < 0
            ? $"{text} ('{symbol}' needs {missing})"
            : text;
    }
}
