using System;
using System.IO;
using Quill.Core;
using Quill.Core.Settings;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer
{
    /// <summary>An engine together with what was learned while loading it. Immutable.</summary>
    internal sealed class EngineState
    {
        public EngineState(QuillEngine engine, SettingsInfo info)
        {
            Engine = engine;
            Info = info;
        }

        public QuillEngine Engine { get; }
        public SettingsInfo Info { get; }
        public string LastError => Info.LastError;
    }

    /// <summary>
    /// Owns the settings store and the current <see cref="QuillEngine"/>. The engine is immutable, so a
    /// reload builds a new one and swaps the reference; requests in flight keep the one they started with.
    /// Reloads come from the file watcher (thread pool) or quill/reload (dispatcher thread).
    /// </summary>
    internal sealed class EngineHost : IDisposable
    {
        private readonly Logger _log;
        private readonly object _loadGate = new object();
        private SettingsStore _store;
        private volatile EngineState _state;

        public EngineHost(Logger log)
        {
            _log = log;
        }

        /// <summary>Raised after every reload (file watcher or <see cref="Reload"/>), on the reloading thread.</summary>
        public event Action<EngineState> Reloaded;

        public EngineState State => _state ?? throw new InvalidOperationException("The engine has not been started");
        public QuillEngine Engine => State.Engine;

        /// <summary>Loads settings from <paramref name="settingsDirectory"/> (null: the default directory) and starts watching it.</summary>
        public void Start(string settingsDirectory)
        {
            _store = new SettingsStore(NormalizeDirectory(settingsDirectory));
            Load();
            _log.Info($"Settings directory: {_store.Directory}, profile: {State.Info.ActiveProfile}");
            if (State.LastError != null) _log.Warn("Settings error: " + State.LastError);

            try
            {
                _store.Changed += OnSettingsChanged;
                _store.EnableWatching();
            }
            catch (Exception ex)
            {
                _log.Warn($"Cannot watch {_store.Directory} ({ex.Message}); run Quill: Reload Settings after editing.");
            }
        }

        public EngineState Reload()
        {
            var state = Load();
            try
            {
                Reloaded?.Invoke(state);
            }
            catch (Exception ex)
            {
                _log.Error("Reload listener failed", ex);
            }
            return state;
        }

        /// <summary>Writes settings.json with defaults if it does not exist yet.</summary>
        public void EnsureSettingsFile() => _store.EnsureSettingsFile();

        public void Dispose() => _store?.Dispose();

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            // Runs on a timer thread: an exception escaping here would terminate the process.
            try
            {
                _log.Info("Settings changed on disk, reloading");
                Reload();
            }
            catch (Exception ex)
            {
                _log.Error("Reloading settings failed", ex);
            }
        }

        private EngineState Load()
        {
            lock (_loadGate)
            {
                var previous = _state;
                QuillEngine engine;
                string error;
                try
                {
                    engine = QuillEngine.Load(_store);
                    error = _store.LastError;
                }
                catch (Exception ex)
                {
                    engine = null;
                    error = ex.Message;
                }

                // A half-edited settings.json must not silently switch formatting back to the defaults:
                // keep the last good engine and report the error until the file is fixed.
                if (error != null && previous != null) engine = previous.Engine;
                engine ??= new QuillEngine(null, null);

                var state = new EngineState(engine, BuildInfo(engine, error));
                _state = state;
                return state;
            }
        }

        private SettingsInfo BuildInfo(QuillEngine engine, string error)
        {
            var profile = engine.Settings.Formatting?.ActiveProfile;
            if (string.IsNullOrWhiteSpace(profile)) profile = SettingsStore.BuiltInProfileName;
            return new SettingsInfo
            {
                Directory = _store.Directory,
                SettingsPath = _store.SettingsPath,
                ProfilePath = _store.ProfilePath(profile),
                ActiveProfile = profile,
                LastError = error,
            };
        }

        /// <summary>Expands %VARS% and ~, and makes the path absolute. Null or blank means the default directory.</summary>
        private static string NormalizeDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;
            try
            {
                var path = Environment.ExpandEnvironmentVariables(directory.Trim());
                if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Substring(Math.Min(2, path.Length)));
                return Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                throw RpcException.InvalidParams($"Invalid settings directory '{directory}': {ex.Message}");
            }
        }
    }
}
