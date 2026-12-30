using System.Text.Json.Serialization;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Core.Models;

/// <summary>
/// What a mutation does; each value defines what its anchor means, so no flag combination is needed.
/// </summary>
[GenerateTypeScript]
[JsonConverter(typeof(JsonStringEnumConverter<MutationAction>))]
public enum MutationAction
{
    /// <summary>New code goes before the anchor (an existing member, element or closing tag), which stays.</summary>
    InsertBefore,

    /// <summary>The anchor is one complete statement or block, replaced verbatim.</summary>
    ReplaceBlock,

    /// <summary>The anchor is one complete statement or block, removed.</summary>
    DeleteBlock,

    /// <summary>The whole definition of the symbol is replaced; the anchor is its declaration line.</summary>
    ReplaceSymbol,

    /// <summary>The whole definition of the symbol is removed; the anchor is its declaration line.</summary>
    DeleteSymbol,

    CreateFile,
    ReplaceFile,
    DeleteFile,

    /// <summary>Work the user does by hand; numbered steps take the place of code and there is no anchor. Never sent to the editor.</summary>
    Manual
}
