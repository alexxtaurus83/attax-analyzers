using System;

/// <summary>
/// Copy this file into your Unity project (for example Assets/Scripts/Base/AttaxAnalyzerMarkers.cs).
/// Marker attributes are matched by simple name across assemblies by Attax.Analyzers.
/// Do NOT decorate these attributes with [Conditional] — they must remain in assembly metadata.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class LocalizedTextAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class AvoidInPresenterInitAttribute : Attribute
{
}
