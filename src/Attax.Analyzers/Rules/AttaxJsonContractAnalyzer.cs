using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

/// <summary>
/// ATTAX013: Flags Newtonsoft.Json and SignalR HubConnection serialization/deserialization calls
/// whose root or nested project-owned contract types lack <c>[Newtonsoft.Json.JsonObject]</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxJsonContractAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticIds.Attax013);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            var jsonObjectAttr = symbols.FindJsonType("JsonObjectAttribute");
            var jsonIgnoreAttr = symbols.FindJsonType("JsonIgnoreAttribute");
            var jsonPropertyAttr = symbols.FindJsonType("JsonPropertyAttribute");
            var nonSerializedAttr = symbols.NonSerializedAttribute;
            var jsonConvert = symbols.FindJsonType("JsonConvert");
            var jToken = symbols.FindJsonType("JToken");
            var hubExtensions = symbols.FindSignalRType("HubConnectionExtensions");

            if (jsonObjectAttr == null)
                return;
            if (jsonConvert == null && jToken == null && hubExtensions == null)
                return;

            compCtx.RegisterOperationAction(
                opCtx => AnalyzeInvocation(opCtx, symbols.Config, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, jsonConvert, jToken, hubExtensions),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext ctx,
        AttaxConfig config,
        INamedTypeSymbol jsonObjectAttr,
        INamedTypeSymbol? jsonIgnoreAttr,
        INamedTypeSymbol? jsonPropertyAttr,
        INamedTypeSymbol? nonSerializedAttr,
        INamedTypeSymbol? jsonConvert,
        INamedTypeSymbol? jToken,
        INamedTypeSymbol? hubExtensions)
    {
        if (ctx.Operation is not IInvocationOperation inv) return;
        if (SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax013Id)) return;

        var method = inv.TargetMethod;
        var containingType = method.ContainingType;
        if (containingType == null) return;

        var roots = new List<ITypeSymbol>();
        string? callLabel = null;

        if (jsonConvert != null && SymbolEqualityComparer.Default.Equals(containingType, jsonConvert))
        {
            if (method.Name == "SerializeObject" && inv.Arguments.Length >= 1)
            {
                var argType = UnwrapExpressionType(inv.Arguments[0].Value);
                if (argType != null)
                {
                    roots.Add(argType);
                    callLabel = "JsonConvert.SerializeObject";
                }
            }
            else if (method.Name == "DeserializeObject")
            {
                if (method.IsGenericMethod && method.TypeArguments.Length >= 1)
                {
                    roots.Add(method.TypeArguments[0]);
                    callLabel = "JsonConvert.DeserializeObject";
                }
                else if (inv.Arguments.Length >= 2)
                {
                    var typeArg = ExtractTypeOfOperand(inv.Arguments[1].Value);
                    if (typeArg != null)
                    {
                        roots.Add(typeArg);
                        callLabel = "JsonConvert.DeserializeObject";
                    }
                }
            }
        }
        else if (jToken != null && method.Name == "ToObject" && IsOrDerivesFrom(containingType, jToken))
        {
            if (method.IsGenericMethod && method.TypeArguments.Length >= 1)
            {
                roots.Add(method.TypeArguments[0]);
                callLabel = $"{containingType.Name}.ToObject";
            }
            else if (inv.Arguments.Length >= 1)
            {
                var typeArg = ExtractTypeOfOperand(inv.Arguments[0].Value);
                if (typeArg != null)
                {
                    roots.Add(typeArg);
                    callLabel = $"{containingType.Name}.ToObject";
                }
            }
        }
        else if (hubExtensions != null && SymbolEqualityComparer.Default.Equals(containingType, hubExtensions))
        {
            if (method.Name == "InvokeAsync")
            {
                if (method.IsGenericMethod)
                {
                    foreach (var ta in method.TypeArguments)
                        roots.Add(ta);
                }
                // Skip arg 0 (HubConnection) and arg 1 (methodName string)
                var startIndex = method.IsExtensionMethod ? 1 : 2;
                for (var i = startIndex; i < inv.Arguments.Length; i++)
                {
                    var pName = inv.Arguments[i].Parameter?.Name;
                    if (pName is "methodName" or "cancellationToken" or "connection")
                        continue;
                    var argType = UnwrapExpressionType(inv.Arguments[i].Value);
                    if (argType != null)
                        roots.Add(argType);
                }
                if (roots.Count > 0)
                    callLabel = "HubConnection.InvokeAsync";
            }
            else if (method.Name == "On" && method.IsGenericMethod && method.TypeArguments.Length > 0)
            {
                foreach (var ta in method.TypeArguments)
                    roots.Add(ta);
                callLabel = "HubConnection.On";
            }
        }

        if (callLabel == null || roots.Count == 0) return;

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var reported = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var root in roots)
        {
            CheckTypeRecursive(ctx, config, inv.Syntax.GetLocation(), callLabel, root, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, visited, reported);
        }
    }

    private static void CheckTypeRecursive(
        OperationAnalysisContext ctx,
        AttaxConfig config,
        Location location,
        string callLabel,
        ITypeSymbol type,
        INamedTypeSymbol jsonObjectAttr,
        INamedTypeSymbol? jsonIgnoreAttr,
        INamedTypeSymbol? jsonPropertyAttr,
        INamedTypeSymbol? nonSerializedAttr,
        HashSet<ITypeSymbol> visited,
        HashSet<ITypeSymbol> reported)
    {
        if (type is IArrayTypeSymbol arrayType)
        {
            CheckTypeRecursive(ctx, config, location, callLabel, arrayType.ElementType, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, visited, reported);
            return;
        }

        if (type is not INamedTypeSymbol named)
            return;

        if (!visited.Add(named))
            return;

        if (named.TypeKind == TypeKind.Error || named.TypeKind == TypeKind.TypeParameter || named.TypeKind == TypeKind.Enum || named.TypeKind == TypeKind.Delegate)
            return;

        // Always unwrap generic type arguments (List<T>, Dictionary<K, V>, Nullable<T>, HubResponse<T>, etc.)
        if (named.IsGenericType)
        {
            foreach (var typeArg in named.TypeArguments)
            {
                CheckTypeRecursive(ctx, config, location, callLabel, typeArg, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, visited, reported);
            }
        }

        if (named.TypeKind != TypeKind.Class && named.TypeKind != TypeKind.Struct)
            return;

        if (!IsTypeInScope(named, ctx.Compilation, config))
            return;

        // Skip framework-like generic wrappers or open generic definitions without concrete usage
        if (named.IsUnboundGenericType || named.IsAnonymousType)
            return;

        var originalDef = named.OriginalDefinition;
        if (!HasAttribute(named, jsonObjectAttr) && !HasAttribute(originalDef, jsonObjectAttr))
        {
            if (reported.Add(originalDef))
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticIds.Attax013,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    callLabel));
            }
        }

        // Recurse into serialized instance fields and properties
        foreach (var member in named.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                continue;

            if (HasAttribute(member, jsonIgnoreAttr) || HasAttribute(member, nonSerializedAttr))
                continue;

            if (member is IFieldSymbol field)
            {
                if (field.IsConst)
                    continue;
                if (field.DeclaredAccessibility != Accessibility.Public && !HasAttribute(field, jsonPropertyAttr))
                    continue;
                CheckTypeRecursive(ctx, config, location, callLabel, field.Type, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, visited, reported);
            }
            else if (member is IPropertySymbol prop)
            {
                if (prop.IsIndexer || prop.GetMethod == null)
                    continue;
                if (prop.DeclaredAccessibility != Accessibility.Public && !HasAttribute(prop, jsonPropertyAttr))
                    continue;
                CheckTypeRecursive(ctx, config, location, callLabel, prop.Type, jsonObjectAttr, jsonIgnoreAttr, jsonPropertyAttr, nonSerializedAttr, visited, reported);
            }
        }
    }

    private static ITypeSymbol? UnwrapExpressionType(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }
        return op.Type;
    }

    private static ITypeSymbol? ExtractTypeOfOperand(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }
        return op is ITypeOfOperation typeOf ? typeOf.TypeOperand : null;
    }

    private static bool IsOrDerivesFrom(INamedTypeSymbol type, INamedTypeSymbol target)
    {
        for (INamedTypeSymbol? cur = type; cur != null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, target))
                return true;
        }
        return false;
    }

    private static bool IsTypeInScope(INamedTypeSymbol type, Compilation compilation, AttaxConfig config)
    {
        if (type.SpecialType != SpecialType.None)
            return false;

        // Source-declared types (current compilation or CompilationReference): check their file path against ATTAX013 scope.
        var hasSourceRef = false;
        foreach (var syntaxRef in type.DeclaringSyntaxReferences)
        {
            hasSourceRef = true;
            var filePath = syntaxRef.SyntaxTree?.FilePath;
            if (!string.IsNullOrEmpty(filePath) &&
                config.TryGetRelativePath(filePath!, out var rel) &&
                config.IsInScope(DiagnosticIds.Attax013Id, rel))
            {
                return true;
            }
        }

        if (hasSourceRef)
            return false;

        // Metadata-referenced types (e.g. precompiled plugin DLLs under Assets/Plugins/...):
        // require a concrete ConfigDirectory so system/runtime DLLs outside the project never match.
        if (!string.IsNullOrEmpty(config.ConfigDirectory) && type.ContainingAssembly != null)
        {
            var metaRef = compilation.GetMetadataReference(type.ContainingAssembly);
            if (metaRef is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath))
            {
                if (config.TryGetRelativePath(pe.FilePath!, out var rel) &&
                    config.IsInScope(DiagnosticIds.Attax013Id, rel))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? attributeType)
    {
        if (attributeType == null) return false;
        foreach (var attr in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attributeType))
                return true;
        }
        return false;
    }
}
