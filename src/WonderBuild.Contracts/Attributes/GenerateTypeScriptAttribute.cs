namespace WonderBuild.Core.Attributes;

/// <summary>
/// Marks an IPC record or enum for export to WonderBuild.Hands: a TypeScript interface (types.generated.ts) and a JSON
/// Schema definition (contracts.schema.json) for editor hosts in other languages.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum, Inherited = false, AllowMultiple = false)]
public sealed class GenerateTypeScriptAttribute : Attribute;
