using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace MiniRP.Build
{
    public sealed class TerminalResourceCatalog : Task
    {
        [Required] public string AndroidResources { get; set; }
        [Required] public string TerminalMessages { get; set; }
        [Required] public string OutputDirectory { get; set; }
        [Output] public ITaskItem[] Resx { get; set; }

        private const string Default = "en";
        private const string ResourceName = "MiniRP.Cli.TerminalText";
        private static readonly Regex AndroidEscapes = new Regex(
            """\\[nrt\\'"]""", RegexOptions.CultureInvariant);

        public override bool Execute()
        {
            try
            {
                Resx = Generate();
                return true;
            }
            catch (Exception error)
            {
                Log.LogErrorFromException(error);
                return false;
            }
        }

        private ITaskItem[] Generate()
        {
            var folders = Directory.EnumerateDirectories(AndroidResources, "values-b+*")
                .Where(folder => File.Exists(Path.Combine(folder, "strings.xml")))
                .ToDictionary(folder => Path.GetFileName(folder).Substring("values-b+".Length).Replace('+', '-'));
            folders.Add(Default, Path.Combine(AndroidResources, "values"));

            Dictionary<string, XElement> terminal;
            using (var source = File.OpenRead(TerminalMessages))
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(source, XmlDictionaryReaderQuotas.Max))
            {
                terminal = XElement.Load(reader).Elements().ToDictionary(locale => locale.Name.LocalName);
            }
            if (!new HashSet<string>(folders.Keys).SetEquals(terminal.Keys))
                throw new InvalidDataException("Android and terminal resource locales differ.");
            var keys = terminal[Default].Elements().Select(entry => entry.Name).ToArray();
            Directory.CreateDirectory(OutputDirectory);
            return folders.OrderBy(folder => folder.Key, StringComparer.Ordinal).Select(pair =>
            {
                var locale = pair.Key;
                var entries = ReadStrings(pair.Value);
                var translations = terminal[locale].Elements();
                if (!new HashSet<XName>(keys).SetEquals(translations.Select(entry => entry.Name)))
                    throw new InvalidDataException("Terminal resource keys differ for " + locale + ".");
                foreach (var entry in translations)
                    entries.Add(entry.Name.LocalName, entry.Value);
                if (locale == Default)
                    entries.Add("terminal_supported_locales", string.Join(",", folders.Keys.OrderBy(tag => tag, StringComparer.Ordinal)));
                return WriteResx(locale, entries);
            }).ToArray();
        }

        private static SortedDictionary<string, string> ReadStrings(string folder)
        {
            var strings = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in new[] { "strings.xml", "core_messages.xml" })
            {
                var path = Path.Combine(folder, name);
                if (!File.Exists(path)) continue;
                foreach (var element in XDocument.Load(path).Root.Elements("string"))
                    strings.Add((string)element.Attribute("name"), DecodeAndroidText(element.Value));
            }
            return strings;
        }

        private ITaskItem WriteResx(string locale, SortedDictionary<string, string> entries)
        {
            var stem = locale == Default ? "TerminalText" : "TerminalText." + locale;
            var path = Path.Combine(OutputDirectory, stem + ".resx");
            var xml = new XElement("root",
                Header("resmimetype", "text/microsoft-resx"), Header("version", "2.0"),
                Header("reader", "System.Resources.ResXResourceReader, System.Windows.Forms"),
                Header("writer", "System.Resources.ResXResourceWriter, System.Windows.Forms"),
                entries.Select(pair => new XElement("data", new XAttribute("name", pair.Key),
                    new XAttribute(XNamespace.Xml + "space", "preserve"), new XElement("value", pair.Value))));
            var content = xml.ToString();
            if (!File.Exists(path) || File.ReadAllText(path) != content) File.WriteAllText(path, content);
            var item = new TaskItem(path);
            item.SetMetadata("LogicalName", ResourceName + (locale == Default ? "" : "." + locale) + ".resources");
            return item;
        }

        private static XElement Header(string name, string value) =>
            new XElement("resheader", new XAttribute("name", name), new XElement("value", value));

        private static string DecodeAndroidText(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2);
            return AndroidEscapes.Replace(value, match =>
            {
                switch (match.Value[1])
                {
                    case 'n': return "\n";
                    case 'r': return "\r";
                    case 't': return "\t";
                    default: return match.Value.Substring(1);
                }
            });
        }
    }
}
