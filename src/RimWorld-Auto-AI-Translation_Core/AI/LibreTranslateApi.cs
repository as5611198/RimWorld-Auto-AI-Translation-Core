using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AutoTranslator_Core
{
    // https://docs.libretranslate.com/api/operations/translate/
    internal static class LibreTranslateApi
    {
        internal const string DefaultBaseUrl = "http://127.0.0.1:5000";

        private static readonly Dictionary<TargetLanguage, string> Codes = new Dictionary<TargetLanguage, string>
        {
            { TargetLanguage.Simplified, "zh" }, { TargetLanguage.Traditional, "zt" },
            { TargetLanguage.English, "en" }, { TargetLanguage.Japanese, "ja" },
            { TargetLanguage.Korean, "ko" }, { TargetLanguage.Russian, "ru" },
            { TargetLanguage.Ukrainian, "uk" }, { TargetLanguage.French, "fr" },
            { TargetLanguage.German, "de" }, { TargetLanguage.Spanish, "es" },
            { TargetLanguage.Italian, "it" }, { TargetLanguage.Polish, "pl" },
            // ATC writes PortugueseBrazilian. LibreTranslate calls its pt-BR model "pb".
            { TargetLanguage.Portuguese, "pb" }, { TargetLanguage.Turkish, "tr" },
            { TargetLanguage.Thai, "th" }
        };

        internal static string Code(TargetLanguage language) => Codes[language];

        internal static string Source(ApiKeyConfig config) =>
            Codes.ContainsValue(config.LibreTranslateSource) ? config.LibreTranslateSource : "auto";

        internal static string Endpoint(string value)
        {
            string address = string.IsNullOrWhiteSpace(value) ? DefaultBaseUrl : value.Trim();
            if (address.IndexOf("://", StringComparison.Ordinal) < 0)
                address = "http://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                return null;
            string root = uri.AbsoluteUri.TrimEnd('/');
            return root.EndsWith("/translate", StringComparison.OrdinalIgnoreCase) ? root : root + "/translate";
        }

        internal static string GetConfigurationProblem(ApiKeyConfig config, bool review)
        {
            if (review)
                return AutoTranslatorMod.WfText("LibreTranslate 只支持翻译，AI 复核需要另配大模型。",
                    "LibreTranslate only translates. AI review requires a language model.");
            if (Endpoint(config.LibreTranslateBaseUrl) == null)
                return AutoTranslatorMod.WfText("请填写 LibreTranslate 服务地址，不要附带参数。密钥请填在 API Key 中。",
                    "Enter a LibreTranslate URL without query parameters. Use the API Key field for your key.");
            return null;
        }

        internal static string Payload(List<string> texts, string source, string target, string key)
        {
            var body = new JObject
            {
                ["q"] = texts.Count == 1 ? (JToken)new JValue(texts[0]) : new JArray(texts),
                ["source"] = source,
                ["target"] = target,
                ["format"] = "text"
            };
            if (!string.IsNullOrWhiteSpace(key)) body["api_key"] = key.Trim();
            return body.ToString(Formatting.None);
        }

        internal static List<string> Parse(string body, int expectedCount)
        {
            // An error page can echo the request, including api_key. Do not surface
            // raw response text or JSON parser excerpts in errors or diagnostics.
            JToken translated;
            try
            {
                var envelope = JObject.Parse(body ?? string.Empty);
                translated = envelope["error"] == null ? envelope["translatedText"] : null;
            }
            catch (JsonException) { translated = null; }
            if (translated?.Type == JTokenType.String) translated = new JArray(translated);
            var values = translated as JArray;
            if (values == null || values.Count != expectedCount ||
                values.Any(value => value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value)))
                throw new AutoTranslatorAPI.WorkflowModelRequestException(
                    AutoTranslatorAPI.TranslationRequestFailureKind.InvalidResponse,
                    AutoTranslatorMod.WfText("LibreTranslate 返回的译文不完整或数量不符，未应用本批译文。",
                        "LibreTranslate returned invalid or missing translations. This batch was not applied."));
            return values.Select(value => ((string)value).Trim()).ToList();
        }

        // Only translate the value inside [title:...] and the right side of rule->text.
        // The workflow passes numbered markers, intercepted UI passes the original tokens.
        private static readonly Regex Protected = new Regex(
            @"(^[^\r\n]*?->|\{[^{}\r\n]+\}|\[title:|\[[^\[\]\r\n]+\]|\]|" +
            @"</?[a-zA-Z][a-zA-Z0-9-]*(?:=[^<>\r\n]*|[ \t]+[^<>\r\n]*)?/?>|\\[nrt]|[\r\n\t]+)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        internal sealed class Batch
        {
            private readonly List<string[]> _rows = new List<string[]>();
            private readonly List<(string[] Row, int Index, string Prefix, string Suffix)> _slots =
                new List<(string[], int, string, string)>();
            internal readonly List<string> Texts = new List<string>();

            internal Batch(IList<string> originals)
            {
                foreach (string original in originals)
                {
                    // Split retains the single capturing group at odd indexes.
                    string[] row = Protected.Split(original ?? string.Empty);
                    _rows.Add(row);
                    for (int i = 0; i < row.Length; i += 2)
                    {
                        string part = row[i];
                        if (!part.Any(char.IsLetter)) continue;
                        string text = part.Trim();
                        int start = part.IndexOf(text, StringComparison.Ordinal);
                        Texts.Add(text);
                        _slots.Add((row, i, part.Substring(0, start), part.Substring(start + text.Length)));
                    }
                }
            }

            internal List<string> Restore(List<string> translations)
            {
                if (translations.Count != _slots.Count)
                    throw new InvalidOperationException("LibreTranslate result count mismatch.");
                for (int i = 0; i < _slots.Count; i++)
                {
                    var slot = _slots[i];
                    slot.Row[slot.Index] = slot.Prefix + translations[i] + slot.Suffix;
                }
                return _rows.Select(row => string.Concat(row)).ToList();
            }
        }
    }
}
