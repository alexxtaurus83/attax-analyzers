using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Attax.Analyzers;

public sealed class AttaxSymbols
{
    public AttaxConfig Config { get; }
    public INamedTypeSymbol? BaseObservableDataModel { get; }
    public INamedTypeSymbol? IObservablePresenter { get; }
    public INamedTypeSymbol? BaseObservablePresenter1 { get; }
    public INamedTypeSymbol? ObservablePresenterWithLogic2 { get; }
    public INamedTypeSymbol? BaseLogic { get; }
    public INamedTypeSymbol? BaseLogic2 { get; }
    public INamedTypeSymbol? ISharedSingleton { get; }
    public INamedTypeSymbol? LoaderWithModel1 { get; }
    public INamedTypeSymbol? ObservableVariable1 { get; }
    public INamedTypeSymbol? ObservableList1 { get; }
    public INamedTypeSymbol? NonSavedAttribute { get; }
    public INamedTypeSymbol? AutoBindAttribute { get; }
    public INamedTypeSymbol? ObservableHandlerAttribute { get; }
    public INamedTypeSymbol? ClickCommandAttribute { get; }
    public INamedTypeSymbol? AutoStaticsCleanupAttribute { get; }
    public INamedTypeSymbol? NoAutoStaticsCleanupAttribute { get; }
    public INamedTypeSymbol? StaticByDesignAttribute { get; }
    public INamedTypeSymbol? RequireComponentAttribute { get; }
    public INamedTypeSymbol? Services { get; }
    public INamedTypeSymbol? UnityObject { get; }
    public INamedTypeSymbol? MonoBehaviour { get; }
    public INamedTypeSymbol? UnityGameObject { get; }
    public INamedTypeSymbol? UnityComponent { get; }
    public INamedTypeSymbol? UnityInput { get; }
    public INamedTypeSymbol? UnityButton { get; }
    public INamedTypeSymbol? PreserveAttribute { get; }
    public INamedTypeSymbol? ObservableEvent1 { get; }
    public INamedTypeSymbol? NotifyOnSameValueAttribute { get; }
    public INamedTypeSymbol? IMmvcEvent { get; }
    public INamedTypeSymbol? EventHandlerAttribute { get; }
    public INamedTypeSymbol? AllowNullGuardAttribute { get; }
    public INamedTypeSymbol? SerializeFieldAttribute { get; }
    public INamedTypeSymbol? NonSerializedAttribute { get; }
    public INamedTypeSymbol? SystemTask { get; }
    public INamedTypeSymbol? SystemTask1 { get; }
    public INamedTypeSymbol? TaskAwaiter { get; }
    public INamedTypeSymbol? TaskAwaiter1 { get; }
    public INamedTypeSymbol? ConfiguredTaskAwaiter { get; }
    public INamedTypeSymbol? ConfiguredTaskAwaiter1 { get; }

    public ImmutableArray<INamedTypeSymbol> TweenTypes { get; }
    public ImmutableArray<string> TweenNamespaces { get; }
    public ImmutableArray<INamedTypeSymbol> TextComponentTypes { get; }
    public ImmutableArray<INamedTypeSymbol> JsonTypes { get; }
    public ImmutableArray<INamedTypeSymbol> SignalRTypes { get; }

    public bool HasMmvcFramework => BaseObservableDataModel != null;

