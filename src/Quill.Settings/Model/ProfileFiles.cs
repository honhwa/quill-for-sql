using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Settings.Model
{
    /// <summary>
    /// The profiles folder and settings.json of a Quill settings directory: which profiles there are, which one
    /// is active, and creating, copying and renaming them. SSMS and VS Code watch this directory and reload.
    /// </summary>
    public sealed class ProfileFiles
    {
        public ProfileFiles(SettingsStore store)
        {
            Store = store;
        }

        public SettingsStore Store { get; }

        /// <summary>Profile names (file names without .json); "Default" is always there, built in or as a file.</summary>
        public List<string> List()
        {
            var names = new List<string>();
            if (Directory.Exists(Store.ProfilesDirectory))
            {
                foreach (var f in Directory.GetFiles(Store.ProfilesDirectory, "*.json"))
                    names.Add(Path.GetFileNameWithoutExtension(f));
            }
            names = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (!names.Any(n => IsDefault(n))) names.Insert(0, SettingsStore.BuiltInProfileName);
            else
            {
                var d = names.First(IsDefault);
                names.Remove(d);
                names.Insert(0, d);
            }
            return names;
        }

        public static bool IsDefault(string name) => string.Equals(name, SettingsStore.BuiltInProfileName, StringComparison.OrdinalIgnoreCase);

        /// <summary>formatting.activeProfile in settings.json; "Default" when it is not set or the file cannot be read.</summary>
        public string ActiveName()
        {
            try
            {
                var name = Store.LoadSettings().Formatting.ActiveProfile;
                return string.IsNullOrWhiteSpace(name) ? SettingsStore.BuiltInProfileName : name;
            }
            catch (Exception)
            {
                return SettingsStore.BuiltInProfileName;
            }
        }

        /// <summary>Sets formatting.activeProfile, leaving the rest of settings.json as it is.</summary>
        /// <summary>Writes formatting.activeProfile into settings.json (only that key changes). Returns the file's new text.</summary>
        public string SetActive(string name)
        {
            string text = File.Exists(Store.SettingsPath) ? File.ReadAllText(Store.SettingsPath) : null;
            var editor = new JsonTextEditor(text);
            editor.Set(new[] { "formatting", "activeProfile" }, new JsonString(name));
            WriteText(Store.SettingsPath, editor.Text);
            return editor.Text;
        }

        public string PathOf(string name) => Store.ProfilePath(name);

        public bool Exists(string name) => File.Exists(PathOf(name));

        /// <summary>The profile file's text, or null when it has no file (the built-in Default).</summary>
        public string ReadText(string name)
        {
            var path = PathOf(name);
            if (!File.Exists(path)) return null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public void Write(string name, string text) => WriteText(PathOf(name), text);

        /// <summary>Why a name cannot be used for a new profile, or null when it can.</summary>
        public string ValidateNewName(string name, string except = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Enter a name.";
            name = name.Trim();
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "A name cannot contain \\ / : * ? \" < > |";
            if (name.Length > 80) return "That name is too long.";
            if (List().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(n, except, StringComparison.OrdinalIgnoreCase)))
                return "There is already a profile called " + name + ".";
            return null;
        }

        /// <summary>Writes a new profile file holding every option, named <paramref name="name"/>.</summary>
        public void Create(string name, FormatProfile profile)
        {
            var copy = profile.Clone();
            copy.Name = name;
            Write(name, JsonBinder.Write(copy) + "\n");
        }

        /// <summary>A new profile from existing file text (or the full profile when there is none), with its name changed.</summary>
        public void CreateFromText(string name, string text, FormatProfile fallback)
        {
            if (text == null)
            {
                Create(name, fallback);
                return;
            }
            var editor = new JsonTextEditor(text);
            editor.Set(new[] { "name" }, new JsonString(name));
            Write(name, editor.Text);
        }

        /// <summary>Renames the file and the name inside it, and follows it in settings.json when it is the active one.</summary>
        public void Rename(string from, string to)
        {
            var text = ReadText(from) ?? throw new InvalidOperationException("The built-in Default profile has no file to rename.");
            var editor = new JsonTextEditor(text);
            editor.Set(new[] { "name" }, new JsonString(to));
            bool wasActive = string.Equals(ActiveName(), from, StringComparison.OrdinalIgnoreCase);
            string oldPath = PathOf(from);
            string newPath = PathOf(to);
            WriteText(newPath, editor.Text);
            if (!string.Equals(Path.GetFullPath(oldPath), Path.GetFullPath(newPath), StringComparison.OrdinalIgnoreCase)) File.Delete(oldPath);
            if (wasActive) SetActive(to);
        }

        /// <summary>Writes UTF-8 without a BOM, creating the folder.</summary>
        public static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }
}
