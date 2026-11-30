using HarmonyLib;
using Newtonsoft.Json;
using RimWorld;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using AutoTranslator_Core.Workflow;
using static AutoTranslator_Core.DeleteTranslationWindow;
// 這個檔案保存模組設定、執行狀態與日誌資料。
// EN: This file stores mod settings, runtime state, and log data.

namespace AutoTranslator_Core
{
    public enum AtcLogLevel
    {
        Error = 0,
        Info = 1,
        Debug = 2
    }

    // 這個類別負責 自動翻譯器設定 的主要流程與狀態。
    // EN: This class manages the main workflow and state for AutoTranslatorSettings.
    public class AutoTranslatorSettings : ModSettings
    {
        internal const int DefaultAnalysisBaseConcurrency = 6;
        internal const int MaxAnalysisBaseConcurrency = 8;
        internal const int MaxAiRequestConcurrency = 30;

        public static int GetDefaultDllAnalysisMaxConcurrency()
        {
            return DefaultAnalysisBaseConcurrency;
        }

        public int GetResolvedDllAnalysisMaxConcurrency()
        {
            return Math.Max(1, Math.Min(MaxAnalysisBaseConcurrency, DllAnalysisMaxConcurrency));
        }

        // 這個欄位保存 目標語言 的執行狀態或快取資料。
        // EN: This field stores target language runtime state or cached data.
        public TargetLanguage TargetLang = TargetLanguage.Traditional;
        // 這個欄位保存 HasManual目標語言 的執行狀態或快取資料。
        // EN: This field stores has manual target language runtime state or cached data.
        public bool HasManualTargetLanguage = false;

        // Read diagnostics only; these are not another copy of the preference.
        internal bool TargetLanguageNodeWasLoaded { get; private set; }
        internal bool ManualLanguageNodeWasLoaded { get; private set; }
        // 這個欄位保存 Only掃描Active模組 的執行狀態或快取資料。
        // EN: This field stores only scan active mods runtime state or cached data.
        public bool OnlyScanActiveMods = true;
        // 這個欄位保存 MaxThreads 的執行狀態或快取資料。
        // EN: This field stores max threads runtime state or cached data.
        public int MaxThreads = 3;
        // Base worker count before the batch size adds more DLL analysis workers.
        // Retain the existing setting name for saved preferences.
        public int DllAnalysisMaxConcurrency = DefaultAnalysisBaseConcurrency;
        public bool EnableTranslationPolicyAgent = false;
        public AtcLogLevel LogLevel = AtcLogLevel.Info;
        // Legacy serialization bridge. New code must use LogLevel.
        public bool EnableDevelopmentDebugLogging = false;
        public bool EnableTerminologyConsistency = false;
        public List<string> TerminologyEnabledPackageIds = new List<string>();
        public Dictionary<string, string> TerminologyGroupByPackageId =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string PolicyCloudContributorId = Guid.NewGuid().ToString("N");
        public List<string> PolicyCloudDisabledPackageIds = new List<string>();
        public int PolicyAgentMaxCallsPerRun = 20;
        public long PolicyAgentMaxEstimatedTokensPerRun = 200000L;
        public int PolicyAgentMaxCallsPerMod = 20;
        public int PolicyAgentMaxRetriesPerRequest = 0;
        public bool EnableTranslationUsageBudget = true;
        public long TranslationBudgetSourceCharactersPerRun = 5000000L;
        public long TranslationBudgetEstimatedTokensPerRun = (5000000L * 5L + 8L) / 9L;
        public List<ApiKeyConfig> ApiConfigs = new List<ApiKeyConfig>();
        // Settings chapters are collapsed by default and remember the user's choices.
        public bool SettingsGeneralExpanded = false;
        public bool SettingsAiExpanded = false;
        public bool SettingsPerformanceExpanded = false;
        public bool SettingsCompatibilityExpanded = false;
        public bool SettingsMaintenanceExpanded = false;

        // 這個欄位保存 CurrentProgress 的執行狀態或快取資料。
        // EN: This field stores current progress runtime state or cached data.
        public float CurrentProgress = 0f;
        // 這個欄位保存 CurrentTask名稱 的執行狀態或快取資料。
        // EN: This field stores current task name runtime state or cached data.
        public string CurrentTaskName = "";
        // 這個欄位保存 SubProgress 的執行狀態或快取資料。
        // EN: This field stores sub progress runtime state or cached data.
        public float SubProgress = 0f;
        // 這個欄位保存 SubTask名稱 的執行狀態或快取資料。
        // EN: This field stores sub task name runtime state or cached data.
        public string SubTaskName = "";
        // 這個欄位保存 Should自動Scroll 的執行狀態或快取資料。
        // EN: This field stores should auto scroll runtime state or cached data.
        public static bool ShouldAutoScroll = true;
        // 這個欄位保存 IsSkipCurrentRequested 的執行狀態或快取資料。
        // EN: This field stores is skip current requested runtime state or cached data.
        public static bool IsSkipCurrentRequested = false;

        // 這個欄位保存 last設定ViewHeight 的執行狀態或快取資料。
        // EN: This field stores last settings view height runtime state or cached data.
        public static float lastSettingsViewHeight = 1000f;
        // 這個欄位保存 ShowFinishPopup 的執行狀態或快取資料。
        // EN: This field stores show finish popup runtime state or cached data.
        // 這個欄位保存 mainScrollPos 的執行狀態或快取資料。
        // EN: This field stores main scroll pos runtime state or cached data.
        public static Vector2 mainScrollPos = Vector2.zero;

