using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace WonderBuild.SourceGenerators;

[Generator]
public sealed class ViewModelPropertyGenerator : IIncrementalGenerator
{
    private static readonly SymbolDisplayFormat NullableFullyQualifiedFormat =
        SymbolDisplayFormat.FullyQualifiedFormat
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // 1. Fast, purely syntactic predicate (zero semantic allocations)
        var classDeclarations = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsCandidateClass(node),
                transform: static (ctx, _) => ExtractClassModel(ctx))
            .Where(static m => m != null);

        // 2. Output directly from cached models without combining CompilationProvider
        context.RegisterSourceOutput(classDeclarations, static (spc, model) =>
        {
            if (model == null || model.Properties.Length == 0) return;

            var sourceCode = GenerateSource(model);
            spc.AddSource($"{model.ClassName}_Properties.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
        });
    }

    private static bool IsCandidateClass(SyntaxNode node)
    {
        if (node is not ClassDeclarationSyntax cds || cds.AttributeLists.Count == 0)
        {
            return false;
        }

        // Fast text inspection of attribute names before requesting semantic models
        foreach (var attrList in cds.AttributeLists)
        {
            foreach (var attr in attrList.Attributes)
            {
                var name = attr.Name.ToString();
                if (name is "GenViewModel" or "GenViewModelAttribute")
                {
                    return true;
                }
            }
        }

        // Check if any member field has [GenProp]
        foreach (var member in cds.Members)
        {
            if (member is FieldDeclarationSyntax fds && fds.AttributeLists.Count > 0)
            {
                foreach (var attrList in fds.AttributeLists)
                {
                    foreach (var attr in attrList.Attributes)
                    {
                        var name = attr.Name.ToString();
                        if (name is "GenProp" or "GenPropAttribute")
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static ClassGenerationModel? ExtractClassModel(GeneratorSyntaxContext context)
    {
        var classDecl = (ClassDeclarationSyntax)context.Node;
        var model = context.SemanticModel.GetDeclaredSymbol(classDecl) as INamedTypeSymbol;
        if (model == null) return null;

        var fields = model.GetMembers().OfType<IFieldSymbol>()
            .Where(f => f.GetAttributes().Any(a => a.AttributeClass?.Name is "GenPropAttribute" or "GenProp"))
            .ToList();

        if (fields.Count == 0) return null;

        var propList = ImmutableArray.CreateBuilder<PropertyGenerationModel>(fields.Count);

        foreach (var field in fields)
        {
            var propName = ResolvePropertyName(field);
            var isPrivateSet = ResolveIsPrivateSet(field);
            var typeName = field.Type.ToDisplayString(NullableFullyQualifiedFormat);

            var alsoNotify = field.GetAttributes()
                .Where(a => a.AttributeClass?.Name is "AlsoNotifyAttribute" or "AlsoNotify")
                .Select(a => a.ConstructorArguments.FirstOrDefault().Value?.ToString())
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .ToImmutableArray();

            propList.Add(new PropertyGenerationModel(field.Name, propName, typeName, isPrivateSet, alsoNotify));
        }

        var ns = model.ContainingNamespace.IsGlobalNamespace ? string.Empty : model.ContainingNamespace.ToDisplayString();
        return new ClassGenerationModel(ns, model.Name, propList.ToImmutable());
    }

    private static string ResolvePropertyName(IFieldSymbol field)
    {
        var attr = field.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name is "GenPropAttribute" or "GenProp");
        var explicitName = attr?.ConstructorArguments.FirstOrDefault().Value?.ToString();
        if (!string.IsNullOrWhiteSpace(explicitName)) return explicitName!;

        var raw = field.Name.TrimStart('_');
        if (raw.Length == 0) return field.Name;
        return char.ToUpperInvariant(raw[0]) + raw.Substring(1);
    }

    private static bool ResolveIsPrivateSet(IFieldSymbol field)
    {
        var attr = field.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name is "GenPropAttribute" or "GenProp");
        if (attr == null) return false;

        // Check constructor positional argument (propertyName, isPrivateSet)
        if (attr.ConstructorArguments.Length > 1 && attr.ConstructorArguments[1].Value is bool posBool)
        {
            return posBool;
        }

        // Check named argument: [GenProp(IsPrivateSet = true)]
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == "IsPrivateSet" && named.Value.Value is bool namedBool)
            {
                return namedBool;
            }
        }

        return false;
    }

    private static string GenerateSource(ClassGenerationModel model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();

        bool hasNamespace = !string.IsNullOrEmpty(model.Namespace);
        if (hasNamespace)
        {
            sb.AppendLine($"namespace {model.Namespace}");
            sb.AppendLine("{");
        }

        string indent = hasNamespace ? "    " : "";

        sb.AppendLine($"{indent}partial class {model.ClassName}");
        sb.AppendLine($"{indent}{{");

        foreach (var prop in model.Properties)
        {
            string setAccessor = prop.IsPrivateSet ? "private set" : "set";

            sb.AppendLine($"{indent}    public {prop.PropertyType} {prop.PropertyName}");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        get => {prop.FieldName};");
            sb.AppendLine($"{indent}        {setAccessor}");
            sb.AppendLine($"{indent}        {{");
            sb.AppendLine($"{indent}            if (SetProperty(ref {prop.FieldName}, value))");
            sb.AppendLine($"{indent}            {{");
            sb.AppendLine($"{indent}                On{prop.PropertyName}Changed(value);");

            foreach (var extra in prop.AlsoNotify)
            {
                sb.AppendLine($"{indent}                OnPropertyChanged(nameof({extra}));");
            }

            sb.AppendLine($"{indent}            }}");
            sb.AppendLine($"{indent}        }}");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine();
            sb.AppendLine($"{indent}    partial void On{prop.PropertyName}Changed({prop.PropertyType} value);");
            sb.AppendLine();
        }

        sb.AppendLine($"{indent}}}");

        if (hasNamespace)
        {
            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    // Value-equatable models ensure Roslyn avoids re-emitting when unimpacted code changes
    private sealed record ClassGenerationModel(
        string Namespace,
        string ClassName,
        ImmutableArray<PropertyGenerationModel> Properties
    );

    private sealed record PropertyGenerationModel(
        string FieldName,
        string PropertyName,
        string PropertyType,
        bool IsPrivateSet,
        ImmutableArray<string> AlsoNotify
    );
}