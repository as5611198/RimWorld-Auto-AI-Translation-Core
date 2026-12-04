using RimWorld;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using static AutoTranslator_Core.DeleteTranslationWindow;
// 這個檔案負責雲端翻譯服務的 自動翻譯器模組雲端繪製，處理 registry、上傳、下載或刪除流程。
// EN: This file contains auto translator mod cloud renderers support code.

namespace AutoTranslator_Core
{
    // 這個類別負責 自動翻譯器模組 的主要流程與狀態。
    // EN: This class manages the main workflow and state for AutoTranslatorMod.
    public partial class AutoTranslatorMod : Mod
    {
        // 這個方法負責繪製 雲端ToolbarAnd設定 介面。
        // EN: This method draws cloud toolbar and settings.
        private void DrawCloudToolbarAndSettings(Listing_Standard l, Rect viewRect)
        {
            Rect headerRow = l.GetRect(30f);
            string languageLabel = WfText("目标语言", "Language");
            string languageValue = GetLangLabel(Settings.TargetLang);
            string refreshLabel = "ATC_Cloud_Refresh".Translate();
            float refreshWidth = WorkflowUiStyle.ButtonWidth(refreshLabel);
            float languageLabelWidth = WorkflowUiStyle.ButtonWidth(languageLabel);
            float languageWidth = languageLabelWidth + Mathf.Max(128f,
                WorkflowUiStyle.ButtonWidth(languageValue + "  ▾"));
            Rect languageRect = new Rect(headerRow.x, headerRow.y,
                Mathf.Min(languageWidth, Mathf.Max(0f, headerRow.width - refreshWidth - 8f)), headerRow.height);
            bool canChangeLanguage = !AutoTranslatorSettings.IsRunning;
            if (WorkflowUiStyle.LabeledDropdown(languageRect, languageLabel, languageValue,
                    languageLabelWidth, canChangeLanguage))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (TargetLanguage lang in Enum.GetValues(typeof(TargetLanguage)))
                {
                    TargetLanguage selectedLanguage = lang;
                    options.Add(new FloatMenuOption(GetLangLabel(lang), () => SetTargetLanguage(selectedLanguage)));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(languageRect, languageValue + "\n" + (canChangeLanguage
                ? WfText("与设置中的当前语言同步。", "Uses the same language as Settings.")
                : WfText("当前任务结束后可切换语言。", "Wait for the current task to finish before changing language.")));

            if (AutoTranslatorSettings.IsFetchingCloud && AutoTranslatorSettings.CloudFetchStartedUtcTicks > 0)
            {
                double elapsedSeconds = (DateTime.UtcNow.Ticks - AutoTranslatorSettings.CloudFetchStartedUtcTicks) / (double)TimeSpan.TicksPerSecond;
                if (elapsedSeconds > 180.0)
                {
                    AutoTranslatorSettings.CloudFetchGeneration++;
                    AutoTranslatorSettings.IsFetchingCloud = false;
                    AutoTranslatorSettings.CloudFetchStartedUtcTicks = 0;
                    AutoTranslatorSettings.CloudConnectionFailed = true;
                    AutoTranslatorSettings.HasFetchedCloudThisSession = false;
                    Verse.Log.Warning("[ATC Cloud] Registry fetch UI watchdog released a stuck cloud fetch state.");
                }
            }

            if (AutoTranslatorSettings.IsFetchingCloud)
            {
                GUI.color = Color.yellow;
                Rect status = new Rect(languageRect.xMax + 8f, headerRow.y,
                    Mathf.Max(0f, headerRow.xMax - languageRect.xMax - 8f), headerRow.height);
                string fetchingLabel = "ATC_Cloud_Fetching".Translate();
                WorkflowUiStyle.SingleLineLabel(status, fetchingLabel, GameFont.Small);
                TooltipHandler.TipRegion(status, fetchingLabel);
                GUI.color = Color.white;
            }
            else
            {
                if (WorkflowUiStyle.Button(new Rect(headerRow.xMax - refreshWidth, headerRow.y, refreshWidth, headerRow.height),
                        refreshLabel, WorkflowButtonStyle.Quiet))
                {
                    _cloudDownloadScanLanguage = null;
                    StartCloudRegistryFetch();
                }
            }

            l.Gap(6f);
            Rect scopeRow = l.GetRect(32f);
            Widgets.Label(new Rect(scopeRow.x, scopeRow.y + 6f, 90f, 24f), WfText("下载范围", "Scope"));
            GUI.color = WorkflowUiStyle.MutedText;
            Widgets.Label(new Rect(scopeRow.x + 90f, scopeRow.y + 6f, 250f, 24f),
                WfText("已加载 Mod / DLC", "Loaded mods / DLC"));
            GUI.color = Color.white;

            l.Gap(6f);
            string bestLabel = WfText("下载最佳译文", "Download best");
            string optionsLabel = AutoTranslatorSettings.CloudDownloadOptionsExpanded
                ? WfText("下载方式  ▴", "Download options  ▴")
                : WfText("下载方式  ▾", "Download options  ▾");
            string exclusionsLabel = WfText("下载排除", "Download exclusions");
            string localDownloadsLabel = WfText("本地云翻译管理", "Manage local downloads");
            Rect[] downloadButtons = GetCloudActionRects(l, bestLabel, optionsLabel, exclusionsLabel, localDownloadsLabel);
            bool canDownload = !AutoTranslatorSettings.IsFetchingCloud && !AutoTranslatorSettings.IsRunning;
            if (WorkflowUiStyle.Button(downloadButtons[0], bestLabel, WorkflowButtonStyle.Primary, canDownload))
                ExecuteBatchDownload("Best");
            TooltipHandler.TipRegion(downloadButtons[0], canDownload
                ? WfText("为已加载的 Mod 下载最佳可用译文。优先选择汉化组精翻，其次是人工精翻和 AI 译文。",
                    "Download the best available translations for loaded mods, preferring group-curated, then human-curated, then AI.")
                : WfText("请等当前任务或云端列表加载结束。", "Wait for the current task or the cloud list to finish loading."));
            if (WorkflowUiStyle.Button(downloadButtons[1], optionsLabel))
                AutoTranslatorSettings.CloudDownloadOptionsExpanded = !AutoTranslatorSettings.CloudDownloadOptionsExpanded;
            if (WorkflowUiStyle.Button(downloadButtons[2], exclusionsLabel))
                Find.WindowStack.Add(new Window_ModBlacklists(cloudDownloadOnly: true));
            if (WorkflowUiStyle.Button(downloadButtons[3], localDownloadsLabel, WorkflowButtonStyle.Quiet))
                Find.WindowStack.Add(new Window_LocalCloudTranslations(GetLangLabel));

            if (AutoTranslatorSettings.CloudDownloadOptionsExpanded)
            {
                l.Gap(6f);
                string groupLabel = WfText("仅下载汉化组精翻", "Translation-group only");
                string humanLabel = WfText("仅下载人工精翻", "Human-curated only");
                string aiLabel = WfText("仅下载 AI 译文", "AI only");
                Rect[] options = GetCloudActionRects(l, groupLabel, humanLabel, aiLabel);
                if (WorkflowUiStyle.Button(options[0], groupLabel, WorkflowButtonStyle.Quiet, canDownload))
                    ExecuteBatchDownload("Official_Group");
                if (WorkflowUiStyle.Button(options[1], humanLabel, WorkflowButtonStyle.Quiet, canDownload))
                    ExecuteBatchDownload("Manual");
                if (WorkflowUiStyle.Button(options[2], aiLabel, WorkflowButtonStyle.Quiet, canDownload))
                    ExecuteBatchDownload("AI_Auto");
            }

            l.Gap(5f);
            Rect orderRow = l.GetRect(30f);
            string orderLabel = "ATC_Cloud_OrderButton".Translate();
            Rect orderButtonRect = new Rect(orderRow.x, orderRow.y,
                Mathf.Min(orderRow.width, WorkflowUiStyle.ButtonWidth(orderLabel)), orderRow.height);
            if (WorkflowUiStyle.Button(orderButtonRect,
                    orderLabel, WorkflowButtonStyle.Quiet))
            {
                Find.WindowStack.Add(new Window_CloudTranslationOrder());
            }
            TooltipHandler.TipRegion(orderButtonRect, "ATC_Cloud_OrderButtonTip".Translate());

            const float parallelWidth = 300f;
            Rect parallelRow = orderRow.xMax - orderButtonRect.xMax >= parallelWidth + 8f
                ? new Rect(orderButtonRect.xMax + 8f, orderRow.y, orderRow.xMax - orderButtonRect.xMax - 8f, orderRow.height)
                : l.GetRect(30f);
            float parallelLabelX = parallelRow.x;
            float parallelLabelWidth = Mathf.Min(parallelRow.width * 0.66f, 195f);
            Widgets.Label(new Rect(parallelLabelX, parallelRow.y + 4f, parallelLabelWidth, 24f),
                "ATC_Cloud_ParallelDownloads".Translate(Settings.CloudBatchDownloadConcurrency));
            int parallelDownloads = Mathf.RoundToInt(Widgets.HorizontalSlider(
                new Rect(parallelLabelX + parallelLabelWidth, parallelRow.y + 7f,
                    parallelRow.width - parallelLabelWidth, 20f),
                Settings.CloudBatchDownloadConcurrency,
                1f,
                4f,
                false,
                null,
                "1",
                "4",
                1f));
            if (parallelDownloads != Settings.CloudBatchDownloadConcurrency)
            {
                Settings.CloudBatchDownloadConcurrency = parallelDownloads;
                WriteSettings();
            }

            l.Gap(8f);
            Rect contributionHeader = l.GetRect(30f);
            string contributionLabel = AutoTranslatorSettings.CloudContributionExpanded
                ? WfText("贡献译文　▲", "Contribute translations  ▲")
                : WfText("贡献译文　▼", "Contribute translations  ▼");
            if (WorkflowUiStyle.Button(contributionHeader, contributionLabel, WorkflowButtonStyle.Quiet))
            {
                AutoTranslatorSettings.CloudContributionExpanded =
                    !AutoTranslatorSettings.CloudContributionExpanded;
            }

            if (AutoTranslatorSettings.CloudContributionExpanded)
            {
                l.Gap(4f);
                Rect userRow = l.GetRect(26f);
                Widgets.Label(new Rect(userRow.x, userRow.y + 3f, 90f, 24f), "ATC_Cloud_Nickname".Translate());
                Settings.CloudNickname = Widgets.TextField(new Rect(userRow.x + 90f, userRow.y, 180f, 24f), Settings.CloudNickname);

                Rect typeRow = l.GetRect(30f);
                bool hasPrivilegeCode = !string.IsNullOrWhiteSpace(Settings.CloudAdminToken);
                string currentUploadType = NormalizeCloudUploadType(Settings.CloudUploadType, hasPrivilegeCode);
                if (Settings.CloudUploadType != currentUploadType)
                {
                    Settings.CloudUploadType = currentUploadType;
                    WriteSettings();
                }
                Widgets.Label(new Rect(typeRow.x, typeRow.y + 5f, 100f, 24f), WfText("上传标记", "Label"));
                if (DrawUploadTypeOption(new Rect(typeRow.x + 100f, typeRow.y, 170f, 30f),
                        "ATC_Cloud_Type_AI".Translate().ToString(), Settings.CloudUploadType == "AI_Auto"))
                {
                    Settings.CloudUploadType = "AI_Auto";
                    WriteSettings();
                }
                if (DrawUploadTypeOption(new Rect(typeRow.x + 280f, typeRow.y, 170f, 30f),
                        WfText("人工精翻", "Human-curated"), Settings.CloudUploadType == "Manual"))
                {
                    Settings.CloudUploadType = "Manual";
                    WriteSettings();
                }
                Widgets.Label(l.GetRect(42f), WfText(
                    "按本次上传内容逐个 Mod 检查：AI 来源超过 50% 不能标记人工精翻；来源不明和外部导入不计为 AI。标记不会改变译文，也不会调用 AI。",
                    "Each mod is checked against this upload: over 50% AI cannot be labeled Human-curated. Unknown and imported sources are not AI. Labels do not change text or call AI."));

                string adminLabel = AutoTranslatorSettings.CloudAdminExpanded
                    ? WfText("管理员模式　▲", "Administrator  ▲")
                    : WfText("管理员模式　▼", "Administrator  ▼");
                if (WorkflowUiStyle.Button(l.GetRect(28f), adminLabel, WorkflowButtonStyle.Link))
                    AutoTranslatorSettings.CloudAdminExpanded = !AutoTranslatorSettings.CloudAdminExpanded;
                if (AutoTranslatorSettings.CloudAdminExpanded)
                {
                    Rect adminRow = l.GetRect(30f);
                    Widgets.Label(new Rect(adminRow.x, adminRow.y + 4f, 100f, 24f), "ATC_Cloud_AdminKey".Translate());
                    Settings.CloudAdminToken = GUI.PasswordField(
                        new Rect(adminRow.x + 100f, adminRow.y, 220f, 24f), Settings.CloudAdminToken, '*');
                    hasPrivilegeCode = !string.IsNullOrWhiteSpace(Settings.CloudAdminToken);
                    if (hasPrivilegeCode && DrawUploadTypeOption(new Rect(adminRow.x + 340f, adminRow.y, 190f, 30f),
                            "ATC_Type_Official".Translate().ToString(), Settings.CloudUploadType == "Official_Group"))
                    {
                        Settings.CloudUploadType = "Official_Group";
                        WriteSettings();
                    }
                }

                Widgets.Label(l.GetRect(22f), "ATC_Cloud_BatchUploadLogLabel".Translate());
                Rect batchLogRect = l.GetRect(54f);
                Settings.CloudBatchUploadLog = WorkflowTextInput.Area(batchLogRect, Settings.CloudBatchUploadLog ?? "");
                if (string.IsNullOrEmpty(Settings.CloudBatchUploadLog))
                {
                    GUI.color = Color.gray;
                    Widgets.Label(new Rect(batchLogRect.x + 5f, batchLogRect.y + 2f,
                        batchLogRect.width - 10f, batchLogRect.height), "ATC_Cloud_BatchUploadLogHint".Translate());
                    GUI.color = Color.white;
                }

                l.Gap(6f);
                string workspaceLabel = "ATC_Cloud_Btn_OpenWorkspace".Translate();
                string uploadWorkspaceLabel = WfText("上传工作区译文", "Upload workspace");
                string uploadLocalLabel = WfText("上传本地译文", "Upload local pack");
                Rect[] uploadButtons = GetCloudActionRects(l, workspaceLabel, uploadWorkspaceLabel, uploadLocalLabel);
                if (WorkflowUiStyle.Button(uploadButtons[0], workspaceLabel))
                {
                    string workspaceRoot = Path.Combine(AutoTranslatorScanner.GetLocalPackPath(), "Upload_Workspace");
                    DesktopFileOpener.OpenFolder(workspaceRoot, createIfMissing: true);
                }
                bool hasNickname = !string.IsNullOrWhiteSpace(Settings.CloudNickname);
                bool canUpload = hasNickname && !AutoTranslatorSettings.IsRunning;
                if (WorkflowUiStyle.Button(uploadButtons[1], uploadWorkspaceLabel, WorkflowButtonStyle.Primary, canUpload))
                    ExecuteBatchUpload(CloudBatchUploadSource.Workspace);
                if (WorkflowUiStyle.Button(uploadButtons[2], uploadLocalLabel, WorkflowButtonStyle.Primary, canUpload))
                    ExecuteBatchUpload(CloudBatchUploadSource.LocalPack);
                if (!canUpload)
                {
                    string disabledReason = hasNickname
                        ? WfText("等当前任务结束后再上传。", "Wait for the current task to finish before uploading.")
                        : WfText("请先填写贡献者昵称。", "Enter a contributor nickname first.");
                    TooltipHandler.TipRegion(uploadButtons[1], disabledReason);
                    TooltipHandler.TipRegion(uploadButtons[2], disabledReason);
                }
            }

            l.Gap(10f);
            Widgets.DrawLineHorizontal(0, l.CurHeight, viewRect.width);
            l.Gap(10f);
        }

        private const int CloudListTypeTranslationGroup = 1;
        private const int CloudListTypeHumanCurated = 2;
        private const int CloudListTypeAi = 4;
        private const int CloudListTypeAll = CloudListTypeTranslationGroup | CloudListTypeHumanCurated | CloudListTypeAi;

        private static Rect[] GetCloudActionRects(Listing_Standard listing, params string[] labels)
        {
            const float gap = 8f;
            const float height = 32f;
            Rect row = listing.GetRect(height);
            var buttons = new Rect[labels.Length];
            float x = row.x;
            for (int i = 0; i < labels.Length; i++)
            {
                float width = Mathf.Min(row.width, WorkflowUiStyle.ButtonWidth(labels[i]));
                if (x > row.x && x + width > row.xMax)
                {
                    listing.Gap(6f);
                    row = listing.GetRect(height);
                    x = row.x;
                }
                buttons[i] = new Rect(x, row.y, width, height);
                x += width + gap;
            }
            return buttons;
        }

        private static void DrawCloudListTypeFilters(Listing_Standard l)
        {
            Widgets.Label(l.GetRect(22f), WfText("列表筛选", "Filter results"));
            string allLabel = WfText("全部线上译文", "All online");
            string groupLabel = WfText("汉化组精翻", "Translation group");
            string humanLabel = WfText("人工精翻", "Human-curated");
            string aiLabel = WfText("AI 译文", "AI");
            Rect[] filters = GetCloudActionRects(l, "✓ " + allLabel, "✓ " + groupLabel,
                "✓ " + humanLabel, "✓ " + aiLabel);
            int mask = NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask);
            if (DrawCloudListTypeFilterOption(filters[0], allLabel, mask == CloudListTypeAll))
            {
                SetCloudListTypeMask(CloudListTypeAll);
            }
            if (DrawCloudListTypeFilterOption(filters[1], groupLabel,
                    mask != CloudListTypeAll && (mask & CloudListTypeTranslationGroup) != 0))
            {
                ToggleCloudListTypeMask(CloudListTypeTranslationGroup);
            }
            if (DrawCloudListTypeFilterOption(filters[2], humanLabel,
                    mask != CloudListTypeAll && (mask & CloudListTypeHumanCurated) != 0))
            {
                ToggleCloudListTypeMask(CloudListTypeHumanCurated);
            }
            if (DrawCloudListTypeFilterOption(filters[3], aiLabel,
                    mask != CloudListTypeAll && (mask & CloudListTypeAi) != 0))
            {
                ToggleCloudListTypeMask(CloudListTypeAi);
            }
        }