        // 這個欄位保存 logScrollPos 的執行狀態或快取資料。
        // EN: This field stores log scroll pos runtime state or cached data.
        public static Vector2 logScrollPos = Vector2.zero;
        public static List<string> RuntimeLogs = new List<string>();
        public static Vector2 warningScrollPos = Vector2.zero;
        public static List<string> WarningLogs = new List<string>();
        public static string AgentBatchProgressText = string.Empty;
        public static float AgentBatchProgress = 0f;

        private sealed class RuntimeStatusLogState
        {
            public string DisplayLine = string.Empty;
            public DateTime LastRefreshUtc = DateTime.MinValue;
            public string PendingMessage = string.Empty;
        }

        private static readonly Dictionary<string, RuntimeStatusLogState> RuntimeStatusLogs =
            new Dictionary<string, RuntimeStatusLogState>(StringComparer.Ordinal);

        // 這個欄位保存 errorScrollPos 的執行狀態或快取資料。
        // EN: This field stores error scroll pos runtime state or cached data.
        public static Vector2 errorScrollPos = Vector2.zero;
        public static List<string> ErrorLogs = new List<string>();
        private static volatile int _warningLogRevision;
        private static volatile int _errorLogRevision;
        private static volatile int _savedResultLogRevision;

        internal static (int Warnings, int Errors, int SavedResults) WorkbenchLogRevisions =>
            (_warningLogRevision, _errorLogRevision, _savedResultLogRevision);

        public static readonly object logLock = new object();
        private static readonly TranslationErrorAggregationTracker ErrorAggregationTracker =
            new TranslationErrorAggregationTracker();
        private static readonly Dictionary<string, string> AggregatedErrorDisplayLines =
            new Dictionary<string, string>(StringComparer.Ordinal);

        // 這個欄位保存 IsCancellationRequested 的執行狀態或快取資料。
        // EN: This field stores is cancellation requested runtime state or cached data.
        public static volatile bool IsCancellationRequested = false;
        private static int _pipelineCancellationGeneration;
        private static readonly object PipelineStateLock = new object();
        // 這個欄位保存 IsRunning 的執行狀態或快取資料。
        // EN: This field stores is running runtime state or cached data.
        private static bool _isRunning;
        public static bool IsRunning
        {
            get
            {
                bool legacyRunning;
                lock (PipelineStateLock) legacyRunning = _isRunning;
                return legacyRunning || WorkflowTaskCoordinator.Instance.IsBusy;
            }
            set
            {
                lock (PipelineStateLock) _isRunning = value;
            }
        }

        internal static bool LegacyPipelineIsRunning
        {
            get { lock (PipelineStateLock) return _isRunning; }
        }

        public static bool IsStopping
        {
            get
            {
                return IsCancellationRequested &&
                    (IsRunning || AutoTranslatorAPI.HasOutstandingTranslationWork || UIInterceptionModeController.HasOutstandingWork);
            }
        }

        // 這個方法負責送出 PipelineCancellation 請求。
        // EN: This method requests pipeline cancellation.
        public static void RequestPipelineCancellation()
        {
            bool needsStandaloneCompletionMonitor;
            int cancellationGeneration;
            bool workflowBusy = WorkflowTaskCoordinator.Instance.IsBusy;
            lock (PipelineStateLock)
            {
                needsStandaloneCompletionMonitor = !_isRunning && !workflowBusy;
                cancellationGeneration = ++_pipelineCancellationGeneration;
                IsCancellationRequested = true;
                IsSkipCurrentRequested = false;
                AutoTranslatorScanner.InvalidateEarlyStartupTranslations();
            }
            WorkflowTaskCoordinator.Instance.RequestCancellation();
            UIInterceptionModeController.CancelPendingWork();
            AutoTranslatorAPI.AbortActiveTranslationRequests("Pipeline cancellation requested");
            if (needsStandaloneCompletionMonitor)
                _ = MonitorStandaloneCancellationCompletionAsync(cancellationGeneration);
        }

        // 這個方法負責重置 PipelineCancellation 狀態。
        // EN: This method resets pipeline cancellation.
        public static void ResetPipelineCancellation()
        {
            lock (PipelineStateLock)
            {
                _pipelineCancellationGeneration++;
                IsCancellationRequested = false;
                IsSkipCurrentRequested = false;
            }
        }

        private static async Task MonitorStandaloneCancellationCompletionAsync(
            int cancellationGeneration)
        {
            await UIInterceptionModeController.WaitForWorkDrainAsync();
            await AutoTranslatorAPI.WaitForTranslationRequestDrainAsync();
            lock (PipelineStateLock)
            {
                if (_pipelineCancellationGeneration != cancellationGeneration ||
                    !IsCancellationRequested ||
                    IsRunning)
                    return;

                AddLog("🛑 " + AutoTranslatorAPI.TranslateText("ATC_StopCompleted"));
            }
        }

        public static async Task CompleteTranslationPipelineAsync()
        {
            bool stoppedByUser;
            while (true)
            {
                if (IsCancellationRequested) await UIInterceptionModeController.WaitForWorkDrainAsync();
                await AutoTranslatorAPI.WaitForTranslationRequestDrainAsync();

                bool mustDrainAgain;
                lock (PipelineStateLock)
                {
                    stoppedByUser = IsCancellationRequested;
                    mustDrainAgain = AutoTranslatorAPI.HasOutstandingTranslationWork ||
                        (IsCancellationRequested && UIInterceptionModeController.HasOutstandingWork);
                    if (!mustDrainAgain)
                    {
                        IsRunning = false;
                        if (stoppedByUser)
                            AddLog("⏹ " + AutoTranslatorAPI.TranslateText("ATC_StopCompleted"));
                    }
                }

                if (!mustDrainAgain) break;
            }
        }

