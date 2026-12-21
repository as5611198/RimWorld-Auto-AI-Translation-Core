// Restored from 2ab909dfbc3bdd6b7bf30eb2822e344401b86f7f; isolated legacy UI interception mode.
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Verse;

namespace AutoTranslator_Core.LegacyInterception
{
    internal enum UITranslationStatusOverride { Automatic, Pending, NoTranslationNeeded, Ignored }

    public sealed class UITranslationManagedEntry
    {
        public string Original;
        public string Translation;
        public string PackageId;
        public bool IsIgnored;
        public bool IsAlreadyTargetLanguage;
        internal bool IsMarkedNoTranslationNeeded;
        internal bool IsMarkedPending;
    }

    public static partial class UIInterceptor
    {
        private enum ManagedTranslationResult { Saved, Unchanged, Rejected, Blocked }

        private static readonly object SourceOwnerMapLock = new object();
        private static readonly ConcurrentDictionary<string, UITranslationStatusOverride> ManagedStatusOverrides =
            new ConcurrentDictionary<string, UITranslationStatusOverride>(StringComparer.Ordinal);
        private static bool _managedStatusDirty;
        private static readonly SemaphoreSlim ManagedModTranslationGate = new SemaphoreSlim(1, 1);
        private static List<SourceOwnerRoot> _sourceOwnerRoots = new List<SourceOwnerRoot>();
        private static int _sourceOwnerRootModCount = -1;

        public static int GetManagedEntryCount()
        {
            return Math.Max(SourceOwners.Count, Math.Max(Cache.Count, IgnoredCache.Count));
        }

        public static List<UITranslationManagedEntry> GetManagedEntries()
        {
            return GetManagedEntries(null);
        }

