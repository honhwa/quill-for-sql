using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using Quill.Core.Completion;
using Quill.Core.Json;

namespace Quill.Core.Settings
{
    /// <summary>
    /// Reads and writes the shared settings directory. Every host (SSMS, VS Code, CLI) points at the
    /// same directory so one settings.json and one set of profiles drive them all.
    ///
    /// Directory resolution: QUILL_HOME environment variable, otherwise %APPDATA%\Quill on Windows
    /// and ~/.config/quill elsewhere.
    /// </summary>
    public sealed class SettingsStore : IDisposable
    {
        public const string SettingsFileName = "settings.json";
        public const string ProfilesFolderName = "profiles";
        public const string BuiltInProfileName = "Default";
        public const string SnippetsFileName = "snippets.json";

        private FileSystemWatcher _watcher;
        private Timer _debounce;

        public SettingsStore(string directory = null)
        {
            Directory = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory;
        }

        public static string DefaultDirectory
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("QUILL_HOME");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData))
                    appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                return Path.Combine(appData, Path.DirectorySeparatorChar == '\\' ? "Quill" : "quill");
            }
        }

        public string Directory { get; }
        public string SettingsPath => Path.Combine(Directory, SettingsFileName);
        public string ProfilesDirectory => Path.Combine(Directory, ProfilesFolderName);
        public string SnippetsPath => Path.Combine(Directory, SnippetsFileName);

        /// <summary>Raised (debounced, on a thread-pool thread) when settings.json, snippets.json or a profile changes on disk.</summary>
        public event EventHandler Changed;

        /// <summary>Last load error, if the file exists but could not be parsed.</summary>
        public string LastError { get; private set; }

        public string ProfilePath(string name) => Path.Combine(ProfilesDirectory, SafeFileName(name) + ".json");

        public QuillSettings LoadSettings()
        {
            LastError = null;
            try
            {
                if (File.Exists(SettingsPath))
                    return JsonBinder.Read<QuillSettings>(ReadAllTextShared(SettingsPath));
            }
            catch (Exception ex)
            {
                LastError = $"{SettingsPath}: {ex.Message}";
            }
            return new QuillSettings();
        }

        /// <summary>Loads a profile by name. Unknown names and "Default" give the built-in profile.</summary>
        public FormatProfile LoadProfile(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) name = BuiltInProfileName;
            var path = ProfilePath(name);
            try
            {
                if (File.Exists(path))
                {
                    var p = JsonBinder.Read<FormatProfile>(ReadAllTextShared(path));
                    if (string.IsNullOrWhiteSpace(p.Name)) p.Name = name;
                    return p;
                }
            }
            catch (Exception ex)
            {
                LastError = $"{path}: {ex.Message}";
            }
            return new FormatProfile { Name = BuiltInProfileName };
        }

        public FormatProfile LoadActiveProfile(QuillSettings settings = null) =>
            LoadProfile((settings ?? LoadSettings()).Formatting.ActiveProfile);

        public void SaveSettings(QuillSettings settings)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(SettingsPath, JsonBinder.Write(settings) + "\n");
        }

        public void SaveProfile(FormatProfile profile)
        {
            System.IO.Directory.CreateDirectory(ProfilesDirectory);
            File.WriteAllText(ProfilePath(profile.Name), JsonBinder.Write(profile) + "\n");
        }

        /// <summary>Writes settings.json with defaults if it does not exist yet. Returns its path.</summary>
        public string EnsureSettingsFile()
        {
            if (!File.Exists(SettingsPath)) SaveSettings(new QuillSettings());
            return SettingsPath;
        }

        /// <summary>snippets.json, or the built-in snippets while it does not exist (or cannot be read: see <see cref="LastError"/>).</summary>
        public List<Snippet> LoadSnippets()
        {
            try
            {
                if (File.Exists(SnippetsPath))
                    return SnippetFile.Parse(ReadAllTextShared(SnippetsPath));
            }
            catch (Exception ex)
            {
                LastError = $"{SnippetsPath}: {ex.Message}";
            }
            return SnippetLibrary.CreateDefaults();
        }

        public void SaveSnippets(IEnumerable<Snippet> snippets)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(SnippetsPath, SnippetFile.Write(snippets));
        }

        /// <summary>Writes snippets.json with the built-in snippets if it does not exist yet. Returns its path.</summary>
        public string EnsureSnippetsFile()
        {
            if (!File.Exists(SnippetsPath)) SaveSnippets(SnippetLibrary.CreateDefaults());
            return SnippetsPath;
        }

        /// <summary>Starts raising <see cref="Changed"/> when files in the settings directory change.</summary>
        public void EnableWatching()
        {
            if (_watcher != null) return;
            System.IO.Directory.CreateDirectory(Directory);
            _debounce = new Timer(_ => Changed?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(Directory, "*.json") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            FileSystemEventHandler h = (s, e) => _debounce.Change(300, Timeout.Infinite);
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Deleted += h;
            _watcher.Renamed += (s, e) => _debounce.Change(300, Timeout.Infinite);
            _watcher.EnableRaisingEvents = true;
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            _debounce?.Dispose();
            _watcher = null;
        }

        private static string ReadAllTextShared(string path)
        {
            // Editors often hold the file open while saving; read with sharing and retry briefly.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs))
                        return sr.ReadToEnd();
                }
                catch (IOException) when (attempt < 3)
                {
                    Thread.Sleep(50);
                }
            }
        }

        private static string SafeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }
    }
}
