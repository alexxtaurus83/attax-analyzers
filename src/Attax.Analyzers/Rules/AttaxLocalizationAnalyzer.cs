using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Attax.Analyzers.Rules;

/// <summary>
/// ATTAX012: Flags hardcoded prose string literals assigned directly to configured text components
/// (e.g. <c>TMP_Text.text</c>), <c>ObservableVariable&lt;string&gt;.Value</c> / <c>.Set(...)</c>,
/// or parameters/properties/fields decorated with <c>[LocalizedText]</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AttaxLocalizationAnalyzer : DiagnosticAnalyzer
{
    private const string LocalizedTextMarker = "LocalizedText";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticIds.Attax012);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compCtx =>
        {
            if (!AttaxSymbols.TryCreate(compCtx.Compilation, compCtx.Options, out var symbols) || symbols == null)
                return;

            compCtx.RegisterOperationAction(opCtx => AnalyzeSimpleAssignment(opCtx, symbols), OperationKind.SimpleAssignment);
            compCtx.RegisterOperationAction(opCtx => AnalyzeInvocation(opCtx, symbols), OperationKind.Invocation);
            compCtx.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        });
    }

    private static void AnalyzeSimpleAssignment(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not ISimpleAssignmentOperation assign) return;
        if (SuppressionHelper.HasAllowComment(assign.Syntax, DiagnosticIds.Attax012Id)) return;

        string? targetName = null;
        if (assign.Target is IPropertyReferenceOperation propRef)
        {
            var prop = propRef.Property;
            if (prop.Name == "text" && symbols.IsTextComponent(prop.ContainingType))
            {
                targetName = $"{prop.ContainingType.Name}.text";
            }
            else if (prop.Name == "Value" && IsStringObservableVariable(prop.ContainingType, symbols))
            {
                if (IsSuppressedInstance(propRef.Instance)) return;
                targetName = "ObservableVariable<string>.Value";
            }
            else if (HasLocalizedTextMarker(prop))
            {
                if (SuppressionHelper.IsSuppressedOnSymbol(prop, DiagnosticIds.Attax012Id)) return;
                targetName = $"{prop.ContainingType?.Name}.{prop.Name}";
            }
        }
        else if (assign.Target is IFieldReferenceOperation fieldRef && HasLocalizedTextMarker(fieldRef.Field))
        {
            if (SuppressionHelper.IsSuppressedOnSymbol(fieldRef.Field, DiagnosticIds.Attax012Id)) return;
            targetName = $"{fieldRef.Field.ContainingType?.Name}.{fieldRef.Field.Name}";
        }

        if (targetName == null) return;
        CheckValueExpression(ctx, assign.Value, targetName);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext ctx, AttaxSymbols symbols)
    {
        if (ctx.Operation is not IInvocationOperation inv) return;
        if (SuppressionHelper.HasAllowComment(inv.Syntax, DiagnosticIds.Attax012Id)) return;

        var method = inv.TargetMethod;
        if (method.Name == "Set" && IsStringObservableVariable(method.ContainingType, symbols) && inv.Arguments.Length >= 1)
        {
            if (IsSuppressedInstance(inv.Instance)) return;
            CheckValueExpression(ctx, inv.Arguments[0].Value, "ObservableVariable<string>.Set");
            return;
        }

        var containing = method.ContainingType?.Name;
        foreach (var arg in inv.Arguments)
        {
            if (arg.Parameter != null && HasLocalizedTextMarker(arg.Parameter))
            {
                CheckValueExpression(ctx, arg.Value, $"{containing}.{method.Name}({arg.Parameter.Name})");
            }
        }
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext ctx)
    {
        if (ctx.Operation is not IObjectCreationOperation creation) return;
        if (SuppressionHelper.HasAllowComment(creation.Syntax, DiagnosticIds.Attax012Id)) return;

        var typeName = creation.Type?.Name;
        foreach (var arg in creation.Arguments)
        {
            if (arg.Parameter != null && HasLocalizedTextMarker(arg.Parameter))
            {
                CheckValueExpression(ctx, arg.Value, $"{typeName}({arg.Parameter.Name})");
            }
        }
        // Note: object-initializer assignments are reported via AnalyzeSimpleAssignment (OperationKind.SimpleAssignment).
    }

    private static void CheckValueExpression(OperationAnalysisContext ctx, IOperation? valueOp, string targetName)
    {
        if (valueOp == null) return;
        if (valueOp is IConversionOperation conv) valueOp = conv.Operand;

        if (valueOp is IConditionalOperation cond)
        {
            CheckValueExpression(ctx, cond.WhenTrue, targetName);
            CheckValueExpression(ctx, cond.WhenFalse, targetName);
            return;
        }

        if (valueOp is IInterpolatedStringOperation interp)
        {
            foreach (var part in interp.Parts)
            {
                if (part is IInterpolatedStringTextOperation textPart &&
                    IsUserProseLiteral(textPart.Text.ConstantValue.Value as string))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticIds.Attax012,
                        valueOp.Syntax.GetLocation(),
                        $"$\"{textPart.Text.ConstantValue.Value}\"",
                        targetName));
                    return;
                }
            }
            return;
        }

        if (valueOp.ConstantValue.HasValue && valueOp.ConstantValue.Value is string s && IsUserProseLiteral(s))
        {
            ctx.ReportDiagnostic(Diagnostic.Create(
                DiagnosticIds.Attax012,
                valueOp.Syntax.GetLocation(),
                $"\"{s}\"",
                targetName));
        }
    }

    private static bool IsSuppressedInstance(IOperation? instance)
    {
        if (instance is IFieldReferenceOperation fieldRef)
            return SuppressionHelper.IsSuppressedOnSymbol(fieldRef.Field, DiagnosticIds.Attax012Id);

        if (instance is IPropertyReferenceOperation propRef)
            return SuppressionHelper.IsSuppressedOnSymbol(propRef.Property, DiagnosticIds.Attax012Id);

        return false;
    }

    private static bool HasLocalizedTextMarker(ISymbol symbol) =>
        SuppressionHelper.HasAttribute(symbol, null, LocalizedTextMarker);

    private static bool IsStringObservableVariable(INamedTypeSymbol? type, AttaxSymbols symbols)
    {
        if (type == null || symbols.ObservableVariable1 == null) return false;
        if (!SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, symbols.ObservableVariable1)) return false;
        return type.TypeArguments.Length == 1 && type.TypeArguments[0].SpecialType == SpecialType.System_String;
    }

    public static bool IsUserProseLiteral(string? s)
    {
        if (s == null || string.IsNullOrWhiteSpace(s)) return false;
        var trimmed = s.Trim();
        if (trimmed.Length <= 1) return false;

        // Ignore placeholders / tokens / format strings / URLs / numeric templates
        if (trimmed is "0%" or "100%" or "00:00" or "—" or "--" or "OK" or "VS" or "BC" or "X") return false;
        if (trimmed.StartsWith("{", StringComparison.Ordinal) && trimmed.EndsWith("}", StringComparison.Ordinal)) return false;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

        // Must contain at least one word-like letter sequence of length >= 2 (ASCII or Cyrillic)
        int run = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (char.IsLetter(c))
            {
                run++;
                if (run >= 2) return true;
            }
            else
            {
                run = 0;
            }
        }
        return false;
    }
}
