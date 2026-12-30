using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

/// <summary>
/// MMVC 3.0 rules: event-bus roles (MMVC016), null guards on required references (MMVC017),
/// compare-then-assign instead of Set (MMVC018) and counter triggers instead of ObservableEvent (MMVC019).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MmvcEventAndNullGuardAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] TeardownMethods = { "OnDisable", "OnDestroy", "OnApplicationQuit" };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Mmvc016,
        DiagnosticIds.Mmvc017,
        DiagnosticIds.Mmvc018,
        DiagnosticIds.Mmvc019);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null || !symbols.HasMmvcFramework)
                return;

            compCtx.RegisterSymbolAction(symCtx => AnalyzeEventHandlerMethod(symCtx, symbols), SymbolKind.Method);

            // MMVC019: [NonSaved] counter fields, marked [NotifyOnSameValue] or incremented anywhere in the compilation.
            var counterFields = new ConcurrentDictionary<IFieldSymbol, string>(SymbolEqualityComparer.Default);
            compCtx.RegisterSymbolAction(symCtx =>
            {
                if (symCtx.Symbol is IFieldSymbol field && IsCounterCandidate(field, symbols) &&
                    SuppressionHelper.HasAttribute(field, symbols.NotifyOnSameValueAttribute, "NotifyOnSameValue"))
                {
                    counterFields.TryAdd(field, "[NotifyOnSameValue]");
                }
            }, SymbolKind.Field);
            compCtx.RegisterOperationAction(opCtx =>
            {
                var field = GetIncrementedCounterField(opCtx.Operation, symbols);
                if (field != null) counterFields.TryAdd(field, "incremented");
            }, OperationKind.Increment, OperationKind.CompoundAssignment);
            compCtx.RegisterCompilationEndAction(endCtx =>
            {
                foreach (var pair in counterFields)
                    ReportCounterTrigger(endCtx, pair.Key, pair.Value);
            });
            compCtx.RegisterOperationAction(opCtx => AnalyzeBusInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterSyntaxNodeAction(synCtx => AnalyzeCompareThenAssign(synCtx, symbols), SyntaxKind.IfStatement);
            compCtx.RegisterSymbolStartAction(startCtx => RegisterNullGuardAnalysis(startCtx, symbols), SymbolKind.NamedType);
        });
    }

    #region MMVC016 event bus roles

    private static void AnalyzeEventHandlerMethod(SymbolAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Symbol is not IMethodSymbol method || method.MethodKind != MethodKind.Ordinary)
            return;
        if (!SuppressionHelper.HasAttribute(method, symbols.EventHandlerAttribute, "EventHandler"))
            return;

        var location = method.Locations.FirstOrDefault();
        if (location == null)
            return;

        if (symbols.IsModel(method.ContainingType))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc016, location,
                $"Model '{method.ContainingType.Name}' must not declare [EventHandler] '{method.Name}': models neither publish nor subscribe; move it to the unit's Logic or Presenter"));
            return;
        }

        string? problem = null;
        if (method.IsStatic) problem = "it must be an instance method";
        else if (!method.ReturnsVoid) problem = "it must return void";
        else if (method.IsGenericMethod) problem = "it must not be generic";
        else if (method.Parameters.Length != 1) problem = $"it has {method.Parameters.Length} parameters; exactly one is required";
        else
        {
            var parameter = method.Parameters[0];
            if (parameter.RefKind != RefKind.None && parameter.RefKind != RefKind.In)
                problem = "the parameter must not be ref or out";
            else if (parameter.Type.TypeKind != TypeKind.Struct || !AttaxSymbols.ImplementsInterface(parameter.Type, symbols.IMmvcEvent))
                problem = $"parameter type '{parameter.Type.Name}' is not a struct implementing IMmvcEvent";
        }

        if (problem != null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc016, location,
                $"[EventHandler] '{method.ContainingType.Name}.{method.Name}' is never bound: {problem}. Expected 'void {method.Name}(TEvent e)' where TEvent is a struct implementing IMmvcEvent"));
        }
    }

    private static void AnalyzeBusInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv || symbols.Services == null)
            return;
        var target = inv.TargetMethod;
        if (!SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.Services))
            return;
        if (target.Name != "Publish" && target.Name != "Subscribe")
            return;

        var owner = ctx.ContainingSymbol as INamedTypeSymbol ?? ctx.ContainingSymbol.ContainingType;
        if (owner == null)
            return;

        string? message = null;
        if (target.Name == "Publish" && symbols.IsPresenter(owner))
            message = $"Presenter '{owner.Name}' must not call Services.Publish: presenters only subscribe; publish from the unit's Logic";
        else if (symbols.IsModel(owner))
            message = $"Model '{owner.Name}' must not call Services.{target.Name}: models neither publish nor subscribe";

        if (message != null && !SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Mmvc016Id))
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc016, inv.Syntax.GetLocation(), message));
    }

    #endregion

    #region MMVC017 null guards on required references

    private static void RegisterNullGuardAnalysis(SymbolStartAnalysisContext startCtx, AttaxSymbols symbols)
    {
        // Fields assigned from a required source somewhere in this type; null checks on them are reported at symbol end.
        var requiredFields = new ConcurrentDictionary<IFieldSymbol, string>(SymbolEqualityComparer.Default);
        var deferred = new ConcurrentBag<(IFieldSymbol Field, Location Location)>();

        startCtx.RegisterOperationAction(opCtx =>
        {
            var assign = (ISimpleAssignmentOperation)opCtx.Operation;
            if (Strip(assign.Target) is IFieldReferenceOperation fieldRef &&
                TryGetRequiredSource(assign.Value, symbols, out var description, out _))
            {
                requiredFields.TryAdd(fieldRef.Field.OriginalDefinition, description);
            }
        }, OperationKind.SimpleAssignment);

        startCtx.RegisterOperationAction(opCtx =>
        {
            var operand = GetNullCheckedOperand(opCtx.Operation);
            if (operand == null || IsExempt(opCtx, symbols))
                return;

            var stripped = Strip(operand);
            if (TryGetRequiredSource(stripped, symbols, out var description, out var resolved) ||
                TryGetRequiredLocal(stripped, symbols, out description, out resolved))
            {
                if (!HasAllowNullGuard(resolved, symbols))
                    ReportNullGuard(opCtx.ReportDiagnostic, opCtx.Operation.Syntax.GetLocation(), description);
                return;
            }

            if (stripped is IFieldReferenceOperation fieldRef)
            {
                var field = fieldRef.Field.OriginalDefinition;
                if (HasAllowNullGuard(field, symbols) || HasAllowNullGuard(field.Type, symbols))
                    return;
                if (SuppressionHelper.HasAttribute(field, symbols.SerializeFieldAttribute, "SerializeField") && symbols.IsUnityObject(field.Type))
                    ReportNullGuard(opCtx.ReportDiagnostic, opCtx.Operation.Syntax.GetLocation(), $"[SerializeField] field '{field.Name}'");
                else
                    deferred.Add((field, opCtx.Operation.Syntax.GetLocation()));
            }
        }, OperationKind.Binary, OperationKind.IsPattern, OperationKind.ConditionalAccess, OperationKind.Coalesce, OperationKind.CoalesceAssignment);

        startCtx.RegisterOperationAction(opCtx =>
        {
            var inv = (IInvocationOperation)opCtx.Operation;
            if (inv.TargetMethod.Name != "EnsureFieldsInitialized" || inv.TargetMethod.Parameters.Length != 0 || inv.Instance == null)
                return;
            if (!symbols.IsModel(inv.Instance.Type) || IsExempt(opCtx, symbols))
                return;

            var receiver = Strip(inv.Instance);
            if (IsGetModelSource(receiver, symbols) || IsLocalFrom(receiver, op => IsGetModelSource(op, symbols)))
            {
                opCtx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc017, inv.Syntax.GetLocation(),
                    "EnsureFieldsInitialized() on a model obtained through GetModel() is redundant: GetModel() already initializes the observable fields"));
            }
        }, OperationKind.Invocation);

        startCtx.RegisterSymbolEndAction(endCtx =>
        {
            foreach (var (field, location) in deferred)
            {
                if (requiredFields.TryGetValue(field, out var description))
                    ReportNullGuard(endCtx.ReportDiagnostic, location, $"field '{field.Name}' (assigned from {description})");
            }
        });
    }

    private static void ReportNullGuard(Action<Diagnostic> report, Location location, string what) =>
        report(Diagnostic.Create(DiagnosticIds.Mmvc017, location,
            $"Do not null-check {what}: it is a required reference and a missing one must throw. Remove the guard, or mark an optional reference with [AllowNullGuard(\"reason\")]"));

    private static IOperation? GetNullCheckedOperand(IOperation operation)
    {
        switch (operation)
        {
            case IBinaryOperation binary when binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals:
                if (IsNullLiteral(binary.RightOperand)) return binary.LeftOperand;
                if (IsNullLiteral(binary.LeftOperand)) return binary.RightOperand;
                return null;
            case IIsPatternOperation isPattern:
                var pattern = isPattern.Pattern is INegatedPatternOperation negated ? negated.Pattern : isPattern.Pattern;
                // 'is null' / 'is not null' and the empty property pattern 'is { }' / 'is not { }' (type tests are not guards).
                if (pattern is IConstantPatternOperation constant && IsNullLiteral(constant.Value)) return isPattern.Value;
                if (pattern is IRecursivePatternOperation { DeclaredSymbol: null } recursive &&
                    recursive.PropertySubpatterns.IsEmpty && recursive.DeconstructionSubpatterns.IsEmpty &&
                    recursive.Syntax is RecursivePatternSyntax { Type: null })
                    return isPattern.Value;
                return null;
            case IConditionalAccessOperation conditional:
                return conditional.Operation;
            case ICoalesceOperation coalesce:
                return coalesce.Value;
            case ICoalesceAssignmentOperation coalesceAssignment:
                return coalesceAssignment.Target;
            default:
                return null;
        }
    }

    private static bool IsNullLiteral(IOperation operation)
    {
        var stripped = Strip(operation);
        return stripped.ConstantValue.HasValue && stripped.ConstantValue.Value == null;
    }

    private static IOperation Strip(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion: operation = conversion.Operand; continue;
                case IParenthesizedOperation parenthesized: operation = parenthesized.Operand; continue;
                default: return operation;
            }
        }
    }

    /// <summary>GetModel() on BaseLogic/BaseObservablePresenter/LoaderWithModel, Services.Get&lt;T&gt;() or Services.GetModel&lt;M&gt;().</summary>
    private static bool TryGetRequiredSource(IOperation operation, AttaxSymbols symbols, out string description, out ITypeSymbol? resolved)
    {
        description = string.Empty;
        resolved = null;
        if (Strip(operation) is not IInvocationOperation inv)
            return false;

        var method = inv.TargetMethod;
        if (symbols.Services != null &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Services) &&
            (method.Name == "Get" || method.Name == "GetModel") &&
            method.TypeArguments.Length == 1)
        {
            resolved = method.TypeArguments[0];
            description = $"Services.{method.Name}<{resolved.Name}>()";
            return true;
        }

        if (IsGetModelSource(inv, symbols))
        {
            resolved = method.ReturnType;
            description = "GetModel()";
            return true;
        }

        return false;
    }

    private static bool IsGetModelSource(IOperation operation, AttaxSymbols symbols)
    {
        if (Strip(operation) is not IInvocationOperation inv)
            return false;
        var method = inv.TargetMethod;
        if (method.Name == "GetModel" && method.Parameters.Length == 0 && method.TypeArguments.Length == 0)
        {
            var owner = method.OriginalDefinition.ContainingType?.OriginalDefinition;
            return SymbolEqualityComparer.Default.Equals(owner, symbols.BaseLogic2) ||
                   SymbolEqualityComparer.Default.Equals(owner, symbols.BaseObservablePresenter1) ||
                   SymbolEqualityComparer.Default.Equals(owner, symbols.LoaderWithModel1);
        }

        return symbols.Services != null &&
               SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Services) &&
               method.Name == "GetModel";
    }

    private static bool TryGetRequiredLocal(IOperation operation, AttaxSymbols symbols, out string description, out ITypeSymbol? resolved)
    {
        string foundDescription = string.Empty;
        ITypeSymbol? foundType = null;
        var matched = IsLocalFrom(operation, init =>
        {
            if (!TryGetRequiredSource(init, symbols, out var d, out var t))
                return false;
            foundDescription = d;
            foundType = t;
            return true;
        }, out var localName);
        description = matched ? $"local '{localName}' (assigned from {foundDescription})" : string.Empty;
        resolved = foundType;
        return matched;
    }

    private static bool IsLocalFrom(IOperation operation, Func<IOperation, bool> isSource) => IsLocalFrom(operation, isSource, out _);

    // A local whose declaration initializer satisfies isSource (same syntax tree).
    private static bool IsLocalFrom(IOperation operation, Func<IOperation, bool> isSource, out string localName)
    {
        localName = string.Empty;
        if (Strip(operation) is not ILocalReferenceOperation localRef || operation.SemanticModel == null)
            return false;

        localName = localRef.Local.Name;
        foreach (var reference in localRef.Local.DeclaringSyntaxReferences)
        {
            if (reference.SyntaxTree != operation.SemanticModel.SyntaxTree)
                continue;
            if (reference.GetSyntax() is VariableDeclaratorSyntax { Initializer: { } initializer } &&
                operation.SemanticModel.GetOperation(initializer.Value) is { } initOperation &&
                isSource(initOperation))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsExempt(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, DiagnosticIds.Mmvc017Id))
            return true;

        for (var symbol = ctx.ContainingSymbol; symbol != null && symbol is not INamespaceSymbol; symbol = symbol.ContainingSymbol)
        {
            if (symbol is IMethodSymbol method && Array.IndexOf(TeardownMethods, method.Name) >= 0)
                return true;
            if (HasAllowNullGuard(symbol, symbols))
                return true;
        }
        return false;
    }

    private static bool HasAllowNullGuard(ISymbol? symbol, AttaxSymbols symbols) =>
        symbol != null && SuppressionHelper.HasAttribute(symbol, symbols.AllowNullGuardAttribute, "AllowNullGuard");

    #endregion

    #region MMVC018 compare-then-assign

    private static void AnalyzeCompareThenAssign(SyntaxNodeAnalysisContext ctx, AttaxSymbols symbols)
    {
        var ifStatement = (IfStatementSyntax)ctx.Node;
        if (ifStatement.Else != null || symbols.ObservableVariable1 == null)
            return;

        // if (a && x.Value != v) { x.Value = v; ... }: the comparison is the last && operand and the assignment the first statement,
        // so 'if (a && x.Set(v))' keeps the same short-circuiting.
        if (LastValueComparison(ifStatement.Condition, SyntaxKind.NotEqualsExpression, SyntaxKind.LogicalAndExpression) is var (receiver, value) &&
            FirstStatement(ifStatement.Statement) is { } first &&
            IsValueAssignment(first, receiver, value) &&
            IsPlainObservableVariable(ctx, receiver, symbols))
        {
            Report(ctx, ifStatement, receiver, value);
            return;
        }

        // if (a || x.Value == v) return; x.Value = v;
        if (!IsBareReturn(ifStatement.Statement) || ifStatement.Parent is not BlockSyntax block)
            return;
        var index = block.Statements.IndexOf(ifStatement);
        if (index < 0 || index + 1 >= block.Statements.Count)
            return;
        if (LastValueComparison(ifStatement.Condition, SyntaxKind.EqualsExpression, SyntaxKind.LogicalOrExpression) is var (r2, v2) &&
            IsValueAssignment(block.Statements[index + 1], r2, v2) &&
            IsPlainObservableVariable(ctx, r2, symbols))
        {
            Report(ctx, ifStatement, r2, v2);
        }
    }

    private static StatementSyntax? FirstStatement(StatementSyntax body) =>
        body is BlockSyntax block ? block.Statements.FirstOrDefault() : body;

    // The 'receiver.Value <op> value' comparison that is the whole condition or the last operand of a 'chainKind' chain.
    private static (ExpressionSyntax Receiver, ExpressionSyntax Value)? LastValueComparison(
        ExpressionSyntax condition, SyntaxKind comparisonKind, SyntaxKind chainKind)
    {
        condition = Unparenthesize(condition);
        while (condition is BinaryExpressionSyntax chain && chain.IsKind(chainKind))
            condition = Unparenthesize(chain.Right);

        if (condition is BinaryExpressionSyntax comparison && comparison.IsKind(comparisonKind))
        {
            if (AsValueAccess(comparison.Left) is { } left) return (left, comparison.Right);
            if (AsValueAccess(comparison.Right) is { } right) return (right, comparison.Left);
        }
        return null;
    }

    // ObservableVariable<T> receiver whose field is not [NotifyOnSameValue] (Set always notifies there).
    private static bool IsPlainObservableVariable(SyntaxNodeAnalysisContext ctx, ExpressionSyntax receiver, AttaxSymbols symbols)
    {
        if (!AttaxSymbols.InheritsFrom(ctx.SemanticModel.GetTypeInfo(receiver, ctx.CancellationToken).Type, symbols.ObservableVariable1))
            return false;
        var symbol = ctx.SemanticModel.GetSymbolInfo(receiver, ctx.CancellationToken).Symbol;
        return !(symbol is IFieldSymbol field &&
                 SuppressionHelper.HasAttribute(field, symbols.NotifyOnSameValueAttribute, "NotifyOnSameValue"));
    }

    private static void Report(SyntaxNodeAnalysisContext ctx, IfStatementSyntax ifStatement, ExpressionSyntax receiver, ExpressionSyntax value)
    {
        if (SuppressionHelper.HasAllowComment(ifStatement, DiagnosticIds.Mmvc018Id))
            return;
        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc018, ifStatement.IfKeyword.GetLocation(), receiver.ToString(), value.ToString()));
    }

    private static ExpressionSyntax? AsValueAccess(ExpressionSyntax expression) =>
        Unparenthesize(expression) is MemberAccessExpressionSyntax { Name.Identifier.Text: "Value" } access ? Unparenthesize(access.Expression) : null;

    private static ExpressionSyntax Unparenthesize(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized) expression = parenthesized.Expression;
        return expression;
    }

    private static bool IsValueAssignment(StatementSyntax statement, ExpressionSyntax receiver, ExpressionSyntax value) =>
        statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } &&
        assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
        AsValueAccess(assignment.Left) is { } target &&
        SyntaxFactory.AreEquivalent(target, receiver) &&
        SyntaxFactory.AreEquivalent(Unparenthesize(assignment.Right), Unparenthesize(value));

    private static bool IsBareReturn(StatementSyntax statement) =>
        statement is ReturnStatementSyntax { Expression: null } ||
        statement is BlockSyntax { Statements.Count: 1 } block && block.Statements[0] is ReturnStatementSyntax { Expression: null };

    #endregion

    #region MMVC019 counter triggers

    // [NonSaved] ObservableVariable<int|long|uint> instance field declared on a model.
    private static bool IsCounterCandidate(IFieldSymbol field, AttaxSymbols symbols)
    {
        if (field.IsStatic || !symbols.IsModel(field.ContainingType))
            return false;
        if (field.Type is not INamedTypeSymbol type ||
            !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.ObservableVariable1) ||
            type.TypeArguments.Length != 1 ||
            type.TypeArguments[0].SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_UInt32))
            return false;
        return SuppressionHelper.HasAttribute(field, symbols.NonSavedAttribute, "NonSaved");
    }

    // 'x.field.Value++', '++x.field.Value' or 'x.field.Value += 1' on a counter candidate.
    private static IFieldSymbol? GetIncrementedCounterField(IOperation operation, AttaxSymbols symbols)
    {
        IOperation target;
        switch (operation)
        {
            case IIncrementOrDecrementOperation increment when increment.Kind == OperationKind.Increment:
                target = increment.Target;
                break;
            case ICompoundAssignmentOperation compound when compound.OperatorKind == BinaryOperatorKind.Add &&
                                                           IsIntegralOne(compound.Value):
                target = compound.Target;
                break;
            default:
                return null;
        }

        if (target is not IPropertyReferenceOperation { Property.Name: "Value" } valueRef ||
            valueRef.Instance == null ||
            Strip(valueRef.Instance) is not IFieldReferenceOperation fieldRef)
            return null;

        var field = fieldRef.Field.OriginalDefinition;
        return IsCounterCandidate(field, symbols) ? field : null;
    }

    private static bool IsIntegralOne(IOperation value)
    {
        var constant = Strip(value).ConstantValue;
        if (!constant.HasValue) return false;
        return constant.Value switch
        {
            int i => i == 1,
            long l => l == 1,
            uint u => u == 1,
            ulong ul => ul == 1,
            short s => s == 1,
            byte b => b == 1,
            _ => false
        };
    }

    private static void ReportCounterTrigger(CompilationAnalysisContext ctx, IFieldSymbol field, string kind)
    {
        var location = field.Locations.FirstOrDefault();
        if (location == null || !location.IsInSource)
            return;
        var syntax = field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ctx.CancellationToken);
        if (syntax != null && SuppressionHelper.HasAllowComment(syntax.Parent?.Parent ?? syntax, DiagnosticIds.Mmvc019Id))
            return;

        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc019, location, field.ContainingType.Name, field.Name, kind));
    }

    #endregion
}