        private static List<UITranslationManagedEntry> GetManagedEntries(string packageId)
        {
            var entries = new Dictionary<string, UITranslationManagedEntry>(StringComparer.Ordinal);
            if (packageId == null)
            {
                AddManagedEntries(Cache.Keys, entries);
                AddManagedEntries(IgnoredCache.Keys, entries);
                AddManagedEntries(SourceOwners.Keys, entries);
                AddManagedEntries(ManagedStatusOverrides.Keys, entries);
            }
            else
            {
                AddManagedEntries(SourceOwners
                    .Where(owner => string.Equals(owner.Value, packageId, StringComparison.OrdinalIgnoreCase))
                    .Select(owner => owner.Key), entries);
            }

            foreach (UITranslationManagedEntry entry in entries.Values)
                UpdateManagedEntry(entry);

            return entries.Values
                .OrderBy(entry => entry.PackageId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Original ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static void UpdateManagedEntry(UITranslationManagedEntry entry)
        {
            string key = BuildCacheKey(entry.Original);
            Cache.TryGetValue(key, out entry.Translation);
            SourceOwners.TryGetValue(key, out entry.PackageId);
            entry.IsIgnored = IgnoredCache.ContainsKey(key);
            entry.IsMarkedNoTranslationNeeded = HasManagedStatus(key, UITranslationStatusOverride.NoTranslationNeeded);
            entry.IsMarkedPending = HasManagedStatus(key, UITranslationStatusOverride.Pending);
            entry.IsAlreadyTargetLanguage = !entry.IsIgnored && !entry.IsMarkedPending && !entry.IsMarkedNoTranslationNeeded &&
                string.IsNullOrWhiteSpace(entry.Translation) && IsManagedTextInTargetLanguage(entry.Original);
        }

        public static bool TrySetManualTranslation(string original, string translated, out string error)
        {
            return TrySaveManagedTranslation(original, translated, fromModel: false, out error, out _);
        }

        internal static bool TrySaveModelTranslation(string original, string translated, out string error, out bool showDraft)
        {
            return TrySaveManagedTranslation(original, translated, fromModel: true, out error, out showDraft);
        }

        private static bool TrySaveManagedTranslation(
            string original, string translated, bool fromModel, out string error, out bool showDraft)
        {
            lock (_cachePersistenceLock)
            {
                ManagedTranslationResult result = StoreManagedTranslation(original, translated, fromModel, out error);
                showDraft = result == ManagedTranslationResult.Rejected;
                if (result != ManagedTranslationResult.Saved) return false;
                PublishManagedTranslationChanges();
                return true;
            }
        }

        internal static async Task<(string Translation, string FormattingRejectedText)> TranslateManagedTextAsync(
            string original, TargetLanguage language, CancellationToken cancellationToken)
        {
            CancellationTokenSource request;
            lock (_cachePersistenceLock)
            {
                request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _requestCts.Token);
            }
            using (request)
            {
                string formattingRejectedText = null;
                List<string> results = await AutoTranslatorAPI.TranslateLegacyUiBatchAsync(
                    new List<string> { original }, language, request.Token, manualUiTranslation: true,
                    onFormattingRejected: (_, text) => formattingRejectedText = text).ConfigureAwait(false);
                lock (_cachePersistenceLock)
                {
                    request.Token.ThrowIfCancellationRequested();
                    if (results[0] == null && !AutoTranslatorSettings.IsCancellationRequested &&
                        language == AutoTranslatorMod.Settings.TargetLang)
                    {
                        string key = BuildCacheKey(language, GetTranslationLookupText(original));
                        if (!Cache.ContainsKey(key) && !SuppressesUITranslation(key) && RememberIgnoredKey(key))
                        {
                            ClearRenderDecisionCache();
                            SaveCacheIfDue(true);
                        }
                    }
                }
                return (results[0], results[0] == null ? formattingRejectedText : null);
            }
        }

        internal static async Task<(int Saved, int Unchanged, int Failed)> TranslateManagedModAsync(string packageId)
        {
            int generation;
            TargetLanguage language;
            CancellationToken token;
            lock (_cachePersistenceLock)
            {
                generation = _uiLanguageGeneration;
                language = AutoTranslatorMod.Settings.TargetLang;
                token = _requestCts.Token;
                Interlocked.Increment(ref _activeUiTranslationBatchCount);
            }

            int saved = 0;
            int unchanged = 0;
            int tagFailures = 0;
            int rejected = 0;
            bool entered = false;
            try
            {
                await ManagedModTranslationGate.WaitAsync(token).ConfigureAwait(false);
                entered = true;
                EnsureManagedModCanContinue(packageId, generation, language, token);
                List<string> originals = await Task.Run(() => GetManagedEntries(packageId)
                    .Where(entry => !entry.IsIgnored && !entry.IsAlreadyTargetLanguage && !entry.IsMarkedNoTranslationNeeded &&
                        string.IsNullOrWhiteSpace(entry.Translation) &&
                        IsManagedBulkSource(entry.Original))
                    .Select(entry => entry.Original).ToList(), token).ConfigureAwait(false);
                const int batchSize = 20;
                for (int offset = 0; offset < originals.Count; offset += batchSize)
                {
                    List<string> batch;
                    lock (_cachePersistenceLock)
                    {
                        EnsureManagedModCanContinue(packageId, generation, language, token);
                        batch = originals.Skip(offset).Take(batchSize).Where(original =>
                        {
                            string key = BuildCacheKey(language, original);
                            return !Cache.ContainsKey(key) && !SuppressesUITranslation(key) &&
                                PendingTranslations.TryAdd(key, true);
                        }).ToList();
                    }
                    if (batch.Count == 0) continue;

                    try
                    {
                        List<string> translations = await AutoTranslatorAPI.TranslateLegacyUiBatchAsync(
                            batch, language, token, manualUiTranslation: true).ConfigureAwait(false);
                        lock (_cachePersistenceLock)
                        {
                            EnsureManagedModCanContinue(packageId, generation, language, token);
                            bool changed = false;
                            for (int i = 0; i < batch.Count; i++)
                            {
                                string original = batch[i];
                                string key = BuildCacheKey(language, original);
                                if (!PendingTranslations.ContainsKey(key) || Cache.ContainsKey(key) || SuppressesUITranslation(key))
                                    continue;
                                if (translations[i] == null)
                                {
                                    changed |= RememberIgnoredKey(key);
                                    tagFailures++;
                                }
                                else
                                {
                                    switch (StoreManagedTranslation(original, translations[i], fromModel: true, out _))
                                    {
                                        case ManagedTranslationResult.Saved:
                                            changed = true;
                                            saved++;
                                            break;
                                        case ManagedTranslationResult.Unchanged:
                                            unchanged++;
                                            break;
                                        default:
                                            rejected++;
                                            break;
                                    }
                                }
                            }
                            if (changed) PublishManagedTranslationChanges();
                        }
                    }
                    finally
                    {
                        lock (_cachePersistenceLock)
                        {
                            if (generation == _uiLanguageGeneration)
                                foreach (string original in batch)
                                    PendingTranslations.TryRemove(BuildCacheKey(language, original), out _);
                        }
                    }
                }
                EnsureManagedModCanContinue(packageId, generation, language, token);
                AutoTranslatorSettings.AddLog($"界面补译 {packageId}，已保存 {saved} 条，原样返回 {unchanged} 条，标签不符 {tagFailures} 条，其他保存校验未通过 {rejected} 条。");
                return (saved, unchanged, tagFailures + rejected);
            }
            finally
            {
                if (entered) ManagedModTranslationGate.Release();
                Interlocked.Decrement(ref _activeUiTranslationBatchCount);
            }
        }

        private static void EnsureManagedModCanContinue(
            string packageId, int generation, TargetLanguage language, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!UIInterceptionModeController.LegacySelected || AutoTranslatorSettings.IsCancellationRequested ||
                generation != Volatile.Read(ref _uiLanguageGeneration) || language != AutoTranslatorMod.Settings.TargetLang ||
                AutoTranslatorMod.Settings.IsUiTranslationModBlacklisted(packageId))
                throw new OperationCanceledException();
        }

