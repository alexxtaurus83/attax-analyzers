using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxTestAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> PlayerPrefsWriteMethods = new(StringComparer.Ordinal)
    {
        "SetInt",
        "SetFloat",
        "SetString",
        "DeleteKey",
        "DeleteAll",
        "Save"
    };

    private static readonly HashSet<string> ListMutatingMethods = new(StringComparer.Ordinal)
    {
        "Add",
        "AddRange",
        "Remove",
        "RemoveAt",
        "RemoveAll",
        "Clear",
        "Insert",
        "InsertRange",
        "Sort",
        "Reverse"
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Tattax001,
        DiagnosticIds.Tattax002,
        DiagnosticIds.Tattax003,
        DiagnosticIds.Tattax004,
        DiagnosticIds.Tattax005,
        DiagnosticIds.Tattax006,
        DiagnosticIds.Tattax007);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
            compCtx.RegisterOperationAction(opCtx => AnalyzeAssignment(opCtx, symbols), OperationKind.SimpleAssignment, OperationKind.CompoundAssignment);
            compCtx.RegisterOperationAction(opCtx => AnalyzeConditionalAccess(opCtx, symbols), OperationKind.ConditionalAccess);
            compCtx.RegisterOperationAction(opCtx => AnalyzeCoalesce(opCtx, symbols), OperationKind.Coalesce, OperationKind.CoalesceAssignment);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv)
            return;

        var method = inv.TargetMethod;
        var containingType = ctx.ContainingSymbol.ContainingType;
        var targetTypeName = method.ContainingType?.ToDisplayString();

        // TATTAX001: Thread.Sleep / Task.Delay
        if ((targetTypeName == "System.Threading.Thread" && method.Name == "Sleep") ||
            (targetTypeName == "System.Threading.Tasks.Task" && method.Name == "Delay"))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Tattax001Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax001,
                    inv.Syntax.GetLocation(),
                    $"{method.ContainingType!.Name}.{method.Name}"));
            }
            return;
        }

        // TATTAX002: Direct PlayerPrefs writes in tests (exempt via [SuppressMessage] or allow comment)
        if (targetTypeName == "UnityEngine.PlayerPrefs" && PlayerPrefsWriteMethods.Contains(method.Name))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Tattax002Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax002,
                    inv.Syntax.GetLocation(),
                    method.Name));
            }
            return;
        }

        // TATTAX004 & TATTAX006: SavableObservable.Services calls
        if (symbols.Services != null && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Services))
        {
            if (method.Name is "TryRegister" or "Unregister" &&
                !SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Tattax004Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax004,
                    inv.Syntax.GetLocation(),
                    method.Name));
                return;
            }

            if (method.Name == "Get" && method.IsGenericMethod && method.TypeArguments.Length == 1)
            {
                var argType = method.TypeArguments[0];
                if ((symbols.IsModel(argType) || symbols.IsPresenter(argType)) &&
                    !SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Tattax006Id))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Tattax006,
                        inv.Syntax.GetLocation(),
                        argType.Name));
                    return;
                }
            }
        }

        // TATTAX007: ObservableList<T>.Value direct mutation
        if (ListMutatingMethods.Contains(method.Name) &&
            !AttaxSymbols.InheritsFrom(containingType, symbols.ObservableList1) &&
            IsObservableListValueProperty(inv.Instance, symbols) &&
            !SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Tattax007Id))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Tattax007,
                inv.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext ctx)
    {
        if (ctx.Operation is not IObjectCreationOperation creation)
            return;

        var typeName = creation.Type?.ToDisplayString();
        if (typeName is "UnityEngine.WaitForSeconds" or "UnityEngine.WaitForSecondsRealtime")
        {
            if (!SuppressionHelper.HasAllowComment(creation.Syntax, DiagnosticIds.Tattax001Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax001,
                    creation.Syntax.GetLocation(),
                    creation.Type!.Name));
            }
        }
    }

    private static void AnalyzeAssignment(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IAssignmentOperation assignment)
            return;

        if (assignment.Target is IPropertyReferenceOperation propRef)
        {
            var ownerName = propRef.Property.ContainingType?.ToDisplayString();
            if (propRef.Property.Name == "timeScale" &&
                ownerName is "UnityEngine.Time" or "DG.Tweening.DOTween" &&
                !SuppressionHelper.HasAllowComment(assignment.Syntax, DiagnosticIds.Tattax003Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax003,
                    assignment.Syntax.GetLocation(),
                    propRef.Property.ContainingType!.Name));
                return;
            }

            if (propRef.Property.IsIndexer &&
                !AttaxSymbols.InheritsFrom(ctx.ContainingSymbol.ContainingType, symbols.ObservableList1) &&
                IsObservableListValueProperty(propRef.Instance, symbols) &&
                !SuppressionHelper.HasAllowComment(assignment.Syntax, DiagnosticIds.Tattax007Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Tattax007,
                    assignment.Syntax.GetLocation()));
            }
        }
    }

    private static void AnalyzeConditionalAccess(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IConditionalAccessOperation cond)
            return;

        if (cond.Operation.Type == null || symbols.UnityObject == null)
            return;

        if (!AttaxSymbols.InheritsFrom(cond.Operation.Type, symbols.UnityObject))
            return;

        if (SuppressionHelper.HasAllowComment(cond.Syntax, DiagnosticIds.Tattax005Id) ||
            SuppressionHelper.HasAllowComment(cond.Syntax, "MMVC007"))
        {
            return;
        }

        ctx.ReportDiagnostic(Diagnostic.Create(
            DiagnosticIds.Tattax005,
            cond.Syntax.GetLocation(),
            cond.Operation.Type.Name));
    }

    private static void AnalyzeCoalesce(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        IOperation? left = ctx.Operation switch
        {
            ICoalesceOperation c => c.Value,
            ICoalesceAssignmentOperation ca => ca.Target,
            _ => null
        };
        var type = left?.Type;
        if (type == null || symbols.UnityObject == null || !AttaxSymbols.InheritsFrom(type, symbols.UnityObject))
            return;
        if (SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, DiagnosticIds.Tattax005Id) ||
            SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, "MMVC007"))
            return;
        ctx.ReportDiagnostic(Diagnostic.Create(
            DiagnosticIds.Tattax005,
            ctx.Operation.Syntax.GetLocation(),
            type.Name));
    }

    private static bool IsObservableListValueProperty(IOperation? instance, AttaxSymbols symbols)
    {
        if (instance is not IPropertyReferenceOperation propRef || propRef.Property.Name != "Value")
            return false;

        return symbols.ObservableList1 != null &&
               AttaxSymbols.InheritsFrom(propRef.Property.ContainingType, symbols.ObservableList1);
    }
}
