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
        private enum ManagedTranslationResult { Saved, Unchanged, MissingText, ChangedNumbers, ChangedTags, WrongChineseVariant, InvalidText }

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
            lock (_cachePersistenceLock)
            {
                ManagedTranslationResult result = StoreManagedTranslation(original, translated);
                error = GetManagedTranslationError(result);
                if (result != ManagedTranslationResult.Saved) return false;
                PublishManagedTranslationChanges();
                return true;
            }
        }

        internal static async Task<string> TranslateManagedTextAsync(
            string original, TargetLanguage language, CancellationToken cancellationToken)
        {
            CancellationTokenSource request;
            lock (_cachePersistenceLock)
            {
                request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _requestCts.Token);
            }
            using (request)
            {
                List<string> results = await AutoTranslatorAPI.TranslateLegacyUiBatchAsync(
                    new List<string> { original }, language, request.Token, manualUiTranslation: true).ConfigureAwait(false);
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
                return results[0];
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
                                    switch (StoreManagedTranslation(original, translations[i]))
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

        private static ManagedTranslationResult StoreManagedTranslation(string original, string translated)
        {
            string cleanOriginal = GetTranslationLookupText(original);
            string candidate = GetTranslationLookupText(translated);
            if (string.IsNullOrWhiteSpace(cleanOriginal) || string.IsNullOrWhiteSpace(candidate))
                return ManagedTranslationResult.MissingText;
            if (string.Equals(cleanOriginal.Trim(), candidate.Trim(), StringComparison.Ordinal))
                return ManagedTranslationResult.Unchanged;
            if (!HasSameUIFormattingTags(cleanOriginal, candidate)) return ManagedTranslationResult.ChangedTags;
            if (!HasSameManagedNumberSlots(cleanOriginal, candidate)) return ManagedTranslationResult.ChangedNumbers;

            string cleanTranslated = SanitizeUITranslationResult(cleanOriginal, candidate);
            if (string.Equals(cleanOriginal.Trim(), cleanTranslated, StringComparison.Ordinal))
                return ManagedTranslationResult.Unchanged;
            if (string.IsNullOrWhiteSpace(cleanTranslated)) return ManagedTranslationResult.InvalidText;
            if (!HasSameUIFormattingTags(cleanOriginal, cleanTranslated)) return ManagedTranslationResult.ChangedTags;
            if (!HasSameManagedNumberSlots(cleanOriginal, cleanTranslated)) return ManagedTranslationResult.ChangedNumbers;
            if (ShouldSkipSavedUITranslation(cleanOriginal, cleanTranslated)) return ManagedTranslationResult.InvalidText;
            if (!IsCachedTranslationCompatibleWithCurrentLanguage(cleanTranslated))
                return ManagedTranslationResult.WrongChineseVariant;

            string key = BuildCacheKey(cleanOriginal);
            Cache[key] = cleanTranslated;
            RemoveManagedStatusOverride(key);
            if (IgnoredCache.TryRemove(key, out _)) MarkIgnoredCacheDirty();
            PendingClassifications.TryRemove(key, out _);
            PendingTranslations.TryRemove(key, out _);
            MarkCacheDirty();
            return ManagedTranslationResult.Saved;
        }

        private static bool HasSameManagedNumberSlots(string original, string translation)
        {
            var slots = UIDynamicNumberTemplate.PlaceholderRegex;
            return slots.Matches(original).Cast<Match>().Select(match => match.Value).OrderBy(value => value, StringComparer.Ordinal)
                .SequenceEqual(slots.Matches(translation).Cast<Match>().Select(match => match.Value).OrderBy(value => value, StringComparer.Ordinal));
        }

        private static string GetManagedTranslationError(ManagedTranslationResult result)
        {
            switch (result)
            {
                case ManagedTranslationResult.Saved: return null;
                case ManagedTranslationResult.Unchanged:
                    return AutoTranslatorMod.WfText("文字和原文一样，这次没保存。", "The text matches the original, so it was not saved.");
                case ManagedTranslationResult.MissingText:
                    return AutoTranslatorMod.WfText("右边还没有译文。填好再保存。", "The translation box is empty. Enter a translation and save again.");
                case ManagedTranslationResult.ChangedNumbers:
                    return AutoTranslatorMod.WfText("译文里的 {num1} 这类文字被改动了。照原文改回去，再保存。",
                        "Text such as {num1} was changed. Copy it from the original and save again.");
                case ManagedTranslationResult.ChangedTags:
                    return AutoTranslatorMod.WfText("译文的颜色或排版和原文不同，这次没保存。",
                        "The translation changed the original formatting, so it was not saved.");
                case ManagedTranslationResult.WrongChineseVariant:
                    return AutoTranslatorMod.Settings.TargetLang == TargetLanguage.Simplified
                        ? AutoTranslatorMod.WfText("译文里还有繁体字，改成简体字后就能保存。", "The translation still contains Traditional Chinese characters. Use Simplified Chinese to save it.")
                        : AutoTranslatorMod.WfText("译文里还有简体字，改成繁体字后就能保存。", "The translation still contains Simplified Chinese characters. Use Traditional Chinese to save it.");
                default: return "ATC_UIManager_InvalidTranslation".Translate();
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
