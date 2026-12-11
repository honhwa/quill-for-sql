using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>quill/settingsInfo, quill/ensureSettingsFile, quill/reload, and status reports for reloads.</summary>
    internal sealed class SettingsHandlers : ILspFeature
    {
        private readonly EngineHost _engine;
        private readonly ClientNotifier _client;
        private readonly Logger _log;

        public SettingsHandlers(EngineHost engine, ClientNotifier client, Logger log)
        {
            _engine = engine;
            _client = client;
            _log = log;
        }

        public void Register(LspServer server)
        {
            server.OnRequest(Methods.SettingsInfo, () => _engine.State.Info);
            server.OnRequest(Methods.EnsureSettingsFile, EnsureSettingsFile);
            server.OnRequest(Methods.Reload, () => _engine.Reload().Info);
            _engine.Reloaded += ReportReload;
        }

        public void AddCapabilities(ServerCapabilities capabilities)
        {
            // quill/* requests need no capability: the Quill client knows them.
        }

        private SettingsInfo EnsureSettingsFile()
        {
            _engine.EnsureSettingsFile();
            return _engine.State.Info;
        }

        private void ReportReload(EngineState state)
        {
            if (state.LastError == null)
            {
                _log.Info($"Settings reloaded, profile {state.Info.ActiveProfile}");
                _client.Status($"Settings reloaded (profile {state.Info.ActiveProfile})", true);
            }
            else
            {
                _log.Warn("Settings error: " + state.LastError);
                _client.Status("Settings error, keeping the previous settings: " + state.LastError, false);
                _client.Log(MessageType.Error, "Quill settings error: " + state.LastError);
            }
        }
    }
}
