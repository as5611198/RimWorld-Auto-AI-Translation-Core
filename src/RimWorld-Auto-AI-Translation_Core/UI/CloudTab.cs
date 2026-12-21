using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using static AutoTranslator_Core.DeleteTranslationWindow;
// 這個檔案負責雲端分頁的 UI 與操作入口。
// EN: This file draws the cloud tab and exposes cloud actions.

namespace AutoTranslator_Core
{
    // 這個類別負責 自動翻譯器模組 的主要流程與狀態。
    // EN: This class manages the main workflow and state for AutoTranslatorMod.
    public partial class AutoTranslatorMod : Mod
    {
        // 這個常數定義 雲端RowHeight 的固定值。
        // EN: This constant defines the fixed value for cloud row height.
        private const float CloudRowHeight = 40f;

        private string _cloudDownloadedLanguage;
        private HashSet<string> _cloudDownloadedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Task<HashSet<string>> _cloudDownloadScan;
        private string _cloudDownloadScanLanguage;
        private int _cloudDownloadScanRevision;
        private int _cloudDownloadScanModVersion;

        // 這個方法負責繪製 雲端分頁 介面。
        // EN: This method draws cloud tab.
        private void DrawCloudTab(Listing_Standard l, Rect viewRect)
        {
            CloudClientIdentity.InitializeOnMainThread();
            DrawCloudToolbarAndSettings(l, viewRect);

            if (AutoTranslatorSettings.IsFetchingCloud) return;

            Text.Font = GameFont.Small;
            TargetLanguage targetLanguage = Settings.TargetLang;
            string targetLangFolder = AutoTranslatorScanner.GetFolderNameByLanguage(targetLanguage);
            EnsureCloudStatsCache(targetLangFolder);

            if (AutoTranslatorSettings.CloudConnectionFailed)
            {
                GUI.color = new Color(1f, 0.4f, 0.4f);
                Widgets.Label(l.GetRect(25f), "ATC_Cloud_ConnectionFailed".Translate());
                GUI.color = Color.white;
            }
            else
            {
                GUI.color = new Color(0.4f, 0.8f, 1f);
                Widgets.Label(l.GetRect(25f), "ATC_Cloud_ConnectionNormal".Translate(_cachedCloudCurrentLangCount));
                GUI.color = Color.white;
            }

            Rect searchRect = l.GetRect(30f);
            string oldSearch = AutoTranslatorSettings.CloudSearchText ?? "";
            AutoTranslatorSettings.CloudSearchText = Widgets.TextField(searchRect, oldSearch);
            if (!string.Equals(oldSearch, AutoTranslatorSettings.CloudSearchText ?? "", StringComparison.Ordinal))
            {
                _cachedCloudDisplayMods = null;
            }

            if (string.IsNullOrEmpty(AutoTranslatorSettings.CloudSearchText))
            {
                GUI.color = Color.gray;
                Widgets.Label(new Rect(searchRect.x + 5f, searchRect.y + 2f, searchRect.width, searchRect.height), "ATC_Cloud_SearchHint".Translate());
                GUI.color = Color.white;
            }

            DrawCloudListTypeFilters(l);
            l.Gap(4f);
            Rect resultModeRow = l.GetRect(30f);
            string modeAction = AutoTranslatorSettings.CloudShowMineOnly
                ? WfText("已加载 Mod", "Loaded mods")
                : WfText("我的上传", "My uploads");
            float modeActionWidth = WorkflowUiStyle.ButtonWidth(modeAction);
            Rect modeButton = new Rect(resultModeRow.xMax - modeActionWidth, resultModeRow.y,
                modeActionWidth, resultModeRow.height);
            if (WorkflowUiStyle.Button(modeButton, modeAction))
            {
                AutoTranslatorSettings.CloudShowMineOnly = !AutoTranslatorSettings.CloudShowMineOnly;
                _cachedCloudDisplayMods = null;
            }
            Rect resultModeLabel = new Rect(resultModeRow.x, resultModeRow.y,
                Mathf.Max(0f, modeButton.x - resultModeRow.x - 8f), resultModeRow.height);
            string resultModeText = (AutoTranslatorSettings.CloudShowMineOnly
                ? WfText("当前列表：我的上传记录", "Showing my uploads")
                : WfText("当前列表：已加载 Mod / DLC", "Showing loaded mods / DLC")) +
                " · " + GetCloudListTypeFilterLabel();
            GUI.color = new Color(0.7f, 0.9f, 1f);
            WorkflowUiStyle.SingleLineLabel(resultModeLabel, resultModeText, GameFont.Small);
            TooltipHandler.TipRegion(resultModeLabel, resultModeText);
            GUI.color = Color.white;
            l.Gap(10f);

            Dictionary<string, List<CloudModRecord>> cloudLookup = BuildCloudLookup(targetLangFolder);
            UpdateCloudDownloadStatus(targetLangFolder);

            if (AutoTranslatorSettings.CloudShowMineOnly)
            {
                List<CloudModRecord> ownRecords = GetOwnLatestCloudRecordsCached(targetLangFolder);
                if (ownRecords.Count == 0)
                {
                    GUI.color = Color.gray;
                    Widgets.Label(l.GetRect(40f), "ATC_Cloud_NoMyUploads".Translate());
                    GUI.color = Color.white;
                    return;
                }

                float ownListStartY = l.CurHeight;
                int ownFirstVisible = Math.Max(0, Mathf.FloorToInt((AutoTranslatorSettings.mainScrollPos.y - ownListStartY) / CloudRowHeight) - 2);
                int ownLastVisible = Math.Min(ownRecords.Count - 1, Mathf.CeilToInt((AutoTranslatorSettings.mainScrollPos.y - ownListStartY + 900f) / CloudRowHeight) + 2);

                for (int i = 0; i < ownRecords.Count; i++)
                {
                    Rect rowRect = l.GetRect(CloudRowHeight);
                    if (i < ownFirstVisible || i > ownLastVisible)
                    {
                        continue;
                    }

                    DrawOwnCloudRecordRow(ownRecords[i], rowRect, cloudLookup, targetLangFolder, targetLanguage);
                }

                return;
            }

            List<ModMetaData> localMods = GetCloudDisplayMods(cloudLookup, targetLangFolder);
            if (localMods.Count == 0)
            {
                GUI.color = Color.gray;
                Widgets.Label(l.GetRect(40f),
                    WfText("当前范围内没有符合筛选条件的线上译文。",
                        "No online translations match the current filters."));
                GUI.color = Color.white;
                return;
            }

            float listStartY = l.CurHeight;
            int firstVisible = Math.Max(0, Mathf.FloorToInt((AutoTranslatorSettings.mainScrollPos.y - listStartY) / CloudRowHeight) - 2);
            int lastVisible = Math.Min(localMods.Count - 1, Mathf.CeilToInt((AutoTranslatorSettings.mainScrollPos.y - listStartY + 900f) / CloudRowHeight) + 2);

            for (int i = 0; i < localMods.Count; i++)
            {
                Rect rowRect = l.GetRect(CloudRowHeight);
                if (i < firstVisible || i > lastVisible)
                {
                    continue;
                }

                DrawCloudModRow(localMods[i], rowRect, cloudLookup, targetLangFolder, targetLanguage);
            }
        }