        private static bool IsManagedTextInTargetLanguage(string original)
        {
            string sample = GetLanguageDetectionSample(StripUIFormattingTags(original));
            return LooksLikeTargetLanguageSourceSample(sample);
        }

        private static bool IsManagedBulkSource(string original)
        {
            string text = StripUIFormattingTags(original);
            return !ShouldSkipUITranslationText(text) && LetterRegex.IsMatch(GetLanguageDetectionSample(text));
        }

        private static ManagedTranslationResult StoreManagedTranslation(
            string original, string translated, bool fromModel, out string error)
        {
            string cleanOriginal = GetTranslationLookupText(original);
            string candidate = GetTranslationLookupText(translated);
            if (string.IsNullOrWhiteSpace(cleanOriginal))
            {
                error = AutoTranslatorMod.WfText("这条没有原文，可以跳过。", "This entry has no original text. You can skip it.");
                return ManagedTranslationResult.Blocked;
            }
            if (string.IsNullOrWhiteSpace(candidate))
            {
                error = fromModel
                    ? AutoTranslatorMod.WfText("AI 返回了空译文。可以再点一次 AI 翻译。", "The AI returned an empty translation. Try AI translate again.")
                    : AutoTranslatorMod.WfText("右边还没有译文。填好再保存。", "The translation box is empty. Enter a translation and save again.");
                return ManagedTranslationResult.Rejected;
            }
            if (string.Equals(cleanOriginal.Trim(), candidate.Trim(), StringComparison.Ordinal))
                return ReportUnchangedTranslation(fromModel, out error);
            error = GetManagedFormattingError(cleanOriginal, candidate, fromModel);
            if (error != null) return ManagedTranslationResult.Rejected;

            string cleanTranslated = SanitizeUITranslationResult(cleanOriginal, candidate, out UITranslationTextIssue issue);
            if (cleanTranslated == null)
            {
                if (issue == UITranslationTextIssue.StructuredData &&
                    LooksLikeStructuredData(StripUIFormattingTags(cleanOriginal)))
                {
                    error = GetBlockedTranslationError(issue);
                    return ManagedTranslationResult.Blocked;
                }
                error = GetUnusableTranslationError(issue, fromModel);
                return ManagedTranslationResult.Rejected;
            }
            if (string.Equals(cleanOriginal.Trim(), cleanTranslated, StringComparison.Ordinal))
                return ReportUnchangedTranslation(fromModel, out error);
            error = GetManagedFormattingError(cleanOriginal, cleanTranslated, fromModel);
            if (error != null) return ManagedTranslationResult.Rejected;
            issue = GetSavedUITranslationTextIssue(cleanOriginal, cleanTranslated);
            if (issue != UITranslationTextIssue.None)
            {
                error = GetBlockedTranslationError(issue);
                return ManagedTranslationResult.Blocked;
            }
            if (!IsCachedTranslationCompatibleWithCurrentLanguage(cleanTranslated))
            {
                error = AutoTranslatorMod.Settings.TargetLang == TargetLanguage.Simplified
                    ? AutoTranslatorMod.WfText("译文里还有繁体字。", "The translation still contains Traditional Chinese characters.")
                    : AutoTranslatorMod.WfText("译文里还有简体字。", "The translation still contains Simplified Chinese characters.");
                error += fromModel
                    ? AutoTranslatorMod.WfText("可以再点一次 AI 翻译。", " Try AI translate again.")
                    : AutoTranslatorMod.WfText("改成你选择的字形后再保存。", " Match the selected Chinese variant and save again.");
                return ManagedTranslationResult.Rejected;
            }

            string key = BuildCacheKey(cleanOriginal);
            Cache[key] = cleanTranslated;
            RemoveManagedStatusOverride(key);
            if (IgnoredCache.TryRemove(key, out _)) MarkIgnoredCacheDirty();
            PendingClassifications.TryRemove(key, out _);
            PendingTranslations.TryRemove(key, out _);
            MarkCacheDirty();
            return ManagedTranslationResult.Saved;
        }

