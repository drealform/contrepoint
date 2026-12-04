using System;

namespace WonderBuild.Core.Attributes;

/// <summary>
/// Marks a class as a candidate for source-generated property notifications.
/// The class must be declared partial.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class GenViewModelAttribute : Attribute;

/// <summary>
/// Generates a public property with SetProperty notification wrapping this backing field.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
public sealed class GenPropAttribute : Attribute
{
    public string? PropertyName { get; }
    public bool IsPrivateSet { get; }

    public GenPropAttribute(string? propertyName = null, bool isPrivateSet = false)
    {
        PropertyName = propertyName;
        IsPrivateSet = isPrivateSet;
    }
}

/// <summary>
/// Instructs the generator to raise OnPropertyChanged for dependent properties when this field changes.
/// </summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = true)]
public sealed class AlsoNotifyAttribute : Attribute
{
    public string PropertyName { get; }

    public AlsoNotifyAttribute(string propertyName)
    {
        PropertyName = propertyName;
    }
}

/// <summary>
/// Generates an ICommand property and backing RelayCommand/AsyncRelayCommand for this method.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class GenCommandAttribute : Attribute
{
    public string? CanExecute { get; set; }
    public string? Name { get; set; }

    public GenCommandAttribute(string? canExecute = null, string? name = null)
    {
        CanExecute = canExecute;
        Name = name;
    }
}

/// <summary>
/// Marks a class as a candidate for source-generated JSON-RPC message dispatching.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class JsonRpcDispatcherAttribute : Attribute;

/// <summary>
/// Maps a method as a handler for one or more JSON-RPC notification or method names.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class JsonRpcMethodAttribute : Attribute
{
    public string[] Methods { get; }

    public JsonRpcMethodAttribute(params string[] methods)
    {
        Methods = methods;
    }
}
