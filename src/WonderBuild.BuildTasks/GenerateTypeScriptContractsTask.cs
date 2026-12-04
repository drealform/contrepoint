using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace WonderBuild.BuildTasks;

public sealed class GenerateTypeScriptContractsTask : Task
{
    [Required]
    public ITaskItem[] SourceFiles { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string OutputPath { get; set; } = string.Empty;

    /// <summary>
    /// Optional: also writes the contracts as a JSON Schema (draft 2020-12, one $defs entry per contract) for editor
    /// hosts that are not written in TypeScript.
    /// </summary>
    public string JsonSchemaOutputPath { get; set; } = string.Empty;

    public override bool Execute()
    {
        try
        {
            if (SourceFiles == null || SourceFiles.Length == 0)
            {
                Log.LogMessage(MessageImportance.Normal, "[TypeScriptContracts] No source files provided.");
                return true;
            }

            var syntaxTrees = new List<SyntaxTree>();
            foreach (var item in SourceFiles)
            {
                var filePath = item.ItemSpec;
                if (!File.Exists(filePath)) continue;

                var text = File.ReadAllText(filePath);
                var tree = CSharpSyntaxTree.ParseText(text, path: filePath);
                syntaxTrees.Add(tree);
            }

            var references = new List<MetadataReference>
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Attribute).Assembly.Location)
            };

            var runtimeDir = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
            var netstandardPath = Path.Combine(runtimeDir, "netstandard.dll");
            if (File.Exists(netstandardPath))
            {
                references.Add(MetadataReference.CreateFromFile(netstandardPath));
            }
            var systemRuntimePath = Path.Combine(runtimeDir, "System.Runtime.dll");
            if (File.Exists(systemRuntimePath))
            {
                references.Add(MetadataReference.CreateFromFile(systemRuntimePath));
            }

            var compilation = CSharpCompilation.Create("ContractsAnalysis", syntaxTrees, references);

            var contracts = new List<ContractModel>();
            foreach (var tree in syntaxTrees)
            {
                var root = tree.GetRoot();
                var semanticModel = compilation.GetSemanticModel(tree);

                foreach (var node in root.DescendantNodes())
                {
                    if (node is not TypeDeclarationSyntax and not EnumDeclarationSyntax) continue;

                    var symbol = semanticModel.GetDeclaredSymbol(node) as INamedTypeSymbol;
                    if (symbol == null) continue;

                    bool hasAttr = symbol.GetAttributes().Any(a => a.AttributeClass?.Name is "GenerateTypeScriptAttribute" or "GenerateTypeScript");
                    if (!hasAttr)
                    {
                        // Check syntax attribute fallback
                        hasAttr = CheckSyntaxForAttribute(node, "GenerateTypeScript");
                    }

                    if (!hasAttr) continue;

                    var model = ExtractContractModel(symbol);
                    if (model != null)
                    {
                        contracts.Add(model);
                    }
                }
            }

            if (contracts.Count == 0)
            {
                Log.LogMessage(MessageImportance.Normal, "[TypeScriptContracts] No contracts with [GenerateTypeScript] found.");
                return true;
            }