        private void UpdateCloudDownloadStatus(string targetLangFolder)
        {
            // Keep the last completed snapshot while a download, deletion or restore is writing files.
            if (AutoTranslatorSettings.IsRunning) return;

            int revision = AutoTranslatorScanner.TranslationFilesRevision;
            int modVersion = ValidModsCacheVersion;
            bool matchesScan = string.Equals(_cloudDownloadScanLanguage, targetLangFolder, StringComparison.Ordinal) &&
                _cloudDownloadScanRevision == revision && _cloudDownloadScanModVersion == modVersion;
            if (_cloudDownloadScan != null)
            {
                if (!_cloudDownloadScan.IsCompleted) return;
                try
                {
                    HashSet<string> packages = _cloudDownloadScan.GetAwaiter().GetResult();
                    if (matchesScan)
                    {
                        _cloudDownloadedLanguage = targetLangFolder;
                        _cloudDownloadedPackages = packages;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("[AutoTranslationCore] Could not read local cloud download status: " + ex.Message);
                }
                _cloudDownloadScan = null;
            }
            if (matchesScan) return;

            string[] packageIds = GetValidModsCached()
                .Where(mod => mod != null && mod.Active && !string.IsNullOrWhiteSpace(mod.PackageId))
                .Select(mod => mod.PackageId)
                .ToArray();
            _cloudDownloadScanLanguage = targetLangFolder;
            _cloudDownloadScanRevision = revision;
            _cloudDownloadScanModVersion = modVersion;
            _cloudDownloadScan = Task.Run(() =>
            {
                var packageKeys = new HashSet<string>(packageIds.Select(TranslationLoadOrderPolicy.NormalizePackageId),
                    StringComparer.OrdinalIgnoreCase);
                List<LocalCloudDownload> downloads = AutoTranslatorScanner.FindLocalCloudDownloads(
                    null, targetLangFolder, packageKeys);
                packageKeys.IntersectWith(downloads.Select(
                    download => TranslationLoadOrderPolicy.NormalizePackageId(download.PackageId)));
                return new HashSet<string>(packageIds.Where(
                    id => packageKeys.Contains(TranslationLoadOrderPolicy.NormalizePackageId(id))),
                    StringComparer.OrdinalIgnoreCase);
            });
        }

        // 這個方法負責取得 雲端Display模組 資料。
        // EN: This method gets cloud display mods.
        private List<ModMetaData> GetCloudDisplayMods(
            Dictionary<string, List<CloudModRecord>> cloudLookup,
            string targetLangFolder)
        {
            List<ModMetaData> validMods = GetValidModsCached() ?? new List<ModMetaData>();
            string searchText = AutoTranslatorSettings.CloudSearchText ?? "";
            int typeMask = NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask);
            int registryGeneration = AutoTranslatorSettings.CloudFetchGeneration;

            if (_cachedCloudDisplayMods != null &&
                _cachedCloudSearchText == searchText &&
                _cachedCloudValidModCount == validMods.Count &&
                _cachedCloudDisplayValidVersion == ValidModsCacheVersion &&
                _cachedCloudDisplayTypeMask == typeMask &&
                _cachedCloudDisplayRegistryGeneration == registryGeneration &&
                string.Equals(_cachedCloudDisplayLangFolder, targetLangFolder, StringComparison.Ordinal))
            {
                return _cachedCloudDisplayMods;
            }

            IEnumerable<ModMetaData> mods = validMods.Where(m => m != null && !ShouldSkipCloudSharingMod(m));
            mods = mods.Where(m => m.Active);
            mods = mods.Where(m =>
                cloudLookup != null &&
                cloudLookup.TryGetValue(m.PackageId ?? string.Empty, out List<CloudModRecord> records) &&
                records.Any(CloudRecordMatchesListTypeFilter));
            if (!string.IsNullOrEmpty(searchText))
            {
                string searchLower = searchText.ToLowerInvariant();
                mods = mods.Where(m =>
                    ((m.Name ?? "").ToLowerInvariant().Contains(searchLower)) ||
                    ((m.PackageId ?? "").ToLowerInvariant().Contains(searchLower)));
            }

            _cachedCloudDisplayMods = mods
                .OrderByDescending(m => AutoTranslatorScanner.IsOfficialBaseGameOrDlcPackage(m.PackageId))
                .ThenBy(m => m.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cachedCloudSearchText = searchText;
            _cachedCloudValidModCount = validMods.Count;
            _cachedCloudDisplayValidVersion = ValidModsCacheVersion;
            _cachedCloudDisplayTypeMask = typeMask;
            _cachedCloudDisplayRegistryGeneration = registryGeneration;
            _cachedCloudDisplayLangFolder = targetLangFolder ?? string.Empty;
            return _cachedCloudDisplayMods;
        }

        private static void EnsureCloudStatsCache(string targetLangFolder)
        {
            int registryCount = AutoTranslatorSettings.CloudRegistry.Count;
            int generation = AutoTranslatorSettings.CloudFetchGeneration;
            if (_cachedCloudStatsRegistryCount == registryCount &&
                _cachedCloudStatsGeneration == generation &&
                string.Equals(_cachedCloudStatsLangFolder, targetLangFolder, StringComparison.Ordinal))
            {
                return;
            }

            int currentLangCount = 0;
            int ownUploadCount = 0;
            foreach (CloudModRecord record in AutoTranslatorSettings.CloudRegistry)
            {
                if (record == null || record.Language != targetLangFolder) continue;
                currentLangCount++;
                if (IsOwnCloudRecord(record)) ownUploadCount++;
            }

            _cachedCloudCurrentLangCount = currentLangCount;
            _cachedCloudOwnUploadCount = ownUploadCount;
            _cachedCloudStatsRegistryCount = registryCount;
            _cachedCloudStatsGeneration = generation;
            _cachedCloudStatsLangFolder = targetLangFolder;
        }

        private static bool IsOwnCloudRecord(CloudModRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.UploaderID)) return false;
            return CloudClientIdentity.IsCurrentUserId(record.UploaderID);
        }

