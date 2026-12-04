using System;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// The catalog prompt (a <c>schema.*</c> id) that becomes this property's <c>description</c> in the JSON schema the
/// model is given. Read when the schema is built, so a reload reaches the next schema.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SchemaPromptAttribute : Attribute
{
    public SchemaPromptAttribute(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    public string Id { get; }
}