        private static ManagedTranslationResult ReportUnchangedTranslation(bool fromModel, out string error)
        {
            error = fromModel
                ? AutoTranslatorMod.WfText("AI 把原文原样发回来了，没有翻译。需要翻译的话，可以再点一次 AI 翻译。",
                    "The AI sent back the original text without translating it. If you need a translation, try AI translate again.")
                : AutoTranslatorMod.WfText("右边和原文一样。要替换原文，先填入译文。",
                    "The two texts are identical. Enter a translation before replacing the original.");
            return ManagedTranslationResult.Unchanged;
        }

        private static string GetManagedFormattingError(string original, string translation, bool fromModel)
        {
            if (!HasSameUIFormattingTags(original, translation))
            {
                return DescribeManagedTagMismatch(original, translation) + (fromModel
                    ? AutoTranslatorMod.WfText("可以再点一次 AI 翻译。", " Try AI translate again.")
                    : AutoTranslatorMod.WfText("照原文恢复格式标记后再保存。", " Restore the formatting tags from the original and save again."));
            }

            var slots = UIDynamicNumberTemplate.PlaceholderRegex;
            string[] expected = slots.Matches(original).Cast<Match>().Select(match => match.Value)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            string[] actual = slots.Matches(translation).Cast<Match>().Select(match => match.Value)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            if (expected.SequenceEqual(actual)) return null;

            var originalMarkers = expected.ToLookup(value => value, StringComparer.Ordinal);
            var translatedMarkers = actual.ToLookup(value => value, StringComparer.Ordinal);
            string marker = expected.Concat(actual).First(value => originalMarkers[value].Count() != translatedMarkers[value].Count());
            int expectedCount = originalMarkers[marker].Count();
            int actualCount = translatedMarkers[marker].Count();
            string reason = AutoTranslatorMod.WfText(
                $"用来填入数字的 {marker} 对不上。原文有 {expectedCount} 处，译文有 {actualCount} 处。",
                $"The game uses {marker} to insert a number. The original has {expectedCount} and the translation has {actualCount}.");
            return reason + (fromModel
                ? AutoTranslatorMod.WfText("可以再点一次 AI 翻译。", " Try AI translate again.")
                : AutoTranslatorMod.WfText("照原文恢复这些数字标记后再保存。", " Restore these markers from the original and save again."));
        }

        internal static string DescribeManagedTagMismatch(string original, string translation)
        {
            MatchCollection originalTags = UIFormattingTagRegex.Matches(original);
            MatchCollection translatedTags = UIFormattingTagRegex.Matches(translation);
            if (originalTags.Count != translatedTags.Count)
                return AutoTranslatorMod.WfText(
                    $"译文里的颜色或排版标记数量对不上。原文有 {originalTags.Count} 个，译文有 {translatedTags.Count} 个。",
                    $"The original has {originalTags.Count} formatting tags and the translation has {translatedTags.Count}.");
            int mismatch = Enumerable.Range(0, originalTags.Count)
                .First(index => originalTags[index].Value != translatedTags[index].Value);
            return AutoTranslatorMod.WfText($"第 {mismatch + 1} 个颜色或排版标记跟原文不一样。",
                $"Formatting tag {mismatch + 1} does not match the original.");
        }