        internal static void InvalidateCloudIdentityCache()
        {
            _cachedCloudStatsRegistryCount = -1;
            _cachedOwnCloudRecords = null;
            _cachedOwnCloudRecordsRegistryCount = -1;
        }

        private List<CloudModRecord> GetOwnLatestCloudRecordsCached(string targetLangFolder)
        {
            string searchText = AutoTranslatorSettings.CloudSearchText ?? "";
            int registryCount = AutoTranslatorSettings.CloudRegistry.Count;
            int generation = AutoTranslatorSettings.CloudFetchGeneration;
            if (_cachedOwnCloudRecords != null &&
                _cachedOwnCloudRecordsRegistryCount == registryCount &&
                _cachedOwnCloudRecordsGeneration == generation &&
                string.Equals(_cachedOwnCloudRecordsLangFolder, targetLangFolder, StringComparison.Ordinal) &&
                string.Equals(_cachedOwnCloudRecordsSearchText, searchText, StringComparison.Ordinal) &&
                _cachedOwnCloudRecordsTypeMask == NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask))
            {
                return _cachedOwnCloudRecords;
            }

            IEnumerable<CloudModRecord> records = AutoTranslatorSettings.CloudRegistry
                .Where(r => r != null &&
                    r.Language == targetLangFolder &&
                    IsOwnCloudRecord(r) &&
                    CloudRecordMatchesListTypeFilter(r));

            if (!string.IsNullOrEmpty(searchText))
            {
                string searchLower = searchText.ToLowerInvariant();
                records = records.Where(r =>
                    ((r.ModName ?? "").ToLowerInvariant().Contains(searchLower)) ||
                    ((r.PackageId ?? "").ToLowerInvariant().Contains(searchLower)) ||
                    ((r.Author ?? "").ToLowerInvariant().Contains(searchLower)));
            }

            _cachedOwnCloudRecords = records
                .GroupBy(r => r.PackageId ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(r => r.LastUpdated).First())
                .OrderByDescending(r => r.LastUpdated)
                .ToList();
            _cachedOwnCloudRecordsRegistryCount = registryCount;
            _cachedOwnCloudRecordsGeneration = generation;
            _cachedOwnCloudRecordsLangFolder = targetLangFolder;
            _cachedOwnCloudRecordsSearchText = searchText;
            _cachedOwnCloudRecordsTypeMask = NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask);
            return _cachedOwnCloudRecords;
        }
    }
}