    private AttaxSymbols(Compilation compilation, AttaxConfig config)
    {
        Config = config;
        BaseObservableDataModel = compilation.GetTypeByMetadataName("SavableObservable.BaseObservableDataModel");
        IObservablePresenter = compilation.GetTypeByMetadataName("SavableObservable.IObservablePresenter");
        BaseObservablePresenter1 = compilation.GetTypeByMetadataName("SavableObservable.BaseObservablePresenter`1");
        ObservablePresenterWithLogic2 = compilation.GetTypeByMetadataName("SavableObservable.ObservablePresenterWithLogic`2");
        BaseLogic = compilation.GetTypeByMetadataName("SavableObservable.BaseLogic");
        BaseLogic2 = compilation.GetTypeByMetadataName("SavableObservable.BaseLogic`2");
        ISharedSingleton = compilation.GetTypeByMetadataName("SavableObservable.ISharedSingleton");
        LoaderWithModel1 = compilation.GetTypeByMetadataName("SavableObservable.LoaderWithModel`1");
        ObservableVariable1 = compilation.GetTypeByMetadataName("SavableObservable.ObservableVariable`1");
        ObservableList1 = compilation.GetTypeByMetadataName("SavableObservable.ObservableList`1");
        NonSavedAttribute = compilation.GetTypeByMetadataName("SavableObservable.NonSavedAttribute");
        AutoBindAttribute = compilation.GetTypeByMetadataName("SavableObservable.AutoBindAttribute");
        ObservableHandlerAttribute = compilation.GetTypeByMetadataName("SavableObservable.ObservableHandlerAttribute");
        ClickCommandAttribute = compilation.GetTypeByMetadataName("SavableObservable.ClickCommandAttribute");
        AutoStaticsCleanupAttribute = compilation.GetTypeByMetadataName("SavableObservable.AutoStaticsCleanupAttribute");
        NoAutoStaticsCleanupAttribute = compilation.GetTypeByMetadataName("SavableObservable.NoAutoStaticsCleanupAttribute");
        StaticByDesignAttribute = compilation.GetTypeByMetadataName("StaticByDesignAttribute")
            ?? compilation.GetTypeByMetadataName("SavableObservable.StaticByDesignAttribute");
        RequireComponentAttribute = compilation.GetTypeByMetadataName("UnityEngine.RequireComponent");
        Services = compilation.GetTypeByMetadataName("SavableObservable.Services");
        UnityObject = compilation.GetTypeByMetadataName("UnityEngine.Object");
        MonoBehaviour = compilation.GetTypeByMetadataName("UnityEngine.MonoBehaviour");
        UnityGameObject = compilation.GetTypeByMetadataName("UnityEngine.GameObject");
        UnityComponent = compilation.GetTypeByMetadataName("UnityEngine.Component");
        UnityInput = compilation.GetTypeByMetadataName("UnityEngine.Input");
        UnityButton = compilation.GetTypeByMetadataName("UnityEngine.UI.Button");
        PreserveAttribute = compilation.GetTypeByMetadataName("UnityEngine.Scripting.PreserveAttribute");
        ObservableEvent1 = compilation.GetTypeByMetadataName("SavableObservable.ObservableEvent`1");
        NotifyOnSameValueAttribute = compilation.GetTypeByMetadataName("SavableObservable.NotifyOnSameValueAttribute");
        IMmvcEvent = compilation.GetTypeByMetadataName("SavableObservable.IMmvcEvent");
        EventHandlerAttribute = compilation.GetTypeByMetadataName("SavableObservable.EventHandlerAttribute");
        AllowNullGuardAttribute = compilation.GetTypeByMetadataName("SavableObservable.AllowNullGuardAttribute");
        SerializeFieldAttribute = compilation.GetTypeByMetadataName("UnityEngine.SerializeField");
        NonSerializedAttribute = compilation.GetTypeByMetadataName("System.NonSerializedAttribute");
        SystemTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        SystemTask1 = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        TaskAwaiter = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.TaskAwaiter");
        TaskAwaiter1 = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.TaskAwaiter`1");
        ConfiguredTaskAwaiter = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter");
        ConfiguredTaskAwaiter1 = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter");

        TweenTypes = ResolveTypes(compilation, config.Libraries.Tween);
        var tweenNs = ImmutableArray.CreateBuilder<string>();
        var seenNs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tweenType in TweenTypes)
        {
            var ns = tweenType.ContainingNamespace?.ToDisplayString();
            if (!string.IsNullOrEmpty(ns) && seenNs.Add(ns!))
                tweenNs.Add(ns!);
        }
        TweenNamespaces = tweenNs.ToImmutable();

        TextComponentTypes = ResolveTypes(compilation, config.Libraries.TextComponent);
        JsonTypes = ResolveTypes(compilation, config.Libraries.Json);
        SignalRTypes = ResolveTypes(compilation, config.Libraries.SignalR);
    }

    private static ImmutableArray<INamedTypeSymbol> ResolveTypes(Compilation compilation, ImmutableArray<string> metadataNames)
    {
        if (metadataNames.IsEmpty)
            return ImmutableArray<INamedTypeSymbol>.Empty;

        var builder = ImmutableArray.CreateBuilder<INamedTypeSymbol>(metadataNames.Length);
        foreach (var name in metadataNames)
        {
            var resolved = compilation.GetTypeByMetadataName(name);
            if (resolved != null)
                builder.Add(resolved);
        }
        return builder.ToImmutable();
    }

    public static bool TryCreate(Compilation compilation, AnalyzerOptions? options, out AttaxSymbols? symbols)
    {
        symbols = null;
        if (!AttaxConfig.TryLoad(options, out var config, out _) || config == null)
            return false;

        symbols = new AttaxSymbols(compilation, config);
        return true;
    }

    public bool IsTweenNamespace(string? ns)
    {
        if (string.IsNullOrEmpty(ns) || TweenNamespaces.IsEmpty)
            return false;

        foreach (var prefix in TweenNamespaces)
        {
            if (string.Equals(ns, prefix, StringComparison.Ordinal) ||
                ns!.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsTweenType(ITypeSymbol? type)
    {
        if (type == null || TweenTypes.IsEmpty)
            return false;

        foreach (var tweenType in TweenTypes)
        {
            if (InheritsFrom(type, tweenType))
                return true;
        }
        return false;
    }

    public bool IsTextComponent(ITypeSymbol? type)
    {
        if (type == null || TextComponentTypes.IsEmpty)
            return false;

        foreach (var textType in TextComponentTypes)
        {
            if (InheritsFrom(type, textType))
                return true;
        }
        return false;
    }

    public INamedTypeSymbol? FindJsonType(string simpleName)
    {
        foreach (var t in JsonTypes)
        {
            if (string.Equals(t.Name, simpleName, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    public INamedTypeSymbol? FindSignalRType(string simpleName)
    {
        foreach (var t in SignalRTypes)
        {
            if (string.Equals(t.Name, simpleName, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    public static bool InheritsFrom(ITypeSymbol? type, INamedTypeSymbol? baseType)
    {
        if (type == null || baseType == null)
            return false;

        for (var current = type; current != null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType))
                return true;
        }
        return false;
    }

    public static bool ImplementsInterface(ITypeSymbol? type, INamedTypeSymbol? interfaceType)
    {
        if (type == null || interfaceType == null)
            return false;

        if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, interfaceType))
            return true;

        foreach (var iface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, interfaceType))
                return true;
        }
        return false;
    }

    public bool IsModel(ITypeSymbol? type) => InheritsFrom(type, BaseObservableDataModel);
    public bool IsPresenter(ITypeSymbol? type) => ImplementsInterface(type, IObservablePresenter) || InheritsFrom(type, BaseObservablePresenter1);
    public bool IsLogic(ITypeSymbol? type) => InheritsFrom(type, BaseLogic) || InheritsFrom(type, BaseLogic2);
    public bool IsLoader(ITypeSymbol? type) => InheritsFrom(type, LoaderWithModel1);
    public bool IsSharedSingleton(ITypeSymbol? type) => ImplementsInterface(type, ISharedSingleton);
    public bool IsUnityObject(ITypeSymbol? type) => InheritsFrom(type, UnityObject);

    public INamedTypeSymbol? GetPresenterModelType(INamedTypeSymbol presenterType)
    {
        for (var current = presenterType; current != null; current = current.BaseType)
        {
            if (BaseObservablePresenter1 != null &&
                SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, BaseObservablePresenter1) &&
                current.TypeArguments.Length == 1)
            {
                return current.TypeArguments[0] as INamedTypeSymbol;
            }
        }
        return null;
    }

    public INamedTypeSymbol? GetPresenterLogicType(INamedTypeSymbol presenterType)
    {
        for (var current = presenterType; current != null; current = current.BaseType)
        {
            if (ObservablePresenterWithLogic2 != null &&
                SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, ObservablePresenterWithLogic2) &&
                current.TypeArguments.Length == 2)
            {
                return current.TypeArguments[1] as INamedTypeSymbol;
            }
        }
        return null;
    }
}
