using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Llm.Schemas;

/// <summary>
/// Builds the JSON schema the model is given for a structured answer. The only place a schema is generated: the tool
/// list, the T0 manifest, the JSON instruction and every response format use what it returns. A property's
/// <c>description</c> is the catalog text named by its <see cref="SchemaPromptAttribute"/>.
/// </summary>
public static class ModelSchemaFactory
{
    private const string DescriptionKey = "description";

    public static JsonElement Create(Type schemaType, IPromptCatalog prompts)
    {
        ArgumentNullException.ThrowIfNull(schemaType);
        ArgumentNullException.ThrowIfNull(prompts);

        var options = AIJsonSchemaCreateOptions.Default with
        {
            TransformSchemaNode = (context, node) => Describe(context, node, prompts)
        };
        return AIJsonUtilities.CreateJsonSchema(schemaType, inferenceOptions: options);
    }

    private static JsonNode Describe(AIJsonSchemaCreateContext context, JsonNode node, IPromptCatalog prompts)
    {
        // INVARIANT: descriptions come only from the catalog; a [Description] would bypass it.
        if (context.GetCustomAttribute<DescriptionAttribute>() != null)
        {
            throw new InvalidOperationException(
                $"Schema node '{PathOf(context)}' of {context.DeclaringType?.Name ?? context.TypeInfo.Type.Name} carries a [Description]; use [SchemaPrompt] with a schema.* prompt id.");
        }

        if (node is JsonObject obj && obj["properties"] is JsonObject props)
        {
            foreach (var prop in context.TypeInfo.Properties)
            {
                var propUnderlying = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                if (propUnderlying == typeof(MutationKind) && props.ContainsKey(prop.Name))
                {
                    if (obj["required"] is not JsonArray required)
                    {
                        required = new JsonArray();
                        obj["required"] = required;
                    }

                    if (!required.Any(r => string.Equals(r?.GetValue<string>(), prop.Name, StringComparison.Ordinal)))
                    {
                        required.Add(prop.Name);
                    }
                }
            }
        }

        if (context.PropertyInfo == null || context.PropertyAttributeProvider == null) return node;
        if (context.PropertyAttributeProvider.GetCustomAttributes(typeof(SchemaPromptAttribute), inherit: false) is not [SchemaPromptAttribute prompt])
        {
            return node;
        }

        string text = prompts.Get(prompt.Id);
        var underlyingType = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        if (underlyingType == typeof(MutationKind))
        {
            var enumValues = new JsonArray(Enum.GetNames<MutationKind>().Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
            return new JsonObject
            {
                [DescriptionKey] = text,
                ["type"] = "string",
                ["enum"] = enumValues
            };
        }

        switch (node)
        {
            case JsonObject schema:
                // First key, where the schema generator writes a description, so the bytes match a [Description].
                schema.Remove(DescriptionKey);
                schema.Insert(0, DescriptionKey, text);
                return schema;
            case JsonValue value when value.GetValueKind() == JsonValueKind.True:
                // A property whose converter hides its type has the schema 'true' (any value).
                return new JsonObject { [DescriptionKey] = text };
            default:
                throw new InvalidOperationException(
                    $"Schema node '{PathOf(context)}' ({node.GetValueKind()}) cannot carry the description '{prompt.Id}'.");
        }
    }

    private static string PathOf(AIJsonSchemaCreateContext context) => "#/" + string.Join("/", context.Path.ToArray());
}
