using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer
{
    /// <summary>Server-to-client notifications. Thread-safe.</summary>
    internal sealed class ClientNotifier
    {
        private readonly LspServer _server;

        public ClientNotifier(LspServer server)
        {
            _server = server;
        }

        /// <summary>window/logMessage: a line in the client's output channel.</summary>
        public void Log(MessageType type, string message) =>
            _server.SendNotification(Methods.LogMessage, new LogMessageParams { Type = type, Message = message });

        /// <summary>quill/status: a short message for the status bar.</summary>
        public void Status(string message, bool success) =>
            _server.SendNotification(Methods.Status, new StatusParams { Message = message, Success = success });
    }
}
