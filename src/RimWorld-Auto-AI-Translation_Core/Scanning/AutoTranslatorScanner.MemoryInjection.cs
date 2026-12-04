using AutoTranslator_Core.TranslationPolicy;
using Newtonsoft.Json;
using RimWorld;
using RimWorld.QuestGen;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Verse;
using static AutoTranslator_Core.DeleteTranslationWindow;
// 這個檔案負責把翻譯資料注入記憶體與主執行緒。
// EN: This file injects translation data into memory through the main thread.

namespace AutoTranslator_Core
{
    // 這個類別負責 自動翻譯器掃描器 的主要流程與狀態。
    // EN: This class manages the main workflow and state for AutoTranslatorScanner.
    public static partial class AutoTranslatorScanner
    {
        private const int MemoryDropKeyedApplyBudget = 3000;
        private const int MemoryDropDefApplyBudget = 3000;

        private sealed class RuntimeKeyedBaseline
        {
            public bool HadReplacement;
            public string Key;
            public string Value;
        }

        private sealed class RuntimeDefBaseline
        {
            public Type DefType;
            public string Path;
            public bool HadInjection;
            public string Injection;
        }

        private sealed class RuntimeDefRestoreRemoval
        {
            public DefInjectionPackage Package;
            public string Path;
            public DefInjectionPackage.DefInjection Injection;
        }

        private static readonly Dictionary<string, RuntimeKeyedBaseline> RuntimeKeyedBaselines =
            new Dictionary<string, RuntimeKeyedBaseline>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> RuntimeInjectedKeyedKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, RuntimeDefBaseline> RuntimeDefBaselines =
            new Dictionary<string, RuntimeDefBaseline>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> RuntimeInjectedDefKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private class MemoryDropPayload
        {
            public int PreparationGeneration;
            public bool KeyedOnly;
            public bool PackageScoped;
            public string PackageId;
            public string TargetFolder;
            public string LangRoot;
            public string KeyedPath;
            public Dictionary<string, HashSet<string>> ClearKeysByDefType =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Keyed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<MemoryDropDefTypePayload> DefsByType = new List<MemoryDropDefTypePayload>();
            public DateTime PreparedAtUtc;
            public int OfficialFallbackKeyed;
            public int OfficialFallbackDefs;
        }

        private class MemoryDropDefTypePayload
        {
            public string DefTypeName;
            public Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private class MemoryDropApplyState
        {
            public MemoryDropPayload Payload;
            public LoadedLanguage Language;
            public IEnumerator<int> ClearSteps;
            public System.Diagnostics.Stopwatch Timer;
            public List<KeyValuePair<string, string>> KeyedEntries = new List<KeyValuePair<string, string>>();
            public int KeyedIndex;
            public int DefTypeIndex;
            public List<KeyValuePair<string, string>> CurrentDefEntries;
            public int CurrentDefEntryIndex;
            public DefInjectionPackage CurrentPackage;
            public Type CurrentDefType;
            public HashSet<string> CurrentQuestTextPaths;
            public int InjectedKeyed;
            public int InjectedDefs;
            public int ClearedKeyed;
            public int ClearedDefs;
            public int RejectedDefs;
            public int UnavailableDefs;
            public string FirstUnavailableDef;
            public int UnavailableDefPaths;
            public readonly List<string> UnavailableDefPathExamples = new List<string>();
            public bool NeedsDataInjection;
            public bool PackageClearApplied;
            public int ApplySlices;
            public long MaxApplySliceMs;
            public long FinalizeMs;
            public bool FinalizationStarted;
            public int FinalizationPhase;
            public long BeforeInjectMs;
            public long AfterInjectMs;
            public long RestoreCleanupMs;
            public long NormalizeMs;
            public bool InjectionFailed;
            public IEnumerator<int> FinalizationSteps;
            public readonly Dictionary<DefInjectionPackage, Dictionary<string, DefInjectionPackage.DefInjection>> ChangedDefInjections =
                new Dictionary<DefInjectionPackage, Dictionary<string, DefInjectionPackage.DefInjection>>();
            public readonly List<RuntimeDefRestoreRemoval> TemporaryDefRestores = new List<RuntimeDefRestoreRemoval>();
        }

        // 這個方法負責重置 ValidationStats 狀態。
        // EN: This method resets validation stats.
        private static void ResetValidationStats()
        {
            lock (_validationStats)
            {
                _validationStats.Reset();
            }

        }


        // 這個方法負責處理 AddValidationStat 相關流程。
        // EN: This method handles add validation stat.
        private static void AddValidationStat(Action<TranslationValidationStats> update)
        {
            lock (_validationStats) update(_validationStats);
        }


        // 這個方法負責處理 LogValidationSummary 相關流程。
        // EN: This method handles log validation summary.
        private static void LogValidationSummary()
        {
            TranslationValidationStats snapshot;
            lock (_validationStats)
            {
                snapshot = new TranslationValidationStats
                {
                    NewlineFixed = _validationStats.NewlineFixed,
                    RulePrefixFixed = _validationStats.RulePrefixFixed,
                    TokenFixed = _validationStats.TokenFixed,
                    StructureFallback = _validationStats.StructureFallback,
                    XmlKeySkipped = _validationStats.XmlKeySkipped,
                    EnglishResidualDetected = _validationStats.EnglishResidualDetected,
                    EnglishResidualRetried = _validationStats.EnglishResidualRetried,
                    EnglishResidualFallback = _validationStats.EnglishResidualFallback,
                    ProtectedTokenMismatchDetected = _validationStats.ProtectedTokenMismatchDetected,
                    ProtectedTokenMismatchRetried = _validationStats.ProtectedTokenMismatchRetried,
                    ProtectedTokenMismatchFallback = _validationStats.ProtectedTokenMismatchFallback
                };
            }

            int total = snapshot.NewlineFixed + snapshot.RulePrefixFixed + snapshot.TokenFixed + snapshot.StructureFallback + snapshot.XmlKeySkipped
                + snapshot.EnglishResidualDetected + snapshot.EnglishResidualRetried + snapshot.EnglishResidualFallback
                + snapshot.ProtectedTokenMismatchDetected + snapshot.ProtectedTokenMismatchRetried + snapshot.ProtectedTokenMismatchFallback;
            if (total <= 0)
            {
                AutoTranslatorSettings.AddLog("🩺 " + "ATC_Log_ValidationClean".Translate());
                return;
            }

            AutoTranslatorSettings.AddLog("🩺 " + AutoTranslatorAPI.TranslateText("ATC_Log_ValidationSummary",
                snapshot.NewlineFixed,
                snapshot.RulePrefixFixed,
                snapshot.TokenFixed,
                snapshot.StructureFallback,
                snapshot.XmlKeySkipped));

            if (snapshot.EnglishResidualDetected > 0 || snapshot.EnglishResidualRetried > 0 || snapshot.EnglishResidualFallback > 0)
            {
                AutoTranslatorSettings.AddLog("🩺 " +
                    AutoTranslatorAPI.TranslateText(
                        "ATC_Log_EnglishResidualSummary",
                        snapshot.EnglishResidualDetected,
                        snapshot.EnglishResidualRetried,
                        snapshot.EnglishResidualFallback));
            }
        }


        // 這個方法負責送出 記憶體Drop 請求。
        // EN: This method requests memory drop.
        public static void RequestMemoryDrop()
        {
            QueueMemoryDropPreparation(false, true);
        }

        public static Task<bool> RequestMemoryDropAsync()
        {
            TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingInjectLock)
            {
                if (_memoryDropCompletionWaiters.Count == 0) _memoryDropCycleSucceeded = true;
                _memoryDropCompletionWaiters.Add(completion);
            }
            QueueMemoryDropPreparation(false, true);
            return completion.Task;
        }

        public static bool IsMemoryDropBusy
        {
            get
            {
                lock (_pendingInjectLock)
                {
                    return Interlocked.CompareExchange(ref _memoryDropPrepareRunning, 0, 0) != 0 ||
                           _pendingMemoryDrop || _pendingKeyedMemoryDrop ||
                           _pendingMemoryDropPackageIds.Count > 0 ||
                           _pendingMemoryDropPayload != null || _activeMemoryDropApply != null;
                }
            }
        }

        public static void RequestMemoryDropForPackage(string packageId)
        {
            RequestMemoryDropForPackage(packageId, null);
        }

        public static void RequestMemoryDropForPackage(string packageId, Dictionary<string, HashSet<string>> clearKeysByDefType)
        {
            if (string.IsNullOrWhiteSpace(packageId))
            {
                RequestMemoryDrop();
                return;
            }

            QueueMemoryDropPreparation(false, true, packageId, clearKeysByDefType);
        }


        // 這個方法負責處理 Pump主畫面執行緒派發器 相關流程。
        // EN: This method handles pump main thread dispatcher.
        public static void RequestKeyedMemoryDrop()
        {
            QueueMemoryDropPreparation(true, false);
        }

