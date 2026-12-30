using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Json;

namespace Quill.Core.Settings
{
    /// <summary>
    /// A Quill settings export: settings.json, My Servers, formatting profiles and snippets in one JSON file, to back
    /// up, move to another computer or share. Every part is optional; an import takes the parts chosen from it.
    /// My Servers (settings.json's servers and environmentRules) is a part of its own because it names servers,
    /// which a shared file may leave out.
    /// </summary>
    public sealed class SettingsBundle
    {
        /// <summary>The property that marks a file as an export; its value is the format's version.</summary>
        public const string Marker = "quillSettingsExport";
        public const int FormatVersion = 1;
        /// <summary>The settings.json properties that make up My Servers.</summary>
        public static readonly string[] ServerKeys = { "servers", "environmentRules" };

        public string QuillVersion { get; set; }
        public DateTime? Exported { get; set; }
        /// <summary>settings.json without <see cref="ServerKeys"/>; null when the file has no settings.</summary>
        public JsonObject Settings { get; set; }
        /// <summary><see cref="ServerKeys"/> from settings.json; null when the file has no servers.</summary>
        public JsonObject Servers { get; set; }
        /// <summary>Profiles, each with its "name".</summary>
        public List<JsonObject> Profiles { get; } = new List<JsonObject>();
        /// <summary>The snippets; null when the file has none.</summary>
        public List<Snippet> Snippets { get; set; }

        public int ServerCount => (Servers?["servers"] as JsonArray)?.Items.Count ?? 0;

        /// <summary>formatting.activeProfile of <see cref="Settings"/>, or null.</summary>
        public string ActiveProfile => ((Settings?["formatting"] as JsonObject)?["activeProfile"] as JsonString)?.Value;

        public static string ProfileName(JsonObject profile) => ((profile?["name"] as JsonString)?.Value ?? "").Trim();

        public IEnumerable<string> ProfileNames => Profiles.Select(ProfileName);

        // ---------------------------------------------------------------- the file

