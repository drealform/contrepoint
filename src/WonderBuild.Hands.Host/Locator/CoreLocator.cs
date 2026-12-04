using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Locator;

/// <summary>
/// The Hands locator core (WonderBuild.Hands/src/core), run in this process by Jint from the bundled script
/// WonderBuild.Locator/dist/wb-locator.lib.js. Calls take the wb-locator methods and parameters (docs/wb-locator.md)
/// and return their results. The engine is loaded once, on first use or by <see cref="Warm"/>, and runs one call at a
/// time; call it off the editor's UI thread (a large file can take a few hundred milliseconds).
/// </summary>
public sealed class CoreLocator
{
    private const string ResourceName = "wb-locator.lib.js";

    // What the core takes from Node: console (its log lines), path.basename, and readline (loaded, not used here).
    private const string NodeShims = """
        var console = { log: function () {}, warn: function () {}, error: function () {} };
        function require(name) {
          if (name === 'path') return {
            basename: function (p) {
              var parts = String(p).split(/[\\/]+/).filter(function (s) { return s.length > 0; });
              return parts.length ? parts[parts.length - 1] : '';
            }
          };
          if (name === 'readline') return {};
          throw new Error('wb-locator: no module ' + name);
        }
        """;

    private readonly Lazy<Engine> _engine = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly object _gate = new();
    private int _nextId;

    /// <summary>Loads the engine in the background, so the first real call does not pay for it.</summary>
    public void Warm() => _ = Task.Run(() => _engine.Value);

    /// <summary>
    /// Runs one wb-locator method. A locator error is a bug on this side (wrong parameters), so it surfaces as -32603
    /// with the locator's message.
    /// </summary>
    public JsonElement Call(string method, object parameters)
    {
        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = Interlocked.Increment(ref _nextId), method, @params = parameters }, CommandRouter.Json);
        string response;
        lock (_gate)
        {
            response = _engine.Value.Invoke("wbHandle", request).AsString();
        }

        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out var error))
        {
            string message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : error.ToString();
            throw new RpcException(RpcException.InternalError, $"The locator could not answer {method}: {message}");
        }
        return root.GetProperty("result").Clone();
    }

    /// <summary>The first match of <paramref name="anchor"/>, ignoring indentation, spacing and wrapping; null when absent.</summary>
    public TextRange? FindAnchor(OpenDocument document, string anchor)
    {
        var result = Call("locator/findAnchor", new { document = Wire(document), anchor });
        return result.GetProperty("range") is { ValueKind: JsonValueKind.Object } range ? ReadRange(range) : null;
    }

    /// <summary>The document as the locator takes it.</summary>
    public static object Wire(OpenDocument document) => new
    {
        text = document.Text,
        fileName = document.FilePath,
        languageId = document.LanguageId,
        version = document.Version,
    };

    /// <summary>Symbols as the locator takes them (LSP DocumentSymbol); none when the editor has no provider.</summary>
    public static object[] WireSymbols(IReadOnlyList<DocumentSymbol>? symbols) =>
        symbols == null ? Array.Empty<object>() : symbols.Select(WireSymbol).ToArray();

    private static object WireSymbol(DocumentSymbol s) => new
    {
        name = s.Name,
        detail = s.Detail,
        kind = s.Kind,
        range = WireRange(s.Range),
        selectionRange = WireRange(s.SelectionRange),
        children = WireSymbols(s.Children),
    };

    public static object WireRange(TextRange r) => new
    {
        start = new { line = r.Start.Line, character = r.Start.Character },
        end = new { line = r.End.Line, character = r.End.Character },
    };

    public static TextRange ReadRange(JsonElement range) => new(ReadPosition(range.GetProperty("start")), ReadPosition(range.GetProperty("end")));

    private static TextPosition ReadPosition(JsonElement position) =>
        new(position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32());

    private static Engine Load()
    {
        var engine = new Engine();
        engine.Execute(NodeShims);
        engine.Execute(ReadBundle());
        engine.Execute("function wbHandle(line) { return globalThis.wbLocator.handleLine(line); }");
        return engine;
    }

    private static string ReadBundle()
    {
        using var stream = typeof(CoreLocator).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The locator script ({ResourceName}) is not embedded in {typeof(CoreLocator).Assembly.GetName().Name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
