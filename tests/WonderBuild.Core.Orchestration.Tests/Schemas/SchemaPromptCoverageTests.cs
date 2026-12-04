using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Schemas;

/// <summary>The field descriptions the model sees come from schema.md through ModelSchemaFactory, and nowhere else.</summary>
public sealed class SchemaPromptCoverageTests
{
    // Model-visible fields that have no description today (adding one changes the schema the model is sent).
    private static readonly HashSet<string> _undescribedByDesign = new(StringComparer.Ordinal)
    {
        "TaskOutlineSchema.level", "TaskOutlineSchema.notes", "TaskOutlineSchema.risks", "TaskOutlineSchema.options", "TaskOutlineSchema.changes",
        "ChallengeItem.category", "ChallengeItem.description", "ChallengeItem.severity",
        "AlternativeOption.id", "AlternativeOption.title", "AlternativeOption.description", "AlternativeOption.recommended", "AlternativeOption.changes",
        "MutationCodeResult.target_id", "MutationCodeResult.code", "MutationCodeResult.anchor",
        "BatchMutationCodeResultSchema.mutations",
        "PlanChallengeItem.category", "PlanChallengeItem.severity",
    };

    private sealed record ModelField(string Key, PropertyInfo Property, SchemaPromptAttribute? Prompt);

    private static IReadOnlyList<ModelField> RegisteredModelFields()
    {
        var fields = new List<ModelField>();
        var seen = new HashSet<Type>();
        // The registered tools, plus the Architecture DAG Level 1 and Refine Subsystems answers: JSON replies only, never
        // in the tool list.
        var specs = OrchestrationToolSpecs.All(TestPrompts.Catalog)
            .Append(WonderBuild.Architecture.Llm.ArchLevel1ExtractionService.CreateOutputSpec(TestPrompts.Catalog))
            .Append(WonderBuild.Architecture.Llm.ArchSubsystemRefineService.CreateOutputSpec(TestPrompts.Catalog))
            .Append(WonderBuild.Benchmarking.Execution.BenchmarkJudgeRunner.CreateOutputSpec(TestPrompts.Catalog));
        foreach (var spec in specs) Collect(AIJsonUtilities.DefaultOptions.GetTypeInfo(spec.SchemaType), seen, fields);
        return fields;
    }

    private static void Collect(JsonTypeInfo info, HashSet<Type> seen, List<ModelField> fields)
    {
        if (!seen.Add(info.Type)) return;
        if (info.Kind == JsonTypeInfoKind.Enumerable && info.ElementType != null)
        {
            Collect(info.Options.GetTypeInfo(info.ElementType), seen, fields);
            return;
        }

        if (info.Kind != JsonTypeInfoKind.Object) return;
        foreach (var property in info.Properties)
        {
            var member = Assert.IsAssignableFrom<PropertyInfo>(property.AttributeProvider);
            if (member.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
            fields.Add(new ModelField($"{info.Type.Name}.{property.Name}", member, member.GetCustomAttribute<SchemaPromptAttribute>()));
            Collect(info.Options.GetTypeInfo(property.PropertyType), seen, fields);
        }
    }

    [Fact]
    public void Every_model_visible_field_has_a_schema_prompt_unless_listed_as_undescribed()
    {
        var fields = RegisteredModelFields();

        var missing = fields.Where(f => f.Prompt == null && !_undescribedByDesign.Contains(f.Key)).Select(f => f.Key).ToList();
        Assert.True(missing.Count == 0, "Model-visible fields without [SchemaPrompt]: " + string.Join(", ", missing));

        var stale = _undescribedByDesign.Except(fields.Where(f => f.Prompt == null).Select(f => f.Key)).ToList();
        Assert.True(stale.Count == 0, "Listed as undescribed but described or gone: " + string.Join(", ", stale));
    }

    [Fact]
    public void Every_schema_prompt_id_is_defined_in_schema_md_and_used_by_a_field()
    {
        var used = RegisteredModelFields().Where(f => f.Prompt != null).Select(f => f.Prompt!.Id).ToList();
        var defined = PromptDefinitions.All.Where(d => d.Id.StartsWith("schema.", StringComparison.Ordinal)).ToList();

        Assert.All(defined, d => Assert.Equal(PromptDefinitions.SchemaFile, d.FileName));
        Assert.All(used, id => Assert.Equal(PromptDefinitions.SchemaFile, PromptDefinitions.Require(id).FileName));
        Assert.Empty(defined.Select(d => d.Id).Except(used));
    }

    [Fact]
    public void No_schema_type_property_carries_a_Description_attribute()
    {
        var types = typeof(TaskOutlineSchema).Assembly.GetTypes().Where(t => t.Namespace == typeof(TaskOutlineSchema).Namespace);
        var described = types.SelectMany(t => t.GetProperties().Where(p => p.IsDefined(typeof(DescriptionAttribute))).Select(p => $"{t.Name}.{p.Name}"))
            .Concat(types.Where(t => t.IsDefined(typeof(DescriptionAttribute))).Select(t => t.Name))
            .ToList();

        Assert.Empty(described);
    }

    [Fact]
    public void A_field_description_is_the_catalog_text()
    {
        var schema = ModelSchemaFactory.Create(typeof(TaskOutlineSchema), TestPrompts.Catalog);
        var changeItem = schema.GetProperty("properties").GetProperty("options").GetProperty("items").GetProperty("properties").GetProperty("changes").GetProperty("items");
        var change = changeItem.GetProperty("properties");

        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.SchemaMutationAnchor), change.GetProperty("anchor").GetProperty("description").GetString());
        // 'desc' has a converter, so its schema has no type: the description still reaches it.
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.SchemaMutationDesc), change.GetProperty("desc").GetProperty("description").GetString());

        var kind = change.GetProperty("kind");
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.SchemaMutationKind), kind.GetProperty("description").GetString());
        Assert.Equal("string", kind.GetProperty("type").GetString());
        var enumValues = kind.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(Enum.GetNames<WonderBuild.Core.Models.MutationKind>(), enumValues);
        Assert.Contains("kind", changeItem.GetProperty("required").EnumerateArray().Select(e => e.GetString()));

        var gemini = System.Text.Json.JsonSerializer.SerializeToElement(UnifiedToolRegistry.ConvertToGeminiResponseSchema(schema));
        var geminiItem = gemini.GetProperty("properties").GetProperty("changes").GetProperty("items");
        var geminiKind = geminiItem.GetProperty("properties").GetProperty("kind");
        Assert.Equal("string", geminiKind.GetProperty("type").GetString());
        Assert.Equal(enumValues, geminiKind.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Contains("kind", geminiItem.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    private sealed record DescribedPayload([property: Description("not from the catalog")] string Name);

    [Fact]
    public void A_Description_attribute_fails_the_schema_build()
    {
        Assert.Throws<InvalidOperationException>(() => ModelSchemaFactory.Create(typeof(DescribedPayload), TestPrompts.Catalog));
    }

    [Fact]
    public void Only_ModelSchemaFactory_generates_a_json_schema()
    {
        string src = Path.Combine(RepositoryRoot(), "src");
        var callers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("CreateJsonSchema(", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .ToList();

        Assert.Equal(new[] { "WonderBuild.Core.Llm/Schemas/ModelSchemaFactory.cs" }, callers);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Contrepoint.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException($"No Contrepoint.slnx above {AppContext.BaseDirectory}.");
    }
}
