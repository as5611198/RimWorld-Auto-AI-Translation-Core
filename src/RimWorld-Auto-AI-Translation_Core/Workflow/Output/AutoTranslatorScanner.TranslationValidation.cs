using System;
namespace AutoTranslator_Core
{
    // Shared mechanical validation used by the workflow, imports and manual edits.
    public static partial class AutoTranslatorScanner
    {

        // 這個方法負責嘗試執行 AcceptTranslatedValue 並回報是否成功。
        // EN: This method tries to accept translated value and reports whether it succeeded.
        internal static bool TryAcceptTranslatedValue(
            string translated,
            string sourceText,
            out string sanitized,
            out string failureReason,
            out string failureDetail)
        {
            sanitized = SanitizeTranslationResult(translated, sourceText);
            return TryValidateTranslatedValue(sanitized, sourceText, out failureReason, out failureDetail);
        }

        internal static bool CanApplyLiteralTranslationEdit(string existing, string translated, string sourceText)
        {
            if (TrySplitGrammarRule(sourceText, out _, out _, out _) &&
                (IsUntranslatableGrammarRule(sourceText) ||
                 !TrySplitGrammarRule(existing, out string existingPrefix, out _, out _) ||
                 !translated.StartsWith(existingPrefix, StringComparison.Ordinal)))
                return false;
            return TryValidateTranslatedValue(translated, sourceText, out _, out _);
        }

        private static bool TryValidateTranslatedValue(
            string translated, string sourceText, out string failureReason, out string failureDetail)
        {
            failureReason = string.Empty;
            failureDetail = string.Empty;
            if (string.IsNullOrWhiteSpace(translated))
            {
                failureReason = TranslationValidationReasons.EmptyResponse;
                failureDetail = "The provider returned an empty or unusable translation.";
                return false;
            }

            if (HasTranslatableTitleTagMismatch(translated, sourceText))
            {
                AddValidationStat(s => s.ProtectedTokenMismatchFallback++);
                failureReason = TranslationValidationReasons.TitleTagMismatch;
                failureDetail = "A [title:] tag was changed or lost.";
                return false;
            }

            if (TryDescribeTokenMismatch(translated, sourceText, ProtectedTokenRegex, 0, out string tokenDetail))
            {
                AddValidationStat(s => s.ProtectedTokenMismatchFallback++);
                failureReason = TranslationValidationReasons.ProtectedTokenMismatch;
                failureDetail = tokenDetail;
                return false;
            }

            if (TryDescribeTokenMismatch(translated, sourceText, FormatArgumentRegex, 1, out string formatDetail))
            {
                AddValidationStat(s => s.ProtectedTokenMismatchFallback++);
                failureReason = TranslationValidationReasons.FormatArgumentMismatch;
                failureDetail = formatDetail;
                return false;
            }

            return true;
        }
    }
}