        public string ToJson()
        {
            var root = new JsonObject();
            root[Marker] = new JsonNumber(FormatVersion);
            if (!string.IsNullOrEmpty(QuillVersion)) root["quillVersion"] = new JsonString(QuillVersion);
            if (Exported.HasValue) root["exported"] = new JsonString(Exported.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            if (Settings != null) root["settings"] = Settings;
            if (Servers != null) root["servers"] = Servers;
            if (Profiles.Count > 0)
            {
                var profiles = new JsonArray();
                foreach (var p in Profiles) profiles.Add(p);
                root["profiles"] = profiles;
            }
            if (Snippets != null)
            {
                // The snippets as snippets.json writes them (multi-line bodies as arrays of lines), without its comment.
                var written = JsonNode.Parse(SnippetFile.Write(Snippets)) as JsonObject;
                root["snippets"] = written?["snippets"] ?? new JsonArray();
            }
            return root.ToJson(true) + "\n";
        }

        /// <summary>Reads an export. Throws <see cref="FormatException"/> with a message to show when the text is not one.</summary>
        public static SettingsBundle Parse(string text)
        {
            JsonObject root;
            try
            {
                root = JsonNode.Parse(text ?? "") as JsonObject;
            }
            catch (JsonException ex)
            {
                throw new FormatException("It is not valid JSON: " + ex.Message);
            }
            if (root == null || !(root[Marker] is JsonNumber version))
                throw new FormatException("It is not a Quill settings export.");
            if (version.Value > FormatVersion)
                throw new FormatException("It comes from a newer Quill. Update Quill, then import it.");

            var bundle = new SettingsBundle
            {
                QuillVersion = (root["quillVersion"] as JsonString)?.Value,
                Settings = root["settings"] as JsonObject,
                Servers = root["servers"] as JsonObject,
            };
            if (root["exported"] is JsonString exported &&
                DateTime.TryParse(exported.Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
                bundle.Exported = when;
            if (root["profiles"] is JsonArray profiles)
            {
                foreach (var node in profiles)
                {
                    if (node is JsonObject p && ProfileName(p).Length > 0 && ProfileName(p).IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                        bundle.Profiles.Add(p);
                }
            }
            if (root["snippets"] is JsonArray snippets)
            {
                try
                {
                    bundle.Snippets = SnippetFile.Parse(snippets.ToJson(true));
                }
                catch (JsonException ex)
                {
                    throw new FormatException("Its snippets could not be read: " + ex.Message);
                }
            }
            return bundle;
        }

        // ---------------------------------------------------------------- export

        /// <summary>What a settings folder holds that an export can take, and what of it could not be read.</summary>
        public sealed class Contents
        {
            public bool HasSettings;
            public int ServerCount;
            /// <summary>Environment rules, which name servers too (part of My Servers).</summary>
            public int RuleCount;
            /// <summary>Profiles with a file, in the order the Settings window lists them.</summary>
            public List<string> Profiles = new List<string>();
            /// <summary>snippets.json exists (Quill's own snippets need no export).</summary>
            public bool HasSnippets;
            public int SnippetCount;
            /// <summary>Files that could not be read, with why.</summary>
            public List<string> Unreadable = new List<string>();
        }

        public static Contents Survey(SettingsStore store)
        {
            var c = new Contents();
            var settings = ReadObject(store.SettingsPath, c.Unreadable);
            c.HasSettings = settings != null;
            c.ServerCount = (settings?["servers"] as JsonArray)?.Items.Count ?? 0;
            c.RuleCount = (settings?["environmentRules"] as JsonArray)?.Items.Count ?? 0;
            foreach (var path in ProfileFiles(store))
                if (ReadObject(path, c.Unreadable) != null) c.Profiles.Add(Path.GetFileNameWithoutExtension(path));
            if (File.Exists(store.SnippetsPath))
            {
                try
                {
                    c.SnippetCount = SnippetFile.Parse(ReadText(store.SnippetsPath)).Count;
                    c.HasSnippets = true;
                }
                catch (Exception ex)
                {
                    c.Unreadable.Add(store.SnippetsPath + ": " + ex.Message);
                }
            }
            return c;
        }

        /// <summary>An export of the parts named. Files that cannot be read are left out (<see cref="Survey"/> lists them).</summary>
        public static SettingsBundle Export(SettingsStore store, bool settings, bool servers, IEnumerable<string> profiles, bool snippets, string quillVersion)
        {
            var bundle = new SettingsBundle { QuillVersion = quillVersion, Exported = DateTime.UtcNow };
            var ignored = new List<string>();
            if (settings || servers)
            {
                var file = ReadObject(store.SettingsPath, ignored) ?? new JsonObject();
                if (settings) bundle.Settings = Without(file, ServerKeys);
                if (servers) bundle.Servers = Only(file, ServerKeys);
            }
            foreach (var name in profiles ?? Enumerable.Empty<string>())
            {
                var p = ReadObject(store.ProfilePath(name), ignored);
                if (p == null) continue;
                if (ProfileName(p).Length == 0) p["name"] = new JsonString(name);
                bundle.Profiles.Add(p);
            }
            if (snippets && File.Exists(store.SnippetsPath))
            {
                try
                {
                    bundle.Snippets = SnippetFile.Parse(ReadText(store.SnippetsPath));
                }
                catch (Exception)
                {
                    // Listed by Survey.
                }
            }
            return bundle;
        }

        // ---------------------------------------------------------------- import

        /// <summary>The parts of an export to import.</summary>
        public sealed class Choice
        {
            public bool Settings;
            public bool Servers;
            public HashSet<string> Profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public bool Snippets;
        }

        /// <summary>What an import changed.</summary>
        public sealed class Result
        {
            public bool SettingsWritten;
            public bool ServersWritten;
            public List<string> ProfilesAdded = new List<string>();
            public List<string> ProfilesReplaced = new List<string>();
            public int SnippetsAdded;
            public int SnippetsReplaced;
            /// <summary>The export's active profile was not imported and does not exist here: the active one stayed.</summary>
            public string ActiveProfileKept;
        }

        /// <summary>How importing the snippets would go: new shortcuts, and shortcuts that replace one already there.</summary>
        public (int Added, int Replaced) SnippetChanges(SettingsStore store)
        {
            if (Snippets == null) return (0, 0);
            var mine = new HashSet<string>(store.LoadSnippets().Select(s => s.Shortcut), StringComparer.OrdinalIgnoreCase);
            var theirs = Snippets.Select(s => s.Shortcut).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int replaced = theirs.Count(mine.Contains);
            return (theirs.Count - replaced, replaced);
        }

        /// <summary>
        /// Writes the chosen parts into the folder: settings replace settings.json (keeping My Servers unless that is
        /// chosen too), My Servers replaces the server list, a profile replaces the profile of its name, and snippets
        /// are added, replacing those with the same shortcut. Call <see cref="Backup"/> first.
        /// </summary>
        public Result ImportInto(SettingsStore store, Choice choice)
        {
            var result = new Result();
            foreach (var p in Profiles.Where(p => choice.Profiles.Contains(ProfileName(p))))
            {
                string name = ProfileName(p);
                string path = store.ProfilePath(name);
                (File.Exists(path) ? result.ProfilesReplaced : result.ProfilesAdded).Add(name);
                WriteText(path, p.ToJson(true) + "\n");
            }

            bool settings = choice.Settings && Settings != null;
            bool servers = choice.Servers && Servers != null;
            if (settings || servers)
            {
                var current = File.Exists(store.SettingsPath) ? ReadObject(store.SettingsPath, new List<string>()) : new JsonObject();
                if (current == null && !settings) throw new IOException("settings.json could not be read, so My Servers cannot be written into it. Fix the file, or import the settings too.");
                var file = settings ? Without(Settings, ServerKeys) : current;
                var source = servers ? Servers : current ?? new JsonObject();
                foreach (var key in ServerKeys)
                {
                    var value = source[key];
                    if (value != null) file[key] = value;
                    else if (servers) file[key] = new JsonArray();
                }
                if (settings)
                {
                    string active = ActiveProfile;
                    if (!string.IsNullOrWhiteSpace(active) && !string.Equals(active, SettingsStore.BuiltInProfileName, StringComparison.OrdinalIgnoreCase) &&
                        !File.Exists(store.ProfilePath(active)))
                    {
                        result.ActiveProfileKept = active;
                        var formatting = file["formatting"] as JsonObject ?? new JsonObject();
                        string mine = ((current?["formatting"] as JsonObject)?["activeProfile"] as JsonString)?.Value;
                        formatting["activeProfile"] = new JsonString(string.IsNullOrWhiteSpace(mine) ? SettingsStore.BuiltInProfileName : mine);
                        file["formatting"] = formatting;
                    }
                }
                WriteText(store.SettingsPath, file.ToJson(true) + "\n");
                result.SettingsWritten = settings;
                result.ServersWritten = servers;
            }

            if (choice.Snippets && Snippets != null)
            {
                var merged = store.LoadSnippets();
                foreach (var s in Snippets)
                {
                    int at = merged.FindIndex(m => string.Equals(m.Shortcut, s.Shortcut, StringComparison.OrdinalIgnoreCase));
                    if (at >= 0)
                    {
                        merged[at] = s;
                        result.SnippetsReplaced++;
                    }
                    else
                    {
                        merged.Add(s);
                        result.SnippetsAdded++;
                    }
                }
                store.SaveSnippets(merged);
            }
            return result;
        }

        /// <summary>
        /// Copies settings.json, snippets.json and the profiles as they are into a new folder under backups ("Before
        /// import" and the time, or <paramref name="why"/>), so an import or another change Quill makes can be undone
        /// by copying them back. Returns the folder, or null when there was nothing to copy.
        /// </summary>
        public static string Backup(SettingsStore store, DateTime now, string why = "Before import")
        {
            var files = new List<string>();
            if (File.Exists(store.SettingsPath)) files.Add(store.SettingsPath);
            if (File.Exists(store.SnippetsPath)) files.Add(store.SnippetsPath);
            files.AddRange(ProfileFiles(store));
            if (files.Count == 0) return null;
            string folder = Path.Combine(store.Directory, "backups", why + " " + now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture));
            foreach (var f in files)
            {
                string relative = f.Substring(store.Directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string target = Path.Combine(folder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(f, target, true);
            }
            return folder;
        }

        // ---------------------------------------------------------------- helpers

        private static IEnumerable<string> ProfileFiles(SettingsStore store) =>
            Directory.Exists(store.ProfilesDirectory)
                ? Directory.GetFiles(store.ProfilesDirectory, "*.json").OrderBy(f => !string.Equals(Path.GetFileNameWithoutExtension(f), SettingsStore.BuiltInProfileName, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
                : Enumerable.Empty<string>();

        private static JsonObject ReadObject(string path, List<string> unreadable)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return JsonNode.Parse(ReadText(path)) as JsonObject ?? throw new JsonException("Expected an object.");
            }
            catch (Exception ex)
            {
                unreadable.Add(path + ": " + ex.Message);
                return null;
            }
        }

        private static string ReadText(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs)) return reader.ReadToEnd();
        }

        private static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        }

        private static JsonObject Without(JsonObject o, string[] keys)
        {
            var copy = new JsonObject();
            foreach (var kv in o)
                if (!keys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) copy[kv.Key] = kv.Value;
            return copy;
        }

        private static JsonObject Only(JsonObject o, string[] keys)
        {
            var copy = new JsonObject();
            foreach (var key in keys)
                if (o[key] != null) copy[key] = o[key];
            return copy;
        }
    }
}
