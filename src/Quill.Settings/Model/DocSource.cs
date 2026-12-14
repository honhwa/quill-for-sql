using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Quill.Settings.Model
{
    /// <summary>Doc comment text for the profile's types, properties and enum values.</summary>
    public interface IDocSource
    {
        string Property(PropertyInfo property);
        string EnumValue(Type enumType, string name);
    }

    /// <summary>Reads Quill.Core's XML documentation file (built with the assembly, embedded in Quill Settings).</summary>
    public sealed class DocSource : IDocSource
    {
        public static readonly IDocSource Empty = new DocSource(new Dictionary<string, string>());

        private readonly Dictionary<string, string> _members;

        private DocSource(Dictionary<string, string> members)
        {
            _members = members;
        }

        public static DocSource Parse(string xml)
        {
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            var doc = XDocument.Parse(xml);
            foreach (var m in doc.Descendants("member"))
            {
                var name = (string)m.Attribute("name");
                var summary = m.Element("summary");
                if (name == null || summary == null) continue;
                var text = Flatten(summary);
                if (text.Length > 0) members[name] = text;
            }
            return new DocSource(members);
        }

        public static DocSource Load(Stream stream)
        {
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return Parse(reader.ReadToEnd());
        }

        public string Property(PropertyInfo property)
        {
            var t = property.DeclaringType;
            return t == null ? null : Get("P:" + t.FullName.Replace('+', '.') + "." + property.Name);
        }

        public string EnumValue(Type enumType, string name) => Get("F:" + enumType.FullName.Replace('+', '.') + "." + name);

        private string Get(string key) => _members.TryGetValue(key, out var s) ? s : null;

        /// <summary>The summary as one line of plain text: cref names kept, markup and line breaks dropped.</summary>
        private static string Flatten(XElement e)
        {
            var sb = new StringBuilder();
            foreach (var node in e.Nodes())
            {
                switch (node)
                {
                    case XText t:
                        sb.Append(t.Value);
                        break;
                    case XElement x when x.Name.LocalName == "see" || x.Name.LocalName == "seealso":
                        var cref = (string)x.Attribute("cref") ?? (string)x.Attribute("langword") ?? "";
                        int dot = cref.LastIndexOf('.');
                        sb.Append(dot >= 0 ? cref.Substring(dot + 1) : cref.Replace("T:", "").Replace("P:", ""));
                        break;
                    case XElement x:
                        sb.Append(Flatten(x));
                        break;
                }
            }
            // Shown as UI text: plain hyphens, never long dashes.
            return Regex.Replace(sb.ToString(), @"\s+", " ").Replace('\u2014', '-').Replace('\u2013', '-').Trim();
        }
    }
}
