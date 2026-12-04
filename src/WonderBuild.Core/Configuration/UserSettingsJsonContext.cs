using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// Compile-time JSON metadata for the settings file. Reading the file through reflection metadata cost ~110 ms of
/// startup on the UI thread (building the type info), most of which this avoids. The JSON is the same either way.
/// </summary>
[JsonSerializable(typeof(UserSettings))]
internal sealed partial class UserSettingsJsonContext : JsonSerializerContext
{
    /// <summary>
    /// The options the settings file is read and written with. Reflection stays as a fallback for any type the
    /// generated metadata does not cover, so nothing that serialized before stops serializing.
    /// </summary>
    internal static JsonSerializerOptions CreateOptions() => new()
    {
        WriteIndented = true,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(new ReflectionFor(InitOnlyTypes), Default, new DefaultJsonTypeInfoResolver())
    };

    // INVARIANT: types whose init-only properties have defaults (records built with `with`) are read through
    // reflection. The generated metadata creates them with every init property at once, so a key missing from the file
    // (one added in a later version) reads as 0/false/null instead of its default.
    private static readonly Type[] InitOnlyTypes = { typeof(WonderBuild.Core.Llm.ModelProviderConfig) };

    /// <summary>Reflection metadata for the given types only; null for any other, so the next resolver answers.</summary>
    private sealed class ReflectionFor : IJsonTypeInfoResolver
    {
        private readonly Type[] _types;
        private readonly DefaultJsonTypeInfoResolver _reflection = new();

        public ReflectionFor(Type[] types) => _types = types;

        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) =>
            Array.IndexOf(_types, type) >= 0 ? _reflection.GetTypeInfo(type, options) : null;
    }
}
