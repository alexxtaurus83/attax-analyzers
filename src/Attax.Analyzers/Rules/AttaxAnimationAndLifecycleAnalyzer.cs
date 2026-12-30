using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxAnimationAndLifecycleAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Attax004,
        DiagnosticIds.Attax005,
        DiagnosticIds.Attax006,
        DiagnosticIds.Attax007);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv)
            return;

        var target = inv.TargetMethod;
        var containingType = ctx.ContainingSymbol.ContainingType;
        var containingMethod = ctx.ContainingSymbol as IMethodSymbol;
        if (containingType == null)
            return;

        var targetNs = target.ContainingNamespace?.ToDisplayString();
        bool isTweenCall = symbols.IsTweenNamespace(targetNs);

        // ATTAX004: No tween library calls inside Logic or Presenter
        if (isTweenCall && (symbols.IsLogic(containingType) || symbols.IsPresenter(containingType)))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax004Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Attax004,
                    inv.Syntax.GetLocation(),
                    target.Name,
                    containingType.Name));
            }
        }

        // ATTAX005: No raw .Play() or .SetLink() on tweens (exempt via [SuppressMessage] or allow comment)
        if (isTweenCall && (target.Name == "Play" || target.Name == "SetLink"))
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax005Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Attax005,
                    inv.Syntax.GetLocation(),
                    target.Name));
            }
        }

        // ATTAX006: No raw .OnKill() on tweens (exempt via [SuppressMessage] or allow comment)
        if (isTweenCall && target.Name == "OnKill")
        {
            if (!SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax006Id))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax006, inv.Syntax.GetLocation()));
            }
        }

        // ATTAX007: Presenters must not resolve [AvoidInPresenterInit] services in InitializePresenter/Awake/OnEnable/InvokeOnBind
        if (symbols.IsPresenter(containingType) &&
            containingMethod != null &&
            symbols.Services != null &&
            SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.Services) &&
            (target.Name == "Get" || target.Name == "TryGet") &&
            target.TypeArguments.Length == 1)
        {
            var resolvedType = target.TypeArguments[0];
            if (SuppressionHelper.HasAttribute(resolvedType, null, "AvoidInPresenterInit"))
            {
                bool isRestrictedMethod =
                    containingMethod.Name == "InitializePresenter" ||
                    containingMethod.Name == "Awake" ||
                    containingMethod.Name == "OnEnable" ||
                    IsInvokeOnBindHandler(containingMethod, symbols);

                if (isRestrictedMethod)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Attax007,
                        inv.Syntax.GetLocation(),
                        containingType.Name,
                        resolvedType.Name,
                        containingMethod.Name));
                }
            }
        }
    }

    private static bool IsInvokeOnBindHandler(IMethodSymbol method, AttaxSymbols symbols)
    {
        foreach (var attr in method.GetAttributes())
        {
            bool isHandler = (symbols.ObservableHandlerAttribute != null &&
                              SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.ObservableHandlerAttribute)) ||
                             attr.AttributeClass?.Name == "ObservableHandlerAttribute";

            if (!isHandler)
                continue;

            var invokeOnBind = attr.NamedArguments.FirstOrDefault(na => na.Key == "InvokeOnBind");
            if (invokeOnBind.Value.Value is bool b && b)
                return true;
        }
        return false;
    }
}
