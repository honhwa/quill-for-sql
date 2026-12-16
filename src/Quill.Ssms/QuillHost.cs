using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Quill.Core;
using Quill.Core.Settings;
using Quill.Ssms.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// The one shared service of the SSMS host: holds the current <see cref="QuillEngine"/>, reloads it when the
    /// settings files change, and talks to the shell (status bar, "Quill" output pane).
    ///
    /// Both entry points use it: the MEF text view listener (always loaded with the editor) and QuillPackage
    /// (loaded on demand when a Quill menu command runs). Whichever comes first initializes it.
    /// </summary>
    internal static class QuillHost
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<string> LoggedOnce = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static SettingsStore _store;
        private static QuillEngine _engine;
        private static Dispatcher _ui;
        private static ServiceSource _services;
        private static bool _servicesFromPackage;
        private static IVsOutputWindowPane _pane;

        // Editor (MEF) services, captured by QuillTextViewListener. The package side has no MEF access of its
        // own (IComponentModel would need a ComponentModelHost version that matches every SSMS).
        public static IVsEditorAdaptersFactoryService AdaptersFactory { get; set; }
        public static ITextBufferUndoManagerProvider UndoManagerProvider { get; set; }
        public static ITextUndoHistoryRegistry UndoHistoryRegistry { get; set; }
        public static ITextDocumentFactoryService DocumentFactory { get; set; }
        /// <summary>For the colors a query editor really shows (<see cref="Features.Highlight.EditorPalette"/>).</summary>
        public static Microsoft.VisualStudio.Text.Classification.IClassifierAggregatorService ClassifierAggregator { get; set; }
        public static Microsoft.VisualStudio.Text.Classification.IClassificationFormatMapService ClassificationFormatMaps { get; set; }

        public static ServiceSource Services => _services;

        public static SettingsStore Store
        {
            get
            {
                EnsureInitialized();
                return _store;
            }
        }

        /// <summary>The current engine. Immutable; replaced as a whole when settings change.</summary>
        public static QuillEngine Engine
        {
            get
            {
                EnsureInitialized();
                return Volatile.Read(ref _engine);
            }
        }

        /// <summary>Call on the UI thread first (captures the dispatcher used for status bar updates).</summary>
        public static void EnsureInitialized()
        {
            if (Volatile.Read(ref _store) != null) return;
            lock (Gate)
            {
                if (_store != null) return;
                _ui = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

                var store = new SettingsStore();
                Log.Write("Settings directory: " + store.Directory);
                var engine = LoadEngine(store, out string error);
                Volatile.Write(ref _engine, engine);
                try
                {
                    store.EnableWatching();
                    store.Changed += (s, e) => Reload(manual: false);
                }
                catch (Exception ex)
                {
                    Log.Error("SettingsStore.EnableWatching", ex);
                }
                Volatile.Write(ref _store, store);
                Log.Write($"Engine ready: profile '{engine.Profile.Name}', formatOnSemicolon={engine.Settings.Formatting.FormatOnSemicolon}, formatOnPaste={engine.Settings.Formatting.FormatOnPaste}, {SnippetSource(store, engine, error)}");
                if (error != null) ReportSettingsError(error);
                else
                {
                    string warning = MissingProfileWarning(store, engine);
                    if (warning != null)
                    {
                        Log.Write(warning);
                        WriteOutput(warning);
                    }
                }
            }
        }

        /// <summary>Rebuilds the engine from disk (settings watcher, or Quill > Reload Settings).</summary>
        public static void Reload(bool manual)
        {
            try
            {
                var store = Store;
                QuillEngine engine;
                string error;
                lock (Gate)
                {
                    engine = LoadEngine(store, out error);
                    Volatile.Write(ref _engine, engine);
                }
                Log.Write($"Settings reloaded ({(manual ? "manual" : "file change")}): profile '{engine.Profile.Name}', {SnippetSource(store, engine, error)}" + (error != null ? ", error: " + error : ""));
                if (error != null)
                {
                    ReportSettingsError(error);
                    return;
                }
                string warning = MissingProfileWarning(store, engine);
                if (warning != null)
                {
                    SetStatus("Quill: " + warning);
                    WriteOutput(warning);
                }
                else
                {
                    SetStatus($"Quill: settings reloaded (profile {engine.Profile.Name})");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Reload", ex);
            }
        }

        public static void Shutdown()
        {
            try
            {
                Features.Tabs.TabsFeature.Stop();
                Features.Updates.UpdateFeature.Stop();
                _store?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Error("Shutdown", ex);
            }
        }

        /// <summary>
        /// Offers a way to reach shell services. The package's site always wins; a provider found on a text view
        /// is used until the package loads (the package is only loaded when a Quill menu command runs).
        /// </summary>
        public static void OfferServices(ServiceSource services, bool fromPackage)
        {
            if (services == null) return;
            lock (Gate)
            {
                if (fromPackage || (_services == null && !_servicesFromPackage))
                {
                    _services = services;
                    _servicesFromPackage |= fromPackage;
                    _pane = null;
                }
            }
        }

        /// <summary>Writes a message to the log once per session for a given key (content type tuning etc).</summary>
        public static void LogOnce(string key, string message)
        {
            lock (LoggedOnce)
            {
                if (!LoggedOnce.Add(key)) return;
            }
            Log.Write(message);
        }

        public static void SetStatus(string text)
        {
            OnUiThread(() =>
            {
                var bar = _services?.Get<IVsStatusbar>(typeof(SVsStatusbar));
                if (bar == null) return;
                bar.IsFrozen(out int frozen);
                if (frozen != 0) bar.FreezeOutput(0);
                bar.SetText(text ?? "");
            });
        }

        /// <summary>Appends a line to the "Quill" Output window pane (created on first use).</summary>
        public static void WriteOutput(string line, bool activate = false)
        {
            OnUiThread(() =>
            {
                var pane = GetPane();
                if (pane == null)
                {
                    Log.Write("(no output pane) " + line);
                    return;
                }
                pane.OutputString(line + Environment.NewLine);
                if (activate) pane.Activate();
            });
        }

        private static IVsOutputWindowPane GetPane()
        {
            if (_pane != null) return _pane;
            var window = _services?.Get<IVsOutputWindow>(typeof(SVsOutputWindow));
            if (window == null) return null;
            var id = Guids.OutputPane;
            if (window.GetPane(ref id, out IVsOutputWindowPane pane) < 0 || pane == null)
            {
                window.CreatePane(ref id, "Quill", 1, 0);
                window.GetPane(ref id, out pane);
            }
            _pane = pane;
            return pane;
        }

        internal static void OnUiThread(Action action)
        {
            void Run()
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log.Error("UI update", ex);
                }
            }

            var ui = _ui;
            if (ui == null || ui.CheckAccess()) Run();
            else ui.BeginInvoke((Action)Run);
        }

        private static QuillEngine LoadEngine(SettingsStore store, out string error)
        {
            try
            {
                var engine = QuillEngine.Load(store);
                error = store.LastError;
                return engine;
            }
            catch (Exception ex)
            {
                // Load is not expected to throw (bad files are reported through LastError), but never fail the host.
                error = ex.Message;
                Log.Error("QuillEngine.Load", ex);
                return new QuillEngine(new QuillSettings(), new FormatProfile());
            }
        }

        /// <summary>For the log: how many snippets the engine has and where they came from.</summary>
        private static string SnippetSource(SettingsStore store, QuillEngine engine, string error)
        {
            string path = store.SnippetsPath;
            if (!File.Exists(path)) return $"{engine.Snippets.Count} built-in snippets ({path} does not exist)";
            if (error != null && error.StartsWith(path, StringComparison.OrdinalIgnoreCase)) return $"{engine.Snippets.Count} built-in snippets ({path} could not be read)";
            return $"{engine.Snippets.Count} snippets from {path}";
        }

        private static void ReportSettingsError(string error)
        {
            SetStatus("Quill: settings error, using defaults where needed - " + error);
            WriteOutput("Settings error: " + error, activate: true);
        }

        private static string MissingProfileWarning(SettingsStore store, QuillEngine engine)
        {
            var wanted = engine.Settings.Formatting.ActiveProfile;
            if (string.IsNullOrWhiteSpace(wanted) || string.Equals(wanted, SettingsStore.BuiltInProfileName, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(store.ProfilePath(wanted)) ? null : $"profile '{wanted}' not found ({store.ProfilePath(wanted)}), using the built-in profile";
        }
    }
}
