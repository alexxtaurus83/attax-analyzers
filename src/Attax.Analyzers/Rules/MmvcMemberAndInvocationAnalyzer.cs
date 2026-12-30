using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MmvcMemberAndInvocationAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] MutatingListMethods = { "Add", "AddRange", "Remove", "RemoveAt", "RemoveAll", "Clear", "Insert", "InsertRange", "Sort", "Reverse" };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DiagnosticIds.Mmvc002,
        DiagnosticIds.Mmvc003,
        DiagnosticIds.Mmvc004,
        DiagnosticIds.Mmvc007,
        DiagnosticIds.Mmvc011,
        DiagnosticIds.Mmvc012,
        DiagnosticIds.Mmvc013,
        DiagnosticIds.Mmvc020,
        DiagnosticIds.Mmvc021);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null || !symbols.HasMmvcFramework)
                return;

            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterOperationAction(opCtx => AnalyzeVariableDeclarator(opCtx, symbols), OperationKind.VariableDeclarator);
            compCtx.RegisterOperationAction(opCtx => AnalyzeAssignment(opCtx, symbols),
                OperationKind.SimpleAssignment,
                OperationKind.CompoundAssignment,
                OperationKind.Increment,
                OperationKind.Decrement);
            compCtx.RegisterSyntaxNodeAction(synCtx => AnalyzeConditionalAccess(synCtx, symbols), SyntaxKind.ConditionalAccessExpression);
            compCtx.RegisterOperationAction(opCtx => AnalyzeCoalesce(opCtx, symbols), OperationKind.Coalesce, OperationKind.CoalesceAssignment);
            compCtx.RegisterSymbolAction(symCtx => AnalyzeNamedTypeMembers(symCtx, symbols), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv)
            return;

        var target = inv.TargetMethod;
        var containingType = ctx.ContainingSymbol.ContainingType;

        // MMVC002: Services.Get<T>() must not resolve a Model or Presenter
        if (symbols.Services != null &&
            SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.Services) &&
            (target.Name == "Get" || target.Name == "TryGet") &&
            target.TypeArguments.Length == 1)
        {
            var resolvedType = target.TypeArguments[0];
            if (symbols.IsModel(resolvedType) || symbols.IsPresenter(resolvedType))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc002,
                    inv.Syntax.GetLocation(),
                    resolvedType.Name));
            }
        }

        // MMVC003: Non-Presenter types must not construct, look up, or invoke methods on a Presenter
        if (containingType != null && !symbols.IsPresenter(containingType))
        {
            if (inv.Instance != null && symbols.IsPresenter(inv.Instance.Type))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc003,
                    inv.Syntax.GetLocation(),
                    containingType.Name,
                    inv.Instance.Type!.Name));
            }
            else if (target.IsGenericMethod && target.TypeArguments.Length == 1 &&
                     symbols.IsPresenter(target.TypeArguments[0]) &&
                     (target.Name.StartsWith("GetComponent", StringComparison.Ordinal) ||
                      target.Name == "TryGetComponent" ||
                      target.Name.StartsWith("Find", StringComparison.Ordinal)))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc003,
                    inv.Syntax.GetLocation(),
                    containingType.Name,
                    target.TypeArguments[0].Name));
            }
        }

        // MMVC013: Do not mutate ObservableList<T>.Value directly
        if (symbols.ObservableList1 != null &&
            inv.Instance is IPropertyReferenceOperation propRef &&
            propRef.Property.Name == "Value" &&
            propRef.Instance != null &&
            AttaxSymbols.InheritsFrom(propRef.Instance.Type, symbols.ObservableList1) &&
            MutatingListMethods.Contains(target.Name))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc013, inv.Syntax.GetLocation()));
        }

        // MMVC021: Presenters must not directly mutate model state
        if (containingType != null &&
            symbols.IsPresenter(containingType) &&
            inv.Instance != null &&
            !SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Mmvc021Id))
        {
            bool mutatesVar = symbols.ObservableVariable1 != null &&
                AttaxSymbols.InheritsFrom(inv.Instance.Type, symbols.ObservableVariable1) &&
                (target.Name == "Set" || target.Name == "ForceNotify");
            bool mutatesList = symbols.ObservableList1 != null &&
                AttaxSymbols.InheritsFrom(inv.Instance.Type, symbols.ObservableList1) &&
                (MutatingListMethods.Contains(target.Name) || target.Name == "ReplaceAll");

            if (mutatesVar || mutatesList)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc021,
                    inv.Syntax.GetLocation(),
                    containingType.Name,
                    DescribeModelMember(inv.Instance, target.Name)));
            }
        }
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
                DiagnosticIds.Mmvc003,
                decl.Syntax.GetLocation(),
                containingType.Name,
                presenterType.Name));
        }
    }

    private static void AnalyzeAssignment(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        IOperation? target = ctx.Operation switch
        {
            ISimpleAssignmentOperation simple => simple.Target,
            ICompoundAssignmentOperation compound => compound.Target,
            IIncrementOrDecrementOperation inc => inc.Target,
            _ => null
        };
        if (target == null)
            return;

        if (ctx.Operation is ISimpleAssignmentOperation &&
            symbols.ObservableList1 != null &&
            target is IPropertyReferenceOperation indexerRef &&
            indexerRef.Property.IsIndexer &&
            indexerRef.Instance is IPropertyReferenceOperation valueProp &&
            valueProp.Property.Name == "Value" &&
            valueProp.Instance != null &&
            AttaxSymbols.InheritsFrom(valueProp.Instance.Type, symbols.ObservableList1))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc013, ctx.Operation.Syntax.GetLocation()));
        }

        var containingType = ctx.ContainingSymbol.ContainingType;
        if (containingType == null || !symbols.IsPresenter(containingType))
            return;

        if (SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, DiagnosticIds.Mmvc021Id))
            return;

        if (target is IMemberReferenceOperation memRef && symbols.IsModel(memRef.Member.ContainingType))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Mmvc021,
                ctx.Operation.Syntax.GetLocation(),
                containingType.Name,
                $"{memRef.Member.ContainingType.Name}.{memRef.Member.Name}"));
            return;
        }

        if (target is IPropertyReferenceOperation propTarget && propTarget.Instance != null)
        {
            bool mutatesVar = propTarget.Property.Name == "Value" &&
                symbols.ObservableVariable1 != null &&
                AttaxSymbols.InheritsFrom(propTarget.Instance.Type, symbols.ObservableVariable1);
            bool mutatesList = propTarget.Property.IsIndexer &&
                symbols.ObservableList1 != null &&
                AttaxSymbols.InheritsFrom(propTarget.Instance.Type, symbols.ObservableList1);

            if (mutatesVar || mutatesList)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc021,
                    ctx.Operation.Syntax.GetLocation(),
                    containingType.Name,
                    DescribeModelMember(propTarget.Instance, propTarget.Property.Name)));
            }
        }
    }

    private static void AnalyzeConditionalAccess(SyntaxNodeAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Node is not ConditionalAccessExpressionSyntax cond)
            return;

        if (SuppressionHelper.HasAllowComment(cond, DiagnosticIds.Mmvc007Id))
            return;

        var typeInfo = ctx.SemanticModel.GetTypeInfo(cond.Expression, ctx.CancellationToken);
        var type = typeInfo.Type ?? typeInfo.ConvertedType;
        if (type != null && symbols.IsUnityObject(type))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Mmvc007,
                cond.OperatorToken.GetLocation(),
                type.Name));
        }
    }

    // `??` / `??=` on a UnityEngine.Object test reference nullness only, so a destroyed object is kept instead of the fallback.
    private static void AnalyzeCoalesce(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        IOperation? left = ctx.Operation switch
        {
            ICoalesceOperation c => c.Value,
            ICoalesceAssignmentOperation ca => ca.Target,
            _ => null
        };
        var type = left?.Type;
        if (type == null || !symbols.IsUnityObject(type))
            return;
        if (SuppressionHelper.HasAllowComment(ctx.Operation.Syntax, DiagnosticIds.Mmvc007Id))
            return;
        ctx.ReportDiagnostic(Diagnostic.Create(
            DiagnosticIds.Mmvc007,
            ctx.Operation.Syntax.GetLocation(),
            type.Name));
    }

    private static void AnalyzeNamedTypeMembers(SymbolAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || type.IsImplicitlyDeclared)
            return;
        if (type.TypeKind != TypeKind.Class && type.TypeKind != TypeKind.Struct)
            return;

        if (!symbols.IsPresenter(type))
        {
            CheckMmvc003TypeReferences(ctx, type, symbols);
        }

        if (type.TypeKind == TypeKind.Class && symbols.IsPresenter(type))
        {
            CheckMmvc004InitializePresenter(ctx, type);
            CheckMmvc011And012PresenterBindings(ctx, type, symbols);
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

    private static void CheckMmvc003TypeReferences(SymbolAnalysisContext ctx, INamedTypeSymbol ownerType, AttaxSymbols symbols)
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
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc003, loc, ownerType.Name, p.Name));
                }
            }
            else if (member is IPropertySymbol prop)
            {
                var p = FindPresenterType(prop.Type, symbols);
                if (p != null)
                {
                    var loc = prop.Locations.FirstOrDefault();
                    if (loc != null)
                        ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc003, loc, ownerType.Name, p.Name));
                }
                foreach (var param in prop.Parameters)
                {
                    var paramP = FindPresenterType(param.Type, symbols);
                    if (paramP != null)
                    {
                        var loc = param.Locations.FirstOrDefault();
                        if (loc != null)
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc003, loc, ownerType.Name, paramP.Name));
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
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc003, loc, ownerType.Name, retP.Name));
                    }
                }
                foreach (var param in method.Parameters)
                {
                    var p = FindPresenterType(param.Type, symbols);
                    if (p != null)
                    {
                        var loc = param.Locations.FirstOrDefault();
                        if (loc != null)
                            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc003, loc, ownerType.Name, p.Name));
                    }
                }
            }
        }
    }

    private static void CheckMmvc004InitializePresenter(SymbolAnalysisContext ctx, INamedTypeSymbol presenterType)
    {
        var initMethod = presenterType.GetMembers("InitializePresenter")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.Parameters.Length == 0 && !m.IsImplicitlyDeclared);

        if (initMethod == null || !initMethod.IsOverride)
            return;

        foreach (var declRef in initMethod.DeclaringSyntaxReferences)
        {
            if (declRef.GetSyntax(ctx.CancellationToken) is not MethodDeclarationSyntax methodSyntax)
                continue;

            var firstStatement = methodSyntax.Body?.Statements.FirstOrDefault();
            bool callsBaseFirst = firstStatement is ExpressionStatementSyntax exprStmt &&
                                  exprStmt.Expression is InvocationExpressionSyntax inv &&
                                  inv.Expression is MemberAccessExpressionSyntax ma &&
                                  ma.Expression is BaseExpressionSyntax &&
                                  ma.Name.Identifier.Text == "InitializePresenter";

            if (!callsBaseFirst)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Mmvc004,
                    methodSyntax.Identifier.GetLocation(),
                    presenterType.Name));
            }
        }
    }

    private static void CheckMmvc011And012PresenterBindings(SymbolAnalysisContext ctx, INamedTypeSymbol presenterType, AttaxSymbols symbols)
    {
        var modelType = symbols.GetPresenterModelType(presenterType);
        var logicType = symbols.GetPresenterLogicType(presenterType);

        foreach (var member in presenterType.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
                continue;

            if (member is IFieldSymbol field)
            {
                var autoBindAttr = GetAttribute(field, symbols.AutoBindAttribute, "AutoBind");
                var clickCmdAttr = GetAttribute(field, symbols.ClickCommandAttribute, "ClickCommand");

                if (clickCmdAttr != null)
                {
                    ValidateClickCommand(ctx, presenterType, field, clickCmdAttr, autoBindAttr != null, logicType, symbols);
                }

                if (autoBindAttr != null && modelType != null)
                {
                    ValidateAutoBind(ctx, presenterType, field, autoBindAttr, modelType, logicType, symbols);
                }
            }
            else if (member is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary)
            {
                var handlerAttr = GetAttribute(method, symbols.ObservableHandlerAttribute, "ObservableHandler");
                if (handlerAttr != null && modelType != null)
                {
                    ValidateObservableHandler(ctx, presenterType, method, handlerAttr, modelType, symbols);
                }
            }
        }
    }

    private static void ValidateAutoBind(
        SymbolAnalysisContext ctx,
        INamedTypeSymbol presenterType,
        IFieldSymbol field,
        AttributeData attr,
        INamedTypeSymbol modelType,
        INamedTypeSymbol? logicType,
        AttaxSymbols symbols)
    {
        var fieldName = attr.ConstructorArguments.FirstOrDefault().Value as string;
        var loc = attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken).GetLocation() ?? field.Locations.FirstOrDefault();
        if (loc == null) return;

        CheckNameofBindingArguments(ctx, "AutoBind", presenterType, field.Name, attr, checkCommandNamedArg: true);

        if (string.IsNullOrEmpty(fieldName))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[AutoBind] on '{presenterType.Name}.{field.Name}' must specify a non-empty model field name"));
            return;
        }

        var modelField = FindFieldInHierarchy(modelType, fieldName!);
        if (modelField == null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[AutoBind(\"{fieldName}\")] on '{presenterType.Name}.{field.Name}' targets missing field '{fieldName}' on '{modelType.Name}'"));
            return;
        }

        var valueType = GetObservableValueType(modelField.Type, symbols, out _);
        if (valueType == null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[AutoBind(\"{fieldName}\")] on '{presenterType.Name}.{field.Name}' targets '{modelType.Name}.{fieldName}' which is not an ObservableVariable<T> or ObservableList<T>"));
            return;
        }

        var commandArg = attr.NamedArguments.FirstOrDefault(na => na.Key == "Command").Value.Value as string;
        if (!string.IsNullOrEmpty(commandArg) && logicType != null)
        {
            var cmdMethod = logicType.GetMembers(commandArg!).OfType<IMethodSymbol>().FirstOrDefault(m =>
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnsVoid &&
                !m.IsAsync &&
                !m.IsGenericMethod &&
                m.Parameters.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, valueType));

            if (cmdMethod == null)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[AutoBind(..., Command = \"{commandArg}\")] on '{presenterType.Name}.{field.Name}' requires 'public void {commandArg}({valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)})' on '{logicType.Name}'"));
            }
        }
    }

    private static void ValidateObservableHandler(
        SymbolAnalysisContext ctx,
        INamedTypeSymbol presenterType,
        IMethodSymbol method,
        AttributeData attr,
        INamedTypeSymbol modelType,
        AttaxSymbols symbols)
    {
        var fieldName = attr.ConstructorArguments.FirstOrDefault().Value as string;
        var loc = attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken).GetLocation() ?? method.Locations.FirstOrDefault();
        if (loc == null) return;

        CheckNameofBindingArguments(ctx, "ObservableHandler", presenterType, method.Name, attr, checkCommandNamedArg: false);

        if (string.IsNullOrEmpty(fieldName))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler] on '{presenterType.Name}.{method.Name}' must specify a non-empty model field name"));
            return;
        }

        var modelField = FindFieldInHierarchy(modelType, fieldName!);
        if (modelField == null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler(\"{fieldName}\")] on '{presenterType.Name}.{method.Name}' targets missing field '{fieldName}' on '{modelType.Name}'"));
            return;
        }

        // ObservableEvent<T>: () or (T); never replayed, so InvokeOnBind is a binding error.
        if (modelField.Type is INamedTypeSymbol eventType &&
            symbols.ObservableEvent1 != null &&
            SymbolEqualityComparer.Default.Equals(eventType.OriginalDefinition, symbols.ObservableEvent1))
        {
            var payload = eventType.TypeArguments[0];
            bool validEventSig = method.Parameters.Length == 0 ||
                                 (method.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, payload));
            if (!validEventSig)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler(\"{fieldName}\")] method '{presenterType.Name}.{method.Name}' must take () or ({payload.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}) for '{modelField.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'"));
            }
            else if (attr.NamedArguments.Any(na => na.Key == "InvokeOnBind" && na.Value.Value is true))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler(\"{fieldName}\", InvokeOnBind = true)] on '{presenterType.Name}.{method.Name}': ObservableEvent fields are never replayed on bind; remove InvokeOnBind"));
            }
            return;
        }

        var valueType = GetObservableValueType(modelField.Type, symbols, out bool isList);
        if (valueType == null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler(\"{fieldName}\")] on '{presenterType.Name}.{method.Name}' targets '{modelType.Name}.{fieldName}' which is not an ObservableVariable<T> or ObservableList<T>"));
            return;
        }

        bool validSig = method.Parameters.Length == 0;
        if (!validSig && !isList)
        {
            validSig = (method.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, valueType)) ||
                       (method.Parameters.Length == 2 &&
                        SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, valueType) &&
                        SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, valueType));
        }
        else if (!validSig && isList)
        {
            validSig = method.Parameters.Length == 1 || method.Parameters.Length == 2;
        }

        if (!validSig)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc011, loc, $"[ObservableHandler(\"{fieldName}\")] method '{presenterType.Name}.{method.Name}' has an incompatible parameter signature for '{modelField.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'"));
        }
    }

    private static void ValidateClickCommand(
        SymbolAnalysisContext ctx,
        INamedTypeSymbol presenterType,
        IFieldSymbol field,
        AttributeData attr,
        bool hasAutoBind,
        INamedTypeSymbol? logicType,
        AttaxSymbols symbols)
    {
        var loc = attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken).GetLocation() ?? field.Locations.FirstOrDefault();
        if (loc == null) return;

        CheckNameofBindingArguments(ctx, "ClickCommand", presenterType, field.Name, attr, checkCommandNamedArg: false);

        if (symbols.UnityButton != null && !SymbolEqualityComparer.Default.Equals(field.Type, symbols.UnityButton))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc012, loc, $"[ClickCommand] on '{presenterType.Name}.{field.Name}' must be placed on a UnityEngine.UI.Button field"));
            return;
        }

        if (hasAutoBind)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc012, loc, $"[ClickCommand] on '{presenterType.Name}.{field.Name}' cannot be combined with [AutoBind]"));
            return;
        }

        var methodName = attr.ConstructorArguments.FirstOrDefault().Value as string;
        if (string.IsNullOrEmpty(methodName) || logicType == null)
            return;

        var targetMethod = logicType.GetMembers(methodName!).OfType<IMethodSymbol>().FirstOrDefault(m =>
            m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnsVoid &&
            !m.IsAsync &&
            !m.IsGenericMethod &&
            m.Parameters.Length == 0);

        if (targetMethod == null)
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc012, loc, $"[ClickCommand(\"{methodName}\")] on '{presenterType.Name}.{field.Name}' requires 'public void {methodName}()' on '{logicType.Name}'"));
            return;
        }

        if (!SuppressionHelper.HasAttribute(targetMethod, symbols.PreserveAttribute, "Preserve"))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(DiagnosticIds.Mmvc012, loc, $"[ClickCommand(\"{methodName}\")] target '{logicType.Name}.{methodName}()' must be decorated with [Preserve] for IL2CPP"));
        }
    }

    private static AttributeData? GetAttribute(ISymbol symbol, INamedTypeSymbol? attrType, string fallbackName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attrType != null && SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attrType))
                return attr;

            var name = attr.AttributeClass?.Name;
            if (name != null && (name == fallbackName || name == fallbackName + "Attribute"))
                return attr;
        }
        return null;
    }

    private static IFieldSymbol? FindFieldInHierarchy(INamedTypeSymbol type, string fieldName)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var field = current.GetMembers(fieldName).OfType<IFieldSymbol>().FirstOrDefault();
            if (field != null)
                return field;
        }
        return null;
    }

    private static ITypeSymbol? GetObservableValueType(ITypeSymbol fieldType, AttaxSymbols symbols, out bool isList)
    {
        isList = false;
        if (fieldType is not INamedTypeSymbol named || named.TypeArguments.Length != 1)
            return null;

        if (symbols.ObservableVariable1 != null &&
            SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, symbols.ObservableVariable1))
            return named.TypeArguments[0];

        if (symbols.ObservableList1 != null &&
            SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, symbols.ObservableList1))
        {
            isList = true;
            return named.TypeArguments[0];
        }

        return null;
    }

    private static void CheckNameofBindingArguments(
        SymbolAnalysisContext ctx,
        string attrName,
        INamedTypeSymbol presenterType,
        string memberName,
        AttributeData attr,
        bool checkCommandNamedArg)
    {
        if (attr.ApplicationSyntaxReference?.GetSyntax(ctx.CancellationToken) is not AttributeSyntax attrSyntax ||
            attrSyntax.ArgumentList == null ||
            SuppressionHelper.HasAllowComment(attrSyntax, DiagnosticIds.Mmvc020Id))
        {
            return;
        }

        bool checkedPositional = false;
        foreach (var arg in attrSyntax.ArgumentList.Arguments)
        {
            if (arg.NameEquals != null)
            {
                if (checkCommandNamedArg &&
                    arg.NameEquals.Name.Identifier.ValueText == "Command" &&
                    !IsNameofExpression(arg.Expression))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Mmvc020,
                        arg.GetLocation(),
                        attrName,
                        presenterType.Name,
                        memberName,
                        "Command"));
                }
                continue;
            }

            if (!checkedPositional)
            {
                checkedPositional = true;
                if (!IsNameofExpression(arg.Expression))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Mmvc020,
                        arg.GetLocation(),
                        attrName,
                        presenterType.Name,
                        memberName,
                        attrName == "ClickCommand" ? "methodName" : "fieldName"));
                }
            }
        }
    }

    private static bool IsNameofExpression(ExpressionSyntax expr) =>
        expr is InvocationExpressionSyntax inv &&
        inv.Expression is IdentifierNameSyntax id &&
        id.Identifier.ValueText == "nameof";

    private static string DescribeModelMember(IOperation instance, string memberName)
    {
        if (instance is IMemberReferenceOperation mem)
            return $"{mem.Member.ContainingType?.Name ?? instance.Type?.Name}.{mem.Member.Name}.{memberName}";
        return $"{instance.Type?.Name ?? "Model"}.{memberName}";
    }
}
