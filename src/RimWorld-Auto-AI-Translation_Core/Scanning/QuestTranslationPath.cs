using System;
using RimWorld;
using RimWorld.QuestGen;

namespace AutoTranslator_Core
{
    internal static class QuestTranslationPath
    {
        internal const string Suffix = "." + SlateRef<string>.SlateRefFieldName;

        internal static bool IsQuestDefType(string name)
        {
            return string.Equals(name, nameof(QuestScriptDef), StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, typeof(QuestScriptDef).FullName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsQuestDefFile(string path)
        {
            string normalized = "/" + (path ?? string.Empty).Replace('\\', '/');
            const string marker = "/DefInjected/";
            int start = normalized.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return false;
            start += marker.Length;
            int end = normalized.IndexOf('/', start);
            return end > start && IsQuestDefType(normalized.Substring(start, end - start));
        }

        internal static bool HasSlateRefSuffix(string key)
        {
            return key?.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) == true;
        }

        internal static string LegacyKey(string key)
        {
            return HasSlateRefSuffix(key) ? key.Substring(0, key.Length - Suffix.Length) : key;
        }

        internal static string LogicalFileKey(string path, string key)
        {
            return HasSlateRefSuffix(key) && IsQuestDefFile(path) ? LegacyKey(key) : key;
        }
    }
}