        // 這個欄位保存 EnableUIInterceptor 的執行狀態或快取資料。
        // EN: This field stores enable UI interceptor runtime state or cached data.
        public bool EnableUIInterceptor = false;
        // Retain the selected mode; temporary DLL UI capture ends on a mode switch.
        public bool UseLegacyUIInterception = true;
        public bool EnableLegacyUIInterceptor = false;
        // UI interception is a temporary discovery probe. 0 means no automatic shutdown.
        public int UIInterceptorAutoDisableMinutes = 5;
        // 這個欄位保存 EnableUINew翻譯 的執行狀態或快取資料。
        // EN: This field stores enable UI new translation runtime state or cached data.
        public bool EnableUINewTranslation = false;
        // Apply saved DLL translations by default when DLL analysis mode is selected.
        public bool EnableHardcodedUiPrototype = true;
        // 這個欄位保存 EnableUIErrorLogInterception 的執行狀態或快取資料。
        // EN: This field stores enable UI error log interception runtime state or cached data.
        public bool EnableUIErrorLogInterception = false;
        // 這個欄位保存 ShowOriginalUI 的執行狀態或快取資料。
        // EN: This field stores show original UI runtime state or cached data.
        public bool ShowOriginalUI = false;
        // 這個欄位保存 翻譯工作台模組Names 的執行狀態或快取資料。
        // EN: This field stores translate workbench mod names runtime state or cached data.
        public bool TranslateWorkbenchModNames = false;
        public bool ShowWorldMainButton = true;
        public bool EnableOneClickAiReview = false;

        // 這個欄位保存 TotalCharCount 的執行狀態或快取資料。
        // EN: This field stores total char count runtime state or cached data.
        public long TotalCharCount = 0;
        // 這個欄位保存 SessionCharCount 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public long SessionCharCount = 0;


        // 這個欄位保存 Active分頁 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        internal const int CloudTabIndex = 0;
        internal const int WorkbenchTabIndex = 1;
        internal const int EditorTabIndex = 2;
        internal const int SettingsTabIndex = 3;
        [NonSerialized] public static int ActiveTab = CloudTabIndex;

        [NonSerialized] public static List<CloudModRecord> CloudRegistry = new List<CloudModRecord>();
        // 這個欄位保存 IsFetching雲端 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static bool IsFetchingCloud = false;
        // 這個欄位保存 HasFetched雲端ThisSession 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static bool HasFetchedCloudThisSession = false;
        // 這個欄位保存 雲端上傳目標 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static string CloudUploadTarget = "";
        // 這個欄位保存 雲端搜尋Text 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static string CloudSearchText = "";
        [NonSerialized] public static bool CloudShowMineOnly = false;
        [NonSerialized] public static int CloudListTranslationTypeMask = 7;
        [NonSerialized] public static bool CloudDownloadOptionsExpanded = false;
        [NonSerialized] public static bool CloudContributionExpanded = false;
        [NonSerialized] public static bool CloudAdminExpanded = false;

        // 這個欄位保存 雲端連線Failed 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static bool CloudConnectionFailed = false;
        // 這個欄位保存 雲端取得Generation 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static int CloudFetchGeneration = 0;
        // 這個欄位保存 雲端取得StartedUtcTicks 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        [NonSerialized] public static long CloudFetchStartedUtcTicks = 0;
        // 這個欄位保存 cloudScrollPos 的執行狀態或快取資料。
        // EN: This field stores cloud scroll pos runtime state or cached data.
        public static Vector2 cloudScrollPos = Vector2.zero;

        // 這個欄位保存 雲端Nickname 的執行狀態或快取資料。
        // EN: This field stores cloud nickname runtime state or cached data.
        public string CloudNickname = "野生大佬";
        // 這個欄位保存 雲端AdminToken 的執行狀態或快取資料。
        // EN: This field stores cloud admin token runtime state or cached data.
        public string CloudAdminToken = "";
        // 這個欄位保存 雲端上傳Type 的執行狀態或快取資料。
        // EN: This field stores cloud upload type runtime state or cached data.
        public string CloudUploadType = "AI_Auto";
        // 這個欄位保存 雲端Batch上傳Log 的執行狀態或快取資料。
        // EN: This field stores cloud batch upload log runtime state or cached data.
        public string CloudBatchUploadLog = "";
        [NonSerialized] public static Dictionary<string, CloudModRecord> SelectedCloudVersion = new Dictionary<string, CloudModRecord>(StringComparer.OrdinalIgnoreCase);

        // 這個欄位保存 自動翻譯OnUpdate 的執行狀態或快取資料。
        // EN: This field stores auto translate on update runtime state or cached data.
        public bool AutoTranslateOnUpdate = false;
        // 這個欄位保存 TimeoutSeconds 的執行狀態或快取資料。
        // EN: This field stores timeout seconds runtime state or cached data.
        public int TimeoutSeconds = 180;
        public string ExtraTranslationInstructions = string.Empty;

        // 這個欄位保存 自動ClearOldOnUpdate 的執行狀態或快取資料。
        // EN: This field stores auto clear old on update runtime state or cached data.
        public bool AutoClearOldOnUpdate = false;
        public Dictionary<string, long> ModLastVerifiedTimes = new Dictionary<string, long>();
        public Dictionary<string, string> ModLastVerifiedFingerprints = new Dictionary<string, string>();
        public List<string> TranslationBlacklist = new List<string>();
        public List<string> CloudDownloadBlacklist = new List<string>();
        public List<string> ForceTranslationPackages = new List<string>();
        public List<string> CloudTranslationPriority = new List<string>();
        public List<string> UITranslationModBlacklist = new List<string>();
        public int CloudBatchDownloadConcurrency = 3;
        private static readonly object PackageBlacklistLock = new object();

