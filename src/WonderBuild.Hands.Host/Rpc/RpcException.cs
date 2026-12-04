using System;

namespace WonderBuild.Hands.Host.Rpc;

/// <summary>
/// A failure answered with a JSON-RPC error code (docs/hands-protocol.md, Errors). The message is shown to the user, so
/// it is a readable sentence. Any other exception a handler throws is answered as -32603 with its message.
/// </summary>
public sealed class RpcException : Exception
{
    public const int ParseError = -32700;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public int Code { get; }

    public RpcException(int code, string message) : base(message)
    {
        Code = code;
    }

    public static RpcException MissingParameter(string name) =>
        new(InvalidParams, $"Missing or invalid required parameter: '{name}'");
}
