using System;
using Microsoft.CodeAnalysis;

namespace Attax.Analyzers;

public static class SuppressionHelper
{
    public static bool HasAllowComment(SyntaxNode node, string ruleId)
    {
        var token = node.GetFirstToken();
        if (HasCommentInTrivia(token.LeadingTrivia, ruleId))
            return true;

        var lineSpan = node.GetLocation().GetLineSpan();
        var line = lineSpan.StartLinePosition.Line;
        var text = node.SyntaxTree.GetText();
        if (line >= 0 && line < text.Lines.Count)
        {
            if (ContainsAllowMarker(text.Lines[line].ToString(), ruleId))
                return true;

            if (line > 0 && ContainsAllowMarker(text.Lines[line - 1].ToString(), ruleId))
                return true;
        }
        return false;
    }

    private static bool HasCommentInTrivia(SyntaxTriviaList triviaList, string ruleId)
    {
        foreach (var trivia in triviaList)
        {
            if (trivia.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SingleLineCommentTrivia) ||
                trivia.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.MultiLineCommentTrivia))
            {
                if (ContainsAllowMarker(trivia.ToString(), ruleId))
                    return true;
            }
        }
        return false;
    }

    private static bool ContainsAllowMarker(string text, string ruleId) =>
        text.IndexOf($"attax-analyzer: allow {ruleId}", StringComparison.OrdinalIgnoreCase) >= 0 ||
        text.IndexOf($"mmvc-guard: allow {ruleId}", StringComparison.OrdinalIgnoreCase) >= 0;

    public static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? attributeSymbol, string fallbackName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attributeSymbol != null && SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attributeSymbol))
                return true;

            var name = attr.AttributeClass?.Name;
            if (name != null && (name == fallbackName || name == fallbackName + "Attribute"))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true if <paramref name="symbol"/> carries a <c>[SuppressMessage(category, checkId)]</c>
    /// attribute whose <c>checkId</c> (before any <c>:</c> separator) matches <paramref name="ruleId"/>.
    /// Used for rules whose diagnostic location is at a usage site rather than the symbol declaration (e.g. ATTAX012).
    /// </summary>
    public static bool IsSuppressedOnSymbol(ISymbol? symbol, string ruleId)
    {
        if (symbol == null)
            return false;

        foreach (var attr in symbol.GetAttributes())
        {
            var attrName = attr.AttributeClass?.Name;
            if (attrName is not ("SuppressMessageAttribute" or "SuppressMessage"))
                continue;

            if (attr.ConstructorArguments.Length >= 2 &&
                attr.ConstructorArguments[1].Value is string checkId &&
                MatchesRuleId(checkId, ruleId))
            {
                return true;
            }
        }
        return false;
    }

    private static bool MatchesRuleId(string checkId, string ruleId)
    {
        var colon = checkId.IndexOf(':');
        var id = colon >= 0 ? checkId.Substring(0, colon) : checkId;
        return string.Equals(id.Trim(), ruleId, StringComparison.OrdinalIgnoreCase);
    }
}