        private static bool DrawCloudListTypeFilterOption(Rect rect, string label, bool selected)
        {
            return WorkflowUiStyle.Button(
                rect,
                (selected ? "✓ " : string.Empty) + label,
                selected ? WorkflowButtonStyle.ActiveTab : WorkflowButtonStyle.Quiet);
        }

        private static void ToggleCloudListTypeMask(int bit)
        {
            int current = NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask);
            int next = current == CloudListTypeAll ? bit : current ^ bit;
            SetCloudListTypeMask(next == 0 ? CloudListTypeAll : next);
        }

        private static void SetCloudListTypeMask(int mask)
        {
            AutoTranslatorSettings.CloudListTranslationTypeMask = NormalizeCloudListTypeMask(mask);
            _cachedCloudDisplayMods = null;
            _cachedOwnCloudRecords = null;
            AutoTranslatorSettings.SelectedCloudVersion.Clear();
            AutoTranslatorSettings.mainScrollPos = Vector2.zero;
        }

        private static int NormalizeCloudListTypeMask(int mask)
        {
            int normalized = mask & CloudListTypeAll;
            return normalized == 0 ? CloudListTypeAll : normalized;
        }

        private static bool CloudRecordMatchesListTypeFilter(CloudModRecord record)
        {
            if (record == null) return false;
            int recordMask;
            if (string.Equals(record.TranslationType, "Official_Group", StringComparison.OrdinalIgnoreCase))
                recordMask = CloudListTypeTranslationGroup;
            else if (string.Equals(record.TranslationType, "Manual", StringComparison.OrdinalIgnoreCase))
                recordMask = CloudListTypeHumanCurated;
            else if (string.Equals(record.TranslationType, "AI_Auto", StringComparison.OrdinalIgnoreCase))
                recordMask = CloudListTypeAi;
            else
                return false;

            return (NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask) & recordMask) != 0;
        }

        private static string GetCloudListTypeFilterLabel()
        {
            int mask = NormalizeCloudListTypeMask(AutoTranslatorSettings.CloudListTranslationTypeMask);
            if (mask == CloudListTypeAll) return WfText("全部线上译文", "All online translations");

            List<string> labels = new List<string>();
            if ((mask & CloudListTypeTranslationGroup) != 0)
                labels.Add(WfText("汉化组精翻", "Translation group"));
            if ((mask & CloudListTypeHumanCurated) != 0)
                labels.Add(WfText("人工精翻", "Human-curated"));
            if ((mask & CloudListTypeAi) != 0)
                labels.Add(WfText("AI 译文", "AI"));
            return WfText("线上译文：", "Online: ") + string.Join("、", labels);
        }

        // 這個方法負責繪製 上傳TypeOption 介面。
        // EN: This method draws upload type option.
        private static bool DrawUploadTypeOption(Rect rect, string label, bool selected)
        {
            Color oldColor = GUI.color;
            TextAnchor oldAnchor = Text.Anchor;
            bool oldWordWrap = Text.WordWrap;

            if (selected)
            {
                Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Selection);
            }
            else if (Mouse.IsOver(rect))
            {
                Widgets.DrawHighlight(rect);
            }

            GUI.color = selected ? new Color(0.75f, 1f, 0.75f) : new Color(0.75f, 0.75f, 0.75f);
            WorkflowUiStyle.DrawBorder(rect, selected
                ? WorkflowUiStyle.GoodText
                : new Color(0.28f, 0.31f, 0.33f));
            GUI.color = Color.white;

            const float radioSize = 24f;
            float radioY = rect.y + ((rect.height - radioSize) / 2f);
            bool clicked = Widgets.RadioButton(new Vector2(rect.x + 6f, radioY), selected, false) || Widgets.ButtonInvisible(rect);

            Rect labelRect = new Rect(rect.x + 36f, rect.y, rect.width - 40f, rect.height);
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.WordWrap = false;
            Widgets.Label(labelRect, label);
            Text.WordWrap = oldWordWrap;
            Text.Anchor = oldAnchor;
            GUI.color = oldColor;

            return clicked && !selected;
        }

        // 這個方法負責建立 雲端Lookup 所需資料。
        // EN: This method builds cloud lookup.
        private Dictionary<string, List<CloudModRecord>> BuildCloudLookup(string targetLangFolder)
        {


            if (_cachedCloudLookup == null ||
                _lastCloudRegistryCount != AutoTranslatorSettings.CloudRegistry.Count ||
                _lastCloudRegistryGeneration != AutoTranslatorSettings.CloudFetchGeneration ||
                _lastCloudLangFolder != targetLangFolder)
            {
                _cachedCloudLookup = new Dictionary<string, List<CloudModRecord>>(StringComparer.OrdinalIgnoreCase);
                foreach (var record in AutoTranslatorSettings.CloudRegistry)
                {
                    if (record.Language == targetLangFolder)
                    {
                        if (!_cachedCloudLookup.ContainsKey(record.PackageId))
                        {
                            _cachedCloudLookup[record.PackageId] = new List<CloudModRecord>();
                        }
                        _cachedCloudLookup[record.PackageId].Add(record);
                    }
                }


                foreach (var key in _cachedCloudLookup.Keys.ToList())
                {
                    _cachedCloudLookup[key] = _cachedCloudLookup[key]
                        .OrderByDescending(GetBatchRecordPriority)
                        .ThenByDescending(GetBatchRecordUpdatedAt)
                        .ToList();
                }

                _lastCloudRegistryCount = AutoTranslatorSettings.CloudRegistry.Count;
                _lastCloudRegistryGeneration = AutoTranslatorSettings.CloudFetchGeneration;
                _lastCloudLangFolder = targetLangFolder;
            }
            var cloudLookup = _cachedCloudLookup;
            return _cachedCloudLookup;
        }

        // 這個方法負責繪製 雲端模組Row 介面。
        // EN: This method draws cloud mod row.
        private void DrawCloudModRow(ModMetaData mod, Rect rowRect, Dictionary<string, List<CloudModRecord>> cloudLookup,
            string targetLangFolder, TargetLanguage targetLanguage)
        {
                Widgets.DrawHighlightIfMouseover(rowRect);
                bool isOfficialGamePackage = AutoTranslatorScanner.IsOfficialBaseGameOrDlcPackage(mod.PackageId);
                bool downloadBlacklisted = AutoTranslatorMod.Settings.IsCloudDownloadBlacklisted(mod.PackageId);


                List<CloudModRecord> allVersions;
                if (cloudLookup.TryGetValue(mod.PackageId, out var foundList))
                {
                    allVersions = foundList.Where(CloudRecordMatchesListTypeFilter).ToList();
                }
                else
                {
                    allVersions = EmptyCloudRecords;
                }

                AutoTranslatorSettings.SelectedCloudVersion.TryGetValue(mod.PackageId, out CloudModRecord cloudRecord);

                if (cloudRecord == null || !allVersions.Any(v => v.RecordId == cloudRecord.RecordId))
                {
                    cloudRecord = allVersions.FirstOrDefault();
                    if (cloudRecord != null)
                    {
                        AutoTranslatorSettings.SelectedCloudVersion[mod.PackageId] = cloudRecord;
                    }
                    else
                    {
                        AutoTranslatorSettings.SelectedCloudVersion.Remove(mod.PackageId);
                    }
                }

                string statusText = "";
                Color statusColor = Color.white;
                bool canDownload = false;

                if (cloudRecord == null)
                {
                    int singleCount = isOfficialGamePackage
                        ? GetCachedSingleCorrectionCount(mod.PackageId, targetLangFolder)
                        : 0;
                    if (singleCount > 0)
                    {
                        statusText = "ATC_Corrections_StatusCount".Translate(singleCount).ToString();
                        statusColor = new Color(0.75f, 0.95f, 1f);
                    }
                    else if (singleCount == 0)
                    {
                        statusText = isOfficialGamePackage ? "ATC_Corrections_StatusOfficial".Translate().ToString() : "ATC_Cloud_Status_NoCloud".Translate().ToString();
                        statusColor = isOfficialGamePackage ? new Color(0.75f, 0.75f, 0.75f) : Color.gray;
                    }
                    else
                    {
                        statusText = "ATC_Corrections_StatusChecking".Translate().ToString();
                        statusColor = new Color(0.75f, 0.75f, 0.75f);
                    }
                }
                else if (IsTranslationGroupCloudRecord(cloudRecord))
                {
                    statusText = "ATC_Cloud_Status_Official".Translate();
                    statusColor = new Color(1f, 0.8f, 0.2f);
                    canDownload = true;
                }
                else if (string.Equals(cloudRecord.TranslationType, "Manual", StringComparison.OrdinalIgnoreCase))
                {
                    statusText = "ATC_Cloud_Status_Manual".Translate();
                    statusColor = new Color(0.4f, 1f, 0.4f);
                    canDownload = true;
                }
                else if (IsLegacyUntaggedCloudAiRecord(cloudRecord))
                {
                    statusText = "ATC_Cloud_Status_LegacyAI".Translate();
                    statusColor = new Color(0.8f, 0.75f, 0.55f);
                    canDownload = true;
                }
                else
                {
                    statusText = "🔵 " + "ATC_Type_AI".Translate();
                    statusColor = new Color(0.4f, 0.8f, 1f);
                    canDownload = true;
                }

                if (cloudRecord != null && cloudRecord.IsVerified)
                    statusText += WfText(" · 已审核", " · Verified");

                if (downloadBlacklisted)
                {
                    statusText = "ATC_Blacklist_DownloadBlockedStatus".Translate().ToString();
                    statusColor = new Color(0.8f, 0.55f, 0.55f);
                    canDownload = false;
                }


                Text.Font = GameFont.Small;
                float cursorX = rowRect.xMax - 5f;

                const float actionGap = 8f;
                string detailsLabel = WfText("详情", "Details");
                float detailsWidth = Mathf.Max(85f, WorkflowUiStyle.ButtonWidth(detailsLabel, GameFont.Tiny));
                cursorX -= detailsWidth;
                Rect detailsBtn = new Rect(cursorX, rowRect.y + 5f, detailsWidth, 30f);
                if (WorkflowUiStyle.Button(detailsBtn, detailsLabel,
                        WorkflowButtonStyle.Quiet, true, GameFont.Tiny))
                {
                    OpenCloudRowDetails(mod, targetLangFolder, cloudRecord, isOfficialGamePackage);
                }
                cursorX -= actionGap;

                if (!isOfficialGamePackage && canDownload)
                {
                    string downloadLabel = "ATC_Cloud_Btn_Download".Translate().ToString();
                    float dlWidth = Mathf.Max(80f, WorkflowUiStyle.ButtonWidth(downloadLabel, GameFont.Tiny));
                    cursorX -= dlWidth;
                    Rect downloadBtn = new Rect(cursorX, rowRect.y + 5f, dlWidth, 30f);
                    GUI.color = new Color(0.6f, 1f, 0.6f);
                    if (WorkflowUiStyle.Button(downloadBtn, downloadLabel,
                            WorkflowButtonStyle.Primary, !AutoTranslatorSettings.IsRunning, GameFont.Tiny))
                    {
                        CloudModRecord targetRecord = cloudRecord;
                        string targetLanguageLabel = GetLangLabel(targetLanguage);
                        string message = WfText(
                            "即将从公共云端下载译文，并替换该 Mod 在 ATC 生成包中的现有本地译文文件。\n\n" +
                            "Mod：" + mod.Name + "\n" +
                            "云端来源：" + GetCloudTranslationTypeLabel(targetRecord) + "\n" +
                            "云端版本：v" + targetRecord.LatestVersion + "\n" +
                            "目标语言：" + targetLanguageLabel + "（" + targetLangFolder + "）\n\n" +
                            "通过译文编辑器保存、已记录到 V4 数据库的“手动翻译”会在下载后重新恢复。" +
                            "直接修改 XML 但尚未点击“刷新状态”的内容可能被覆盖。\n\n" +
                            "建议先返回翻译工作台刷新状态。是否仍要开始下载？",
                            "Cloud translations will replace the existing local translation files for this mod in the ATC generated pack.\n\n" +
                            "Mod: " + mod.Name + "\n" +
                            "Cloud source: " + GetCloudTranslationTypeLabel(targetRecord) + "\n" +
                            "Cloud version: v" + targetRecord.LatestVersion + "\n" +
                            "Target language: " + targetLanguageLabel + " (" + targetLangFolder + ")\n\n" +
                            "Manual translations saved through the translation editor and recorded in the V4 database will be restored after download. " +
                            "Direct XML edits that have not been synchronized with Refresh Status may be overwritten.\n\n" +
                            "Refreshing status in Translation Workbench first is recommended. Start download anyway?");
                        Find.WindowStack.Add(new Window_AtcDialog(
                            message,
                            WfText("确认下载", "Download"),
                            () => StartPreparedBatchDownload(
                                new List<BatchDownloadItem>
                                {
                                    new BatchDownloadItem
                                    {
                                        PackageId = mod.PackageId,
                                        DisplayName = mod.Name,
                                        Record = targetRecord
                                    }
                                },
                                targetLanguage),
                            WfText("取消", "Cancel"),
                            null,
                            WfText("确认云端下载", "Confirm cloud download")));
                    }
                    GUI.color = Color.white;
                    cursorX -= actionGap;
                }


                if (cloudRecord != null)
                {
                    string versionLabel = WfText("版本", "Version");
                    string versionValue = "v" + cloudRecord.LatestVersion;
                    float versionLabelWidth = Mathf.Max(40f, WorkflowUiStyle.ButtonWidth(versionLabel, GameFont.Tiny) - 16f);
                    float dropWidth = versionLabelWidth + Mathf.Max(95f,
                        WorkflowUiStyle.ButtonWidth(versionValue + "  ▾", GameFont.Tiny));
                    cursorX -= dropWidth;
                    Rect verDropRect = new Rect(cursorX, rowRect.y + 5f, dropWidth, 30f);

                    string mergedTag = cloudRecord.IsSmartMerged ? "ATC_Cloud_SmartMerged".Translate().ToString() : "";


                    string currentLocType = GetCloudTranslationTypeLabel(cloudRecord);

                    string verLabel = $"v{cloudRecord.LatestVersion} ({currentLocType}){mergedTag}";

                    if (WorkflowUiStyle.LabeledDropdown(verDropRect, versionLabel,
                            versionValue, versionLabelWidth, font: GameFont.Tiny))
                    {
                        List<FloatMenuOption> verOptions = new List<FloatMenuOption>();
                        foreach (var v in allVersions)
                        {
                            string mTag = v.IsSmartMerged ? "ATC_Cloud_SmartMerged".Translate().ToString() : "";
                            string vLocType = GetCloudTranslationTypeLabel(v);
                            string uploader = string.IsNullOrWhiteSpace(v.Author)
                                ? WfText("未知", "Unknown")
                                : v.Author.Trim();

                            string optLabel = $"v{v.LatestVersion} ({vLocType}){mTag} · " +
                                WfText("上传者：", "Uploader: ") + uploader +
                                $" · {v.LastUpdated:yyyy-MM-dd}";
                            verOptions.Add(new FloatMenuOption(optLabel, () => { AutoTranslatorSettings.SelectedCloudVersion[mod.PackageId] = v; }));
                        }
                        Find.WindowStack.Add(new FloatMenu(verOptions));
                    }
                    if (Mouse.IsOver(verDropRect))
                    {
                        string yesStr = "ATC_Cloud_YesWithCount".Translate(cloudRecord.MergedAiCount);
                        string noStr = "ATC_Cloud_No".Translate();
                        string mergeStatus = cloudRecord.IsSmartMerged ? yesStr : noStr;
                        string logDisplay = string.IsNullOrWhiteSpace(cloudRecord.UpdateLog) ? "ATC_Cloud_NoLog".Translate().ToString() : cloudRecord.UpdateLog;


                        string currentUploader = string.IsNullOrWhiteSpace(cloudRecord.Author)
                            ? WfText("未知", "Unknown")
                            : cloudRecord.Author.Trim();
                        string tipStr = verLabel + "\n" + WfText("上传者：", "Uploader: ") + currentUploader + "\n" +
                                        "ATC_Cloud_UploadDate".Translate(cloudRecord.LastUpdated.ToString("yyyy-MM-dd HH:mm")) + "\n" +
                                        "ATC_Cloud_TransType".Translate(currentLocType) + "\n" +
                                        "ATC_Cloud_IsSmartMerged".Translate(mergeStatus) + "\n" +
                                        "📜 " + "ATC_Cloud_LogTitle".Translate() + ": " + logDisplay;
                        if (IsLegacyUntaggedCloudAiRecord(cloudRecord))
                        {
                            tipStr += "\n" + "ATC_Cloud_LegacyAiTooltip".Translate();
                        }
                        TooltipHandler.TipRegion(verDropRect, tipStr);
                    }
                }

                float leftSpace = cursorX - rowRect.x - 10f;
                Rect nameRect = new Rect(rowRect.x + 5f, rowRect.y + 2f, leftSpace, 20f);
                Rect statusRect = new Rect(rowRect.x + 5f, rowRect.y + 22f, leftSpace, 18f);

                Text.Font = GameFont.Small;


                Text.WordWrap = false;
                Widgets.Label(nameRect, mod.Name);
                Text.WordWrap = true;

                if (Mouse.IsOver(nameRect))
                {
                    TooltipHandler.TipRegion(nameRect, mod.Name);
                }

                if (statusRect.width > 0f && _cloudDownloadedLanguage == targetLangFolder &&
                    _cloudDownloadedPackages.Contains(mod.PackageId))
                {
                    string downloadedLabel = "✓ " + "ATC_Cloud_Status_Downloaded".Translate();
                    float labelWidth = Mathf.Min(statusRect.width,
                        WorkflowUiStyle.ButtonWidth(downloadedLabel, GameFont.Tiny) - 16f);
                    GUI.color = WorkflowUiStyle.GoodText;
                    WorkflowUiStyle.SingleLineLabel(new Rect(statusRect.x, statusRect.y, labelWidth, statusRect.height),
                        downloadedLabel, GameFont.Tiny);
                    statusRect.xMin += labelWidth;
                }

                GUI.color = statusColor;
                WorkflowUiStyle.SingleLineLabel(statusRect, statusText, GameFont.Tiny);
                GUI.color = Color.white;
        }

        private void OpenCloudRowDetails(
            ModMetaData mod,
            string targetLangFolder,
            CloudModRecord cloudRecord,
            bool isOfficialGamePackage)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>
            {
                new FloatMenuOption(WfText("查看纠错记录", "View corrections"), () =>
                    Find.WindowStack.Add(new Window_AppliedCorrections(mod, targetLangFolder)))
            };

            if (!isOfficialGamePackage)
            {
                bool downloadBlocked = Settings.IsCloudDownloadBlacklisted(mod.PackageId);
                options.Add(new FloatMenuOption(
                    downloadBlocked
                        ? WfText("移出云端下载排除列表", "Allow cloud downloads")
                        : WfText("加入云端下载排除列表", "Exclude from cloud downloads"),
                    () =>
                    {
                        Settings.SetCloudDownloadBlacklisted(mod.PackageId, !downloadBlocked);
                        WriteSettings();
                    }));

                options.Add(new FloatMenuOption(WfText("打开贡献工作区", "Open contribution workspace"), () =>
                {
                    string packPath = AutoTranslatorScanner.GetLocalPackPath();
                    string workspaceDir = Path.Combine(packPath, "Upload_Workspace", mod.PackageId, targetLangFolder);
                    DesktopFileOpener.OpenFolder(workspaceDir, createIfMissing: true);
                }));

                options.Add(new FloatMenuOption(WfText("贡献这个 Mod 的译文", "Contribute this mod"), () =>
                {
                    string packPath = AutoTranslatorScanner.GetLocalPackPath();
                    string workspaceDir = Path.Combine(packPath, "Upload_Workspace", mod.PackageId, targetLangFolder);
                    string liveLangDir = Path.Combine(packPath, "Languages", targetLangFolder);
                    bool useWorkspace = Directory.Exists(workspaceDir) &&
                        AutoTranslatorScanner.GetXmlFilesForTranslationCache(
                            workspaceDir, SearchOption.AllDirectories).Count > 0;
                    string sourceDir = useWorkspace ? workspaceDir : liveLangDir;
                    Find.WindowStack.Add(new Window_UploadPreview(
                        mod, targetLangFolder, sourceDir, mod.Name));
                }));

                if (!string.IsNullOrWhiteSpace(Settings.CloudAdminToken) && cloudRecord != null)
                {
                    options.Add(new FloatMenuOption(WfText("删除云端版本…", "Delete cloud version…"),
                        string.IsNullOrEmpty(AutoTranslatorSettings.CloudUploadTarget)
                            ? (Action)(() => ConfirmCloudRecordDeletion(cloudRecord, targetLangFolder, mod.Name))
                            : null));
                }
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void ConfirmCloudRecordDeletion(CloudModRecord record, string targetLangFolder, string displayName)
        {
            string version = "v" + record.LatestVersion;
            Find.WindowStack.Add(new Window_AtcDialog(
                WfText($"删除 {displayName} 的云端译文 {version}（{targetLangFolder}）？",
                    $"Delete the cloud translation {version} ({targetLangFolder}) for {displayName}?"),
                WfText("删除版本", "Delete version"), () =>
                {
                    string token = Settings.CloudAdminToken;
                    if (string.IsNullOrWhiteSpace(token) ||
                        !string.IsNullOrEmpty(AutoTranslatorSettings.CloudUploadTarget)) return;
                    AutoTranslatorSettings.CloudUploadTarget = record.PackageId + "_" + record.RecordId + "_del";
                    Task.Run(async () =>
                    {
                        bool success = await AutoTranslatorCloudClient.DeleteCloudRecordAsync(
                            record.PackageId, targetLangFolder, record.RecordId, token);
                        ATC_Dispatcher.RunOnMainThread(() =>
                        {
                            AutoTranslatorSettings.CloudUploadTarget = string.Empty;
                            if (success) AutoTranslatorSettings.HasFetchedCloudThisSession = false;
                            Messages.Message((success ? "ATC_Msg_DeleteCloudSuccess" : "ATC_Msg_DeleteCloudFailed")
                                    .Translate(displayName),
                                success ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                        });
                    });
                }, WfText("取消", "Cancel"), buttonADestructive: true));
        }

        private void DrawOwnCloudRecordRow(CloudModRecord record, Rect rowRect, Dictionary<string, List<CloudModRecord>> cloudLookup,
            string targetLangFolder, TargetLanguage targetLanguage)
        {
            if (record == null) return;

            ModMetaData localMod = null;
            GetCloudLocalModMap().TryGetValue(record.PackageId ?? "", out localMod);

            if (localMod != null)
            {
                AutoTranslatorSettings.SelectedCloudVersion[localMod.PackageId] = record;
                DrawCloudModRow(localMod, rowRect, cloudLookup, targetLangFolder, targetLanguage);
                return;
            }

            Widgets.DrawHighlightIfMouseover(rowRect);

            float cursorX = rowRect.xMax - 5f;
            if (!string.IsNullOrEmpty(Settings.CloudAdminToken))
            {
                string deleteLabel = WfText("删除云端版本…", "Delete cloud version…");
                string deleteKey = record.PackageId + "_" + record.RecordId + "_del";
                bool deleting = AutoTranslatorSettings.CloudUploadTarget == deleteKey;
                float buttonWidth = WorkflowUiStyle.ButtonWidth(deleteLabel, GameFont.Tiny);
                cursorX -= buttonWidth;
                Rect deleteCloudBtn = new Rect(cursorX, rowRect.y + 5f, buttonWidth, 30f);
                if (WorkflowUiStyle.Button(deleteCloudBtn,
                        deleting ? WfText("删除中…", "Deleting…") : deleteLabel,
                        WorkflowButtonStyle.Stop, string.IsNullOrEmpty(AutoTranslatorSettings.CloudUploadTarget), GameFont.Tiny))
                {
                    string displayName = string.IsNullOrWhiteSpace(record.ModName) ? record.PackageId : record.ModName;
                    ConfirmCloudRecordDeletion(record, targetLangFolder, displayName);
                }
                cursorX -= 5f;
            }

            float leftSpace = cursorX - rowRect.x - 10f;
            Rect nameRect = new Rect(rowRect.x + 5f, rowRect.y + 2f, leftSpace, 20f);
            Rect statusRect = new Rect(rowRect.x + 5f, rowRect.y + 22f, leftSpace, 18f);

            string display = string.IsNullOrWhiteSpace(record.ModName) ? record.PackageId : record.ModName;
            string currentLocType = GetCloudTranslationTypeLabel(record);

            Text.Font = GameFont.Small;
            Text.WordWrap = false;
            Widgets.Label(nameRect, display);
            Text.WordWrap = true;
            if (Mouse.IsOver(nameRect))
            {
                TooltipHandler.TipRegion(nameRect, display + "\n" + record.PackageId);
            }

            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.8f, 0.8f, 0.8f);
            Widgets.Label(statusRect, "ATC_Cloud_Status_NotInstalled".Translate(record.LastUpdated.ToString("yyyy-MM-dd HH:mm"), currentLocType));
            GUI.color = Color.white;
        }

        private static Dictionary<string, ModMetaData> GetCloudLocalModMap()
        {
            List<ModMetaData> validMods = GetValidModsCached() ?? new List<ModMetaData>();
            if (_cachedCloudLocalModMap != null &&
                _cachedCloudLocalModMapCount == validMods.Count &&
                _cachedCloudLocalModMapVersion == ValidModsCacheVersion)
            {
                return _cachedCloudLocalModMap;
            }

            var map = new Dictionary<string, ModMetaData>(StringComparer.OrdinalIgnoreCase);
            foreach (ModMetaData mod in validMods)
            {
                if (mod == null || string.IsNullOrEmpty(mod.PackageId)) continue;
                if (!map.ContainsKey(mod.PackageId)) map.Add(mod.PackageId, mod);
            }

            _cachedCloudLocalModMap = map;
            _cachedCloudLocalModMapCount = validMods.Count;
            _cachedCloudLocalModMapVersion = ValidModsCacheVersion;
            return _cachedCloudLocalModMap;
        }

        private static string GetCloudTranslationTypeLabel(CloudModRecord record)
        {
            if (IsLegacyUntaggedCloudAiRecord(record)) return "ATC_Type_LegacyAI".Translate();
            return GetCloudTranslationTypeLabel(record != null ? record.TranslationType : null);
        }

        private static string GetCloudTranslationTypeLabel(string type)
        {
            if (type == "Official_Group") return "ATC_Type_Official".Translate();
            if (type == "Manual") return WfText("人工精翻", "Human-curated");
            if (type == "AI_Auto") return "ATC_Type_AI".Translate();
            return type ?? "";
        }

        private static int GetCachedSingleCorrectionCount(string packageId, string targetLangFolder)
        {
            if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(targetLangFolder)) return 0;
            string cacheKey = packageId.ToLowerInvariant() + "|" + targetLangFolder;
            if (_singleCorrectionCountCache.TryGetValue(cacheKey, out int cached)) return cached;

            if (_singleCorrectionCountFetchInFlight.Add(cacheKey))
            {
                Task.Run(async () =>
                {
                    int count = 0;
                    try
                    {
                        List<AppliedTranslationCorrection> corrections =
                            await AutoTranslatorCloudClient.FetchAppliedCorrectionsAsync(packageId, targetLangFolder);
                        count = corrections != null ? corrections.Count : 0;
                    }
                    catch { }

                    ATC_Dispatcher.RunOnMainThread(() =>
                    {
                        _singleCorrectionCountCache[cacheKey] = count;
                        _singleCorrectionCountFetchInFlight.Remove(cacheKey);
                    });
                });
            }

            return -1;
        }

        private static bool IsLegacyUntaggedCloudAiRecord(CloudModRecord record)
        {
            if (record == null) return false;
            if (!string.Equals(record.TranslationType, "AI_Auto", StringComparison.OrdinalIgnoreCase)) return false;
            if (record.TranslationSourceSchemaVersion > 0) return false;

            string sourceKind = !string.IsNullOrWhiteSpace(record.TranslationSourceKind)
                ? record.TranslationSourceKind
                : record.SourceKind;
            return string.IsNullOrWhiteSpace(sourceKind);
        }
    }
}
