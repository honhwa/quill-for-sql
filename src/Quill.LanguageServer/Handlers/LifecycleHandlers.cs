using System.Collections.Generic;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>initialize, initialized, shutdown, exit.</summary>
    internal sealed class LifecycleHandlers
    {
        private readonly LspServer _server;
        private readonly EngineHost _engine;
        private readonly ClientNotifier _client;
        private readonly IReadOnlyList<ILspFeature> _features;
        private readonly Logger _log;

        public LifecycleHandlers(LspServer server, EngineHost engine, ClientNotifier client, IReadOnlyList<ILspFeature> features, Logger log)
        {
            _server = server;
            _engine = engine;
            _client = client;
            _features = features;
            _log = log;
        }

        public void Register()
        {
            _server.OnRequest<InitializeParams, InitializeResult>(Methods.Initialize, Initialize);
            _server.OnNotification(Methods.Initialized, Initialized);
            _server.OnRequest<object>(Methods.Shutdown, Shutdown);
            _server.OnNotification(Methods.Exit, _server.RequestExit);
        }

        private InitializeResult Initialize(InitializeParams p)
        {
            if (p.ClientInfo != null) _log.Info($"Client: {p.ClientInfo.Name} {p.ClientInfo.Version}");
            _engine.Start(p.InitializationOptions?.SettingsDirectory);

            var capabilities = new ServerCapabilities();
            foreach (var feature in _features) feature.AddCapabilities(capabilities);

            _server.MarkInitialized();
            return new InitializeResult
            {
                Capabilities = capabilities,
                ServerInfo = new ServerInfo { Name = "Quill", Version = Program.Version },
            };
        }

        private void Initialized()
        {
            // Settings problems found at startup are reported once the client is ready to listen.
            var error = _engine.State.LastError;
            if (error == null) return;
            _client.Status("Settings error: " + error, false);
            _client.Log(MessageType.Error, "Quill settings error: " + error);
        }

        private object Shutdown()
        {
            _server.MarkShutDown();
            _engine.Dispose();
            return null;
        }
    }
}