        private static string GetUnusableTranslationError(UITranslationTextIssue issue, bool fromModel)
        {
            string reason;
            switch (issue)
            {
                case UITranslationTextIssue.PlaceholderReply:
                    reason = AutoTranslatorMod.WfText("译文只写了类似「翻译」的字样，没有给出实际译文。",
                        "The reply contains filler such as “translation” instead of translated text.");
                    break;
                case UITranslationTextIssue.NumberMarkers:
                    reason = AutoTranslatorMod.WfText("译文增加或丢掉了游戏用来填入数字的标记。",
                        "The translation added or removed markers the game uses to insert numbers.");
                    break;
                case UITranslationTextIssue.StructuredData:
                    reason = AutoTranslatorMod.WfText("译文是数据或代码格式，没能取出可以显示的文字。",
                        "The reply is in a data or code format, and no display text could be extracted.");
                    break;
                default:
                    reason = AutoTranslatorMod.WfText("译文里没有可显示的字。",
                        "The reply contains no text the game can display.");
                    break;
            }
            return reason + (fromModel
                ? AutoTranslatorMod.WfText("可以再点一次 AI 翻译。", " Try AI translate again.")
                : AutoTranslatorMod.WfText("在右边填入实际译文后再保存。", " Enter the translated text in the box and save again."));
        }

        private static string GetBlockedTranslationError(UITranslationTextIssue issue)
        {
            switch (issue)
            {
                case UITranslationTextIssue.TooShort:
                    return AutoTranslatorMod.WfText("界面翻译会跳过只有一个字符的文字。可以跳过这一条。",
                        "UI translation skips text that is only one character long. You can skip this entry.");
                case UITranslationTextIssue.Empty:
                case UITranslationTextIssue.NoLetters:
                    return AutoTranslatorMod.WfText("去掉排版标记后，译文里没有可以替换的正文。界面翻译会跳过这一条。",
                        "There is no text to replace after removing formatting tags. UI translation skips this entry.");
                case UITranslationTextIssue.LiveReadout:
                case UITranslationTextIssue.StackCount:
                case UITranslationTextIssue.NumericStatus:
                    return AutoTranslatorMod.WfText("界面翻译把这条识别成会变化的游戏数值，已跳过。",
                        "UI translation recognized this as a changing game value and skipped it.");
                case UITranslationTextIssue.InternalKey:
                case UITranslationTextIssue.StructuredData:
                    return AutoTranslatorMod.WfText("界面翻译把这条识别成游戏内部用的代码或数据，已跳过。",
                        "UI translation recognized this as internal game code or data and skipped it.");
                case UITranslationTextIssue.DeveloperLog:
                    return AutoTranslatorMod.WfText("界面翻译把译文识别成调试日志，原文没有通过同样的日志识别，所以跳过了这一条。",
                        "UI translation recognized the result as a debug log but did not recognize the original as one, so it skipped this entry.");
                case UITranslationTextIssue.ModList:
                    return AutoTranslatorMod.WfText("界面翻译把这条识别成模组列表信息，已跳过。",
                        "UI translation recognized this as mod-list information and skipped it.");
                case UITranslationTextIssue.RichText:
                    return AutoTranslatorMod.WfText("界面翻译会跳过这种游戏专用的显示格式。",
                        "UI translation skips this game-specific display format.");
                default:
                    return AutoTranslatorMod.WfText("这条文字带有跳过界面翻译的标记，已跳过。",
                        "This text is marked to bypass UI translation, so it was skipped.");
            }
        }

        private static void PublishManagedTranslationChanges()
        {
            InvalidateRuntimeRenderDecisions();
            SaveCacheIfDue(true);
        }

        public static void RemoveManagedTranslation(string original)
        {
            lock (_cachePersistenceLock)
            {
                RemoveManagedTranslationCore(original);
            }
        }

        private static void RemoveManagedTranslationCore(string original)
        {
            string key = BuildCacheKey(GetTranslationLookupText(original));
            if (Cache.TryRemove(key, out _)) MarkCacheDirty();
            PendingTranslations.TryRemove(key, out _);
            PublishManagedTranslationChanges();
        }

        public static void SetManagedIgnored(string original, bool ignored)
        {
            lock (_cachePersistenceLock)
            {
                SetManagedIgnoredCore(original, ignored);
            }
        }

        private static void SetManagedIgnoredCore(string original, bool ignored)
        {
            string cleanOriginal = GetTranslationLookupText(original);
            string key = BuildCacheKey(cleanOriginal);
            if (ignored)
            {
                RemoveManagedStatusOverride(key);
                RememberIgnoredKey(key);
                if (Cache.TryRemove(key, out _)) MarkCacheDirty();
                PendingClassifications.TryRemove(key, out _);
                PendingTranslations.TryRemove(key, out _);
            }
            else if (IgnoredCache.TryRemove(key, out _))
            {
                MarkIgnoredCacheDirty();
            }

            PublishManagedTranslationChanges();
        }

