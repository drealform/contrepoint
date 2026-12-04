using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>A Hands method: its params in, the result to send back (null answers <c>"result": null</c>).</summary>
public delegate Task<object?> CommandHandler(RpcParams parameters, CancellationToken cancellationToken);

/// <summary>Methods by name, and the JSON-RPC response for one request (docs/hands-protocol.md: Framing, Errors).</summary>
public sealed class CommandRouter
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Dictionary<string, CommandHandler> _handlers = new(StringComparer.Ordinal);

    public CommandRouter Register(string method, CommandHandler handler)
    {
        _handlers[method] = handler;
        return this;
    }

    public CommandRouter Register(string method, Func<RpcParams, object?> handler) =>
        Register(method, (p, _) => Task.FromResult(handler(p)));

    public bool Handles(string method) => _handlers.ContainsKey(method);

    /// <summary>
    /// The response line for one request line, or null for a notification (no id), which Hands ignores. Never throws:
    /// a line that is not JSON answers -32700 with id "unknown".
    /// </summary>
    public async Task<string?> AnswerAsync(string line, CancellationToken cancellationToken)
    {
        JsonDocument request;
        try
        {
            request = JsonDocument.Parse(line.TrimStart('﻿'));
        }
        catch (JsonException ex)
        {
            return Error("unknown", RpcException.ParseError, $"Parse error: {ex.Message}");
        }

        using (request)
        {
            var root = request.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Error("unknown", RpcException.ParseError, "Parse error: a request must be a JSON object.");
            if (!root.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null) return null;

            string method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "";
            if (!_handlers.TryGetValue(method, out var handler)) return Error(id, RpcException.MethodNotFound, $"Method not found: {method}");

            JsonElement? parameters = root.TryGetProperty("params", out var p) ? p.Clone() : null;
            var idCopy = id.Clone();
            try
            {
                object? result = await handler(new RpcParams(parameters), cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Serialize(new Response { Id = idCopy, Result = result }, Json);
            }
            catch (RpcException ex)
            {
                return Error(idCopy, ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                return Error(idCopy, RpcException.InternalError, ex.Message);
            }
        }
    }

    /// <summary>A notification line: a method and params, no id.</summary>
    public static string Notification(string method, object? parameters) =>
        JsonSerializer.Serialize(new NotificationMessage { Method = method, Params = parameters }, Json);

    private static string Error(object id, int code, string message) =>
        JsonSerializer.Serialize(new ErrorResponse { Id = id, Error = new ErrorBody { Code = code, Message = message } }, Json);

    private sealed class Response
    {
        public string Jsonrpc { get; set; } = "2.0";
        public object? Id { get; set; }
        public object? Result { get; set; }
    }

    private sealed class ErrorResponse
    {
        public string Jsonrpc { get; set; } = "2.0";
        public object? Id { get; set; }
        public ErrorBody Error { get; set; } = new();
    }

    private sealed class ErrorBody
    {
        public int Code { get; set; }
        public string Message { get; set; } = "";
    }

    private sealed class NotificationMessage
    {
        public string Jsonrpc { get; set; } = "2.0";
        public string Method { get; set; } = "";
        public object? Params { get; set; }
    }
}