        // 這個欄位保存 Filtered模組Count 的執行狀態或快取資料。
        // EN: This field stores filtered mods count runtime state or cached data.
        public static int FilteredModsCount = 0;

        // 這個欄位保存 HasAccepted導出Eula 的執行狀態或快取資料。
        // EN: This field stores has accepted export eula runtime state or cached data.
        public bool HasAcceptedExportEula = false;
        // 這個欄位保存 EulaAcceptedTimestamp 的執行狀態或快取資料。
        // EN: This field stores eula accepted timestamp runtime state or cached data.
        public string EulaAcceptedTimestamp = "";
        // 這個欄位保存 EulaAccepted版本 的執行狀態或快取資料。
        // EN: This field stores eula accepted version runtime state or cached data.
        public string EulaAcceptedVersion = "";
        // 這個欄位保存 EulaAcceptCount 的執行狀態或快取資料。
        // EN: This field stores eula accept count runtime state or cached data.
        public int EulaAcceptCount = 0;


        public List<string> ExportHistory = new List<string>();
        // 這個欄位保存 Today導出Date 的執行狀態或快取資料。
        // EN: This field stores today export date runtime state or cached data.
        public string TodayExportDate = "";
        // 這個欄位保存 Today導出Count 的執行狀態或快取資料。
        // EN: This field stores today export count runtime state or cached data.
        public int TodayExportCount = 0;


        // 這個方法負責判斷 IsEulaStillValid 條件是否成立。
        // EN: This method checks is eula still valid.
        public bool IsEulaStillValid()
        {
            if (!HasAcceptedExportEula) return false;
            if (string.IsNullOrEmpty(EulaAcceptedTimestamp)) return false;
            if (EulaAcceptedVersion != ExportEulaVersion.CurrentVersion) return false;

            if (DateTime.TryParse(EulaAcceptedTimestamp, out DateTime accepted))
            {
                return (DateTime.Now - accepted).TotalDays < 30;
            }
            return false;
        }


        // 這個方法負責取得 EulaRemainingDays 資料。
        // EN: This method gets eula remaining days.
        public int GetEulaRemainingDays()
        {
            if (!DateTime.TryParse(EulaAcceptedTimestamp, out DateTime accepted)) return 0;
            return 30 - (int)(DateTime.Now - accepted).TotalDays;
        }

        public bool IsTranslationBlacklisted(string packageId)
        {
            return ContainsPackageId(TranslationBlacklist, packageId);
        }

        public bool IsCloudDownloadBlacklisted(string packageId)
        {
            return ContainsPackageId(CloudDownloadBlacklist, packageId);
        }

        public bool IsPolicyCloudAccelerationDisabled(string packageId)
        {
            return ContainsPackageId(PolicyCloudDisabledPackageIds, packageId);
        }





        public void SetTranslationBlacklisted(string packageId, bool blocked)
        {
            SetPackageIdBlocked(TranslationBlacklist, packageId, blocked);
            AutoTranslatorMod.InvalidateValidModsCache();
        }

        public void SetCloudDownloadBlacklisted(string packageId, bool blocked)
        {
            SetPackageIdBlocked(CloudDownloadBlacklist, packageId, blocked);
        }

        public void SetPolicyCloudAccelerationDisabled(string packageId, bool disabled)
        {
            SetPackageIdBlocked(PolicyCloudDisabledPackageIds, packageId, disabled);
        }

        public void ClearPackageBlacklists()
        {
            lock (PackageBlacklistLock)
            {
                TranslationBlacklist.Clear();
                CloudDownloadBlacklist.Clear();
            }
            AutoTranslatorMod.InvalidateValidModsCache();
        }

        public void ClearCloudDownloadBlacklist()
        {
            lock (PackageBlacklistLock)
            {
                CloudDownloadBlacklist.Clear();
            }
        }

        public bool IsForceTranslationEnabled(string packageId)
        {
            return ContainsPackageId(ForceTranslationPackages, packageId);
        }

        public void SetForceTranslationEnabled(string packageId, bool enabled)
        {
            SetPackageIdBlocked(ForceTranslationPackages, packageId, enabled);
            AutoTranslatorMod.InvalidateValidModsCache();
            ModUpdateDetector.ClearStatusCache();
        }

        public bool IsUiTranslationModBlacklisted(string packageId)
        {
            return ContainsPackageId(UITranslationModBlacklist, packageId);
        }

        public void SetUiTranslationModBlacklisted(string packageId, bool blocked)
        {
            SetPackageIdBlocked(UITranslationModBlacklist, packageId, blocked);
            UIInterceptor.ResetProbeCaches();
            UIInterceptionModeController.RefreshLegacyRenderCache();
        }

        private static bool ContainsPackageId(List<string> packageIds, string packageId)
        {
            if (packageIds == null || string.IsNullOrWhiteSpace(packageId)) return false;
            lock (PackageBlacklistLock)
            {
                return packageIds.Any(id => string.Equals(id, packageId, StringComparison.OrdinalIgnoreCase));
            }
        }

        private static void SetPackageIdBlocked(List<string> packageIds, string packageId, bool blocked)
        {
            if (packageIds == null || string.IsNullOrWhiteSpace(packageId)) return;
            string normalized = packageId.Trim().ToLowerInvariant();
            lock (PackageBlacklistLock)
            {
                packageIds.RemoveAll(id => string.Equals(id, normalized, StringComparison.OrdinalIgnoreCase));
                if (blocked) packageIds.Add(normalized);
            }
        }