        internal static void SetManagedStatus(string original, UITranslationStatusOverride status)
        {
            lock (_cachePersistenceLock)
            {
                string key = BuildCacheKey(GetTranslationLookupText(original));
                if (status == UITranslationStatusOverride.Pending && Cache.ContainsKey(key)) return;
                if (status == UITranslationStatusOverride.Ignored)
                {
                    RemoveManagedStatusOverride(key);
                    RememberIgnoredKey(key);
                }
                else
                {
                    if (IgnoredCache.TryRemove(key, out _)) MarkIgnoredCacheDirty();
                    if (status == UITranslationStatusOverride.Automatic)
                        RemoveManagedStatusOverride(key);
                    else
                    {
                        ManagedStatusOverrides[key] = status;
                        _managedStatusDirty = true;
                    }
                }
                PendingClassifications.TryRemove(key, out _);
                PendingTranslations.TryRemove(key, out _);
                TextDecisionCache.TryRemove(key, out _);
                PublishManagedTranslationChanges();
            }
        }

        private static bool HasManagedStatus(string key, UITranslationStatusOverride status)
        {
            return ManagedStatusOverrides.TryGetValue(key, out UITranslationStatusOverride current) && current == status;
        }

        private static bool SuppressesUITranslation(string key)
        {
            return IgnoredCache.ContainsKey(key) || HasManagedStatus(key, UITranslationStatusOverride.NoTranslationNeeded);
        }

        private static void RemoveManagedStatusOverride(string key)
        {
            if (!ManagedStatusOverrides.TryRemove(key, out _)) return;
            _managedStatusDirty = true;
            TextDecisionCache.TryRemove(key, out _);
        }

        private static void LoadManagedStatusOverrides()
        {
            if (!File.Exists(ManagedStatusFilePath)) return;
            try
            {
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, UITranslationStatusOverride>>(
                    File.ReadAllText(ManagedStatusFilePath));
                if (loaded == null) return;
                foreach (var pair in loaded)
                    if (pair.Value == UITranslationStatusOverride.Pending || pair.Value == UITranslationStatusOverride.NoTranslationNeeded)
                        ManagedStatusOverrides[pair.Key] = pair.Value;
            }
            catch (Exception ex)
            {
                QuarantineBrokenCacheFile(ManagedStatusFilePath);
                Log.Warning("[AutoTranslationCore] UI status load failed: " + ex.GetType().Name);
            }
        }

        private static void SaveManagedStatusOverrides()
        {
            if (!_managedStatusDirty) return;
            try
            {
                WriteAllTextAtomic(ManagedStatusFilePath, JsonConvert.SerializeObject(
                    ManagedStatusOverrides, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter()));
                _managedStatusDirty = false;
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoTranslationCore] UI status save failed: " + ex.GetType().Name);
            }
        }

        public static string GetManagedCacheDirectory()
        {
            return Path.GetDirectoryName(CacheFilePath) ?? AutoTranslatorScanner.GetLocalPackPath();
        }

        private static void AddManagedEntries(IEnumerable<string> keys, IDictionary<string, UITranslationManagedEntry> entries)
        {
            foreach (string key in keys)
            {
                if (!TryGetOriginalTextFromCacheKey(key, out string original, out TargetLanguage? language)) continue;
                if (language.HasValue && language.Value != AutoTranslatorMod.Settings.TargetLang) continue;
                if (string.IsNullOrWhiteSpace(original) || entries.ContainsKey(original)) continue;
                entries[original] = new UITranslationManagedEntry { Original = original };
            }
        }

