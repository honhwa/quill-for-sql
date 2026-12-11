using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.JsonRpc
{
    /// <summary>
    /// JSON-RPC 2.0 dispatcher with the LSP lifecycle rules. Handlers register one method each with
    /// <see cref="OnRequest{TParams,TResult}"/> / <see cref="OnNotification{TParams}"/>; params are bound
    /// with System.Text.Json and results serialized back.
    ///
    /// Messages are handled one at a time, in order, on the thread that calls <see cref="Run"/>, so
    /// handlers see a consistent document state without locking. <see cref="SendNotification"/> is
    /// thread-safe.
    /// </summary>
    internal sealed class LspServer
    {
        private delegate object RequestHandler(JsonElement? @params);
        private delegate void NotificationHandler(JsonElement? @params);

        private enum Lifecycle { AwaitingInitialize, Running, ShutDown }

        private readonly Dictionary<string, RequestHandler> _requests = new Dictionary<string, RequestHandler>(StringComparer.Ordinal);
        private readonly Dictionary<string, NotificationHandler> _notifications = new Dictionary<string, NotificationHandler>(StringComparer.Ordinal);
        private readonly MessageTransport _transport;
        private readonly Logger _log;
        private Lifecycle _state = Lifecycle.AwaitingInitialize;
        private bool _exitRequested;

        public LspServer(MessageTransport transport, Logger log)
        {
            _transport = transport;
            _log = log;
        }

        // ------------------------------------------------------------------ registration

        /// <summary>Registers a request whose params are required.</summary>
        public void OnRequest<TParams, TResult>(string method, Func<TParams, TResult> handler) where TParams : class =>
            _requests[method] = p => handler(BindParams<TParams>(method, p));

        /// <summary>Registers a request that takes no params (any params sent are ignored).</summary>
        public void OnRequest<TResult>(string method, Func<TResult> handler) =>
            _requests[method] = _ => handler();

        public void OnNotification<TParams>(string method, Action<TParams> handler) where TParams : class =>
            _notifications[method] = p => handler(BindParams<TParams>(method, p));

        public void OnNotification(string method, Action handler) =>
            _notifications[method] = _ => handler();

        // ------------------------------------------------------------------ lifecycle (called by handlers)

        /// <summary>Called by the initialize handler once it has succeeded.</summary>
        public void MarkInitialized() => _state = Lifecycle.Running;

        /// <summary>Called by the shutdown handler: from now on only exit is accepted.</summary>
        public void MarkShutDown() => _state = Lifecycle.ShutDown;

        /// <summary>Called by the exit handler: <see cref="Run"/> returns after the current message.</summary>
        public void RequestExit() => _exitRequested = true;

        // ------------------------------------------------------------------ outgoing

        public void SendNotification(string method, object @params)
        {
            try
            {
                _transport.Write(Serialize(w =>
                {
                    w.WriteString("method", method);
                    if (@params != null)
                    {
                        w.WritePropertyName("params");
                        JsonSerializer.Serialize(w, @params, @params.GetType(), RpcJson.Options);
                    }
                }));
            }
            catch (Exception ex)
            {
                _log.Error($"Could not send {method}", ex);
            }
        }

        // ------------------------------------------------------------------ main loop

        /// <summary>Serves messages until exit or end of input. Returns the process exit code.</summary>
        public int Run()
        {
            while (!_exitRequested)
            {
                byte[] body;
                try
                {
                    body = _transport.Read();
                }
                catch (Exception ex)
                {
                    _log.Error("Reading from the client failed", ex);
                    break;
                }

                if (body == null)
                {
                    _log.Info("Input closed");
                    break;
                }

                try
                {
                    HandleMessage(body);
                }
                catch (Exception ex)
                {
                    // Last line of defense: one bad message must never stop the server.
                    _log.Error("Unhandled error while processing a message", ex);
                }
            }

            // LSP: exit code 0 if shutdown came first, 1 otherwise.
            return _state == Lifecycle.ShutDown ? 0 : 1;
        }

        private void HandleMessage(byte[] body)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                _log.Warn("Received invalid JSON: " + ex.Message);
                SendError(null, ErrorCodes.ParseError, "Parse error: " + ex.Message);
                return;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    SendError(null, ErrorCodes.InvalidRequest, "A message must be a JSON object");
                    return;
                }

                JsonElement? id = null;
                if (root.TryGetProperty("id", out var idElement) && (idElement.ValueKind == JsonValueKind.Number || idElement.ValueKind == JsonValueKind.String))
                    id = idElement.Clone();

                string method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                JsonElement? @params = root.TryGetProperty("params", out var p) && p.ValueKind != JsonValueKind.Null ? p : (JsonElement?)null;

                if (method == null)
                {
                    // A response to a server-to-client request. The server sends none yet.
                    if (root.TryGetProperty("result", out _) || root.TryGetProperty("error", out _)) return;
                    SendError(id, ErrorCodes.InvalidRequest, "Missing method");
                    return;
                }

                if (id.HasValue) DispatchRequest(id.Value, method, @params);
                else DispatchNotification(method, @params);
            }
        }

        private void DispatchRequest(JsonElement id, string method, JsonElement? @params)
        {
            var timer = Stopwatch.StartNew();
            byte[] response;
            try
            {
                if (_state == Lifecycle.AwaitingInitialize && method != Methods.Initialize)
                    throw new RpcException(ErrorCodes.ServerNotInitialized, "The server has not been initialized");
                if (_state != Lifecycle.AwaitingInitialize && method == Methods.Initialize)
                    throw new RpcException(ErrorCodes.InvalidRequest, "initialize was already received");
                if (_state == Lifecycle.ShutDown)
                    throw new RpcException(ErrorCodes.InvalidRequest, "The server is shutting down");
                if (!_requests.TryGetValue(method, out var handler))
                    throw new RpcException(ErrorCodes.MethodNotFound, "Unhandled method " + method);

                var result = handler(@params);
                response = Serialize(w =>
                {
                    WriteId(w, id);
                    w.WritePropertyName("result");
                    JsonSerializer.Serialize(w, result, result?.GetType() ?? typeof(object), RpcJson.Options);
                });
            }
            catch (RpcException ex)
            {
                _log.Trace($"{method} -> error {ex.Code}: {ex.Message}");
                SendError(id, ex.Code, ex.Message);
                return;
            }
            catch (Exception ex)
            {
                _log.Error($"{method} failed", ex);
                SendError(id, ErrorCodes.InternalError, $"{method} failed: {ex.Message}");
                return;
            }

            Send(response);
            _log.Trace($"{method} handled in {timer.ElapsedMilliseconds} ms");
        }

        private void DispatchNotification(string method, JsonElement? @params)
        {
            if (_state == Lifecycle.AwaitingInitialize && method != Methods.Exit)
            {
                _log.Trace($"Dropping {method}: not initialized yet");
                return;
            }

            if (!_notifications.TryGetValue(method, out var handler))
            {
                // $/cancelRequest, $/setTrace and anything else the server does not care about.
                _log.Trace("Ignoring notification " + method);
                return;
            }

            try
            {
                handler(@params);
            }
            catch (Exception ex)
            {
                _log.Error($"{method} failed", ex);
            }
        }

        // ------------------------------------------------------------------ helpers

        private static TParams BindParams<TParams>(string method, JsonElement? @params) where TParams : class
        {
            if (!@params.HasValue) throw RpcException.InvalidParams($"{method}: params are required");
            TParams value;
            try
            {
                value = @params.Value.Deserialize<TParams>(RpcJson.Options);
            }
            catch (JsonException ex)
            {
                throw RpcException.InvalidParams($"{method}: {ex.Message}");
            }
            return value ?? throw RpcException.InvalidParams($"{method}: params are required");
        }

        private void SendError(JsonElement? id, int code, string message)
        {
            try
            {
                Send(Serialize(w =>
                {
                    WriteId(w, id);
                    w.WritePropertyName("error");
                    JsonSerializer.Serialize(w, new ResponseError { Code = code, Message = message }, RpcJson.Options);
                }));
            }
            catch (Exception ex)
            {
                _log.Error("Could not send an error response", ex);
            }
        }

        private void Send(byte[] message)
        {
            try
            {
                _transport.Write(message);
            }
            catch (IOException ex)
            {
                _log.Error("Writing to the client failed", ex);
            }
        }

        private static void WriteId(Utf8JsonWriter w, JsonElement? id)
        {
            w.WritePropertyName("id");
            if (id.HasValue) id.Value.WriteTo(w);
            else w.WriteNullValue();
        }

        /// <summary>Builds {"jsonrpc":"2.0", ...members written by <paramref name="body"/>}.</summary>
        private static byte[] Serialize(Action<Utf8JsonWriter> body)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                body(w);
                w.WriteEndObject();
            }
            return buffer.WrittenSpan.ToArray();
        }
    }
}