        private static void NormalizePackageIdList(ref List<string> packageIds)
        {
            lock (PackageBlacklistLock)
            {
                packageIds = (packageIds ?? new List<string>())
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim().ToLowerInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static void NormalizeOrderedPackageIdList(ref List<string> packageIds)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            packageIds = (packageIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim().ToLowerInvariant())
                .Where(id => seen.Add(id))
                .ToList();
        }

        // 這個方法負責處理 AddLog 相關流程。
        // EN: This method handles add log.
        public static void AddLog(string msg)
        {
            AddLog(msg, resultSaved: false);
        }

        internal static void AddLog(string msg, bool resultSaved)
        {
            if (AutoTranslatorMod.Settings != null &&
                AutoTranslatorMod.Settings.LogLevel < AtcLogLevel.Info)
                return;
            string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
            Verse.Log.Message("[AutoTranslationCore] " + (msg ?? string.Empty));
            lock (logLock)
            {
                RuntimeLogs.Add(line);
                if (RuntimeLogs.Count > 500) RuntimeLogs.RemoveAt(0);
                WriteLogToFile(line);
                if (resultSaved) _savedResultLogRevision++;
            }
        }

        // 這個方法負責處理 AddErrorLog 相關流程。
        // EN: This method handles add error log.
        public static void AddErrorLog(string msg, bool showMessage = true)
        {
            lock (logLock)
            {
                if (ErrorLogs.Any(x => x.Contains(msg))) return;
                string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
                ErrorLogs.Add(line);
                if (ErrorLogs.Count > 100) ErrorLogs.RemoveAt(0);
                errorScrollPos.y = 99999f;
                WriteLogToFile("[ERROR] " + line);
                _errorLogRevision++;
            }

            Verse.Log.Error("[AutoTranslationCore] " + (msg ?? string.Empty));


            if (showMessage)
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    TryShowRejectMessage(msg);
                });
        }

        public static void AddWarningLog(string msg)
        {
            if (AutoTranslatorMod.Settings != null &&
                AutoTranslatorMod.Settings.LogLevel < AtcLogLevel.Info)
                return;
            string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
            Verse.Log.Message("[AutoTranslationCore] [WARNING] " + (msg ?? string.Empty));
            lock (logLock)
            {
                WarningLogs.Add(line);
                if (WarningLogs.Count > 200) WarningLogs.RemoveAt(0);
                warningScrollPos.y = 99999f;
                WriteLogToFile("[WARNING] " + line);
                _warningLogRevision++;
            }
        }

        /// <summary>
        /// Writes developer diagnostics to RimWorld's log and the persistent ATC log file.
        /// Never pass API keys, authorization headers, request payloads, or unredacted URLs here.
        /// </summary>
        public static void AddDebugLog(string message)
        {
            if (AutoTranslatorMod.Settings == null ||
                AutoTranslatorMod.Settings.LogLevel < AtcLogLevel.Debug)
                return;

            string line = "[DEBUG] " + (message ?? string.Empty);
            Verse.Log.Message("[AutoTranslationCore] " + line);
            lock (logLock)
            {
                WriteLogToFile(line);
            }
        }

