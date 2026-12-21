using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AutoTranslator_Core
{
    internal readonly struct ReportedTokenUsage
    {
        private ReportedTokenUsage(long? inputTokens, long? outputTokens, long? totalTokens)
        {
            InputTokens = inputTokens;
            OutputTokens = outputTokens;
            TotalTokens = totalTokens;
        }

        internal long? InputTokens { get; }
        internal long? OutputTokens { get; }
        internal long? TotalTokens { get; }

        internal static long? ReadTotal(TranslatorProvider provider, string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody)) return null;
            try
            {
                return Read(provider, JObject.Parse(responseBody)).TotalTokens;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal static ReportedTokenUsage Read(TranslatorProvider provider, JObject envelope)
        {
            bool google = provider == TranslatorProvider.Google;
            JObject usage = envelope[google ? "usageMetadata" : "usage"] as JObject;
            if (usage == null) return default(ReportedTokenUsage);

            long? input = ReadCount(usage[google ? "promptTokenCount" : "prompt_tokens"]);
            long? output = ReadCount(usage[google ? "candidatesTokenCount" : "completion_tokens"]);
            long? total = ReadCount(usage[google ? "totalTokenCount" : "total_tokens"]);
            if (!total.HasValue && input.HasValue && output.HasValue)
            {
                long combined = Add(input.Value, output.Value);
                if (!google)
                {
                    // Chat Completions reports cached and reasoning tokens within the split counts.
                    total = combined;
                }
                else
                {
                    // These counts are separate from output candidates in GenerateContent.
                    long? thoughts = ReadOptionalCount(usage["thoughtsTokenCount"]);
                    long? toolPrompts = ReadOptionalCount(usage["toolUsePromptTokenCount"]);
                    if (thoughts.HasValue && toolPrompts.HasValue)
                        total = Add(Add(combined, thoughts.Value), toolPrompts.Value);
                }
            }

            return new ReportedTokenUsage(input, output, total);
        }

        private static long? ReadCount(JToken field)
        {
            if (field?.Type != JTokenType.Integer && field?.Type != JTokenType.String) return null;
            return long.TryParse(field.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long count) &&
                   count >= 0 ? (long?)count : null;
        }

        private static long? ReadOptionalCount(JToken field) =>
            field == null || field.Type == JTokenType.Null ? 0L : ReadCount(field);

        private static long Add(long first, long second) => first + Math.Min(second, long.MaxValue - first);
    }
}
