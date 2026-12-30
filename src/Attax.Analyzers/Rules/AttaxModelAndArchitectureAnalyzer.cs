using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxModelAndArchitectureAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> AllowedModelMethods = new(StringComparer.Ordinal)
    {
        "EnsureFieldsInitialized",
        "OnValidate",
        "OnDestroy"
    };

    private static readonly HashSet<string> GameObjectFindMethods = new(StringComparer.Ordinal)
    {
        "Find",
        "FindWithTag",
        "FindGameObjectWithTag",
        "FindGameObjectsWithTag"
    };

    private static readonly HashSet<string> UnityObjectFindMethods = new(StringComparer.Ordinal)
    {
        "FindObjectOfType",
        "FindObjectsOfType",
        "FindFirstObjectByType",
        "FindAnyObjectByType",
        "FindObjectsByType"
    };

    private static readonly HashSet<string> ComponentOrGoMethods = new(StringComparer.Ordinal)
    {
        "GetComponent",
        "GetComponents",
        "GetComponentInChildren",
        "GetComponentsInChildren",
        "GetComponentInParent",
        "GetComponentsInParent",
        "TryGetComponent",
        "AddComponent"
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Attax001,
        DiagnosticIds.Attax002,
        DiagnosticIds.Attax003,
        DiagnosticIds.Attax008,
        DiagnosticIds.Attax009);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            compCtx.RegisterSymbolAction(symCtx => AnalyzeNamedType(symCtx, symbols), SymbolKind.NamedType);
            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterOperationAction(opCtx => AnalyzeVariableDeclarator(opCtx, symbols), OperationKind.VariableDeclarator);
            compCtx.RegisterOperationAction(opCtx => AnalyzeMemberReference(opCtx, symbols), OperationKind.PropertyReference, OperationKind.FieldReference);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || type.IsImplicitlyDeclared)
            return;
        if (type.TypeKind != TypeKind.Class && type.TypeKind != TypeKind.Struct)
            return;

        if (!symbols.IsPresenter(type))
        {
            CheckAttax009TypeReferences(ctx, type, symbols);
        }

        if (type.TypeKind != TypeKind.Class)
            return;

        // ATTAX001 & ATTAX008 on Models
        if (symbols.IsModel(type) && !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.BaseObservableDataModel))
        {
            CheckAttax001(ctx, type, symbols);
            CheckAttax008(ctx, type);
        }

        // ATTAX003: [RequireComponent]
        CheckAttax003(ctx, type, symbols);
    }

    private static void CheckAttax001(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (type.IsAbstract)
            return;

        foreach (var member in type.GetMembers())
        {
            if (member is not IFieldSymbol field || field.IsImplicitlyDeclared || field.DeclaredAccessibility != Accessibility.Public)
                continue;

            bool isObservable = (symbols.ObservableVariable1 != null && AttaxSymbols.InheritsFrom(field.Type, symbols.ObservableVariable1)) ||
                                (symbols.ObservableList1 != null && AttaxSymbols.InheritsFrom(field.Type, symbols.ObservableList1));

            if (!isObservable)
                continue;

            if (!SuppressionHelper.HasAttribute(field, symbols.NonSavedAttribute, "NonSaved"))
            {
                var loc = field.Locations.FirstOrDefault();
                if (loc != null)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax001, loc, type.Name, field.Name));
                }
            }
        }
    }

    private static void CheckAttax008(SymbolAnalysisContext ctx, INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared || method.MethodKind != MethodKind.Ordinary)
                continue;

            if (AllowedModelMethods.Contains(method.Name))
                continue;

            var loc = method.Locations.FirstOrDefault();
            if (loc != null)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax008, loc, type.Name, method.Name));
            }
        }
    }

    private static void CheckAttax003(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (symbols.RequireComponentAttribute == null)
            return;

        bool isPresenter = symbols.IsPresenter(type);

        foreach (var attr in type.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.RequireComponentAttribute))
                continue;

            foreach (var arg in attr.ConstructorArguments)
            {
                if (arg.Kind != TypedConstantKind.Type || arg.Value is not INamedTypeSymbol targetType)
                    continue;

                if (isPresenter || symbols.IsSharedSingleton(targetType))
                {
                    var loc = attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken).GetLocation()
                              ?? type.Locations.FirstOrDefault();
                    if (loc != null)
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax003, loc, targetType.Name, type.Name));
                    }
                }
            }
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv)
            return;

        var containingType = ctx.ContainingSymbol.ContainingType;
        if (containingType == null)
            return;

        // ATTAX009: Non-Presenter types must not call methods on a Presenter or resolve a Presenter
        if (!symbols.IsPresenter(containingType))
        {
            if (inv.Instance != null && symbols.IsPresenter(inv.Instance.Type))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Attax009,
                    inv.Syntax.GetLocation(),
                    containingType.Name,
                    inv.Instance.Type!.Name));
            }
            else if (inv.TargetMethod.IsGenericMethod && inv.TargetMethod.TypeArguments.Length == 1 &&
                     symbols.IsPresenter(inv.TargetMethod.TypeArguments[0]) &&
                     (IsUnityFindOrGetComponentMethod(inv.TargetMethod, symbols) ||
                      (symbols.Services != null && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.Services))))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Attax009,
                    inv.Syntax.GetLocation(),
                    containingType.Name,
                    inv.TargetMethod.TypeArguments[0].Name));
            }
        }

        if (!IsUnityFindOrGetComponentMethod(inv.TargetMethod, symbols))
            return;

        if (SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax002Id))
            return;

        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax002, inv.Syntax.GetLocation(), inv.TargetMethod.Name));
    }

    private static bool IsUnityFindOrGetComponentMethod(IMethodSymbol method, AttaxSymbols symbols)
    {
        var name = method.Name;
        var declaring = method.ContainingType;
        if (declaring == null)
            return false;

        if (GameObjectFindMethods.Contains(name))
            return AttaxSymbols.InheritsFrom(declaring, symbols.UnityGameObject);

        if (UnityObjectFindMethods.Contains(name))
            return AttaxSymbols.InheritsFrom(declaring, symbols.UnityObject);

        if (ComponentOrGoMethods.Contains(name))
            return AttaxSymbols.InheritsFrom(declaring, symbols.UnityGameObject) ||
                   AttaxSymbols.InheritsFrom(declaring, symbols.UnityComponent);

        return false;
    }

    private static void AnalyzeVariableDeclarator(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IVariableDeclaratorOperation decl)
            return;

        var containingType = ctx.ContainingSymbol.ContainingType;
        if (containingType == null || symbols.IsPresenter(containingType))
            return;

        var presenterType = FindPresenterType(decl.Symbol.Type, symbols);
        if (presenterType != null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Attax009,
                decl.Syntax.GetLocation(),
                containingType.Name,
                presenterType.Name));
        }
    }

    private static void AnalyzeMemberReference(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        var containingType = ctx.ContainingSymbol.ContainingType;
        if (containingType == null || symbols.IsPresenter(containingType))
            return;

        if (ctx.Operation is IMemberReferenceOperation memberRef &&
            memberRef.Instance != null &&
            symbols.IsPresenter(memberRef.Instance.Type))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Attax009,
                memberRef.Syntax.GetLocation(),
                containingType.Name,
                memberRef.Instance.Type!.Name));
        }
    }

    private static ITypeSymbol? FindPresenterType(ITypeSymbol? type, AttaxSymbols symbols)
    {
        if (type == null) return null;
        if (symbols.IsPresenter(type)) return type;
        if (type is IArrayTypeSymbol arr) return FindPresenterType(arr.ElementType, symbols);
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            foreach (var arg in named.TypeArguments)
            {
                var found = FindPresenterType(arg, symbols);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static void CheckAttax009TypeReferences(SymbolAnalysisContext ctx, INamedTypeSymbol ownerType, AttaxSymbols symbols)
    {
        foreach (var member in ownerType.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
                continue;

            if (member is IFieldSymbol field)
            {
                var p = FindPresenterType(field.Type, symbols);
                if (p != null)
                {
                    var loc = field.Locations.FirstOrDefault();
                    if (loc != null)
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax009, loc, ownerType.Name, p.Name));
                }
            }
            else if (member is IPropertySymbol prop)
            {
                var p = FindPresenterType(prop.Type, symbols);
                if (p != null)
                {
                    var loc = prop.Locations.FirstOrDefault();
                    if (loc != null)
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax009, loc, ownerType.Name, p.Name));
                }
                foreach (var param in prop.Parameters)
                {
                    var paramP = FindPresenterType(param.Type, symbols);
                    if (paramP != null)
                    {
                        var loc = param.Locations.FirstOrDefault();
                        if (loc != null)
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax009, loc, ownerType.Name, paramP.Name));
                    }
                }
            }
            else if (member is IMethodSymbol method &&
                     method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor)
            {
                if (method.MethodKind == MethodKind.Ordinary)
                {
                    var retP = FindPresenterType(method.ReturnType, symbols);
                    if (retP != null)
                    {
                        var loc = method.Locations.FirstOrDefault();
                        if (loc != null)
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax009, loc, ownerType.Name, retP.Name));
                    }
                }
                foreach (var param in method.Parameters)
                {
                    var p = FindPresenterType(param.Type, symbols);
                    if (p != null)
                    {
                        var loc = param.Locations.FirstOrDefault();
                        if (loc != null)
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Attax009, loc, ownerType.Name, p.Name));
                    }
                }
            }
        }
    }
}