        public static void QueueStartupFullMemoryDrop(int delayMs = 8000)
        {
            if (Interlocked.CompareExchange(ref _startupFullMemoryDropQueued, 1, 0) != 0)
            {
                return;
            }

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(Math.Max(1000, delayMs));
                    for (int attempt = 0; attempt < 12; attempt++)
                    {
                        if (AutoTranslatorMod.Settings != null && LanguageDatabase.activeLanguage != null)
                        {
                            break;
                        }

                        await Task.Delay(1000);
                    }

                    if (AutoTranslatorMod.Settings == null || LanguageDatabase.activeLanguage == null)
                    {
                        Interlocked.Exchange(ref _startupFullMemoryDropQueued, 0);
                        return;
                    }

                    QueueMemoryDropPreparation(false, true);
                }
                catch (Exception ex)
                {
                    Log.Warning("[AutoTranslationCore] Startup full memory drop queue failed: " + ex.Message);
                }
            });
        }

        private static void QueueMemoryDropPreparation(bool keyedOnly, bool logQueued, string packageId = null, Dictionary<string, HashSet<string>> clearKeysByDefType = null)
        {
            string normalizedPackageId = string.IsNullOrWhiteSpace(packageId) ? null : packageId.Trim();
            lock (_pendingInjectLock)
            {
                if (keyedOnly)
                {
                    _pendingKeyedMemoryDrop = true;
                }
                else if (!string.IsNullOrEmpty(normalizedPackageId))
                {
                    if (!_pendingMemoryDrop)
                    {
                        _pendingMemoryDropPackageIds.Add(normalizedPackageId);
                        MergePendingPackageClearKeys(normalizedPackageId, clearKeysByDefType);
                    }
                }
                else
                {
                    _pendingMemoryDrop = true;
                    _pendingKeyedMemoryDrop = false;
                    _pendingMemoryDropPackageIds.Clear();
                    _pendingMemoryDropClearKeysByPackage.Clear();
                }
            }

            if (logQueued && !keyedOnly)
            {
                AutoTranslatorSettings.AddLog("🪂 " + "ATC_Log_MemoryDropQueued".Translate());
            }

            StartMemoryDropPreparationIfNeeded();
        }

        private static void StartMemoryDropPreparationIfNeeded()
        {
            bool keyedOnly;
            int generation;
            List<string> packageIds = null;
            Dictionary<string, Dictionary<string, HashSet<string>>> clearKeysByPackage = null;
            lock (_pendingInjectLock)
            {
                if (_pendingMemoryDropPayload != null)
                {
                    return;
                }

                if (_pendingMemoryDrop)
                {
                    keyedOnly = false;
                }
                else if (_pendingMemoryDropPackageIds.Count > 0)
                {
                    keyedOnly = false;
                    packageIds = _pendingMemoryDropPackageIds.ToList();
                    clearKeysByPackage = CloneClearKeysForPackages(packageIds);
                }
                else if (_pendingKeyedMemoryDrop)
                {
                    keyedOnly = true;
                }
                else
                {
                    return;
                }
                if (Interlocked.CompareExchange(ref _memoryDropPrepareRunning, 1, 0) != 0) return;
                generation = _memoryDropGeneration;
            }

            Task.Run(() => PrepareMemoryDropPayloadWorker(keyedOnly, packageIds, clearKeysByPackage, generation));
        }

        private static void PrepareMemoryDropPayloadWorker(bool keyedOnly, List<string> packageIds, Dictionary<string, Dictionary<string, HashSet<string>>> clearKeysByPackage, int generation)
        {
            System.Diagnostics.Stopwatch prepareTimer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                MemoryDropPayload payload = BuildMemoryDropPayload(keyedOnly, packageIds, clearKeysByPackage);
                prepareTimer.Stop();
                int keyedCount = payload?.Keyed?.Count ?? 0;
                int defTypeCount = payload?.DefsByType?.Count ?? 0;
                int defEntryCount = payload?.DefsByType?.Sum(item => item?.Data?.Count ?? 0) ?? 0;
                string scope = keyedOnly
                    ? "keyed"
                    : packageIds != null && packageIds.Count > 0
                        ? "package"
                        : "full";
                AutoTranslatorSettings.AddLog(
                    "⏱ Memory Drop 准备完成：耗时 " + prepareTimer.ElapsedMilliseconds +
                    " ms；范围=" + scope +
                    "；包=" + (packageIds?.Count ?? 0) +
                    "；Keyed=" + keyedCount +
                    "；Def=" + defEntryCount +
                    "；Def 类型=" + defTypeCount +
                    (payload == null ? "；无需应用" : string.Empty));
                lock (_pendingInjectLock)
                {
                    if (generation != Volatile.Read(ref _memoryDropGeneration)) return;

                    if (payload != null)
                    {
                        payload.PreparationGeneration = generation;
                        _pendingMemoryDropPayload = payload;
                        if (payload.KeyedOnly)
                        {
                            _pendingKeyedMemoryDrop = false;
                        }
                        else
                        {
                            if (payload.PackageScoped && packageIds != null)
                            {
                                foreach (string packageId in packageIds)
                                {
                                    _pendingMemoryDropPackageIds.Remove(packageId);
                                    _pendingMemoryDropClearKeysByPackage.Remove(packageId);
                                }
                            }
                            else
                            {
                                _pendingMemoryDrop = false;
                                _pendingKeyedMemoryDrop = false;
                                _pendingMemoryDropPackageIds.Clear();
                                _pendingMemoryDropClearKeysByPackage.Clear();
                            }
                        }
                    }
                    else
                    {
                        if (keyedOnly)
                        {
                            _pendingKeyedMemoryDrop = false;
                        }
                        else if (packageIds != null)
                        {
                            foreach (string packageId in packageIds)
                            {
                                _pendingMemoryDropPackageIds.Remove(packageId);
                                _pendingMemoryDropClearKeysByPackage.Remove(packageId);
                            }
                        }
                        else
                        {
                            _pendingMemoryDrop = false;
                            _pendingKeyedMemoryDrop = false;
                            _pendingMemoryDropPackageIds.Clear();
                            _pendingMemoryDropClearKeysByPackage.Clear();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_pendingInjectLock)
                {
                    if (generation != _memoryDropGeneration) return;
                    _memoryDropCycleSucceeded = false;
                }
                AutoTranslatorSettings.AddErrorLog("❌ " + AutoTranslatorAPI.TranslateText("ATC_LogError_MemoryDropFailed", ex.Message));
                Log.Error($"[AutoTranslationCore] Memory Drop preparation failed: {ex}");
            }
            finally
            {
                Interlocked.Exchange(ref _memoryDropPrepareRunning, 0);
                StartMemoryDropPreparationIfNeeded();
                CompleteMemoryDropWaitersIfIdle();
            }
        }


        internal static void PumpMainThreadDispatcher()
        {
            BindRuntimeTranslationLanguage(LanguageDatabase.activeLanguage);
            TargetedHardcodedUi.HardcodedUiTargetedPatchManager.PumpReload();
            int currentFrame = UnityEngine.Time.frameCount;
            if (_activeMemoryDropApply != null && _lastMemoryDropApplyFrame != currentFrame)
            {
                _lastMemoryDropApplyFrame = currentFrame;
                ContinueMemoryDropApply();
            }

            MemoryDropPayload payload = null;
            lock (_pendingInjectLock)
            {
                if (_activeMemoryDropApply == null && _pendingMemoryDropPayload != null)
                {
                    payload = _pendingMemoryDropPayload;
                    _pendingMemoryDropPayload = null;
                }
            }

            if (payload != null)
            {
                BeginMemoryDropApply(payload);
            }

            if (_activeMemoryDropApply != null && _lastMemoryDropApplyFrame != currentFrame)
            {
                _lastMemoryDropApplyFrame = currentFrame;
                ContinueMemoryDropApply();
            }

            StartMemoryDropPreparationIfNeeded();

            PumpStaticCachedTranslationRefresh();
        }

        private static MemoryDropPayload BuildMemoryDropPayload(bool keyedOnly)
        {
            return BuildMemoryDropPayload(keyedOnly, null);
        }

        private static MemoryDropPayload BuildMemoryDropPayload(bool keyedOnly, List<string> packageIds)
        {
            return BuildMemoryDropPayload(keyedOnly, packageIds, null);
        }

        private static MemoryDropPayload BuildMemoryDropPayload(bool keyedOnly, List<string> packageIds,
            Dictionary<string, Dictionary<string, HashSet<string>>> clearKeysByPackage,
            string packPath = null, string targetFolder = null, TranslationFileOrderSnapshot startupOrder = null)
        {
            if (startupOrder == null && AutoTranslatorMod.Settings == null) return null;

            packPath = packPath ?? GetLocalPackPath();
            targetFolder = targetFolder ?? GetFolderNameByLanguage(AutoTranslatorMod.Settings.TargetLang);
            string langRoot = Path.Combine(packPath, "Languages", targetFolder);
            if (!Directory.Exists(langRoot)) return null;

            string keyedPath = Path.Combine(langRoot, "Keyed");
            bool packageScoped = !keyedOnly && packageIds != null && packageIds.Count > 0;
            HashSet<string> cleanPackageIds = packageScoped
                ? new HashSet<string>(packageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(CleanPackageIdForFileMatch), StringComparer.OrdinalIgnoreCase)
                : null;

            if (packageScoped && cleanPackageIds.Count == 0)
            {
                return null;
            }

            if (!packageScoped && keyedOnly && IsKeyedMemoryDropStampCurrent(keyedPath, targetFolder))
            {
                return null;
            }

            if (startupOrder == null && !packageScoped && !keyedOnly && IsFullMemoryDropStampCurrent(langRoot, targetFolder))
            {
                Log.Message("[AutoTranslationCore] Memory Drop skipped: translation files unchanged since last full injection.");
                return null;
            }

            var payload = new MemoryDropPayload
            {
                KeyedOnly = keyedOnly,
                PackageScoped = packageScoped,
                PackageId = packageScoped ? string.Join(",", packageIds) : null,
                TargetFolder = targetFolder,
                LangRoot = langRoot,
                KeyedPath = keyedPath,
                ClearKeysByDefType = BuildMemoryDropClearKeys(packageIds, clearKeysByPackage),
                Keyed = Directory.Exists(keyedPath)
                    ? LoadXmlFilesToDictForMemoryDrop(keyedPath, cleanPackageIds, startupOrder)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                DefsByType = new List<MemoryDropDefTypePayload>(),
                PreparedAtUtc = DateTime.UtcNow
            };

            string defPath = Path.Combine(langRoot, "DefInjected");
            if (!keyedOnly && Directory.Exists(defPath))
            {
                foreach (var typeDir in Directory.GetDirectories(defPath))
                {
                    string defTypeName = Path.GetFileName(typeDir);
                    var defDict = LoadXmlFilesToDictForMemoryDrop(typeDir, cleanPackageIds, startupOrder);
                    if (defDict.Count == 0) continue;

                    payload.DefsByType.Add(new MemoryDropDefTypePayload
                    {
                        DefTypeName = defTypeName,
                        Data = defDict
                    });
                }
            }

            AddOfficialPackageFallbacksForClearedKeys(payload, packageIds, clearKeysByPackage);
            return payload;
        }

        private static void AddOfficialPackageFallbacksForClearedKeys(
            MemoryDropPayload payload,
            List<string> packageIds,
            Dictionary<string, Dictionary<string, HashSet<string>>> clearKeysByPackage)
        {
            if (payload == null || !payload.PackageScoped || packageIds == null || clearKeysByPackage == null) return;
            if (AutoTranslatorMod.Settings == null) return;

            foreach (string packageId in packageIds)
            {
                if (string.IsNullOrWhiteSpace(packageId)) continue;
                if (!IsOfficialBaseGameOrDlcPackage(packageId)) continue;
                if (!clearKeysByPackage.TryGetValue(packageId, out Dictionary<string, HashSet<string>> packageClearKeys) ||
                    packageClearKeys == null ||
                    packageClearKeys.Count == 0)
                {
                    continue;
                }

                string rootDir = GetInstalledModRootDir(packageId);
                if (string.IsNullOrWhiteSpace(rootDir)) continue;

                if (packageClearKeys.TryGetValue("Keyed", out HashSet<string> keyedKeys) &&
                    keyedKeys != null &&
                    keyedKeys.Count > 0)
                {
                    Dictionary<string, string> officialKeyed = LoadOfficialTarTranslationsByCategory(
                        packageId,
                        rootDir,
                        AutoTranslatorMod.Settings.TargetLang,
                        "Keyed");
                    foreach (string key in keyedKeys)
                    {
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        if (payload.Keyed.ContainsKey(key)) continue;
                        if (!officialKeyed.TryGetValue(key, out string value) || string.IsNullOrWhiteSpace(value)) continue;

                        payload.Keyed[key] = value;
                        payload.OfficialFallbackKeyed++;
                    }
                }

                Dictionary<string, Dictionary<string, string>> officialDefs = null;
                foreach (KeyValuePair<string, HashSet<string>> pair in packageClearKeys)
                {
                    if (pair.Value == null || pair.Value.Count == 0) continue;
                    if (pair.Key.Equals("Keyed", StringComparison.OrdinalIgnoreCase)) continue;

                    if (officialDefs == null)
                    {
                        officialDefs = LoadOfficialTarDefTranslations(packageId, rootDir, AutoTranslatorMod.Settings.TargetLang);
                    }

                    if (!officialDefs.TryGetValue(pair.Key, out Dictionary<string, string> officialTypeTranslations)) continue;
                    MemoryDropDefTypePayload typePayload = GetOrCreateMemoryDropDefPayload(payload, pair.Key);
                    bool quest = QuestTranslationPath.IsQuestDefType(pair.Key);

                    foreach (string key in pair.Value)
                    {
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        if (typePayload.Data.ContainsKey(key)) continue;
                        string fallbackKey = key;
                        if (quest)
                        {
                            string alternate = QuestTranslationPath.HasSlateRefSuffix(key)
                                ? QuestTranslationPath.LegacyKey(key)
                                : key + QuestTranslationPath.Suffix;
                            if (typePayload.Data.ContainsKey(alternate)) continue;
                            if (!officialTypeTranslations.ContainsKey(key)) fallbackKey = alternate;
                        }
                        if (!officialTypeTranslations.TryGetValue(fallbackKey, out string value) ||
                            string.IsNullOrWhiteSpace(value)) continue;

                        typePayload.Data[fallbackKey] = value;
                        payload.OfficialFallbackDefs++;
                    }
                }
            }
        }

        private static MemoryDropDefTypePayload GetOrCreateMemoryDropDefPayload(MemoryDropPayload payload, string defTypeName)
        {
            MemoryDropDefTypePayload existing = payload.DefsByType.FirstOrDefault(p =>
                p != null && string.Equals(p.DefTypeName, defTypeName, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            MemoryDropDefTypePayload created = new MemoryDropDefTypePayload
            {
                DefTypeName = defTypeName ?? "",
                Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };
            payload.DefsByType.Add(created);
            return created;
        }

        private static string GetInstalledModRootDir(string packageId)
        {
            try
            {
                ModMetaData mod = ModLister.AllInstalledMods.FirstOrDefault(m =>
                    m != null &&
                    string.Equals(m.PackageId, packageId, StringComparison.OrdinalIgnoreCase) &&
                    m.RootDir != null &&
                    Directory.Exists(m.RootDir.FullName));
                return mod != null ? mod.RootDir.FullName : "";
            }
            catch
            {
                return "";
            }
        }

        private static void MergePendingPackageClearKeys(string packageId, Dictionary<string, HashSet<string>> clearKeysByDefType)
        {
            if (string.IsNullOrWhiteSpace(packageId) || clearKeysByDefType == null || clearKeysByDefType.Count == 0) return;

            if (!_pendingMemoryDropClearKeysByPackage.TryGetValue(packageId, out Dictionary<string, HashSet<string>> target))
            {
                target = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                _pendingMemoryDropClearKeysByPackage[packageId] = target;
            }

            foreach (var pair in clearKeysByDefType)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null || pair.Value.Count == 0) continue;

                if (!target.TryGetValue(pair.Key, out HashSet<string> keys))
                {
                    keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    target[pair.Key] = keys;
                }

                foreach (string key in pair.Value)
                {
                    if (!string.IsNullOrWhiteSpace(key)) keys.Add(key);
                }
            }
        }

        private static Dictionary<string, Dictionary<string, HashSet<string>>> CloneClearKeysForPackages(List<string> packageIds)
        {
            var clone = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.OrdinalIgnoreCase);
            if (packageIds == null || packageIds.Count == 0) return clone;

            foreach (string packageId in packageIds)
            {
                if (string.IsNullOrWhiteSpace(packageId)) continue;
                if (!_pendingMemoryDropClearKeysByPackage.TryGetValue(packageId, out Dictionary<string, HashSet<string>> source)) continue;

                var packageClone = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in source)
                {
                    packageClone[pair.Key] = pair.Value != null
                        ? new HashSet<string>(pair.Value, StringComparer.OrdinalIgnoreCase)
                        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                clone[packageId] = packageClone;
            }

            return clone;
        }

        private static Dictionary<string, HashSet<string>> BuildMemoryDropClearKeys(List<string> packageIds, Dictionary<string, Dictionary<string, HashSet<string>>> clearKeysByPackage)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            if (packageIds == null || clearKeysByPackage == null || clearKeysByPackage.Count == 0) return result;

            foreach (string packageId in packageIds)
            {
                if (string.IsNullOrWhiteSpace(packageId)) continue;
                if (!clearKeysByPackage.TryGetValue(packageId, out Dictionary<string, HashSet<string>> packageKeys)) continue;

                foreach (var pair in packageKeys)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null || pair.Value.Count == 0) continue;

                    if (!result.TryGetValue(pair.Key, out HashSet<string> keys))
                    {
                        keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        result[pair.Key] = keys;
                    }

                    foreach (string key in pair.Value)
                    {
                        if (!string.IsNullOrWhiteSpace(key)) keys.Add(key);
                    }
                }
            }

            return result;
        }

        private static Dictionary<string, string> LoadXmlFilesToDictForMemoryDrop(string path, HashSet<string> cleanPackageIds,
            TranslationFileOrderSnapshot order)
        {
            bool filterPackages = cleanPackageIds != null && cleanPackageIds.Count > 0;
            var dict = new Dictionary<string, string>(filterPackages ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            if (!Directory.Exists(path)) return dict;

            foreach (var file in GetXmlFilesCached(path, SearchOption.AllDirectories, order))
            {
                if (filterPackages)
                {
                    string fileName = Path.GetFileNameWithoutExtension(file);
                    if (!cleanPackageIds.Any(cleanId => fileName.IndexOf(cleanId, StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;
                }

                var fileDict = LoadXmlFileToDict(file);
                foreach (var pair in fileDict)
                {
                    dict[pair.Key] = pair.Value;
                }
            }

            return dict;
        }

        private static string CleanPackageIdForFileMatch(string packageId)
        {
            return (packageId ?? "").Replace(".", "_").ToLowerInvariant();
        }

        private static void BeginMemoryDropApply(MemoryDropPayload payload)
        {
            if (payload == null || payload.PreparationGeneration != Volatile.Read(ref _memoryDropGeneration)) return;
            if (LanguageDatabase.activeLanguage == null || AutoTranslatorMod.Settings == null) return;
            // Preserve the language-loading prerequisite of the game's global
            // injection wrappers before creating any runtime replacement packages.
            try { LanguageDatabase.activeLanguage.LoadData(); }
            catch (Exception ex)
            {
                lock (_pendingInjectLock) _memoryDropCycleSucceeded = false;
                AutoTranslatorSettings.AddErrorLog("Memory Drop 语言数据加载失败：" + ex.Message);
                Log.Error($"[AutoTranslationCore] Memory Drop language loading failed: {ex}");
                CompleteMemoryDropWaitersIfIdle();
                return;
            }

            int defEntryCount = payload.DefsByType?.Sum(item => item?.Data?.Count ?? 0) ?? 0;
            long queuedMs = payload.PreparedAtUtc == default(DateTime)
                ? 0L
                : Math.Max(0L, (long)(DateTime.UtcNow - payload.PreparedAtUtc).TotalMilliseconds);
            AutoTranslatorSettings.AddLog(
                "⏱ Memory Drop 开始主线程应用：等待 " + queuedMs +
                " ms；范围=" + (payload.KeyedOnly ? "keyed" : payload.PackageScoped ? "package" : "full") +
                "；Keyed=" + (payload.Keyed?.Count ?? 0) +
                "；Def=" + defEntryCount);
            _activeMemoryDropApply = new MemoryDropApplyState
            {
                Payload = payload,
                Language = LanguageDatabase.activeLanguage,
                Timer = System.Diagnostics.Stopwatch.StartNew(),
                KeyedEntries = payload.Keyed != null
                    ? payload.Keyed.ToList()
                    : new List<KeyValuePair<string, string>>()
            };
        }

        private static void ContinueMemoryDropApply()
        {
            MemoryDropApplyState state = _activeMemoryDropApply;
            if (state == null) return;

            System.Diagnostics.Stopwatch sliceTimer = System.Diagnostics.Stopwatch.StartNew();
            string phase = !state.PackageClearApplied
                ? "clear"
                : state.KeyedIndex < state.KeyedEntries.Count
                    ? "keyed"
                    : state.DefTypeIndex < (state.Payload.DefsByType?.Count ?? 0) || state.CurrentDefEntries != null
                        ? "def"
                        : GetMemoryDropFinalizationPhaseName(state.FinalizationPhase);
            bool shouldFinish = false;
            bool finishSucceeded = false;
            try
            {
                LoadedLanguage activeLang = LanguageDatabase.activeLanguage;
                if (activeLang == null || AutoTranslatorMod.Settings == null || !ReferenceEquals(state.Language, activeLang) ||
                    !string.Equals(state.Payload.TargetFolder, GetFolderNameByLanguage(AutoTranslatorMod.Settings.TargetLang), StringComparison.OrdinalIgnoreCase))
                {
                    shouldFinish = true;
                    return;
                }

                if (ContinuePackageClear(state, activeLang)) return;
                if (ApplyKeyedBatch(state, activeLang)) return;
                if (!state.Payload.KeyedOnly && ApplyDefBatch(state, activeLang)) return;
                if (!state.Payload.KeyedOnly && !state.Payload.PackageScoped && ReferenceEquals(_earlyDefsToNormalize, activeLang))
                    state.NeedsDataInjection = true;
                if (!state.Payload.KeyedOnly && state.NeedsDataInjection && !state.FinalizationStarted)
                {
                    state.FinalizationStarted = true;
                    return;
                }
                phase = GetMemoryDropFinalizationPhaseName(state.FinalizationPhase);
                if (!state.Payload.KeyedOnly && state.NeedsDataInjection &&
                    ContinueMemoryDropFinalization(state, activeLang)) return;

                shouldFinish = true;
                finishSucceeded = true;
            }
            catch (Exception ex)
            {
                AutoTranslatorSettings.AddErrorLog("❌ " + AutoTranslatorAPI.TranslateText("ATC_LogError_MemoryDropFailed", ex.Message));
                if (state.FinalizationStarted) phase = GetMemoryDropFinalizationPhaseName(state.FinalizationPhase);
                Log.Error($"[AutoTranslationCore] Memory Drop Failed: [{phase}] {ex}");
                shouldFinish = true;
            }
            finally
            {
                sliceTimer.Stop();
                state.ApplySlices++;
                state.MaxApplySliceMs = Math.Max(state.MaxApplySliceMs, sliceTimer.ElapsedMilliseconds);
                if (sliceTimer.ElapsedMilliseconds >= 50L)
                {
                    string timingDetail = "Memory Drop 主线程分片耗时 " + sliceTimer.ElapsedMilliseconds +
                        " ms；阶段=" + phase +
                        "；Keyed=" + state.KeyedIndex + "/" + state.KeyedEntries.Count +
                        "；Def 类型=" + state.DefTypeIndex + "/" + (state.Payload.DefsByType?.Count ?? 0);
                    if (sliceTimer.ElapsedMilliseconds >= 1000L)
                        AutoTranslatorSettings.AddWarningLog(timingDetail);
                    else
                        AutoTranslatorSettings.AddDebugLog(timingDetail);
                }
                if (shouldFinish)
                    FinishMemoryDropApply(state, finishSucceeded);
            }
        }

        private static void QueueChangedDef(MemoryDropApplyState state, DefInjectionPackage package, string path)
        {
            DefInjectionPackage.DefInjection injection;
            if (!package.injections.TryGetValue(path, out injection)) return;
            Dictionary<string, DefInjectionPackage.DefInjection> changes;
            if (!state.ChangedDefInjections.TryGetValue(package, out changes))
            {
                changes = new Dictionary<string, DefInjectionPackage.DefInjection>(StringComparer.Ordinal);
                state.ChangedDefInjections.Add(package, changes);
            }
            changes[path] = injection;
        }

        private static IEnumerator<int> InjectChangedDefs(MemoryDropApplyState state, bool reportMissingDefs)
        {
            foreach (var changedPackage in state.ChangedDefInjections)
            {
                // Use the game's own field/path injection logic, but supply only this
                // operation's changed objects. Do not replace the live package dictionary.
                var batch = new DefInjectionPackage(changedPackage.Key.defType);
                int inspected = 0;
                foreach (var changed in changedPackage.Value)
                {
                    if (++inspected % 64 == 0) yield return 0;
                    var injection = changed.Value;
                    DefInjectionPackage.DefInjection live;
                    if (injection.injected || !changedPackage.Key.injections.TryGetValue(changed.Key, out live) ||
                        !ReferenceEquals(live, injection)) continue;
                    batch.injections[changed.Key] = injection;
                    if (batch.injections.Count < 64) continue;
                    ApplyChangedDefBatch(state, changedPackage.Key, batch, reportMissingDefs);
                    batch = new DefInjectionPackage(changedPackage.Key.defType);
                    yield return 0;
                }
                if (batch.injections.Count > 0)
                {
                    ApplyChangedDefBatch(state, changedPackage.Key, batch, reportMissingDefs);
                    yield return 0;
                }
            }
        }

        private static void ApplyChangedDefBatch(MemoryDropApplyState state, DefInjectionPackage original,
            DefInjectionPackage batch, bool reportMissingDefs)
        {
            batch.InjectIntoDefs(reportMissingDefs);
            original.loadSyntaxSuggestions.AddRange(batch.loadSyntaxSuggestions);
            if (!reportMissingDefs) return;
            foreach (string error in batch.loadErrors)
            {
                original.loadErrors.Add(error);
                AutoTranslatorSettings.AddWarningLog("XML 增量注入：" + error);
            }
            foreach (var entry in batch.injections)
            {
                if (entry.Value.injected) continue;
                InspectRuntimeDefPath(batch.defType, entry.Key, out _, out bool missingDef, out string reason);
                if (!RecordUnavailableRuntimeDef(state, batch.defType, entry.Key, missingDef, reason))
                    state.InjectionFailed = true;
            }
        }

        private static IEnumerator<int> FinalizeMemoryDropSteps(MemoryDropApplyState state)
        {
            state.FinalizationPhase = 0;
            using (var before = InjectChangedDefs(state, false)) while (before.MoveNext()) yield return 0;
            state.FinalizationPhase = 1;
            using (var after = InjectChangedDefs(state, true)) while (after.MoveNext()) yield return 0;
            state.FinalizationPhase = 2;
            foreach (var removal in state.TemporaryDefRestores)
            {
                RemoveTemporaryDefRestores(new[] { removal });
                yield return 0;
            }
            state.FinalizationPhase = 3;
            using (var normalize = NormalizeInjectedDefsSteps(state.Language)) while (normalize.MoveNext()) yield return 0;
            state.FinalizationPhase = 4;
        }

        private static bool ContinueMemoryDropFinalization(MemoryDropApplyState state, LoadedLanguage activeLang)
        {
            if (state == null || activeLang == null || state.FinalizationPhase >= 4) return false;
            if (state.FinalizationSteps == null) state.FinalizationSteps = FinalizeMemoryDropSteps(state);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            bool more;
            do
            {
                int phase = state.FinalizationPhase;
                long beforeMs = timer.ElapsedMilliseconds;
                more = state.FinalizationSteps.MoveNext();
                long elapsedMs = timer.ElapsedMilliseconds - beforeMs;
                switch (phase)
                {
                    case 0: state.BeforeInjectMs += elapsedMs; break;
                    case 1: state.AfterInjectMs += elapsedMs; break;
                    case 2: state.RestoreCleanupMs += elapsedMs; break;
                    case 3: state.NormalizeMs += elapsedMs; break;
                }
            }
            while (more && timer.ElapsedMilliseconds < 4);
            timer.Stop();
            state.FinalizeMs += timer.ElapsedMilliseconds;
            if (!more)
            {
                state.FinalizationSteps.Dispose();
                state.FinalizationSteps = null;
            }
            return more;
        }

        private static string GetMemoryDropFinalizationPhaseName(int phase)
        {
            switch (phase)
            {
                case 0: return "finalize-inject-before";
                case 1: return "finalize-inject-after";
                case 2: return "finalize-restore-cleanup";
                case 3: return "finalize-normalize";
                default: return "finalize-complete";
            }
        }

        private static bool ContinuePackageClear(MemoryDropApplyState state, LoadedLanguage activeLang)
        {
            if (state.PackageClearApplied) return false;
            if (state.ClearSteps == null) state.ClearSteps = ApplyPackageClearSteps(state, activeLang);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            bool more;
            do { more = state.ClearSteps.MoveNext(); }
            while (more && timer.ElapsedMilliseconds < 4);
            if (!more)
            {
                state.ClearSteps.Dispose();
                state.ClearSteps = null;
                state.PackageClearApplied = true;
            }
            return more;
        }

        private static IEnumerator<int> ApplyPackageClearSteps(MemoryDropApplyState state, LoadedLanguage activeLang)
        {
            if (state == null || state.PackageClearApplied) yield break;
            if (activeLang == null || state.Payload == null || !state.Payload.PackageScoped ||
                state.Payload.ClearKeysByDefType == null || state.Payload.ClearKeysByDefType.Count == 0)
            {
                yield break;
            }

            if (activeLang.keyedReplacements == null)
            {
                activeLang.keyedReplacements = new Dictionary<string, LoadedLanguage.KeyedReplacement>();
            }

            if (state.Payload.ClearKeysByDefType.TryGetValue("Keyed", out HashSet<string> keyedKeys) &&
                keyedKeys != null && keyedKeys.Count > 0)
            {
                foreach (string key in keyedKeys)
                {
                    yield return 0;
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    if (!RuntimeInjectedKeyedKeys.Remove(key)) continue;

                    if (RuntimeKeyedBaselines.TryGetValue(key, out RuntimeKeyedBaseline baseline) && baseline.HadReplacement)
                    {
                        activeLang.keyedReplacements[key] = new LoadedLanguage.KeyedReplacement
                        {
                            key = baseline.Key ?? key,
                            value = baseline.Value ?? ""
                        };
                    }
                    else
                    {
                        activeLang.keyedReplacements.Remove(key);
                    }

                    RuntimeKeyedBaselines.Remove(key);
                    state.ClearedKeyed++;
                }
            }

            foreach (var pair in state.Payload.ClearKeysByDefType)
            {
                if (pair.Value == null || pair.Value.Count == 0) continue;
                if (pair.Key.Equals("Keyed", StringComparison.OrdinalIgnoreCase)) continue;

                Type defType = GenTypes.GetTypeInAnyAssembly(pair.Key);
                if (defType == null) continue;

                DefInjectionPackage package = GetOrCreateRuntimeDefPackage(activeLang, defType);
                if (package == null) continue;

                foreach (string key in pair.Value)
                {
                    yield return 0;
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    InspectRuntimeDefPath(defType, key, out string path, out _, out _);
                    string runtimeKey = GetRuntimeDefKey(defType, path);
                    if (!RuntimeInjectedDefKeys.Remove(runtimeKey)) continue;

                    package.injections.TryGetValue(path, out DefInjectionPackage.DefInjection currentInjection);
                    if (RuntimeDefBaselines.TryGetValue(runtimeKey, out RuntimeDefBaseline baseline) && baseline.HadInjection)
                    {
                        package.injections[path] = CreateRuntimeDefInjection(path, baseline.Injection);
                    }
                    else if (currentInjection != null && currentInjection.replacedString != null)
                    {
                        DefInjectionPackage.DefInjection restoreInjection = CreateRuntimeDefInjection(path, currentInjection.replacedString);
                        package.injections[path] = restoreInjection;
                        state.TemporaryDefRestores.Add(new RuntimeDefRestoreRemoval
                        {
                            Package = package,
                            Path = path,
                            Injection = restoreInjection
                        });
                    }
                    else
                    {
                        package.injections.Remove(path);
                    }

                    QueueChangedDef(state, package, path);
                    RuntimeDefBaselines.Remove(runtimeKey);
                    state.ClearedDefs++;
                    state.NeedsDataInjection = true;
                }
            }
        }

        private static void RememberRuntimeKeyedBaseline(LoadedLanguage activeLang, string key)
        {
            if (activeLang == null || string.IsNullOrWhiteSpace(key) || RuntimeInjectedKeyedKeys.Contains(key)) return;
            if (RuntimeKeyedBaselines.ContainsKey(key)) return;

            LoadedLanguage.KeyedReplacement replacement = null;
            bool hadReplacement = activeLang.keyedReplacements != null &&
                activeLang.keyedReplacements.TryGetValue(key, out replacement);
            RuntimeKeyedBaselines[key] = new RuntimeKeyedBaseline
            {
                HadReplacement = hadReplacement,
                Key = hadReplacement ? replacement.key : key,
                Value = hadReplacement ? replacement.value : null
            };
        }

        private static void RememberRuntimeDefBaseline(Type defType, DefInjectionPackage package, string path)
        {
            if (defType == null || package == null || string.IsNullOrWhiteSpace(path)) return;

            string runtimeKey = GetRuntimeDefKey(defType, path);
            if (RuntimeInjectedDefKeys.Contains(runtimeKey) || RuntimeDefBaselines.ContainsKey(runtimeKey)) return;

            DefInjectionPackage.DefInjection existing = null;
            bool hadInjection = package.injections != null &&
                package.injections.TryGetValue(path, out existing);
            RuntimeDefBaselines[runtimeKey] = new RuntimeDefBaseline
            {
                DefType = defType,
                Path = path,
                HadInjection = hadInjection,
                Injection = hadInjection ? existing.injection : null
            };
        }

        private static string GetRuntimeDefKey(Type defType, string path)
        {
            return (defType != null ? defType.FullName : "") + "\n" + (path ?? "");
        }

        private static DefInjectionPackage.DefInjection CreateRuntimeDefInjection(string path, string value)
        {
            return new DefInjectionPackage.DefInjection
            {
                path = path,
                injection = value ?? "",
                injected = false
            };
        }

        private static DefInjectionPackage GetOrCreateRuntimeDefPackage(LoadedLanguage activeLang, Type defType)
        {
            if (activeLang == null || defType == null) return null;
            if (activeLang.defInjections == null)
            {
                activeLang.defInjections = new List<DefInjectionPackage>();
            }

            DefInjectionPackage package = activeLang.defInjections.FirstOrDefault(p => p.defType == defType);
            if (package == null)
            {
                package = new DefInjectionPackage(defType);
                activeLang.defInjections.Add(package);
            }

            if (package.injections == null)
            {
                package.injections = new Dictionary<string, DefInjectionPackage.DefInjection>();
            }
            return package;
        }

        private static void RemoveTemporaryDefRestores(IEnumerable<RuntimeDefRestoreRemoval> removals)
        {
            if (removals == null) return;

            foreach (RuntimeDefRestoreRemoval removal in removals)
            {
                if (removal?.Package?.injections == null || string.IsNullOrWhiteSpace(removal.Path)) continue;
                if (removal.Package.injections.TryGetValue(removal.Path, out DefInjectionPackage.DefInjection current) &&
                    ReferenceEquals(current, removal.Injection))
                {
                    removal.Package.injections.Remove(removal.Path);
                }
            }
        }

        public static void RestoreRuntimeTranslationsAfterPackReset()
        {
            if (!UnityData.IsInMainThread)
            {
                ATC_Dispatcher.RunOnMainThread(RestoreRuntimeTranslationsAfterPackReset);
                return;
            }

            InvalidateEarlyStartupTranslations();
            BindRuntimeTranslationLanguage(LanguageDatabase.activeLanguage);
            Interlocked.Increment(ref _memoryDropGeneration);
            lock (_pendingInjectLock)
            {
                _pendingMemoryDrop = false;
                _pendingKeyedMemoryDrop = false;
                _pendingMemoryDropPackageIds.Clear();
                _pendingMemoryDropClearKeysByPackage.Clear();
                _pendingMemoryDropPayload = null;
            }
            _activeMemoryDropApply = null;
            Interlocked.Exchange(ref _startupFullMemoryDropQueued, 0);
            lock (_pendingInjectLock) _memoryDropCycleSucceeded = false;
            CompleteMemoryDropWaitersIfIdle();

            LoadedLanguage activeLang = LanguageDatabase.activeLanguage;
            if (activeLang == null)
            {
                RuntimeKeyedBaselines.Clear();
                RuntimeInjectedKeyedKeys.Clear();
                RuntimeDefBaselines.Clear();
                RuntimeInjectedDefKeys.Clear();
                ResetMemoryDropStamps();
                return;
            }

            if (activeLang.keyedReplacements == null)
            {
                activeLang.keyedReplacements = new Dictionary<string, LoadedLanguage.KeyedReplacement>();
            }

            int restoredKeyed = 0;
            foreach (string key in RuntimeInjectedKeyedKeys.ToList())
            {
                if (RuntimeKeyedBaselines.TryGetValue(key, out RuntimeKeyedBaseline baseline) && baseline.HadReplacement)
                {
                    activeLang.keyedReplacements[key] = new LoadedLanguage.KeyedReplacement
                    {
                        key = baseline.Key ?? key,
                        value = baseline.Value ?? ""
                    };
                }
                else
                {
                    activeLang.keyedReplacements.Remove(key);
                }
                restoredKeyed++;
            }

            bool needsDefInjection = false;
            int restoredDefs = 0;
            var temporaryRemovals = new List<RuntimeDefRestoreRemoval>();
            foreach (RuntimeDefBaseline baseline in RuntimeDefBaselines.Values.ToList())
            {
                if (baseline?.DefType == null || string.IsNullOrWhiteSpace(baseline.Path)) continue;
                string runtimeKey = GetRuntimeDefKey(baseline.DefType, baseline.Path);
                if (!RuntimeInjectedDefKeys.Contains(runtimeKey)) continue;

                DefInjectionPackage package = GetOrCreateRuntimeDefPackage(activeLang, baseline.DefType);
                if (package == null) continue;

                package.injections.TryGetValue(baseline.Path, out DefInjectionPackage.DefInjection currentInjection);
                if (baseline.HadInjection)
                {
                    package.injections[baseline.Path] = CreateRuntimeDefInjection(baseline.Path, baseline.Injection);
                    needsDefInjection = true;
                    restoredDefs++;
                }
                else if (currentInjection != null && currentInjection.replacedString != null)
                {
                    DefInjectionPackage.DefInjection restoreInjection = CreateRuntimeDefInjection(baseline.Path, currentInjection.replacedString);
                    package.injections[baseline.Path] = restoreInjection;
                    temporaryRemovals.Add(new RuntimeDefRestoreRemoval
                    {
                        Package = package,
                        Path = baseline.Path,
                        Injection = restoreInjection
                    });
                    needsDefInjection = true;
                    restoredDefs++;
                }
                else
                {
                    package.injections.Remove(baseline.Path);
                }
            }

            if (needsDefInjection)
            {
                activeLang.InjectIntoData_BeforeImpliedDefs();
                activeLang.InjectIntoData_AfterImpliedDefs();
                RemoveTemporaryDefRestores(temporaryRemovals);
                NormalizeInjectedDefs(activeLang);
            }

            RuntimeKeyedBaselines.Clear();
            RuntimeInjectedKeyedKeys.Clear();
            RuntimeDefBaselines.Clear();
            RuntimeInjectedDefKeys.Clear();
            ResetMemoryDropStamps();

            if (restoredKeyed > 0)
            {
                RequestStaticCachedTranslationRefresh();
            }
            Log.Message($"[AutoTranslationCore] Restored runtime translation baselines after pack reset: Keyed={restoredKeyed}, Defs={restoredDefs}.");
        }

        private static void ResetMemoryDropStamps()
        {
            lock (_memoryDropStampLock)
            {
                _lastKeyedMemoryDropStamp = null;
                _lastFullMemoryDropStamp = null;
            }
        }

        private static LoadedLanguage _runtimeTranslationLanguage;

        private static void BindRuntimeTranslationLanguage(LoadedLanguage language)
        {
            var oldApply = _activeMemoryDropApply;
            if (oldApply != null && oldApply.Payload.PreparationGeneration != Volatile.Read(ref _memoryDropGeneration))
            {
                oldApply.ClearSteps?.Dispose();
                oldApply.FinalizationSteps?.Dispose();
                _activeMemoryDropApply = null;
            }
            if (ReferenceEquals(_runtimeTranslationLanguage, language)) return;
            _runtimeTranslationLanguage = language;
            _earlyDefsToNormalize = null;
            RuntimeKeyedBaselines.Clear();
            RuntimeInjectedKeyedKeys.Clear();
            RuntimeDefBaselines.Clear();
            RuntimeInjectedDefKeys.Clear();
            ResetMemoryDropStamps();
            lock (_staticTranslationRefreshLock)
            {
                _staticTranslationRefreshGeneration++;
                _staticTranslationAssemblyScanQueue = null;
                _staticTranslationRefreshQueue = null;
                _staticTranslationTargetHints.Clear();
                _staticTranslationSourceHints.Clear();
                _staticTranslationTargetLookup.Clear();
                _staticTranslationSourceLookup.Clear();
            }
        }

        private static void DiscardMemoryDropForClearedPlayData()
        {
            List<TaskCompletionSource<bool>> oldWaiters;
            lock (_pendingInjectLock)
            {
                Interlocked.Increment(ref _memoryDropGeneration);
                _pendingMemoryDropPayload = null;
                _pendingMemoryDrop = false;
                _pendingKeyedMemoryDrop = false;
                _pendingMemoryDropPackageIds.Clear();
                _pendingMemoryDropClearKeysByPackage.Clear();
                _pendingStaticCachedTranslationRefresh = false;
                oldWaiters = new List<TaskCompletionSource<bool>>(_memoryDropCompletionWaiters);
                _memoryDropCompletionWaiters.Clear();
                _memoryDropCycleSucceeded = true;
            }
            ResetMemoryDropStamps();
            foreach (var waiter in oldWaiters) waiter.TrySetResult(false);
        }

        private static bool ApplyKeyedBatch(MemoryDropApplyState state, LoadedLanguage activeLang)
        {
            if (state == null || activeLang == null || state.KeyedEntries == null) return false;
            if (state.KeyedIndex >= state.KeyedEntries.Count) return false;
            if (activeLang.keyedReplacements == null)
            {
                activeLang.keyedReplacements = new Dictionary<string, LoadedLanguage.KeyedReplacement>();
            }

            int remaining = MemoryDropKeyedApplyBudget;
            var sliceTimer = System.Diagnostics.Stopwatch.StartNew();
            while (state.KeyedIndex < state.KeyedEntries.Count && remaining-- > 0 && sliceTimer.ElapsedMilliseconds < 4)
            {
                var kvp = state.KeyedEntries[state.KeyedIndex++];

                RememberRuntimeKeyedBaseline(activeLang, kvp.Key);
                if (activeLang.keyedReplacements.TryGetValue(kvp.Key, out LoadedLanguage.KeyedReplacement existingReplacement))
                {
                    RememberStaticTranslationSourceHint(kvp.Key, existingReplacement.value);
                }

                activeLang.keyedReplacements[kvp.Key] = new LoadedLanguage.KeyedReplacement
                {
                    key = kvp.Key,
                    value = kvp.Value
                };
                RememberStaticTranslationTargetHint(kvp.Key, kvp.Value);
                RuntimeInjectedKeyedKeys.Add(kvp.Key);
                state.InjectedKeyed++;
            }

            return state.KeyedIndex < state.KeyedEntries.Count;
        }

        private static bool ApplyDefBatch(MemoryDropApplyState state, LoadedLanguage activeLang)
        {
            if (state == null || activeLang == null || state.Payload == null || state.Payload.DefsByType == null) return false;

            int remaining = MemoryDropDefApplyBudget;
            var sliceTimer = System.Diagnostics.Stopwatch.StartNew();
            while (state.DefTypeIndex < state.Payload.DefsByType.Count && remaining > 0 && sliceTimer.ElapsedMilliseconds < 4)
            {
                if (state.CurrentDefEntries == null)
                {
                    MemoryDropDefTypePayload typePayload = state.Payload.DefsByType[state.DefTypeIndex];
                    Type defType = GenTypes.GetTypeInAnyAssembly(typePayload.DefTypeName);
                    if (defType == null)
                    {
                        state.UnavailableDefs += typePayload.Data.Count;
                        if (state.FirstUnavailableDef == null)
                            state.FirstUnavailableDef = typePayload.DefTypeName + "（定义类型未加载）";
                        state.DefTypeIndex++;
                        continue;
                    }

                    DefInjectionPackage package = GetOrCreateRuntimeDefPackage(activeLang, defType);
                    if (package == null)
                    {
                        state.DefTypeIndex++;
                        continue;
                    }

                    state.CurrentPackage = package;
                    state.CurrentDefType = defType;
                    bool quest = QuestTranslationPath.IsQuestDefType(typePayload.DefTypeName);
                    state.CurrentQuestTextPaths = quest ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
                    state.CurrentDefEntries = quest
                        ? typePayload.Data.OrderByDescending(entry => QuestTranslationPath.HasSlateRefSuffix(entry.Key)).ToList()
                        : typePayload.Data.ToList();
                    state.CurrentDefEntryIndex = 0;
                }

                while (state.CurrentDefEntryIndex < state.CurrentDefEntries.Count && remaining-- > 0 && sliceTimer.ElapsedMilliseconds < 4)
                {
                    var kvp = state.CurrentDefEntries[state.CurrentDefEntryIndex++];
                    if (IsUnsafeRuntimeDefInjectionPath(kvp.Key) || TranslationPolicyClassifier.IsDefReferencePath(kvp.Key))
                    {
                        state.RejectedDefs++;
                        continue;
                    }

                    // Most entries were already applied during the early language pass.
                    if (state.CurrentQuestTextPaths == null &&
                        state.CurrentPackage.injections.TryGetValue(kvp.Key, out var applied) && applied.injected &&
                        string.Equals(applied.injection, kvp.Value, StringComparison.Ordinal)) continue;

                    InspectRuntimeDefPath(state.CurrentDefType, kvp.Key, out string path,
                        out bool missingDef, out string missingPathReason);
                    if (RecordUnavailableRuntimeDef(state, state.CurrentDefType, kvp.Key, missingDef, missingPathReason))
                        continue;
                    if (state.CurrentQuestTextPaths != null && QuestTranslationPath.HasSlateRefSuffix(path) &&
                        !state.CurrentQuestTextPaths.Add(path)) continue;
                    if (state.CurrentPackage.injections.TryGetValue(path, out var existing) && existing.injected &&
                        string.Equals(existing.injection, kvp.Value, StringComparison.Ordinal)) continue;
                    RememberRuntimeDefBaseline(state.CurrentDefType, state.CurrentPackage, path);
                    state.CurrentPackage.injections[path] = new DefInjectionPackage.DefInjection
                    {
                        path = path,
                        injection = kvp.Value
                    };
                    QueueChangedDef(state, state.CurrentPackage, path);
                    RuntimeInjectedDefKeys.Add(GetRuntimeDefKey(state.CurrentDefType, path));
                    state.InjectedDefs++;
                    state.NeedsDataInjection = true;
                }

                if (state.CurrentDefEntryIndex >= state.CurrentDefEntries.Count)
                {
                    state.CurrentPackage = null;
                    state.CurrentDefType = null;
                    state.CurrentQuestTextPaths = null;
                    state.CurrentDefEntries = null;
                    state.CurrentDefEntryIndex = 0;
                    state.DefTypeIndex++;
                }
            }

            return state.DefTypeIndex < state.Payload.DefsByType.Count || state.CurrentDefEntries != null;
        }

        private static void ReportUnavailableRuntimeDefs(MemoryDropApplyState state)
        {
            if (state.UnavailableDefs > 0)
                AutoTranslatorSettings.AddWarningLog(
                    "本次跳过 " + state.UnavailableDefs + " 条当前游戏没有对应内容的 Def 译文，文件已保留；首条：" +
                    state.FirstUnavailableDef);
            if (state.UnavailableDefPaths > 0)
                AutoTranslatorSettings.AddWarningLog(
                    "本次跳过 " + state.UnavailableDefPaths +
                    " 条找不到对应文字的 Def 译文，文件已保留；其他译文继续加载。详情：" +
                    string.Join("；", state.UnavailableDefPathExamples));
        }

        private static bool RecordUnavailableRuntimeDef(
            MemoryDropApplyState state, Type defType, string key, bool missingDef, string reason)
        {
            if (missingDef)
            {
                state.UnavailableDefs++;
                if (state.FirstUnavailableDef == null) state.FirstUnavailableDef = defType.Name + "/" + key;
                return true;
            }
            if (reason == null) return false;
            state.UnavailableDefPaths++;
            string detail = defType.Name + "/" + key + "：" + reason;
            if (state.UnavailableDefPathExamples.Count < 3)
                state.UnavailableDefPathExamples.Add(detail);
            AutoTranslatorSettings.AddDebugLog("XML 跳过找不到对应文字的路径：" + detail);
            return true;
        }

        internal static string GetQuestTranslationOutputPath(string path)
        {
            InspectRuntimeDefPath(typeof(QuestScriptDef), path, out string resolvedPath, out _, out _);
            return QuestTranslationPath.HasSlateRefSuffix(resolvedPath)
                ? QuestTranslationPath.LegacyKey(path) + QuestTranslationPath.Suffix
                : path;
        }

        private static void InspectRuntimeDefPath(Type defType, string path, out string resolvedPath,
            out bool missingDef, out string reason)
        {
            resolvedPath = path;
            missingDef = false;
            reason = null;
            try
            {
                bool quest = defType == typeof(QuestScriptDef);
                bool explicitSlateRef = quest && QuestTranslationPath.HasSlateRefSuffix(path);
                string lookupPath = TKeySystem.TryGetNormalizedPath(path, out string normalizedPath) ? normalizedPath : path;
                string[] parts = (lookupPath ?? string.Empty).Split('.');
                if (parts.Length < 2 || parts.Any(string.IsNullOrWhiteSpace)) return;
                string defName = BackCompatibility.BackCompatibleDefName(defType, parts[0], true, null);
                object target = GenDefDatabase.GetDefSilentFail(defType, parts[0], false);
                if (target == null && !string.Equals(parts[0], defName, StringComparison.Ordinal))
                {
                    target = GenDefDatabase.GetDefSilentFail(defType, defName, false);
                    if (target != null)
                    {
                        parts[0] = defName;
                        lookupPath = string.Join(".", parts);
                        resolvedPath = lookupPath;
                    }
                }
                if (target == null)
                {
                    missingDef = true;
                    return;
                }
                if (explicitSlateRef) resolvedPath = lookupPath;
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.Static |
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;
                FieldInfo listField = null;
                for (int i = 1; i < parts.Length; i++)
                {
                    if (target == null)
                    {
                        reason = "路径中的 " + parts[i - 1] + " 为空";
                        return;
                    }
                    string segment = parts[i];
                    bool numericIndex = int.TryParse(segment, out int index);
                    Type targetType = target.GetType();
                    if (!numericIndex)
                    {
                        // Match DefInjectionPackage.GetFieldNamed, including LoadAlias.
                        FieldInfo field = targetType.GetField(segment, fields) ?? targetType.GetFields(fields)
                            .FirstOrDefault(candidate => candidate.GetCustomAttributes(typeof(LoadAliasAttribute), false)
                                .Cast<LoadAliasAttribute>().Any(alias => alias.alias == segment));
                        if (field != null)
                        {
                            if (TranslationPolicyClassifier.IsDefReferenceField(field.Name))
                            {
                                reason = "字段 " + field.Name + " 保存 Def 引用";
                                return;
                            }
                            if (i == parts.Length - 1)
                            {
                                if (quest && (field.FieldType == typeof(SlateRef<string>) ||
                                              field.FieldType == typeof(SlateRef<TaggedString>)) &&
                                    !field.IsDefined(typeof(NoTranslateAttribute), true) &&
                                    !field.IsDefined(typeof(UnsavedAttribute), true))
                                {
                                    resolvedPath = lookupPath + QuestTranslationPath.Suffix;
                                }
                                else if (typeof(IList).IsAssignableFrom(field.FieldType))
                                {
                                    reason = "字段 " + segment + " 是列表，译文未指定其中的条目";
                                }
                                return;
                            }
                            listField = field;
                            target = field.GetValue(target);
                            continue;
                        }
                    }
                    if (target is IList list)
                    {
                        if (!numericIndex)
                        {
                            string handle = segment;
                            int handleIndex = -1;
                            int separator = segment.IndexOf('-');
                            if (separator >= 0)
                            {
                                handle = segment.Substring(0, separator);
                                if (!int.TryParse(segment.Substring(separator + 1), out handleIndex)) return;
                            }
                            try
                            {
                                index = TranslationHandleUtility.GetElementIndexByHandle(list, handle, handleIndex);
                            }
                            catch (InvalidOperationException ex) when (
                                ex.Message == $"None of the list elements have a handle named {handle}." ||
                                (ex.Message.StartsWith(
                                    $"Tried to access handle {handle}[{Math.Max(0, handleIndex)}], but there are only ",
                                    StringComparison.Ordinal) &&
                                 ex.Message.EndsWith(" handles matching this name.", StringComparison.Ordinal)))
                            {
                                // Verse throws for a missing name or occurrence instead of returning an index.
                                index = -1;
                            }
                        }
                        if (index < 0 || index >= list.Count)
                        {
                            if (i == parts.Length - 1 && numericIndex && index >= 0 &&
                                target is IList<string> &&
                                listField?.IsDefined(typeof(TranslationCanChangeCountAttribute), true) == true)
                                return;
                            reason = numericIndex
                                ? "当前列表没有第 " + segment + " 项（从 0 开始）"
                                : "当前列表没有名为 " + segment + " 的条目";
                            return;
                        }
                        if (i == parts.Length - 1) return;
                        target = list[index];
                        listField = null;
                        continue;
                    }
                    // Other custom indexers remain the game's responsibility.
                    if (numericIndex || targetType.GetProperty("Count") != null) return;
                    reason = "字段 " + segment + " 在 " + targetType.FullName + " 中不存在";
                    return;
                }
            }
            catch
            {
                // An inspection failure is not proof that a target is absent.
                // Keep the normal injection and its error reporting in that case.
            }
        }

        private static void FinishMemoryDropApply(MemoryDropApplyState state, bool success)
        {
            if (state == null) return;
            success = success && !state.InjectionFailed;
            state.FinalizationSteps?.Dispose();
            state.ClearSteps?.Dispose();

            try
            {
                if (!success)
                {
                    lock (_pendingInjectLock) _memoryDropCycleSucceeded = false;
                    try
                    {
                        RemoveTemporaryDefRestores(state.TemporaryDefRestores);
                    }
                    catch (Exception cleanupEx)
                    {
                        AutoTranslatorSettings.AddWarningLog(
                            "Memory Drop 失败后的临时恢复项清理失败：" + cleanupEx.Message);
                    }
                }
                if (success && state.FinalizeMs >= 50L)
                {
                    string timingDetail = "Memory Drop 最终 Def 注入耗时 " + state.FinalizeMs +
                        " ms；注入 Def=" + state.InjectedDefs +
                        "；Def 类型=" + (state.Payload.DefsByType?.Count ?? 0) +
                        "；分段 ms=注入前 " + state.BeforeInjectMs +
                        " / 注入后 " + state.AfterInjectMs +
                        " / 恢复清理 " + state.RestoreCleanupMs +
                        " / 规范化 " + state.NormalizeMs;
                    // Total work across multiple frames is not a single-frame stall.
                    AutoTranslatorSettings.AddDebugLog(timingDetail);
                }

                if (state.RejectedDefs > 0)
                {
                    Log.Warning($"[AutoTranslationCore] Blocked {state.RejectedDefs} unsafe DefInjected entries during memory injection.");
                }
                ReportUnavailableRuntimeDefs(state);

                if (success && (state.InjectedKeyed > 0 || state.InjectedDefs > 0 || state.ClearedKeyed > 0 || state.ClearedDefs > 0))
                {
                    if (state.InjectedKeyed > 0 || state.ClearedKeyed > 0)
                    {
                        RequestStaticCachedTranslationRefresh();
                    }

                    if (!state.Payload.KeyedOnly)
                    {
                        AutoTranslatorSettings.AddLog("🪂 " + AutoTranslatorAPI.TranslateText("ATC_Log_MemoryDropSuccess", state.InjectedKeyed, state.InjectedDefs));
                    }

                    string mode = state.Payload.KeyedOnly
                        ? "Keyed memory prewarm"
                        : state.Payload.PackageScoped
                            ? "Package memory drop"
                            : "Memory Drop Success";
                    Log.Message($"[AutoTranslationCore] {mode}: Injected {state.InjectedKeyed} Keyed & {state.InjectedDefs} Defs without restart. Cleared {state.ClearedKeyed} Keyed & {state.ClearedDefs} Defs. Package={state.Payload.PackageId ?? "<full>"}");
                    if (state.Payload.OfficialFallbackKeyed > 0 || state.Payload.OfficialFallbackDefs > 0)
                    {
                        Log.Message($"[AutoTranslationCore] Official fallback restored {state.Payload.OfficialFallbackKeyed} Keyed & {state.Payload.OfficialFallbackDefs} Defs during package memory drop.");
                    }
                }

                if (success && state.Payload.KeyedOnly && state.InjectedKeyed > 0)
                {
                    MarkKeyedMemoryDropStamp(state.Payload.KeyedPath, state.Payload.TargetFolder);
                }
                else if (success && !state.Payload.KeyedOnly && !state.Payload.PackageScoped)
                {
                    if (state.FinalizationPhase >= 4 && ReferenceEquals(_earlyDefsToNormalize, state.Language))
                        _earlyDefsToNormalize = null;
                    MarkFullMemoryDropStamp(state.Payload.LangRoot, state.Payload.TargetFolder);
                }
            }
            finally
            {
                state.Timer?.Stop();
                if (!state.Payload.KeyedOnly)
                {
                    AutoTranslatorPerf.RecordMemoryDrop(state.Timer != null ? state.Timer.ElapsedMilliseconds : 0, state.InjectedKeyed, state.InjectedDefs);
                    AutoTranslatorSettings.AddLog(
                        "⏱ Memory Drop 完成：总耗时 " + (state.Timer?.ElapsedMilliseconds ?? 0L) +
                        " ms；主线程分片=" + state.ApplySlices +
                        "；最慢分片=" + state.MaxApplySliceMs +
                        " ms；最终注入=" + state.FinalizeMs +
                        " ms；Keyed=" + state.InjectedKeyed +
                        "；Def=" + state.InjectedDefs +
                        "；暂不适用 Def=" + state.UnavailableDefs +
                        "；暂不适用字段路径=" + state.UnavailableDefPaths +
                        "；成功=" + (success ? "是" : "否"));
                }

                if (ReferenceEquals(_activeMemoryDropApply, state))
                {
                    _activeMemoryDropApply = null;
                }
                Interlocked.Exchange(ref _startupFullMemoryDropQueued, 0);
                StartMemoryDropPreparationIfNeeded();
                CompleteMemoryDropWaitersIfIdle();
            }
        }

        private static void CompleteMemoryDropWaitersIfIdle()
        {
            List<TaskCompletionSource<bool>> waiters = null;
            bool success = true;
            lock (_pendingInjectLock)
            {
                bool idle = Interlocked.CompareExchange(ref _memoryDropPrepareRunning, 0, 0) == 0 &&
                            !_pendingMemoryDrop && !_pendingKeyedMemoryDrop &&
                            _pendingMemoryDropPackageIds.Count == 0 &&
                            _pendingMemoryDropPayload == null && _activeMemoryDropApply == null;
                if (!idle || _memoryDropCompletionWaiters.Count == 0) return;
                waiters = new List<TaskCompletionSource<bool>>(_memoryDropCompletionWaiters);
                _memoryDropCompletionWaiters.Clear();
                success = _memoryDropCycleSucceeded;
                _memoryDropCycleSucceeded = true;
            }
            foreach (TaskCompletionSource<bool> waiter in waiters) waiter.TrySetResult(success);
        }

        private static void NormalizeInjectedDefs(LoadedLanguage language)
        {
            using (var steps = NormalizeInjectedDefsSteps(language)) while (steps.MoveNext()) { }
        }

        private static IEnumerator<int> CollectAppliedDefTranslationPaths(
            LoadedLanguage language, Type defType, HashSet<string> paths)
        {
            var package = language?.defInjections?.FirstOrDefault(item => item.defType == defType);
            if (package?.injections == null) yield break;

            int inspected = 0;
            // Other loading work can change the live collections between frames.
            foreach (var entry in package.injections.ToArray())
            {
                var translation = entry.Value;
                if (translation.injected && !translation.isPlaceholder && !string.IsNullOrWhiteSpace(translation.injection))
                {
                    // Use the path resolved by the game so translation aliases protect the actual field.
                    paths.Add(string.IsNullOrEmpty(translation.normalizedPath) ? entry.Key : translation.normalizedPath);
                }
                if (++inspected % 64 == 0) yield return 0;
            }
        }

        private static IEnumerator<int> NormalizeInjectedDefsSteps(LoadedLanguage language)
        {
            var translatedRecipeFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var paths = CollectAppliedDefTranslationPaths(language, typeof(RecipeDef), translatedRecipeFields))
                while (paths.MoveNext()) yield return 0;
            foreach (var recipe in DefDatabase<RecipeDef>.AllDefsListForReading.ToArray())
            {
                NormalizeAutoGeneratedRecipeText(recipe, translatedRecipeFields);
                yield return 0;
            }

            var translatedThingFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var paths = CollectAppliedDefTranslationPaths(language, typeof(ThingDef), translatedThingFields))
                while (paths.MoveNext()) yield return 0;
            foreach (var thingDef in DefDatabase<ThingDef>.AllDefsListForReading.ToArray())
            {
                yield return 0;
                if (!translatedThingFields.Contains(thingDef.defName + ".description"))
                    NormalizeThingDescriptionLead(thingDef);

                if (thingDef.race != null && !string.IsNullOrEmpty(thingDef.label))
                {

                    if (thingDef.race.corpseDef != null &&
                        thingDef.race.corpseDef.defName == "Corpse_" + thingDef.defName &&
                        !translatedThingFields.Contains(thingDef.race.corpseDef.defName + ".label"))
                    {
                        thingDef.race.corpseDef.label = "CorpseLabel".Translate(thingDef.label).Resolve();
                    }


                    // RimWorld derives the meat name from the race only when no explicit meat label is defined.
                    if (thingDef.race.meatDef != null &&
                        thingDef.race.meatDef.defName == "Meat_" + thingDef.defName &&
                        string.IsNullOrEmpty(thingDef.race.meatLabel) &&
                        !translatedThingFields.Contains(thingDef.race.meatDef.defName + ".label"))
                    {
                        thingDef.race.meatDef.label = "MeatLabel".Translate(thingDef.label).Resolve();
                    }


                    if (thingDef.race.leatherDef != null &&
                        !string.IsNullOrEmpty(thingDef.race.leatherDef.label) &&
                        thingDef.race.leatherDef.defName == "Leather_" + thingDef.defName &&
                        !translatedThingFields.Contains(thingDef.race.leatherDef.defName + ".label"))
                    {
                        string engName = thingDef.defName;
                        if (thingDef.race.leatherDef.label.IndexOf(engName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            thingDef.race.leatherDef.label = System.Text.RegularExpressions.Regex.Replace(
                                thingDef.race.leatherDef.label,
                                engName,
                                thingDef.label,
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase
                            );
                        }
                    }
                }
            }
        }


        // 這個方法負責處理 記憶體DropInjectNow 相關流程。
        // EN: This method handles memory drop inject now.
        public static void MemoryDrop_InjectNow()
        {
            MemoryDrop_InjectNow(false);
        }

        public static void MemoryDrop_InjectKeyedNow()
        {
            MemoryDrop_InjectNow(true);
        }

        private static void MemoryDrop_InjectNow(bool keyedOnly)
        {
            // Compatibility entry points share the background preparation and
            // framed application pipeline rather than injecting synchronously.
            QueueMemoryDropPreparation(keyedOnly, !keyedOnly);
        }

        // 這個方法負責清除 Global翻譯Database 資料。
        // EN: This method clears global translation database.
        private static void NormalizeAutoGeneratedRecipeText(RecipeDef recipe, HashSet<string> translatedFields)
        {
            if (recipe == null || recipe.products == null || recipe.products.Count == 0) return;

            bool normalizeLabel = !translatedFields.Contains(recipe.defName + ".label") &&
                ShouldNormalizeAutoGeneratedRecipeLabel(recipe);
            bool normalizeJobString = !translatedFields.Contains(recipe.defName + ".jobString") &&
                ShouldNormalizeAutoGeneratedRecipeJobString(recipe);
            if (!normalizeLabel && !normalizeJobString) return;

            ThingDef productDef = recipe.products[0].thingDef;
            if (productDef == null || string.IsNullOrWhiteSpace(productDef.label)) return;
            string translatedProductLabel = ResolveTranslatedRecipeProductLabel(productDef);
            if (string.IsNullOrWhiteSpace(translatedProductLabel)) return;

            string verb = GetRecipeVerb(recipe);
            if (string.IsNullOrWhiteSpace(verb)) return;

            if (normalizeLabel)
            {
                recipe.label = $"{verb} {translatedProductLabel}";
            }
            if (recipe.defName.StartsWith("Make_", StringComparison.OrdinalIgnoreCase) &&
                IsMakeRecipeVerb(recipe) &&
                !string.IsNullOrWhiteSpace(recipe.jobString) &&
                normalizeJobString)
            {
                recipe.jobString = "RecipeMakeJobString".Translate(translatedProductLabel).Resolve();
            }
        }

        private static string ResolveTranslatedRecipeProductLabel(ThingDef productDef)
        {
            if (productDef == null || string.IsNullOrWhiteSpace(productDef.label)) return "";
            TargetLanguage targetLanguage = AutoTranslatorMod.Settings.TargetLang;
            if (targetLanguage == TargetLanguage.English || LanguageDetector.LooksLikeTargetLanguage(productDef.label, targetLanguage))
            {
                return productDef.label;
            }

            string normalizedPath = productDef.defName + ".label";
            string globalKey = "ThingDef/" + normalizedPath;
            if (GlobalPrimaryDefDict.TryGetValue(globalKey, out string cachedLabel) && !string.IsNullOrWhiteSpace(cachedLabel))
            {
                return cachedLabel;
            }

            LoadedLanguage activeLanguage = LanguageDatabase.activeLanguage;
            DefInjectionPackage package = activeLanguage?.defInjections?.FirstOrDefault(p => p.defType == typeof(ThingDef));
            if (package?.injections != null &&
                package.injections.TryGetValue(normalizedPath, out DefInjectionPackage.DefInjection injection) &&
                !string.IsNullOrWhiteSpace(injection.injection))
            {
                return injection.injection;
            }

            return "";
        }

        private static bool IsKeyedMemoryDropStampCurrent(string keyedPath, string targetFolder)
        {
            string stamp = BuildKeyedMemoryDropStamp(keyedPath, targetFolder);
            lock (_memoryDropStampLock)
            {
                return !string.IsNullOrEmpty(stamp) &&
                       string.Equals(_lastKeyedMemoryDropStamp, stamp, StringComparison.Ordinal);
            }
        }

        private static void MarkKeyedMemoryDropStamp(string keyedPath, string targetFolder)
        {
            string stamp = BuildKeyedMemoryDropStamp(keyedPath, targetFolder);
            if (string.IsNullOrEmpty(stamp)) return;

            lock (_memoryDropStampLock)
            {
                _lastKeyedMemoryDropStamp = stamp;
            }
        }

        private static string BuildKeyedMemoryDropStamp(string keyedPath, string targetFolder)
        {
            try
            {
                long ticks = 0L;
                if (Directory.Exists(keyedPath))
                {
                    ticks = Directory.GetLastWriteTimeUtc(keyedPath).Ticks;
                    foreach (string file in GetXmlFilesCached(keyedPath, SearchOption.AllDirectories))
                    {
                        long fileTicks = File.GetLastWriteTimeUtc(file).Ticks;
                        if (fileTicks > ticks) ticks = fileTicks;
                    }
                }

                return (targetFolder ?? "") + "|" + ticks.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFullMemoryDropStampCurrent(string langRoot, string targetFolder)
        {
            string stamp = BuildFullMemoryDropStamp(langRoot, targetFolder);
            lock (_memoryDropStampLock)
            {
                return !string.IsNullOrEmpty(stamp) &&
                       string.Equals(_lastFullMemoryDropStamp, stamp, StringComparison.Ordinal);
            }
        }

        private static void MarkFullMemoryDropStamp(string langRoot, string targetFolder)
        {
            string stamp = BuildFullMemoryDropStamp(langRoot, targetFolder);
            if (string.IsNullOrEmpty(stamp)) return;

            lock (_memoryDropStampLock)
            {
                _lastFullMemoryDropStamp = stamp;
            }
        }

        private static string BuildFullMemoryDropStamp(string langRoot, string targetFolder)
        {
            try
            {
                return (targetFolder ?? "") + "|" + BuildXmlTreeFingerprint(langRoot);
            }
            catch
            {
                return null;
            }
        }

        private static bool ShouldNormalizeAutoGeneratedRecipeLabel(RecipeDef recipe)
        {
            if (recipe == null || string.IsNullOrWhiteSpace(recipe.defName) || string.IsNullOrWhiteSpace(recipe.label)) return false;
            if (!recipe.defName.StartsWith("Make_", StringComparison.OrdinalIgnoreCase)) return false;
            bool hasEnglishResidual = HasLikelyEnglishResidual(recipe.label, recipe.label);
            if (LanguageDetector.LooksLikeTargetLanguage(recipe.label, AutoTranslatorMod.Settings.TargetLang) && !hasEnglishResidual) return false;

            return recipe.label.StartsWith("make ", StringComparison.OrdinalIgnoreCase) ||
                   recipe.label.StartsWith("make_", StringComparison.OrdinalIgnoreCase) ||
                   recipe.label.StartsWith("Make ", StringComparison.Ordinal) ||
                   hasEnglishResidual;
        }

        private static bool ShouldNormalizeAutoGeneratedRecipeJobString(RecipeDef recipe)
        {
            if (recipe == null || string.IsNullOrWhiteSpace(recipe.jobString)) return false;
            bool hasEnglishResidual = HasLikelyEnglishResidual(recipe.jobString, recipe.jobString);
            if (LanguageDetector.LooksLikeTargetLanguage(recipe.jobString, AutoTranslatorMod.Settings.TargetLang) && !hasEnglishResidual) return false;
            return recipe.jobString.StartsWith("Making ", StringComparison.OrdinalIgnoreCase) || hasEnglishResidual;
        }

        private static bool IsMakeRecipeVerb(RecipeDef recipe)
        {
            return string.Equals(GetRecipeVerbKind(recipe), "make", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetRecipeVerb(RecipeDef recipe)
        {
            return GetRecipeVerbText(GetRecipeVerbKind(recipe));
        }

        private static string GetRecipeVerbKind(RecipeDef recipe)
        {
            if (recipe == null || string.IsNullOrWhiteSpace(recipe.defName)) return "";
            string defName = recipe.defName;
            string jobString = recipe.jobString ?? "";
            string label = recipe.label ?? "";
            string combined = defName + " " + jobString + " " + label;

            if (combined.IndexOf("smelt", StringComparison.OrdinalIgnoreCase) >= 0) return "smelt";
            if (combined.IndexOf("refin", StringComparison.OrdinalIgnoreCase) >= 0) return "refine";
            if (combined.IndexOf("extract", StringComparison.OrdinalIgnoreCase) >= 0) return "extract";
            if (combined.IndexOf("incubat", StringComparison.OrdinalIgnoreCase) >= 0) return "incubate";
            if (combined.IndexOf("reclaim", StringComparison.OrdinalIgnoreCase) >= 0 ||
                combined.IndexOf("recycle", StringComparison.OrdinalIgnoreCase) >= 0) return "recycle";
            if (defName.StartsWith("Make_", StringComparison.OrdinalIgnoreCase)) return "make";
            return "";
        }

        private static string GetRecipeVerbText(string verb)
        {
            bool simplified = AutoTranslatorMod.Settings.TargetLang == TargetLanguage.Simplified;
            switch (verb)
            {
                case "make": return simplified ? "制造" : "製作";
                case "smelt": return simplified ? "熔炼" : "熔煉";
                case "refine": return simplified ? "提炼" : "提煉";
                case "extract": return simplified ? "提取" : "提取";
                case "incubate": return simplified ? "培育" : "培育";
                case "recycle": return simplified ? "回收" : "回收";
                default: return "";
            }
        }

        private static void NormalizeThingDescriptionLead(ThingDef thingDef)
        {
            if (thingDef == null || string.IsNullOrWhiteSpace(thingDef.label) || string.IsNullOrWhiteSpace(thingDef.description)) return;
            if (AutoTranslatorMod.Settings.TargetLang != TargetLanguage.Simplified &&
                AutoTranslatorMod.Settings.TargetLang != TargetLanguage.Traditional) return;

            string label = thingDef.label.Trim();
            string description = thingDef.description.TrimStart();
            if (description.StartsWith(label, StringComparison.OrdinalIgnoreCase)) return;

            string[] markers = { "是一", "是", "為", "为" };
            int markerIndex = -1;
            string marker = "";
            foreach (string candidate in markers)
            {
                int index = description.IndexOf(candidate, StringComparison.Ordinal);
                if (index > 0 && index <= 18 && (markerIndex < 0 || index < markerIndex))
                {
                    markerIndex = index;
                    marker = candidate;
                }
            }

            if (markerIndex <= 0 || markerIndex > 18) return;

            string lead = description.Substring(0, markerIndex).Trim();
            if (lead.Length < 2 || lead.Length > 18) return;
            if (!lead.Any(IsCjkChar) || lead.Contains(" ") || lead.Contains("\n") || lead.Contains("\r")) return;

            thingDef.description = label + description.Substring(markerIndex);
        }

        private static bool IsCjkChar(char c)
        {
            return (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u4E00' && c <= '\u9FFF') ||
                   (c >= '\uF900' && c <= '\uFAFF');
        }

        private static void ClearGlobalTranslationDatabase()
        {
            GlobalPrimaryDefDict.Clear();
            GlobalSecondaryDefDict.Clear();
            GlobalPrimaryKeyedDict.Clear();
            GlobalSecondaryKeyedDict.Clear();
            GlobalPrimaryDefSourceDict.Clear();
            GlobalSecondaryDefSourceDict.Clear();
            GlobalPrimaryKeyedSourceDict.Clear();
            GlobalSecondaryKeyedSourceDict.Clear();
            AutoTranslatorSettings.AddLog("🧹 " + "ATC_Log_Clean".Translate());
        }


        // 這個方法負責建立 Global翻譯Database 所需資料。
        // EN: This method builds global translation database.
        private static void InvalidateGlobalTranslationDatabaseCache()
        {
            lock (GlobalTranslationDatabaseCacheLock)
            {
                GlobalTranslationDatabaseCacheGeneration++;
                GlobalTranslationDatabaseCacheKey = null;
                GlobalTranslationDatabaseCachedPrimaryDefDict = null;
                GlobalTranslationDatabaseCachedSecondaryDefDict = null;
                GlobalTranslationDatabaseCachedPrimaryKeyedDict = null;
                GlobalTranslationDatabaseCachedSecondaryKeyedDict = null;
                GlobalTranslationDatabaseCachedPrimaryDefSourceDict = null;
                GlobalTranslationDatabaseCachedSecondaryDefSourceDict = null;
                GlobalTranslationDatabaseCachedPrimaryKeyedSourceDict = null;
                GlobalTranslationDatabaseCachedSecondaryKeyedSourceDict = null;
            }
        }

        private static void BuildGlobalTranslationDatabase(List<ModMetaData> mods)
        {
            AutoTranslatorSettings.AddLog("📦 " + "ATC_Log_Init".Translate());

            var settings = AutoTranslatorMod.Settings;
            settings.SubTaskName = "ATC_SubTask_AnalyzingDict".Translate();
            settings.SubProgress = 0f;

            GlobalPrimaryDefDict.Clear(); GlobalSecondaryDefDict.Clear();
            GlobalPrimaryKeyedDict.Clear(); GlobalSecondaryKeyedDict.Clear();
            GlobalPrimaryDefSourceDict.Clear(); GlobalSecondaryDefSourceDict.Clear();
            GlobalPrimaryKeyedSourceDict.Clear(); GlobalSecondaryKeyedSourceDict.Clear();

            string cacheKey = BuildGlobalTranslationDatabaseCacheKey(mods, settings.TargetLang);
            int cacheGeneration;
            lock (GlobalTranslationDatabaseCacheLock)
            {
                cacheGeneration = GlobalTranslationDatabaseCacheGeneration;
                if (!string.IsNullOrEmpty(cacheKey) &&
                    string.Equals(GlobalTranslationDatabaseCacheKey, cacheKey, StringComparison.Ordinal) &&
                    GlobalTranslationDatabaseCachedPrimaryDefDict != null &&
                    GlobalTranslationDatabaseCachedSecondaryDefDict != null &&
                    GlobalTranslationDatabaseCachedPrimaryKeyedDict != null &&
                    GlobalTranslationDatabaseCachedSecondaryKeyedDict != null)
                {
                    GlobalPrimaryDefDict = new Dictionary<string, string>(GlobalTranslationDatabaseCachedPrimaryDefDict, StringComparer.OrdinalIgnoreCase);
                    GlobalSecondaryDefDict = new Dictionary<string, string>(GlobalTranslationDatabaseCachedSecondaryDefDict, StringComparer.OrdinalIgnoreCase);
                    GlobalPrimaryKeyedDict = new Dictionary<string, string>(GlobalTranslationDatabaseCachedPrimaryKeyedDict, StringComparer.OrdinalIgnoreCase);
                    GlobalSecondaryKeyedDict = new Dictionary<string, string>(GlobalTranslationDatabaseCachedSecondaryKeyedDict, StringComparer.OrdinalIgnoreCase);
                    GlobalPrimaryDefSourceDict = CloneProvenanceDict(GlobalTranslationDatabaseCachedPrimaryDefSourceDict);
                    GlobalSecondaryDefSourceDict = CloneProvenanceDict(GlobalTranslationDatabaseCachedSecondaryDefSourceDict);
                    GlobalPrimaryKeyedSourceDict = CloneProvenanceDict(GlobalTranslationDatabaseCachedPrimaryKeyedSourceDict);
                    GlobalSecondaryKeyedSourceDict = CloneProvenanceDict(GlobalTranslationDatabaseCachedSecondaryKeyedSourceDict);
                    settings.SubProgress = 1f;
                    settings.SubTaskName = "ATC_SubTask_DictDone".Translate();
                    AutoTranslatorSettings.AddLog("??" + AutoTranslatorAPI.TranslateText("ATC_Log_InitDone", GlobalPrimaryDefDict.Count));
                    return;
                }
            }

            string targetFolder = GetFolderNameByLanguage(settings.TargetLang);
            string otherFolder = GetSecondaryFolderNameByLanguage(settings.TargetLang);

            Action<string, Dictionary<string, string>, Dictionary<string, TranslationProvenanceEntry>, TargetLanguage?, TranslationProvenanceEntry> loadKeyed = (languageDir, dict, sourceDict, lang, sourceInfo) => {
                if (string.IsNullOrEmpty(languageDir) || dict == null || !Directory.Exists(languageDir)) return;
                string keyedDir = Path.Combine(languageDir, "Keyed");
                if (!Directory.Exists(keyedDir)) return;
                foreach (var file in GetXmlFilesCached(keyedDir, SearchOption.AllDirectories))
                {
                    var d = LoadXmlFileToDict(file, lang);
                    foreach (var kv in d)
                    {
                        dict[kv.Key] = kv.Value;
                        if (sourceDict != null) sourceDict[kv.Key] = CloneProvenance(sourceInfo, kv.Value);
                    }
                }
            };

            Action<string, Dictionary<string, string>, Dictionary<string, TranslationProvenanceEntry>, TargetLanguage?, TranslationProvenanceEntry> loadDef = (path, dict, sourceDict, lang, sourceInfo) => {
                if (!Directory.Exists(path)) return;
                foreach (var typeDir in Directory.GetDirectories(path))
                {
                    string defType = Path.GetFileName(typeDir);
                    foreach (var file in GetXmlFilesCached(typeDir, SearchOption.AllDirectories))
                    {
                        var d = LoadXmlFileToDict(file, lang);
                        foreach (var kv in d)
                        {
                            string globalKey = $"{defType}/{kv.Key}";
                            dict[globalKey] = kv.Value;
                            if (sourceDict != null) sourceDict[globalKey] = CloneProvenance(sourceInfo, kv.Value);
                        }
                    }
                }
                foreach (var file in GetXmlFilesCached(path, SearchOption.TopDirectoryOnly))
                {
                    var d = LoadXmlFileToDict(file, lang);
                    foreach (var kv in d)
                    {
                        string globalKey = $"General/{kv.Key}";
                        dict[globalKey] = kv.Value;
                        if (sourceDict != null) sourceDict[globalKey] = CloneProvenance(sourceInfo, kv.Value);
                    }
                }
            };

            string localPackLangRoot = Path.Combine(GetLocalPackPath(), "Languages");
            TranslationProvenanceEntry localPackSource = CreateProvenance(ProvenanceKindLocalPackExisting, "aitranslation.pack", "", localPackLangRoot, targetFolder, "");
            foreach (string targetLangDir in ResolveLanguageFolders(localPackLangRoot, targetFolder))
            {
                loadKeyed(targetLangDir, GlobalPrimaryKeyedDict, GlobalPrimaryKeyedSourceDict, settings.TargetLang, localPackSource);
                loadDef(Path.Combine(targetLangDir, "DefInjected"), GlobalPrimaryDefDict, GlobalPrimaryDefSourceDict, settings.TargetLang, localPackSource);
            }

            if (!string.IsNullOrEmpty(otherFolder))
            {
                TargetLanguage secLang = settings.TargetLang == TargetLanguage.Traditional ? TargetLanguage.Simplified : TargetLanguage.Traditional;
                foreach (string secondaryLangDir in ResolveLanguageFolders(localPackLangRoot, otherFolder))
                {
                    loadKeyed(secondaryLangDir, GlobalSecondaryKeyedDict, GlobalSecondaryKeyedSourceDict, secLang, localPackSource);
                    loadDef(Path.Combine(secondaryLangDir, "DefInjected"), GlobalSecondaryDefDict, GlobalSecondaryDefSourceDict, secLang, localPackSource);
                }
            }

            int modCount = mods != null ? mods.Count : 0;
            for (int i = 0; i < modCount; i++)
            {
                if (AutoTranslatorSettings.IsCancellationRequested) return;

                var mod = mods[i];

                settings.SubProgress = modCount > 0 ? (float)i / modCount : 1f;
                settings.SubTaskName = AutoTranslatorAPI.TranslateText("ATC_SubTask_BuildingDict", mod.Name);

                bool isTranslationPatch = IsTranslationPatchMod(mod);
                TranslationProvenanceEntry modSource = CreateProvenance(
                    isTranslationPatch ? ProvenanceKindExternalPatch : ProvenanceKindModNativeTarget,
                    mod.PackageId,
                    mod.Name,
                    mod.RootDir != null ? mod.RootDir.FullName : "",
                    targetFolder,
                    "");

                var langRoots = isTranslationPatch
                    ? GetAllTranslationPatchLangPaths(mod)
                    : GetAllEffectiveLangPaths(mod);

                foreach (var langRoot in langRoots)
                {
                    foreach (string targetLangDir in ResolveLanguageFolders(langRoot, targetFolder))
                    {
                        loadKeyed(targetLangDir, GlobalPrimaryKeyedDict, GlobalPrimaryKeyedSourceDict, settings.TargetLang, modSource);
                    }

                    if (!string.IsNullOrEmpty(otherFolder))
                    {
                        TargetLanguage secLang = settings.TargetLang == TargetLanguage.Traditional ? TargetLanguage.Simplified : TargetLanguage.Traditional;
                        foreach (string secondaryLangDir in ResolveLanguageFolders(langRoot, otherFolder))
                        {
                            loadKeyed(secondaryLangDir, GlobalSecondaryKeyedDict, GlobalSecondaryKeyedSourceDict, secLang, modSource);
                        }
                    }


                    foreach (string targetLangDir in ResolveLanguageFolders(langRoot, targetFolder))
                    {
                        loadDef(Path.Combine(targetLangDir, "DefInjected"), GlobalPrimaryDefDict, GlobalPrimaryDefSourceDict, settings.TargetLang, modSource);
                    }

                    if (!string.IsNullOrEmpty(otherFolder))
                    {
                        TargetLanguage secLang = settings.TargetLang == TargetLanguage.Traditional ? TargetLanguage.Simplified : TargetLanguage.Traditional;
                        foreach (string secondaryLangDir in ResolveLanguageFolders(langRoot, otherFolder))
                        {
                            loadDef(Path.Combine(secondaryLangDir, "DefInjected"), GlobalSecondaryDefDict, GlobalSecondaryDefSourceDict, secLang, modSource);
                        }
                    }
                }
            }

            settings.SubProgress = 1f;
            settings.SubTaskName = "ATC_SubTask_DictDone".Translate();
            AutoTranslatorSettings.AddLog("✨ " + AutoTranslatorAPI.TranslateText("ATC_Log_InitDone", GlobalPrimaryDefDict.Count));
            lock (GlobalTranslationDatabaseCacheLock)
            {
                if (!string.IsNullOrEmpty(cacheKey) && cacheGeneration == GlobalTranslationDatabaseCacheGeneration)
                {
                    GlobalTranslationDatabaseCacheKey = cacheKey;
                    GlobalTranslationDatabaseCachedPrimaryDefDict = new Dictionary<string, string>(GlobalPrimaryDefDict, StringComparer.OrdinalIgnoreCase);
                    GlobalTranslationDatabaseCachedSecondaryDefDict = new Dictionary<string, string>(GlobalSecondaryDefDict, StringComparer.OrdinalIgnoreCase);
                    GlobalTranslationDatabaseCachedPrimaryKeyedDict = new Dictionary<string, string>(GlobalPrimaryKeyedDict, StringComparer.OrdinalIgnoreCase);
                    GlobalTranslationDatabaseCachedSecondaryKeyedDict = new Dictionary<string, string>(GlobalSecondaryKeyedDict, StringComparer.OrdinalIgnoreCase);
                    GlobalTranslationDatabaseCachedPrimaryDefSourceDict = CloneProvenanceDict(GlobalPrimaryDefSourceDict);
                    GlobalTranslationDatabaseCachedSecondaryDefSourceDict = CloneProvenanceDict(GlobalSecondaryDefSourceDict);
                    GlobalTranslationDatabaseCachedPrimaryKeyedSourceDict = CloneProvenanceDict(GlobalPrimaryKeyedSourceDict);
                    GlobalTranslationDatabaseCachedSecondaryKeyedSourceDict = CloneProvenanceDict(GlobalSecondaryKeyedSourceDict);
                }
            }
        }

        private static Dictionary<string, TranslationProvenanceEntry> CloneProvenanceDict(Dictionary<string, TranslationProvenanceEntry> source)
        {
            Dictionary<string, TranslationProvenanceEntry> clone =
                new Dictionary<string, TranslationProvenanceEntry>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return clone;

            foreach (KeyValuePair<string, TranslationProvenanceEntry> pair in source)
            {
                clone[pair.Key] = CloneProvenance(pair.Value);
            }

            return clone;
        }

        private static string BuildGlobalTranslationDatabaseCacheKey(List<ModMetaData> mods, TargetLanguage targetLang)
        {
            try
            {
                string targetFolder = GetFolderNameByLanguage(targetLang);
                string otherFolder = GetSecondaryFolderNameByLanguage(targetLang);
                string packLanguagesRoot = Path.Combine(GetLocalPackPath(), "Languages");
                string packFingerprint = BuildGlobalLanguageRootsFingerprint(
                    new List<string> { packLanguagesRoot },
                    targetFolder,
                    otherFolder);

                IEnumerable<string> modKeys = (mods ?? new List<ModMetaData>())
                    .Where(m => m != null && !string.IsNullOrEmpty(m.PackageId))
                    .Select(m =>
                    {
                        string root = m.RootDir?.FullName ?? "";
                        bool isTranslationPatch = IsTranslationPatchMod(m);
                        List<string> langRoots = isTranslationPatch
                            ? GetAllTranslationPatchLangPaths(m)
                            : GetAllEffectiveLangPaths(m);

                        string langFingerprint = BuildGlobalLanguageRootsFingerprint(
                            langRoots,
                            targetFolder,
                            otherFolder);
                        string loadFolders = BuildFileSignature(Path.Combine(root, "LoadFolders.xml"));
                        return (m.PackageId ?? "").ToLowerInvariant() + "|" +
                               (isTranslationPatch ? "patch" : "mod") + "|" +
                               loadFolders + "|" +
                               langFingerprint;
                    })
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase);

                return targetLang + "|" + packFingerprint + "|" + string.Join(";", modKeys.ToArray());
            }
            catch
            {
                return null;
            }
        }

        private static string BuildGlobalLanguageRootsFingerprint(List<string> langRoots, string targetFolder, string otherFolder)
        {
            if (langRoots == null || langRoots.Count == 0) return "none";

            List<string> parts = new List<string>();
            foreach (string langRoot in langRoots.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                List<string> languageDirs = new List<string>();
                try
                {
                    languageDirs.AddRange(ResolveLanguageFolders(langRoot, targetFolder));
                    if (!string.IsNullOrEmpty(otherFolder))
                    {
                        languageDirs.AddRange(ResolveLanguageFolders(langRoot, otherFolder));
                    }
                }
                catch { }

                languageDirs = languageDirs
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                string rootPath = NormalizeCachePath(langRoot);
                if (languageDirs.Count == 0)
                {
                    parts.Add(rootPath + "|no-target-language");
                    continue;
                }

                foreach (string languageDir in languageDirs)
                {
                    string normalizedDir = NormalizeCachePath(languageDir);
                    parts.Add(rootPath + "|" + normalizedDir + "|" + BuildXmlTreeFingerprint(languageDir));
                }
            }

            return string.Join(";", parts.ToArray());
        }

    }
}
