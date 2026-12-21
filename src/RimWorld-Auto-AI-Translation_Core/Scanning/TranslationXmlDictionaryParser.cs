using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace AutoTranslator_Core
{
    internal static class TranslationXmlDictionaryParser
    {
        internal static Dictionary<string, string> Parse(XmlNode documentElement, bool defInjected = false)
        {
            Dictionary<string, string> result = new Dictionary<string, string>();
            if (documentElement == null) return result;

            foreach (XmlNode child in documentElement.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element) continue;
                if (defInjected && child.Name == "rep")
                {
                    using (var reader = new XmlNodeReader(child))
                    {
                        XElement entry = XElement.Load(reader);
                        XElement value = GetEntryValueElement(entry, true, out string key);
                        if (value != entry)
                        {
                            result[key] = NormalizeDefInjectedValue(value.Value);
                            continue;
                        }
                    }
                }
                AddElement(result, child, child.Name);
            }

            return result;
        }

        private static void AddElement(
            Dictionary<string, string> result,
            XmlNode node,
            string path)
        {
            bool hasElementChildren = false;
            int listIndex = 0;

            foreach (XmlNode child in node.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element) continue;
                hasElementChildren = true;

                string segment;
                if (child.Name.Equals("li", StringComparison.OrdinalIgnoreCase))
                {
                    segment = listIndex.ToString(CultureInfo.InvariantCulture);
                    listIndex++;
                }
                else
                {
                    segment = child.Name;
                }

                AddElement(result, child, path + "." + segment);
            }

            if (hasElementChildren) return;

            result[path] = NormalizeDefInjectedValue(node.InnerText);
        }

        internal static bool IsDefInjectedPath(string path)
        {
            return (path ?? string.Empty).Split('/', '\\')
                .Any(part => part.Equals("DefInjected", StringComparison.OrdinalIgnoreCase));
        }

        internal static string NormalizeDefInjectedValue(string value)
        {
            return (value ?? string.Empty).Replace("\\n", "\n").Replace("\\r", "\r").Replace("/n", "\n");
        }

        internal static void ReadDefInjectedEntry(
            XElement entry, Action<string, XElement> addEntry)
        {
            ReadEntry(entry, true, addEntry);
        }

        internal static void ReadEntry(XElement entry, bool defInjected, Action<string, XElement> addEntry)
        {
            XElement value = GetEntryValueElement(entry, defInjected, out string key);
            if (value.HasElements)
                ReadListEntries(entry, GetQualifiedName(entry), addEntry);
            else
                addEntry(value == entry ? GetQualifiedName(entry) : key, value);
        }

        private static void ReadListEntries(XElement element, string path, Action<string, XElement> addEntry)
        {
            if (!element.HasElements)
            {
                addEntry(path, element);
                return;
            }

            int listIndex = 0;
            foreach (XElement child in element.Elements())
            {
                string name = GetQualifiedName(child);
                string segment = name.Equals("li", StringComparison.OrdinalIgnoreCase)
                    ? (listIndex++).ToString(CultureInfo.InvariantCulture)
                    : name;
                ReadListEntries(child, path + "." + segment, addEntry);
            }
        }

        private static string GetQualifiedName(XElement element)
        {
            string prefix = element.GetPrefixOfNamespace(element.Name.Namespace);
            return string.IsNullOrEmpty(prefix) ? element.Name.LocalName : prefix + ":" + element.Name.LocalName;
        }

        internal static XElement GetEntryValueElement(XElement entry, bool defInjected, out string key)
        {
            key = entry.Name.LocalName;
            if (defInjected && entry.Name == "rep")
            {
                XElement path = entry.Element("path");
                XElement value = entry.Element("trans");
                if (path != null || value != null)
                {
                    if (path == null || value == null || entry.Elements().Count() != 2 ||
                        path.HasElements || value.HasElements || string.IsNullOrWhiteSpace(path.Value))
                        throw new InvalidDataException("Invalid DefInjected replacement. Expected a path and a translation.");
                    key = path.Value;
                    return value;
                }
            }
            return entry;
        }

        internal static string GetEntryKey(XElement entry, bool defInjected)
        {
            GetEntryValueElement(entry, defInjected, out string key);
            return key;
        }

        internal static IEnumerable<KeyValuePair<string, string>> ReadFlatEntries(XElement root, bool defInjected)
        {
            if (root == null) yield break;
            foreach (XElement entry in root.Elements())
            {
                XElement value = GetEntryValueElement(entry, defInjected, out string key);
                if (!value.HasElements) yield return new KeyValuePair<string, string>(key, value.Value);
            }
        }

        internal static XElement CreateOutputEntry(string key, string value, bool defInjected)
        {
            try
            {
                XmlConvert.VerifyNCName(key);
            }
            catch (XmlException) when (defInjected && key.IndexOf('.') > 0)
            {
                XmlConvert.VerifyXmlChars(key);
                return new XElement("rep", new XElement("path", key), new XElement("trans", value));
            }
            return new XElement(key, value);
        }
    }
}
