using System;

namespace Quill.LanguageServer.JsonRpc
{
    /// <summary>JSON-RPC 2.0 and LSP error codes.</summary>
    internal static class ErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int ServerNotInitialized = -32002;
        public const int RequestFailed = -32803;
    }

    /// <summary>Thrown by handlers to answer a request with a specific error code.</summary>
    internal sealed class RpcException : Exception
    {
        public RpcException(int code, string message) : base(message)
        {
            Code = code;
        }

        public int Code { get; }

        public static RpcException InvalidParams(string message) => new RpcException(ErrorCodes.InvalidParams, message);
        public static RpcException RequestFailed(string message) => new RpcException(ErrorCodes.RequestFailed, message);
    }

    internal sealed class ResponseError
    {
        public int Code { get; set; }
        public string Message { get; set; }
    }
}