        internal static string WriteFailedModelResponseDiagnostic(
            string workflowName,
            string modIdentity,
            string sourceFile,
            int batchIndex,
            string responseContent)
        {
            if (AutoTranslatorMod.Settings == null ||
                AutoTranslatorMod.Settings.LogLevel < AtcLogLevel.Debug ||
                string.IsNullOrEmpty(responseContent))
                return string.Empty;

            try
            {
                string directory = Path.Combine(
                    AutoTranslatorScanner.GetLocalPackPath(),
                    "Diagnostics",
                    "ModelResponses");
                Directory.CreateDirectory(directory);
                string fileName = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") +
                                  "_" + SanitizeDiagnosticFileName(workflowName) +
                                  "_batch" + Math.Max(0, batchIndex) +
                                  "_" + Guid.NewGuid().ToString("N") + ".txt";
                string path = Path.Combine(directory, fileName);
                File.WriteAllText(path, responseContent, new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex)
            {
                AddDebugLog(
                    "workflow.model_response diagnostic_write_failed exception_type=" +
                    ex.GetType().Name + " message=" + ex.Message);
                return string.Empty;
            }
        }

        private static string SanitizeDiagnosticFileName(string value)
        {
            string source = string.IsNullOrWhiteSpace(value) ? "workflow" : value.Trim();
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder builder = new StringBuilder(Math.Min(source.Length, 48));
            foreach (char character in source)
            {
                if (builder.Length >= 48) break;
                builder.Append(invalid.Contains(character) || char.IsWhiteSpace(character)
                    ? '_'
                    : character);
            }
            return builder.Length == 0 ? "workflow" : builder.ToString();
        }

        internal static void AddAggregatedErrorLog(
            string rootCauseKey,
            string userMessage,
            string developerDetail,
            int affectedItems)
        {
            if (string.IsNullOrWhiteSpace(userMessage)) return;
            TranslationErrorAggregateSnapshot aggregate = ErrorAggregationTracker.Record(
                rootCauseKey,
                affectedItems);
            string displayMessage = userMessage;
            if (aggregate.Occurrences > 1)
            {
                displayMessage += "\n" + "ATC_ErrorAggregate_Summary".Translate(
                    aggregate.Occurrences,
                    aggregate.AffectedItems);
            }

            lock (logLock)
            {
                if (AggregatedErrorDisplayLines.TryGetValue(
                        aggregate.Key,
                        out string previousLine))
                    ErrorLogs.Remove(previousLine);

                string line = $"[{DateTime.Now:HH:mm:ss}] {displayMessage}";
                ErrorLogs.Add(line);
                AggregatedErrorDisplayLines[aggregate.Key] = line;
                while (ErrorLogs.Count > 100)
                {
                    string removed = ErrorLogs[0];
                    ErrorLogs.RemoveAt(0);
                    foreach (string key in AggregatedErrorDisplayLines
                                 .Where(pair => string.Equals(pair.Value, removed, StringComparison.Ordinal))
                                 .Select(pair => pair.Key)
                                 .ToList())
                        AggregatedErrorDisplayLines.Remove(key);
                }
                errorScrollPos.y = 99999f;
                WriteLogToFile(
                    "[ERROR DETAIL][" + aggregate.Key + "][" +
                    aggregate.Occurrences + "] " +
                    (string.IsNullOrWhiteSpace(developerDetail)
                        ? userMessage
                        : developerDetail));
                _errorLogRevision++;
            }

            if (aggregate.IsFirstOccurrence)
            {
                ATC_Dispatcher.RunOnMainThread(() => TryShowRejectMessage(userMessage));
            }
        }

        public static bool UpdateRuntimeStatusLog(
            string key,
            string message,
            int minimumRefreshSeconds,
            bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                AddLog(message);
                return true;
            }

            lock (logLock)
            {
                RuntimeStatusLogState state;
                if (!RuntimeStatusLogs.TryGetValue(key, out state))
                {
                    state = new RuntimeStatusLogState();
                    RuntimeStatusLogs[key] = state;
                }

                state.PendingMessage = message ?? string.Empty;
                DateTime nowUtc = DateTime.UtcNow;
                double elapsedSeconds = (nowUtc - state.LastRefreshUtc).TotalSeconds;
                if (!forceRefresh &&
                    state.LastRefreshUtc != DateTime.MinValue &&
                    elapsedSeconds < Math.Max(0, minimumRefreshSeconds))
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(state.DisplayLine))
                    RuntimeLogs.Remove(state.DisplayLine);

                string line = $"[{DateTime.Now:HH:mm:ss}] {state.PendingMessage}";
                RuntimeLogs.Add(line);
                if (RuntimeLogs.Count > 500) RuntimeLogs.RemoveAt(0);
                state.DisplayLine = line;
                state.LastRefreshUtc = nowUtc;
                WriteLogToFile(line);
                return true;
            }
        }

        // 這個方法負責嘗試執行 ShowRejectMessage 並回報是否成功。
        // EN: This method tries to show reject message and reports whether it succeeded.
        private static void TryShowRejectMessage(string msg)
        {
            try
            {
                if (string.IsNullOrEmpty(msg)) return;
                if (Current.ProgramState == ProgramState.MapInitializing) return;

                Verse.Messages.Message(msg, RimWorld.MessageTypeDefOf.RejectInput, false);
            }
            catch
            {

            }
        }
        // 這個方法負責保存 LogToFile 資料。
        // EN: This method saves log to file.
        private static void WriteLogToFile(string line)
        {
            try
            {
                string path = Path.Combine(AutoTranslatorScanner.GetLocalPackPath(), "AutoTranslation_Log.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, line + "\n");
            }
            catch { }
        }

        // 這個方法負責清除 Log 資料。
        // EN: This method clears log.
        public static void ClearLog()
        {
            lock (logLock)
            {
                RuntimeLogs.Clear();
                WarningLogs.Clear();
                ErrorLogs.Clear();
                RuntimeStatusLogs.Clear();
                AgentBatchProgressText = string.Empty;
                AgentBatchProgress = 0f;
                AggregatedErrorDisplayLines.Clear();
                logScrollPos = Vector2.zero;
                warningScrollPos = Vector2.zero;
                errorScrollPos = Vector2.zero;
            }
            ErrorAggregationTracker.Reset();
            try
            {
                string path = Path.Combine(AutoTranslatorScanner.GetLocalPackPath(), "AutoTranslation_Log.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, $"=== Auto Translation Core {AutoTranslatorMod.BuildVersion} [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ===\n\n");
            }
            catch { }
        }

        public static void ClearCurrentDisplayedLog(bool errorLog, bool warningLog = false)
        {
            lock (logLock)
            {
                if (errorLog)
                {
                    ErrorLogs.Clear();
                    AggregatedErrorDisplayLines.Clear();
                    errorScrollPos = Vector2.zero;
                }
                else if (warningLog)
                {
                    WarningLogs.Clear();
                    warningScrollPos = Vector2.zero;
                }
                else
                {
                    RuntimeLogs.Clear();
                    RuntimeStatusLogs.Clear();
                    logScrollPos = Vector2.zero;
                }
            }

            if (errorLog)
                ErrorAggregationTracker.Reset();
        }

        // 這個方法負責處理 Expose資料 相關流程。
        // EN: This method handles expose data.
        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving)
                EnableDevelopmentDebugLogging = LogLevel == AtcLogLevel.Debug;
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                TargetLanguageNodeWasLoaded = Scribe.loader.curXmlParent?["TargetLang"] != null;
                ManualLanguageNodeWasLoaded = Scribe.loader.curXmlParent?["HasManualTargetLanguage"] != null;
            }
            // Always keep the chosen value explicit, including the historical default.
            Scribe_Values.Look(ref TargetLang, "TargetLang", TargetLanguage.Traditional, true);
            Scribe_Values.Look(ref HasManualTargetLanguage, "HasManualTargetLanguage", false, true);
            Scribe_Values.Look(ref SettingsGeneralExpanded, "SettingsGeneralExpanded", false);
            Scribe_Values.Look(ref SettingsAiExpanded, "SettingsAiExpanded", false);
            Scribe_Values.Look(ref SettingsPerformanceExpanded, "SettingsPerformanceExpanded", false);
            Scribe_Values.Look(ref SettingsCompatibilityExpanded, "SettingsCompatibilityExpanded", false);
            Scribe_Values.Look(ref SettingsMaintenanceExpanded, "SettingsMaintenanceExpanded", false);
            Scribe_Values.Look(ref OnlyScanActiveMods, "OnlyScanActiveMods", true);
            Scribe_Values.Look(ref EnableUIInterceptor, "EnableUIInterceptor", false);
            Scribe_Values.Look(ref UseLegacyUIInterception, "UseLegacyUIInterception", true);
            // Save explicit values for older builds that defaulted both switches to true.
            Scribe_Values.Look(ref EnableLegacyUIInterceptor, "EnableLegacyUIInterceptor", false, true);
            Scribe_Values.Look(ref EnableUINewTranslation, "EnableUINewTranslation", false, true);
            // A saved true from an older build may have come from its defaults.
            bool legacyUiOptInDefaultsApplied = true;
            Scribe_Values.Look(ref legacyUiOptInDefaultsApplied, "LegacyUIOptInDefaultsApplied", false);
            if (Scribe.mode == LoadSaveMode.LoadingVars && !legacyUiOptInDefaultsApplied)
            {
                EnableLegacyUIInterceptor = false;
                EnableUINewTranslation = false;
            }
            Scribe_Values.Look(ref UIInterceptorAutoDisableMinutes, "UIInterceptorAutoDisableMinutes", 5);
            if (UIInterceptorAutoDisableMinutes < 0) UIInterceptorAutoDisableMinutes = 5;
            else if (UIInterceptorAutoDisableMinutes == 1) UIInterceptorAutoDisableMinutes = 2;
            else if (UIInterceptorAutoDisableMinutes > 30) UIInterceptorAutoDisableMinutes = 30;
            Scribe_Values.Look(ref EnableHardcodedUiPrototype, "EnableHardcodedUiPrototype", true);
            Scribe_Values.Look(ref EnableUIErrorLogInterception, "EnableUIErrorLogInterception", false);
            Scribe_Values.Look(ref TranslateWorkbenchModNames, "TranslateWorkbenchModNames", false);
            Scribe_Values.Look(ref ShowWorldMainButton, "ShowWorldMainButton", true);
            Scribe_Values.Look(ref EnableOneClickAiReview, "EnableOneClickAiReview", false);
            Scribe_Values.Look(ref MaxThreads, "MaxThreads", 3);
            Scribe_Values.Look(
                ref DllAnalysisMaxConcurrency,
                "DllAnalysisMaxConcurrency",
                DefaultAnalysisBaseConcurrency);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
                DllAnalysisMaxConcurrency = GetResolvedDllAnalysisMaxConcurrency();
            Scribe_Values.Look(ref EnableTranslationPolicyAgent, "EnableTranslationPolicyAgent", false);
            // V4 has independent AI review and explicit Mod scope. Older persisted values must
            // never silently reactivate the retired Agent prediction path.
            EnableTranslationPolicyAgent = false;
            Scribe_Values.Look(ref EnableDevelopmentDebugLogging, "EnableDevelopmentDebugLogging", false);
            int serializedLogLevel = Scribe.mode == LoadSaveMode.Saving ? (int)LogLevel : -1;
            Scribe_Values.Look(ref serializedLogLevel, "LogLevel", -1);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                LogLevel = serializedLogLevel >= (int)AtcLogLevel.Error &&
                           serializedLogLevel <= (int)AtcLogLevel.Debug
                    ? (AtcLogLevel)serializedLogLevel
                    : (EnableDevelopmentDebugLogging ? AtcLogLevel.Debug : AtcLogLevel.Info);
                EnableDevelopmentDebugLogging = LogLevel == AtcLogLevel.Debug;
            }
            Scribe_Values.Look(ref EnableTerminologyConsistency, "EnableTerminologyConsistency", false);
            // V4 keeps terminology data for a future integration, but the current
            // translation workflow must not silently activate the unfinished feature.
            EnableTerminologyConsistency = false;
            Scribe_Collections.Look(
                ref TerminologyEnabledPackageIds,
                "TerminologyEnabledPackageIds",
                LookMode.Value);
            NormalizePackageIdList(ref TerminologyEnabledPackageIds);
            Scribe_Collections.Look(
                ref TerminologyGroupByPackageId,
                "TerminologyGroupByPackageId",
                LookMode.Value,
                LookMode.Value);
            if (TerminologyGroupByPackageId == null)
                TerminologyGroupByPackageId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Scribe_Values.Look(ref PolicyCloudContributorId, "PolicyCloudContributorId", string.Empty);
            if (string.IsNullOrWhiteSpace(PolicyCloudContributorId))
                PolicyCloudContributorId = Guid.NewGuid().ToString("N");
            Scribe_Collections.Look(ref PolicyCloudDisabledPackageIds, "PolicyCloudDisabledPackageIds", LookMode.Value);
            NormalizePackageIdList(ref PolicyCloudDisabledPackageIds);
            Scribe_Values.Look(ref PolicyAgentMaxCallsPerRun, "PolicyAgentMaxCallsPerRun", 20);
            Scribe_Values.Look(ref PolicyAgentMaxEstimatedTokensPerRun, "PolicyAgentMaxEstimatedTokensPerRun", 200000L);
            Scribe_Values.Look(ref PolicyAgentMaxCallsPerMod, "PolicyAgentMaxCallsPerMod", 20);
            Scribe_Values.Look(ref PolicyAgentMaxRetriesPerRequest, "PolicyAgentMaxRetriesPerRequest", 0);
            PolicyAgentMaxCallsPerRun = Math.Min(20, Math.Max(0, PolicyAgentMaxCallsPerRun));
            PolicyAgentMaxEstimatedTokensPerRun = Math.Min(200000L, Math.Max(0L, PolicyAgentMaxEstimatedTokensPerRun));
            PolicyAgentMaxCallsPerMod = Math.Min(20, Math.Max(0, PolicyAgentMaxCallsPerMod));
            PolicyAgentMaxRetriesPerRequest = 0;
            Scribe_Values.Look(ref EnableTranslationUsageBudget, "EnableTranslationUsageBudget", true);
            Scribe_Values.Look(
                ref TranslationBudgetSourceCharactersPerRun,
                "TranslationBudgetSourceCharactersPerRun",
                5000000L);
            TranslationBudgetSourceCharactersPerRun = Math.Min(
                100000000L,
                Math.Max(1000L, TranslationBudgetSourceCharactersPerRun));
            // The UI exposes characters only. Internally 900,000 characters map to
            // the agreed 500,000-token guardrail without requiring a price table.
            TranslationBudgetEstimatedTokensPerRun = Math.Max(
                1000L,
                (TranslationBudgetSourceCharactersPerRun * 5L + 8L) / 9L);
            Scribe_Values.Look(ref ShowOriginalUI, "ShowOriginalUI", false);
            Scribe_Collections.Look(ref ApiConfigs, "ApiConfigs", LookMode.Deep);
            Scribe_Values.Look(ref TotalCharCount, "TotalCharCount", 0L);

            Scribe_Values.Look(ref AutoClearOldOnUpdate, "AutoClearOldOnUpdate", false);
            // Compatibility migration: these switches belonged to the retired startup/legacy
            // scan chain. Keep the fields for old call sites, but permanently disarm saved values.
            AutoClearOldOnUpdate = false;
            Scribe_Collections.Look(ref ModLastVerifiedTimes, "ModLastVerifiedTimes", LookMode.Value, LookMode.Value);
            if (ModLastVerifiedTimes == null) ModLastVerifiedTimes = new Dictionary<string, long>();
            Scribe_Collections.Look(ref ModLastVerifiedFingerprints, "ModLastVerifiedFingerprints", LookMode.Value, LookMode.Value);
            if (ModLastVerifiedFingerprints == null) ModLastVerifiedFingerprints = new Dictionary<string, string>();
            Scribe_Collections.Look(ref TranslationBlacklist, "TranslationBlacklist", LookMode.Value);
            Scribe_Collections.Look(ref CloudDownloadBlacklist, "CloudDownloadBlacklist", LookMode.Value);
            Scribe_Collections.Look(ref ForceTranslationPackages, "ForceTranslationPackages", LookMode.Value);
            Scribe_Collections.Look(ref CloudTranslationPriority, "CloudTranslationPriority", LookMode.Value);
            Scribe_Collections.Look(ref UITranslationModBlacklist, "UITranslationModBlacklist", LookMode.Value);
            NormalizePackageIdList(ref TranslationBlacklist);
            NormalizePackageIdList(ref CloudDownloadBlacklist);
            NormalizePackageIdList(ref ForceTranslationPackages);
            NormalizeOrderedPackageIdList(ref CloudTranslationPriority);
            NormalizePackageIdList(ref UITranslationModBlacklist);
            Scribe_Values.Look(ref CloudBatchDownloadConcurrency, "CloudBatchDownloadConcurrency", 3);
            CloudBatchDownloadConcurrency = Math.Max(1, Math.Min(4, CloudBatchDownloadConcurrency));

            Scribe_Values.Look(ref TimeoutSeconds, "TimeoutSeconds", 180);
            Scribe_Values.Look(ref ExtraTranslationInstructions, "ExtraTranslationInstructions", string.Empty);
            ExtraTranslationInstructions = TranslationPreferences.Normalize(ExtraTranslationInstructions);

            Scribe_Values.Look(ref CloudNickname, "CloudNickname", "野生大佬");
            Scribe_Values.Look(ref CloudAdminToken, "CloudAdminToken", "");
            Scribe_Values.Look(ref CloudUploadType, "CloudUploadType", "AI_Auto");
            Scribe_Values.Look(ref CloudBatchUploadLog, "CloudBatchUploadLog", "");
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                // Keep older versions' cloud language in sync when reading a newly saved config.
                TargetLanguage legacyCloudTarget = TargetLang;
                Scribe_Values.Look(ref legacyCloudTarget, "CloudTargetLang", TargetLanguage.Traditional, true);
            }

            Scribe_Values.Look(ref HasAcceptedExportEula, "HasAcceptedExportEula", false);
            Scribe_Values.Look(ref EulaAcceptedTimestamp, "EulaAcceptedTimestamp", "");
            Scribe_Values.Look(ref EulaAcceptedVersion, "EulaAcceptedVersion", "");
            Scribe_Values.Look(ref EulaAcceptCount, "EulaAcceptCount", 0);
            Scribe_Values.Look(ref AutoTranslateOnUpdate, "AutoTranslateOnUpdate", false);
            AutoTranslateOnUpdate = false;
            // Remaining legacy manual scan entry points keep the conservative enabled-Mod scope.
            OnlyScanActiveMods = true;


            Scribe_Collections.Look(ref ExportHistory, "ExportHistory", LookMode.Value);
            Scribe_Values.Look(ref TodayExportDate, "TodayExportDate", "");
            Scribe_Values.Look(ref TodayExportCount, "TodayExportCount", 0);

            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                if (ApiConfigs == null || ApiConfigs.Count == 0)
                {
                    ApiConfigs = new List<ApiKeyConfig> { new ApiKeyConfig() };
                }

                if (ExportHistory == null) ExportHistory = new List<string>();
            }
        }
    }
}
