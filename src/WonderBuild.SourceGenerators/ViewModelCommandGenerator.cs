using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace WonderBuild.SourceGenerators;

[Generator]
public sealed class ViewModelCommandGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classDeclarations = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsCandidateClass(node),
                transform: static (ctx, _) => ExtractCommandModel(ctx))
            .Where(static m => m != null);

        context.RegisterSourceOutput(classDeclarations, static (spc, model) =>
        {
            if (model == null || model.Commands.Length == 0) return;

            var sourceCode = GenerateSource(model);
            spc.AddSource($"{model.ClassName}_Commands.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
        });
    }

    private static bool IsCandidateClass(SyntaxNode node)
    {
        if (node is not ClassDeclarationSyntax cds)
        {
            return false;
        }

        foreach (var member in cds.Members)
        {
            if (member is MethodDeclarationSyntax mds && mds.AttributeLists.Count > 0)
            {
                foreach (var attrList in mds.AttributeLists)
                {
                    foreach (var attr in attrList.Attributes)
                    {
                        var name = attr.Name.ToString();
                        if (name is "GenCommand" or "GenCommandAttribute")
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static CommandClassGenerationModel? ExtractCommandModel(GeneratorSyntaxContext context)
    {
        var classDecl = (ClassDeclarationSyntax)context.Node;
        var model = context.SemanticModel.GetDeclaredSymbol(classDecl) as INamedTypeSymbol;
        if (model == null) return null;

        var methods = model.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.GetAttributes().Any(a => a.AttributeClass?.Name is "GenCommandAttribute" or "GenCommand"))
            .ToList();

        if (methods.Count == 0) return null;

        var commandList = ImmutableArray.CreateBuilder<CommandMethodModel>(methods.Count);

        foreach (var method in methods)
        {
            var attr = method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name is "GenCommandAttribute" or "GenCommand");
            if (attr == null) continue;

            string? explicitCanExecute = null;
            string? explicitName = null;

            if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string ce && !string.IsNullOrWhiteSpace(ce))
            {
                explicitCanExecute = ce;
            }
            if (attr.ConstructorArguments.Length > 1 && attr.ConstructorArguments[1].Value is string n && !string.IsNullOrWhiteSpace(n))
            {
                explicitName = n;
            }

            foreach (var named in attr.NamedArguments)
            {
                if (named.Key == "CanExecute" && named.Value.Value is string namedCe && !string.IsNullOrWhiteSpace(namedCe))
                {
                    explicitCanExecute = namedCe;
                }
                else if (named.Key == "Name" && named.Value.Value is string namedN && !string.IsNullOrWhiteSpace(namedN))
                {
                    explicitName = namedN;
                }
            }

            var commandName = ResolveCommandName(method.Name, explicitName);
            var fieldName = "_" + char.ToLowerInvariant(commandName[0]) + commandName.Substring(1);

            bool isAsync = method.ReturnType.ToDisplayString() is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask"
                || method.ReturnType.Name is "Task" or "ValueTask";

            var hasParam = method.Parameters.Length == 1;
            var paramType = hasParam ? method.Parameters[0].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null;

            var (canExecuteIsMethod, canExecuteMethodHasParam) = !string.IsNullOrEmpty(explicitCanExecute)
                ? AnalyzeCanExecuteMethod(model, explicitCanExecute!)
                : (false, false);

            commandList.Add(new CommandMethodModel(
                method.Name,
                commandName,
                fieldName,
                isAsync,
                hasParam,
                paramType,
                explicitCanExecute,
                canExecuteIsMethod,
                canExecuteMethodHasParam));
        }

        var ns = model.ContainingNamespace.IsGlobalNamespace ? string.Empty : model.ContainingNamespace.ToDisplayString();
        return new CommandClassGenerationModel(ns, model.Name, commandList.ToImmutable());
    }

    private static (bool IsMethod, bool HasParameter) AnalyzeCanExecuteMethod(INamedTypeSymbol typeSymbol, string memberName)
    {
        INamedTypeSymbol? current = typeSymbol;
        while (current != null)
        {
            var method = current.GetMembers(memberName).OfType<IMethodSymbol>().FirstOrDefault();
            if (method != null)
            {
                return (true, method.Parameters.Length > 0);
            }
            current = current.BaseType;
        }
        return (false, false);
    }

    private static string ResolveCommandName(string methodName, string? explicitName)
    {
        if (!string.IsNullOrWhiteSpace(explicitName)) return explicitName!;

        var name = methodName;
        if (name.StartsWith("Execute", StringComparison.Ordinal) && name.Length > 7)
        {
            name = name.Substring(7);
        }
        if (name.EndsWith("Async", StringComparison.Ordinal) && name.Length > 5)
        {
            name = name.Substring(0, name.Length - 5);
        }
        if (!name.EndsWith("Command", StringComparison.Ordinal))
        {
            name += "Command";
        }

        return char.ToUpperInvariant(name[0]) + name.Substring(1);
    }

    private static string GenerateSource(CommandClassGenerationModel model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System;");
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

        foreach (var cmd in model.Commands)
        {
            string commandType;
            string newExpr;
            string canExecuteArg = string.Empty;

            if (!string.IsNullOrEmpty(cmd.CanExecute))
            {
                if (cmd.HasParameter)
                {
                    if (cmd.CanExecuteIsMethod)
                    {
                        canExecuteArg = cmd.CanExecuteMethodHasParam
                            ? $", {cmd.CanExecute}"
                            : $", _ => {cmd.CanExecute}()";
                    }
                    else
                    {
                        canExecuteArg = $", _ => {cmd.CanExecute}";
                    }
                }
                else
                {
                    canExecuteArg = cmd.CanExecuteIsMethod
                        ? $", {cmd.CanExecute}"
                        : $", () => {cmd.CanExecute}";
                }
            }

            if (cmd.IsAsync)
            {
                if (cmd.HasParameter)
                {
                    commandType = $"global::WonderBuild.Presentation.Common.AsyncRelayCommand<{cmd.ParameterType}>";
                    newExpr = $"new {commandType}({cmd.MethodName}{canExecuteArg})";
                }
                else
                {
                    commandType = "global::WonderBuild.Presentation.Common.AsyncRelayCommand";
                    newExpr = $"new {commandType}({cmd.MethodName}{canExecuteArg})";
                }
            }
            else
            {
                if (cmd.HasParameter)
                {
                    commandType = $"global::WonderBuild.Presentation.Common.RelayCommand<{cmd.ParameterType}>";
                    newExpr = $"new {commandType}({cmd.MethodName}{canExecuteArg})";
                }
                else
                {
                    commandType = "global::WonderBuild.Presentation.Common.RelayCommand";
                    newExpr = $"new {commandType}({cmd.MethodName}{canExecuteArg})";
                }
            }

            sb.AppendLine($"{indent}    private {commandType}? {cmd.FieldName};");
            sb.AppendLine($"{indent}    public System.Windows.Input.ICommand {cmd.CommandName} => {cmd.FieldName} ??= {newExpr};");
            sb.AppendLine();
        }

        sb.AppendLine($"{indent}    public void RaiseCommandStates()");
        sb.AppendLine($"{indent}    {{");
        foreach (var cmd in model.Commands)
        {
            sb.AppendLine($"{indent}        {cmd.FieldName}?.RaiseCanExecuteChanged();");
        }
        sb.AppendLine($"{indent}    }}");

        sb.AppendLine($"{indent}}}");

        if (hasNamespace)
        {
            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    private sealed record CommandClassGenerationModel(
        string Namespace,
        string ClassName,
        ImmutableArray<CommandMethodModel> Commands
    );

    private sealed record CommandMethodModel(
        string MethodName,
        string CommandName,
        string FieldName,
        bool IsAsync,
        bool HasParameter,
        string? ParameterType,
        string? CanExecute,
        bool CanExecuteIsMethod,
        bool CanExecuteMethodHasParam
    );
}