        private static void LoadSourceOwners()
        {
            try
            {
                if (!File.Exists(SourceOwnersFilePath)) return;
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(SourceOwnersFilePath));
                if (loaded == null) return;

                foreach (var pair in loaded)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)) continue;
                    if (TryGetOriginalTextFromCacheKey(pair.Key, out string original, out TargetLanguage? language) &&
                        (!language.HasValue || language.Value == AutoTranslatorMod.Settings.TargetLang))
                    {
                        string cleanOriginal = GetTranslationLookupText(original);
                        if (!string.IsNullOrWhiteSpace(cleanOriginal))
                        {
                            SourceOwners[BuildCacheKey(cleanOriginal)] = pair.Value.Trim().ToLowerInvariant();
                            if (!language.HasValue) _sourceOwnersDirty = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                QuarantineBrokenCacheFile(SourceOwnersFilePath);
                Log.Warning("[AutoTranslationCore] UI source-owner cache load failed: " + ex.Message);
            }
        }

        private static void SaveSourceOwners()
        {
            lock (_cachePersistenceLock)
            {
                try
                {
                    var merged = LoadExistingCacheFileForMerge(SourceOwnersFilePath, false);
                    RemoveCurrentLanguageEntries(merged);
                    foreach (var pair in SourceOwners) merged[pair.Key] = pair.Value;
                    WriteAllTextAtomic(SourceOwnersFilePath, JsonConvert.SerializeObject(merged, Formatting.Indented));
                    _sourceOwnersDirty = false;
                    System.Threading.Interlocked.Exchange(ref _lastCacheSaveTicks, DateTime.UtcNow.Ticks);
                }
                catch (Exception ex)
                {
                    Log.Warning("[AutoTranslationCore] UI source-owner cache save failed: " + ex.Message);
                }
            }
        }

        private static void CaptureSourceOwnerIfNeeded(string original)
        {
            string lookup = GetTranslationLookupText(original);
            string key = BuildCacheKey(lookup);
            if (SourceOwners.ContainsKey(key)) return;

            string packageId = ResolveSourceOwnerFromStack();
            if (string.IsNullOrWhiteSpace(packageId)) return;
            if (SourceOwners.TryAdd(key, packageId))
            {
                _sourceOwnersDirty = true;
            }
        }

        private static bool IsSourceOwnerBlacklisted(string original)
        {
            string key = BuildCacheKey(GetTranslationLookupText(original));
            return SourceOwners.TryGetValue(key, out string packageId) &&
                   AutoTranslatorMod.Settings.IsUiTranslationModBlacklisted(packageId);
        }

        private static string ResolveSourceOwnerFromStack()
        {
            try
            {
                List<SourceOwnerRoot> roots = GetSourceOwnerRoots();
                StackFrame[] frames = new StackTrace(2, false).GetFrames();
                if (frames == null) return null;

                Assembly ownAssembly = typeof(UIInterceptor).Assembly;
                foreach (StackFrame frame in frames)
                {
                    Assembly assembly = frame.GetMethod()?.DeclaringType?.Assembly;
                    if (assembly == null || assembly == ownAssembly) continue;
                    string location;
                    try { location = Path.GetFullPath(assembly.Location ?? string.Empty); }
                    catch { continue; }
                    if (string.IsNullOrWhiteSpace(location)) continue;

                    SourceOwnerRoot match = roots.FirstOrDefault(root => IsPathUnderRoot(location, root.Root));
                    if (match != null) return match.PackageId;
                }
            }
            catch
            {
            }
            return null;
        }

        private static List<SourceOwnerRoot> GetSourceOwnerRoots()
        {
            List<ModContentPack> running = LoadedModManager.RunningModsListForReading?.ToList() ?? new List<ModContentPack>();
            if (_sourceOwnerRootModCount == running.Count) return _sourceOwnerRoots;

            lock (SourceOwnerMapLock)
            {
                if (_sourceOwnerRootModCount == running.Count) return _sourceOwnerRoots;
                _sourceOwnerRoots = running
                    .Where(mod => mod != null && !string.IsNullOrWhiteSpace(mod.RootDir) && !string.IsNullOrWhiteSpace(mod.PackageId))
                    .Select(mod => new SourceOwnerRoot
                    {
                        PackageId = mod.PackageId.Trim().ToLowerInvariant(),
                        Root = NormalizeRoot(mod.RootDir)
                    })
                    .Where(root => !string.IsNullOrWhiteSpace(root.Root))
                    .OrderByDescending(root => root.Root.Length)
                    .ToList();
                _sourceOwnerRootModCount = running.Count;
                return _sourceOwnerRoots;
            }
        }

        private static string NormalizeRoot(string path)
        {
            try
            {
                return Path.GetFullPath(path ?? string.Empty)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            }
            catch { return string.Empty; }
        }

        private static bool IsPathUnderRoot(string path, string root)
        {
            return !string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(root) &&
                   path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class SourceOwnerRoot
        {
            public string PackageId;
            public string Root;
        }
    }
}
