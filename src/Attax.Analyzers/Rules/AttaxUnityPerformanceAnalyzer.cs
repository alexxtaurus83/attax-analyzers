using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxUnityPerformanceAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Unity001,
        DiagnosticIds.Unity002,
        DiagnosticIds.Unity003,
        DiagnosticIds.Unity004,
        DiagnosticIds.Unity005,
        DiagnosticIds.Unity006);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterOperationAction(opCtx => AnalyzePropertyReference(opCtx, symbols), OperationKind.PropertyReference);
            compCtx.RegisterOperationAction(AnalyzeConversion, OperationKind.Conversion);
            compCtx.RegisterOperationAction(AnalyzeInterpolation, OperationKind.Interpolation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv)
            return;

        var target = inv.TargetMethod;

        // UNITY001: UnityEngine.Object.Instantiate* (exempt via [SuppressMessage] or allow comment)
        if (symbols.UnityObject != null &&
            target.Name.StartsWith("Instantiate", StringComparison.Ordinal) &&
            SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.UnityObject))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Unity001Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity001,
                    inv.Syntax.GetLocation(),
                    target.Name));
            }
            return;
        }

        // UNITY005: Legacy UnityEngine.Input API method calls
        if (symbols.UnityInput != null &&
            SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.UnityInput))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Unity005Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity005,
                    inv.Syntax.GetLocation(),
                    target.Name));
            }
            return;
        }

        // UNITY006: Synchronous Task waits (Wait, WaitAll, WaitAny, GetAwaiter().GetResult())
        if (IsBlockingTaskWait(target, symbols))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Unity006Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity006,
                    inv.Syntax.GetLocation(),
                    $"{target.ContainingType?.Name}.{target.Name}()"));
            }
            return;
        }

        // UNITY002: Implicit params array allocation for methods declared in the current compilation assembly
        if (SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, ctx.Compilation.Assembly) &&
            target.Parameters.Length > 0 &&
            target.Parameters[target.Parameters.Length - 1].IsParams)
        {
            foreach (var arg in inv.Arguments)
            {
                if (arg.ArgumentKind == ArgumentKind.ParamArray)
                {
                    if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Unity002Id))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticIds.Unity002,
                            inv.Syntax.GetLocation(),
                            target.Name));
                    }
                    break;
                }
            }
        }
    }

    private static void AnalyzePropertyReference(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IPropertyReferenceOperation propRef)
            return;

        var prop = propRef.Property;

        // UNITY005: Legacy UnityEngine.Input property reads/writes
        if (symbols.UnityInput != null &&
            SymbolEqualityComparer.Default.Equals(prop.ContainingType, symbols.UnityInput))
        {
            if (!SuppressionHelper.HasAllowComment(propRef.Syntax, DiagnosticIds.Unity005Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity005,
                    propRef.Syntax.GetLocation(),
                    prop.Name));
            }
            return;
        }

        // UNITY006: Unguarded Task<T>.Result reads
        if (prop.Name == "Result" &&
            symbols.SystemTask1 != null &&
            prop.ContainingType != null &&
            SymbolEqualityComparer.Default.Equals(prop.ContainingType.OriginalDefinition, symbols.SystemTask1))
        {
            if (!IsGuardedByIsCompleted(propRef) &&
                !SuppressionHelper.HasAllowComment(propRef.Syntax, DiagnosticIds.Unity006Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity006,
                    propRef.Syntax.GetLocation(),
                    "Task<T>.Result"));
            }
            return;
        }

        // UNITY003: Reading UnityEngine.Object.name (writes are exempt)
        if (symbols.UnityObject != null &&
            prop.Name == "name" &&
            AttaxSymbols.InheritsFrom(prop.ContainingType, symbols.UnityObject))
        {
            if (propRef.Parent is ISimpleAssignmentOperation assign && ReferenceEquals(assign.Target, propRef))
                return;

            if (!SuppressionHelper.HasAllowComment(propRef.Syntax, DiagnosticIds.Unity003Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Unity003,
                    propRef.Syntax.GetLocation(),
                    prop.ContainingType?.Name ?? "Object"));
            }
        }
    }

    private static void AnalyzeConversion(OperationAnalysisContext ctx)
    {
        if (ctx.Operation is not IConversionOperation conv)
            return;

        if (!IsBoxingConversion(conv))
            return;

        if (SuppressionHelper.HasAllowComment(conv.Syntax, DiagnosticIds.Unity004Id))
            return;

        var typeName = conv.Operand?.Type?.Name ?? "value";
        ctx.ReportDiagnostic(Diagnostic.Create(
            DiagnosticIds.Unity004,
            conv.Syntax.GetLocation(),
            typeName));
    }

    private static bool IsBoxingConversion(IConversionOperation conv)
    {
        if (!conv.Conversion.Exists || conv.Conversion.IsIdentity || conv.Conversion.IsUserDefined)
            return false;

        var srcType = conv.Operand?.Type;
        var dstType = conv.Type;
        if (srcType == null || dstType == null)
            return false;

        if (!dstType.IsReferenceType)
            return false;

        if (srcType.IsValueType)
            return true;

        return srcType.TypeKind == TypeKind.TypeParameter && !srcType.IsReferenceType;
    }

    private static void AnalyzeInterpolation(OperationAnalysisContext ctx)
    {
        if (ctx.Operation is not IInterpolationOperation interp)
            return;

        var expr = interp.Expression;
        if (expr?.Type == null || !expr.Type.IsValueType)
            return;

        if (expr.ConstantValue.HasValue)
            return;

        if (SuppressionHelper.HasAllowComment(interp.Syntax, DiagnosticIds.Unity004Id))
            return;

        ctx.ReportDiagnostic(Diagnostic.Create(
            DiagnosticIds.Unity004,
            interp.Syntax.GetLocation(),
            expr.Type.Name));
    }

    private static bool IsBlockingTaskWait(IMethodSymbol target, AttaxSymbols symbols)
    {
        if (symbols.SystemTask != null)
        {
            if (target.Name == "Wait" && AttaxSymbols.InheritsFrom(target.ContainingType, symbols.SystemTask))
                return true;

            if ((target.Name == "WaitAll" || target.Name == "WaitAny") &&
                SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.SystemTask))
                return true;
        }

        if (target.Name == "GetResult" && target.ContainingType != null)
        {
            var def = target.ContainingType.OriginalDefinition;
            if ((symbols.TaskAwaiter != null && SymbolEqualityComparer.Default.Equals(def, symbols.TaskAwaiter)) ||
                (symbols.TaskAwaiter1 != null && SymbolEqualityComparer.Default.Equals(def, symbols.TaskAwaiter1)) ||
                (symbols.ConfiguredTaskAwaiter != null && SymbolEqualityComparer.Default.Equals(def, symbols.ConfiguredTaskAwaiter)) ||
                (symbols.ConfiguredTaskAwaiter1 != null && SymbolEqualityComparer.Default.Equals(def, symbols.ConfiguredTaskAwaiter1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsGuardedByIsCompleted(IPropertyReferenceOperation propRef)
    {
        if (propRef.Syntax is not MemberAccessExpressionSyntax access)
            return false;

        string receiverText = access.Expression.ToString();
        SyntaxNode? bodyRoot = propRef.Syntax.Ancestors().FirstOrDefault(n =>
            n is BaseMethodDeclarationSyntax || n is LocalFunctionStatementSyntax || n is AnonymousFunctionExpressionSyntax);
        if (bodyRoot == null)
            return false;

        int resultPos = propRef.Syntax.SpanStart;
        foreach (var member in bodyRoot.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (member.SpanStart >= resultPos)
                break;

            if (member.Name.Identifier.ValueText == "IsCompleted" &&
                string.Equals(member.Expression.ToString(), receiverText, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
