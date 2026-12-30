using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MmvcClassDeclarationAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] LifecycleMethods = { "Awake", "OnDestroy", "Reset", "OnValidate" };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Mmvc001,
        DiagnosticIds.Mmvc006,
        DiagnosticIds.Mmvc008,
        DiagnosticIds.Mmvc009,
        DiagnosticIds.Mmvc010,
        DiagnosticIds.Mmvc014,
        DiagnosticIds.Mmvc015);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null || !symbols.HasMmvcFramework)
                return;

            compCtx.RegisterSymbolAction(symCtx => AnalyzeNamedType(symCtx, symbols), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Symbol is not INamedTypeSymbol type)
            return;

        if (type.IsImplicitlyDeclared)
            return;

        CheckMmvc001(ctx, type, symbols);

        if (type.TypeKind != TypeKind.Class)
            return;

        CheckMmvc008(ctx, type, symbols);
        CheckMmvc009(ctx, type, symbols);
        CheckMmvc010(ctx, type, symbols);
        CheckMmvc014(ctx, type, symbols);
        CheckMmvc006(ctx, type, symbols);
        CheckMmvc015(ctx, type, symbols);
    }

    private static void CheckMmvc001(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (symbols.ISharedSingleton == null)
            return;

        if (type.TypeKind == TypeKind.Interface)
        {
            if (AttaxSymbols.ImplementsInterface(type, symbols.ISharedSingleton) &&
                !SymbolEqualityComparer.Default.Equals(type, symbols.ISharedSingleton))
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc001, type, type.Name);
            }
            return;
        }

        if (type.TypeKind == TypeKind.Class && (symbols.IsModel(type) || symbols.IsPresenter(type)))
        {
            if (AttaxSymbols.ImplementsInterface(type, symbols.ISharedSingleton))
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc001, type, type.Name);
            }
        }
    }

    private static void CheckMmvc008(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (type.IsAbstract)
            return;

        if (symbols.IsLogic(type))
        {
            if (!type.Name.EndsWith("Logic", StringComparison.Ordinal))
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc008, type, type.Name, "inherits BaseLogic and must end with 'Logic'");
            }
            return;
        }

        if (symbols.IsSharedSingleton(type))
        {
            if (!AttaxSymbols.InheritsFrom(type, symbols.MonoBehaviour))
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc008, type, type.Name, "implements ISharedSingleton and must inherit MonoBehaviour and end with 'Service'");
            }
            else if (!type.Name.EndsWith("Service", StringComparison.Ordinal))
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc008, type, type.Name, "implements ISharedSingleton and must end with 'Service'");
            }
        }
    }

    private static void CheckMmvc009(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.BaseObservableDataModel) ||
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.BaseObservablePresenter1) ||
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.ObservablePresenterWithLogic2) ||
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.BaseLogic) ||
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.BaseLogic2))
            return;

        if (!symbols.IsLogic(type) && !symbols.IsPresenter(type) && !symbols.IsModel(type))
            return;

        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
                continue;

            if (!LifecycleMethods.Contains(method.Name) || method.Parameters.Length != 0)
                continue;

            if (!method.IsOverride)
            {
                var loc = method.Locations.FirstOrDefault() ?? type.Locations.FirstOrDefault();
                if (loc != null)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Mmvc009,
                        loc,
                        type.Name,
                        method.Name,
                        "hides the base lifecycle method; declare it as 'override' and call base." + method.Name + "()"));
                }
                continue;
            }

            foreach (var declRef in method.DeclaringSyntaxReferences)
            {
                if (declRef.GetSyntax(ctx.CancellationToken) is not MethodDeclarationSyntax methodSyntax)
                    continue;

                var callsBase = methodSyntax.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Any(inv => inv.Expression is MemberAccessExpressionSyntax ma &&
                                ma.Expression is BaseExpressionSyntax &&
                                ma.Name.Identifier.Text == method.Name);

                if (!callsBase)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Mmvc009,
                        methodSyntax.Identifier.GetLocation(),
                        type.Name,
                        method.Name,
                        "must call base." + method.Name + "()"));
                }
            }
        }
    }

    private static void CheckMmvc010(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (!symbols.IsPresenter(type) || symbols.RequireComponentAttribute == null)
            return;

        foreach (var attr in type.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.RequireComponentAttribute))
                continue;

            foreach (var arg in attr.ConstructorArguments)
            {
                if (arg.Kind == TypedConstantKind.Type && arg.Value is INamedTypeSymbol targetType)
                {
                    if (symbols.IsModel(targetType) || symbols.IsLogic(targetType) || symbols.IsLoader(targetType))
                    {
                        var loc = attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken).GetLocation()
                                  ?? type.Locations.FirstOrDefault();
                        if (loc != null)
                        {
                            ctx.ReportDiagnostic(Diagnostic.Create(
                                DiagnosticIds.Mmvc010,
                                loc,
                                type.Name,
                                targetType.Name));
                        }
                    }
                }
            }
        }
    }

    private static void CheckMmvc014(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        if (type.IsAbstract)
            return;

        if (symbols.IsModel(type))
        {
            // Allow subclasses of non-root intermediate models (e.g. ModalWindowDataModel)
            if (type.BaseType != null && !SymbolEqualityComparer.Default.Equals(type.BaseType.OriginalDefinition, symbols.BaseObservableDataModel))
                return;

            var hasFieldsOrProps = type.GetMembers().Any(m =>
                !m.IsImplicitlyDeclared && (m.Kind == SymbolKind.Field || m.Kind == SymbolKind.Property));

            if (!hasFieldsOrProps)
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc014, type, "Model", type.Name);
            }
            return;
        }

        if (symbols.IsPresenter(type))
        {
            var hasMembers = type.GetMembers().Any(m =>
                !m.IsImplicitlyDeclared &&
                (m.Kind == SymbolKind.Field || m.Kind == SymbolKind.Property ||
                 (m is IMethodSymbol ms && ms.MethodKind == MethodKind.Ordinary)));

            if (!hasMembers)
            {
                ReportOnType(ctx, DiagnosticIds.Mmvc014, type, "Presenter", type.Name);
            }
        }
    }

    private static void CheckMmvc006(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        bool isSharedSingleton = symbols.IsSharedSingleton(type);

        foreach (var member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared || !member.IsStatic)
                continue;

            if (member.DeclaredAccessibility != Accessibility.Public &&
                member.DeclaredAccessibility != Accessibility.Internal)
                continue;

            if (member is not IMethodSymbol && member is not IPropertySymbol)
                continue;

            if (member is IMethodSymbol ms)
            {
                if (ms.MethodKind != MethodKind.Ordinary || ms.IsExtensionMethod)
                    continue;

                if (SuppressionHelper.HasAttribute(ms, null, "RuntimeInitializeOnLoadMethod") ||
                    SuppressionHelper.HasAttribute(ms, null, "OnEnteringPlayMode") ||
                    SuppressionHelper.HasAttribute(ms, null, "OnExitingPlayMode"))
                    continue;
            }

            if (SuppressionHelper.HasAttribute(member, symbols.StaticByDesignAttribute, "StaticByDesign") ||
                SuppressionHelper.HasAttribute(type, symbols.StaticByDesignAttribute, "StaticByDesign"))
                continue;

            var syntax = member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ctx.CancellationToken);
            if (syntax != null && SuppressionHelper.HasAllowComment(syntax, DiagnosticIds.Mmvc006Id))
                continue;

            if (isSharedSingleton)
            {
                var loc = member.Locations.FirstOrDefault();
                if (loc != null)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc006, loc, member.Name, type.Name));
                }
                continue;
            }

            if (syntax != null && BodyResolvesServicesGet(syntax))
            {
                var loc = member.Locations.FirstOrDefault();
                if (loc != null)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc006, loc, member.Name, type.Name));
                }
            }
        }
    }

    private static bool BodyResolvesServicesGet(SyntaxNode syntax)
    {
        foreach (var inv in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (inv.Expression is MemberAccessExpressionSyntax ma &&
                ma.Expression is IdentifierNameSyntax id &&
                id.Identifier.Text == "Services")
            {
                var name = ma.Name.Identifier.Text;
                if (name == "Get" || name == "GetModel" || name == "TryGet")
                    return true;
            }
        }
        return false;
    }

    private static void CheckMmvc015(SymbolAnalysisContext ctx, INamedTypeSymbol type, AttaxSymbols symbols)
    {
        bool hasAutoCleanupOnType = SuppressionHelper.HasAttribute(type, symbols.AutoStaticsCleanupAttribute, "AutoStaticsCleanup");
        bool anyMemberHasAutoCleanup = false;

        foreach (var member in type.GetMembers())
        {
            if (member is not IFieldSymbol field || field.IsImplicitlyDeclared || !field.IsStatic || field.IsConst)
                continue;

            bool hasAutoCleanup = SuppressionHelper.HasAttribute(field, symbols.AutoStaticsCleanupAttribute, "AutoStaticsCleanup");
            bool hasNoCleanup = SuppressionHelper.HasAttribute(field, symbols.NoAutoStaticsCleanupAttribute, "NoAutoStaticsCleanup");

            if (hasAutoCleanup)
                anyMemberHasAutoCleanup = true;

            if (hasAutoCleanup || hasNoCleanup || hasAutoCleanupOnType)
                continue;

            if (field.IsReadOnly && IsImmutableStaticReadOnlyType(field.Type))
                continue;

            var loc = field.Locations.FirstOrDefault();
            if (loc != null)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc015,
                    loc,
                    $"Mutable static field '{type.Name}.{field.Name}' must be marked with [AutoStaticsCleanup] or [NoAutoStaticsCleanup] for Fast Play Mode"));
            }
        }

        if (hasAutoCleanupOnType || anyMemberHasAutoCleanup)
        {
            for (var current = type; current != null; current = current.ContainingType)
            {
                foreach (var declRef in current.DeclaringSyntaxReferences)
                {
                    if (declRef.GetSyntax(ctx.CancellationToken) is TypeDeclarationSyntax tds &&
                        !tds.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticIds.Mmvc015,
                            tds.Identifier.GetLocation(),
                            $"Type '{current.Name}' uses [AutoStaticsCleanup] and must be declared 'partial'"));
                    }
                }
            }
        }
    }

    private static bool IsImmutableStaticReadOnlyType(ITypeSymbol type)
    {
        if (type.SpecialType != SpecialType.None)
            return true;

        if (type.TypeKind == TypeKind.Enum || type.TypeKind == TypeKind.Struct)
            return true;

        return false;
    }

    private static void ReportOnType(SymbolAnalysisContext ctx, DiagnosticDescriptor descriptor, INamedTypeSymbol type, params object[] args)
    {
        var loc = type.Locations.FirstOrDefault();
        if (loc != null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(descriptor, loc, args));
        }
    }
}