            WriteIfChanged(OutputPath, GenerateTypeScriptInterfaces(contracts), $"{contracts.Count} TypeScript contracts", Encoding.UTF8);
            if (!string.IsNullOrWhiteSpace(JsonSchemaOutputPath))
            {
                // No byte-order mark: strict JSON parsers reject one.
                WriteIfChanged(JsonSchemaOutputPath, GenerateJsonSchema(contracts), $"{contracts.Count} JSON Schema definitions", new UTF8Encoding(false));
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.LogError($"[TypeScriptContracts] Error generating contracts: {ex}");
            return false;
        }
    }

    private static bool CheckSyntaxForAttribute(SyntaxNode node, string attributeName)
    {
        SyntaxList<AttributeListSyntax> attributeLists = node switch
        {
            TypeDeclarationSyntax tds => tds.AttributeLists,
            EnumDeclarationSyntax eds => eds.AttributeLists,
            _ => default
        };

        foreach (var list in attributeLists)
        {
            foreach (var attr in list.Attributes)
            {
                var name = attr.Name.ToString();
                if (name == attributeName || name == attributeName + "Attribute")
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static ContractModel? ExtractContractModel(INamedTypeSymbol symbol)
    {
        if (symbol.TypeKind == TypeKind.Enum)
        {
            var enumMembers = symbol.GetMembers().OfType<IFieldSymbol>()
                .Where(f => f.IsConst)
                .Select(f => f.Name)
                .ToImmutableArray();

            return new ContractModel(symbol.Name, true, enumMembers, ImmutableArray<PropertyModel>.Empty);
        }

        // A constructor parameter with a default may be left out of the JSON, so its property is optional on the TS side.
        var defaulted = new HashSet<string>(
            symbol.InstanceConstructors.SelectMany(c => c.Parameters).Where(p => p.HasExplicitDefaultValue).Select(p => p.Name),
            StringComparer.Ordinal);

        var properties = symbol.GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => !p.IsStatic
                     && p.DeclaredAccessibility == Accessibility.Public
                     && p.Name != "EqualityContract"
                     && !HasJsonIgnore(p))
            .Select(p =>
            {
                var tsName = ResolvePropertyName(p);
                var tsType = ToTypeScriptType(p.Type, out var isNullable);
                return new PropertyModel(tsName, tsType, isNullable || defaulted.Contains(p.Name), ToJsonSchema(p.Type));
            })
            .ToImmutableArray();

        return new ContractModel(symbol.Name, false, ImmutableArray<string>.Empty, properties);
    }

    private static bool HasJsonIgnore(IPropertySymbol prop)
    {
        if (prop.GetAttributes().Any(a => a.AttributeClass?.Name is "JsonIgnoreAttribute" or "JsonIgnore"))
        {
            return true;
        }

        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is PropertyDeclarationSyntax pds)
            {
                foreach (var list in pds.AttributeLists)
                {
                    foreach (var attr in list.Attributes)
                    {
                        var name = attr.Name.ToString();
                        if (name is "JsonIgnore" or "JsonIgnoreAttribute") return true;
                    }
                }
            }
        }
        return false;
    }

    private static string ResolvePropertyName(IPropertySymbol prop)
    {
        var jsonAttr = prop.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name is "JsonPropertyNameAttribute" or "JsonPropertyName");
        if (jsonAttr != null && jsonAttr.ConstructorArguments.Length > 0 && jsonAttr.ConstructorArguments[0].Value is string jsonName && !string.IsNullOrWhiteSpace(jsonName))
        {
            return jsonName;
        }

        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is PropertyDeclarationSyntax pds)
            {
                foreach (var list in pds.AttributeLists)
                {
                    foreach (var attr in list.Attributes)
                    {
                        if (attr.Name.ToString().Contains("JsonPropertyName") &&
                            attr.ArgumentList != null &&
                            attr.ArgumentList.Arguments.Count > 0)
                        {
                            var arg = attr.ArgumentList.Arguments[0].ToString().Trim('"', ' ');
                            if (!string.IsNullOrEmpty(arg)) return arg;
                        }
                    }
                }
            }
        }

        var name = prop.Name;
        if (string.IsNullOrEmpty(name)) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    private static string ToTypeScriptType(ITypeSymbol type, out bool isOptional)
    {
        bool isNullable = type.NullableAnnotation == NullableAnnotation.Annotated;

        ITypeSymbol actualType = type;
        if (type is INamedTypeSymbol nts && nts.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            isNullable = true;
            actualType = nts.TypeArguments[0];
        }

        isOptional = isNullable;

        string tsType = actualType.SpecialType switch
        {
            SpecialType.System_String => "string",
            SpecialType.System_Boolean => "boolean",
            SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Double
                or SpecialType.System_Single or SpecialType.System_Decimal or SpecialType.System_Byte
                or SpecialType.System_Int16 => "number",
            _ => ResolveComplexType(actualType)
        };

        return isNullable ? $"{tsType} | null" : tsType;
    }

    private static string ResolveComplexType(ITypeSymbol actualType)
    {
        if (actualType.ToDisplayString() is "System.Guid" or "Guid") return "string";

        if (actualType is IArrayTypeSymbol arr)
        {
            return $"{ToTypeScriptType(arr.ElementType, out _)}[]";
        }

        if (actualType is INamedTypeSymbol list && (list.Name.Contains("List") || list.Name.Contains("Collection") || list.Name.Contains("Enumerable")))
        {
            var elem = list.TypeArguments.FirstOrDefault();
            return elem != null ? $"{ToTypeScriptType(elem, out _)}[]" : "any[]";
        }

        if (actualType.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum)
        {
            return actualType.Name;
        }

        return "any";
    }

    private static string GenerateTypeScriptInterfaces(IEnumerable<ContractModel> models)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated>");
        sb.AppendLine("// Generated by WonderBuild.BuildTasks. Do not edit directly.");
        sb.AppendLine("// </auto-generated>");
        sb.AppendLine();

        foreach (var m in models.Where(m => m.IsEnum))
        {
            var union = string.Join(" | ", m.EnumMembers.Select(e => $"'{e}'"));
            sb.AppendLine($"export type {m.Name} = {union};");
            sb.AppendLine();
        }

        foreach (var m in models.Where(m => !m.IsEnum))
        {
            sb.AppendLine($"export interface {m.Name} {{");
            foreach (var prop in m.Properties)
            {
                var opt = prop.IsOptional ? "?" : "";
                sb.AppendLine($"  {prop.Name}{opt}: {prop.Type};");
            }
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private sealed class ContractModel
    {
        public string Name { get; }
        public bool IsEnum { get; }
        public ImmutableArray<string> EnumMembers { get; }
        public ImmutableArray<PropertyModel> Properties { get; }

        public ContractModel(string name, bool isEnum, ImmutableArray<string> enumMembers, ImmutableArray<PropertyModel> properties)
        {
            Name = name;
            IsEnum = isEnum;
            EnumMembers = enumMembers;
            Properties = properties;
        }
    }

    private sealed class PropertyModel
    {
        public string Name { get; }
        public string Type { get; }
        public bool IsOptional { get; }
        /// <summary>The property's JSON Schema, as JSON text.</summary>
        public string Schema { get; }

        public PropertyModel(string name, string type, bool isOptional, string schema)
        {
            Name = name;
            Type = type;
            IsOptional = isOptional;
            Schema = schema;
        }
    }

    /// <summary>The file's bytes: the encoding's preamble (a BOM for Encoding.UTF8, as File.WriteAllText writes) and the text.</summary>
    private static byte[] Encode(string content, Encoding encoding) =>
        encoding.GetPreamble().Concat(encoding.GetBytes(content)).ToArray();

    private void WriteIfChanged(string outputPath, string content, string what, Encoding encoding)
    {
        var resolved = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(resolved) && File.ReadAllBytes(resolved).SequenceEqual(Encode(content, encoding)))
        {
            Log.LogMessage(MessageImportance.Normal, $"[TypeScriptContracts] Up to date: {resolved}");
            return;
        }

        File.WriteAllBytes(resolved, Encode(content, encoding));
        Log.LogMessage(MessageImportance.High, $"[TypeScriptContracts] Generated {what} -> {resolved}");
    }

    /// <summary>
    /// The JSON Schema of a property type: the same mapping as the TypeScript one (strings, numbers, lists, other
    /// contracts by reference); a nullable type also accepts null.
    /// </summary>
    private static string ToJsonSchema(ITypeSymbol type)
    {
        bool isNullable = type.NullableAnnotation == NullableAnnotation.Annotated;
        ITypeSymbol actual = type;
        if (type is INamedTypeSymbol nts && nts.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            isNullable = true;
            actual = nts.TypeArguments[0];
        }

        string schema = actual.SpecialType switch
        {
            SpecialType.System_String => "{\"type\":\"string\"}",
            SpecialType.System_Boolean => "{\"type\":\"boolean\"}",
            SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Int16 or SpecialType.System_Byte
                => "{\"type\":\"integer\"}",
            SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal => "{\"type\":\"number\"}",
            _ => ComplexJsonSchema(actual)
        };

        return isNullable ? $"{{\"anyOf\":[{schema},{{\"type\":\"null\"}}]}}" : schema;
    }

    private static string ComplexJsonSchema(ITypeSymbol actual)
    {
        if (actual.ToDisplayString() is "System.Guid" or "Guid") return "{\"type\":\"string\",\"format\":\"uuid\"}";

        if (actual is IArrayTypeSymbol arr)
        {
            return $"{{\"type\":\"array\",\"items\":{ToJsonSchema(arr.ElementType)}}}";
        }

        if (actual is INamedTypeSymbol list && (list.Name.Contains("List") || list.Name.Contains("Collection") || list.Name.Contains("Enumerable")))
        {
            var elem = list.TypeArguments.FirstOrDefault();
            return elem != null ? $"{{\"type\":\"array\",\"items\":{ToJsonSchema(elem)}}}" : "{\"type\":\"array\"}";
        }

        if (actual.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum)
        {
            return $"{{\"$ref\":\"#/$defs/{actual.Name}\"}}";
        }

        return "{}";
    }

    /// <summary>
    /// One JSON Schema document: every contract under $defs, enums as their member names (the Brain serialises them as
    /// strings), records as objects whose non-optional properties are required. Unknown properties are allowed, as the
    /// Brain and Hands ignore them, so a newer side can add fields.
    /// </summary>
    private static string GenerateJsonSchema(IReadOnlyList<ContractModel> models)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"$schema\": \"https://json-schema.org/draft/2020-12/schema\",\n");
        sb.Append("  \"$comment\": \"Generated by WonderBuild.BuildTasks from the [GenerateTypeScript] contracts in WonderBuild.Contracts. Do not edit directly.\",\n");
        sb.Append("  \"title\": \"WonderBuild Hands IPC contracts\",\n");
        sb.Append("  \"$defs\": {\n");

        var ordered = models.Where(m => m.IsEnum).Concat(models.Where(m => !m.IsEnum)).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            sb.Append($"    \"{m.Name}\": ");
            if (m.IsEnum)
            {
                sb.Append($"{{ \"type\": \"string\", \"enum\": [{string.Join(", ", m.EnumMembers.Select(e => $"\"{e}\""))}] }}");
            }
            else
            {
                sb.Append("{\n      \"type\": \"object\",\n      \"properties\": {");
                for (int p = 0; p < m.Properties.Length; p++)
                {
                    var prop = m.Properties[p];
                    sb.Append(p == 0 ? "\n" : ",\n");
                    sb.Append($"        \"{prop.Name}\": {prop.Schema}");
                }
                sb.Append(m.Properties.Length > 0 ? "\n      },\n" : "},\n");
                var required = m.Properties.Where(p => !p.IsOptional).Select(p => $"\"{p.Name}\"");
                sb.Append($"      \"required\": [{string.Join(", ", required)}],\n");
                sb.Append("      \"additionalProperties\": true\n    }");
            }
            sb.Append(i < ordered.Count - 1 ? ",\n" : "\n");
        }

        sb.Append("  }\n}\n");
        // The platform's newline, as the TypeScript file's AppendLine writes, so a checkout and a build agree.
        return sb.ToString().Replace("\n", Environment.NewLine);
    }
}
