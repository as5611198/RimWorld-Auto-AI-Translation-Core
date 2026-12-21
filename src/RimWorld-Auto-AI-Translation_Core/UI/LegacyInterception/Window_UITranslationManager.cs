// Restored from 2ab909dfbc3bdd6b7bf30eb2822e344401b86f7f; isolated legacy UI interception mode.
using RimWorld;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core.LegacyInterception
{
    public sealed class Window_UITranslationManager : Window
    {
        private const float RowHeight = 54f;
        private const float ButtonHeight = 35f;
        private const float ButtonGap = 10f;
        private enum EntryStatus { All, Translated, Pending, Ignored, NoTranslationNeeded }

        private List<UITranslationManagedEntry> _allEntries = new List<UITranslationManagedEntry>();
        private List<UITranslationManagedEntry> _displayEntries = new List<UITranslationManagedEntry>();
        private Vector2 _scrollPosition = Vector2.zero;
        private string _searchText = string.Empty;
        private string _packageFilter = string.Empty;
        private EntryStatus _statusFilter;
        private UITranslationManagedEntry _selected;
        private string _translationDraft = string.Empty;
        private CancellationTokenSource _translationRequest;
        private bool _closed;

        public override Vector2 InitialSize => new Vector2(1080f, 760f);

        public Window_UITranslationManager()
        {
            UIInterceptionModeController.EnsureLegacyDataInitialized();
            doCloseX = true;
            forcePause = true;
            absorbInputAroundWindow = true;
            RefreshEntries();
        }

        public override void PostClose()
        {
            _closed = true;
            CancelDraftTranslation();
            base.PostClose();
            UIInterceptor.FlushCache();
            LoadedModManager.GetMod<AutoTranslatorMod>()?.WriteSettings();
        }

        public override void DoWindowContents(Rect inRect)
        {
            bool previousBypass = Patch_GUI_Label_GUIContent.BypassInterceptor;
            Patch_GUI_Label_GUIContent.BypassInterceptor = true;
            try
            {
                DrawHeader(inRect);
                float leftWidth = Mathf.Min(510f, inRect.width * 0.49f);
                DrawEntryList(new Rect(0f, 88f, leftWidth, inRect.height - 136f));
                DrawEditor(new Rect(leftWidth + 18f, 88f, inRect.width - leftWidth - 18f, inRect.height - 136f));

                float footerY = inRect.height - ButtonHeight - 5f;
                Rect folderRect = new Rect(0f, footerY, 180f, ButtonHeight);
                if (WorkflowUiStyle.Button(folderRect, "ATC_UIManager_OpenFolder".Translate())) OpenCacheFolder();

                Rect refreshRect = new Rect(folderRect.xMax + ButtonGap, footerY, 150f, ButtonHeight);
                if (WorkflowUiStyle.Button(refreshRect, "ATC_UIManager_Refresh".Translate())) RefreshEntries();

                Rect closeRect = new Rect(inRect.width - 140f, footerY, 140f, ButtonHeight);
                if (WorkflowUiStyle.Button(closeRect, "ATC_ContactAuthor_Close".Translate())) Close();
            }
            finally
            {
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                Patch_GUI_Label_GUIContent.BypassInterceptor = previousBypass;
            }
        }

        private void DrawHeader(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), "ATC_UIManager_Title".Translate());
            Text.Font = GameFont.Small;

            Rect searchRect = new Rect(0f, 42f, inRect.width * 0.43f, 32f);
            string nextSearch = Widgets.TextField(searchRect, _searchText ?? string.Empty);
            if (!string.Equals(nextSearch, _searchText, StringComparison.Ordinal))
            {
                _searchText = nextSearch;
                RebuildDisplayEntries();
            }
            if (string.IsNullOrEmpty(_searchText))
            {
                GUI.color = Color.gray;
                Widgets.Label(new Rect(searchRect.x + 6f, searchRect.y + 3f, searchRect.width - 12f, searchRect.height), "ATC_UIManager_Search".Translate());
                GUI.color = Color.white;
            }

            float statusWidth = Mathf.Min(240f, inRect.width * 0.24f);
            Rect statusRect = new Rect(inRect.width - statusWidth, searchRect.y, statusWidth, searchRect.height);
            float packageX = searchRect.xMax + ButtonGap;
            Rect packageRect = new Rect(packageX, searchRect.y, Mathf.Max(0f, statusRect.x - packageX - ButtonGap), searchRect.height);
            string packageLabel = string.IsNullOrWhiteSpace(_packageFilter)
                ? "ATC_UIManager_AllMods".Translate().ToString()
                : GetPackageDisplayName(_packageFilter);
            if (WorkflowUiStyle.LabeledDropdown(packageRect,
                    AutoTranslatorMod.WfText("来源 Mod", "Source Mod"), packageLabel, Mathf.Min(100f, packageRect.width * 0.4f)))
                ShowPackageFilterMenu();
            TooltipHandler.TipRegion(packageRect, packageLabel);

            string statusCaption = "ATC_UIManager_StatusFilter".Translate();
            string statusLabel = GetStatusLabel(_statusFilter);
            if (WorkflowUiStyle.LabeledDropdown(statusRect, statusCaption, statusLabel,
                    Mathf.Min(WorkflowUiStyle.ButtonWidth(statusCaption), statusRect.width * 0.42f)))
                ShowStatusFilterMenu();
            TooltipHandler.TipRegion(statusRect, statusLabel);
        }

        private void DrawEntryList(Rect outRect)
        {
            Widgets.DrawBox(outRect, 1);
            Rect inner = outRect.ContractedBy(4f);
            Rect viewRect = new Rect(0f, 0f, inner.width - 18f, Math.Max(inner.height, _displayEntries.Count * RowHeight));
            Widgets.BeginScrollView(inner, ref _scrollPosition, viewRect);
            int first = Mathf.Max(0, Mathf.FloorToInt(_scrollPosition.y / RowHeight) - 1);
            int last = Mathf.Min(_displayEntries.Count - 1, Mathf.CeilToInt((_scrollPosition.y + inner.height) / RowHeight) + 1);
            for (int index = first; index <= last; index++)
            {
                UITranslationManagedEntry entry = _displayEntries[index];
                Rect row = new Rect(0f, index * RowHeight, viewRect.width, RowHeight);
                if (_selected != null && string.Equals(_selected.Original, entry.Original, StringComparison.Ordinal))
                    Widgets.DrawHighlightSelected(row);
                else
                    Widgets.DrawHighlightIfMouseover(row);

                string status = GetStatusLabel(GetEntryStatus(entry));
                string packageId = string.IsNullOrWhiteSpace(entry.PackageId)
                    ? "ATC_UIManager_UnknownMod".Translate().ToString()
                    : entry.PackageId;
                Rect labelRect = row.ContractedBy(5f);
                string statusColor = entry.IsIgnored ? "#FFFFFF" : "#888888";
                Widgets.Label(labelRect, Compact(entry.Original, 68) + "\n<size=10><color=#888888>" +
                    Compact(packageId, 42) + " | </color><color=" + statusColor + ">" + status + "</color></size>");
                if (Widgets.ButtonInvisible(row)) SelectEntry(entry);
                Widgets.DrawLineHorizontal(row.x, row.yMax - 1f, row.width);
            }
            if (_displayEntries.Count == 0)
                Widgets.Label(new Rect(6f, 6f, viewRect.width - 12f, 30f), "ATC_UIManager_NoMatchingEntries".Translate());
            Widgets.EndScrollView();
        }

        private void DrawEditor(Rect rect)
        {
            Widgets.DrawBox(rect, 1);
            Rect content = rect.ContractedBy(10f);
            if (_selected == null)
            {
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(content, "ATC_UIManager_SelectEntry".Translate());
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
                return;
            }

            float y = content.y;
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(content.x, y, content.width, 22f), "ATC_UIManager_Original".Translate());
            GUI.color = Color.white;
            y += 22f;
            Rect originalRect = new Rect(content.x, y, content.width, 94f);
            Widgets.DrawBoxSolid(originalRect, new Color(0.08f, 0.08f, 0.08f, 0.45f));
            Text.Font = GameFont.Small;
            Widgets.Label(originalRect.ContractedBy(6f), _selected.Original ?? string.Empty);
            Text.Font = GameFont.Tiny;
            y += 104f;

            GUI.color = Color.gray;
            Widgets.Label(new Rect(content.x, y, content.width, 22f), "ATC_UIManager_Translation".Translate());
            GUI.color = Color.white;
            y += 22f;
            _translationDraft = WorkflowTextInput.Area(new Rect(content.x, y, content.width, 132f), _translationDraft ?? string.Empty);
            y += 142f;
            Text.Font = GameFont.Small;

            string packageId = _selected.PackageId;
            Widgets.Label(new Rect(content.x, y, content.width, 28f), "ATC_UIManager_SourceMod".Translate(
                string.IsNullOrWhiteSpace(packageId) ? "ATC_UIManager_UnknownMod".Translate().ToString() : GetPackageDisplayName(packageId)));
            y += 34f;

            string entryStatusCaption = "ATC_UIManager_StatusFilter".Translate();
            Rect entryStatusRect = new Rect(content.x, y, content.width, ButtonHeight + 4f);
            if (WorkflowUiStyle.LabeledDropdown(entryStatusRect, entryStatusCaption,
                    GetStatusLabel(GetEntryStatus(_selected)), WorkflowUiStyle.ButtonWidth(entryStatusCaption),
                    maximumControlWidth: 180f))
                ShowEntryStatusMenu(_selected);
            TooltipHandler.TipRegion(entryStatusRect, AutoTranslatorMod.WfText(
                "只修改当前这条文字的状态。", "Change the status of the selected text only."));
            y += ButtonHeight + 8f;

            if (!string.IsNullOrWhiteSpace(packageId))
            {
                bool blocked = AutoTranslatorMod.Settings.IsUiTranslationModBlacklisted(packageId);
                if (DrawTranslationToggle(new Rect(content.x, y, content.width, ButtonHeight),
                        "ATC_UIManager_BlockMod".Translate(), "ATC_UIManager_ModBlocked".Translate(),
                        blocked, "ATC_UIManager_BlockModTip".Translate()))
                {
                    AutoTranslatorMod.Settings.SetUiTranslationModBlacklisted(packageId, !blocked);
                    LoadedModManager.GetMod<AutoTranslatorMod>()?.WriteSettings();
                    if (blocked && UIInterceptionModeController.LegacyEnabled &&
                        AutoTranslatorMod.Settings.EnableUINewTranslation)
                        TranslateModEntries(packageId);
                }
            }

            float buttonWidth = Mathf.Clamp((content.width - ButtonGap * 2f) / 3f, 0f, 150f);
            Rect translateRect = new Rect(content.x, content.yMax - ButtonHeight - 5f, buttonWidth, ButtonHeight);
            bool translating = _translationRequest != null;
            bool modelReady = AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Precision);
            if (WorkflowUiStyle.Button(translateRect,
                    translating ? AutoTranslatorMod.WfText("翻译中…", "Translating…") : AutoTranslatorMod.WfText("AI 翻译", "AI translate"),
                    WorkflowButtonStyle.Quiet, !translating && modelReady && !AutoTranslatorSettings.IsCancellationRequested))
                TranslateSelectedEntry();
            TooltipHandler.TipRegion(translateRect, !modelReady
                ? AutoTranslatorMod.WfText("未配置大模型", "No language model configured")
                : AutoTranslatorSettings.IsCancellationRequested
                    ? AutoTranslatorMod.WfText("翻译已停止，请先恢复翻译。", "Translation is stopped. Resume it first.")
                    : AutoTranslatorMod.WfText("翻译选中的原文，成功后自动保存。", "Translate the selected text and save it automatically."));

            Rect saveRect = new Rect(translateRect.xMax + ButtonGap, translateRect.y, buttonWidth, ButtonHeight);
            if (WorkflowUiStyle.Button(saveRect, "ATC_UIManager_Save".Translate(),
                    WorkflowButtonStyle.Primary)) SaveTranslation();

            Rect resetRect = new Rect(saveRect.xMax + ButtonGap, translateRect.y, buttonWidth, ButtonHeight);
            if (WorkflowUiStyle.Button(resetRect, "ATC_UIManager_Reset".Translate(), WorkflowButtonStyle.Stop))
            {
                CancelDraftTranslation();
                UIInterceptor.RemoveManagedTranslation(_selected.Original);
                UpdateCurrentEntry();
            }
        }

        private static bool DrawTranslationToggle(Rect row, string offLabel, string onLabel, bool active, string tooltip)
        {
            float width = Mathf.Max(WorkflowUiStyle.ToggleButtonWidth(offLabel), WorkflowUiStyle.ToggleButtonWidth(onLabel));
            Rect button = new Rect(row.x, row.y, Mathf.Min(row.width, width), row.height);
            TooltipHandler.TipRegion(button, tooltip);
            return WorkflowUiStyle.ToggleButton(button, active ? onLabel : offLabel, active);
        }

        private async void TranslateSelectedEntry()
        {
            string original = _selected.Original;
            string initialDraft = _translationDraft;
            TargetLanguage language = AutoTranslatorMod.Settings.TargetLang;
            var request = new CancellationTokenSource();
            _translationRequest = request;
            string translation = null;
            string formattingRejectedText = null;
            Exception failure = null;
            try
            {
                (translation, formattingRejectedText) = await UIInterceptor.TranslateManagedTextAsync(original, language, request.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The window, selection, or translation session changed.
            }
            catch (Exception ex)
            {
                AutoTranslatorSettings.AddWarningLog("UI 单条 AI 翻译失败（" + ex.GetType().Name + "）。");
                failure = ex;
            }

            ATC_Dispatcher.RunOnMainThread(() =>
            {
                try
                {
                    if (!ReferenceEquals(_translationRequest, request)) return;
                    _translationRequest = null;
                    if (request.IsCancellationRequested || AutoTranslatorSettings.IsCancellationRequested ||
                        language != AutoTranslatorMod.Settings.TargetLang) return;
                    string error = failure == null ? null : DescribeModelRequestFailure(failure);
                    if (formattingRejectedText != null)
                    {
                        UpdateCurrentEntry(keepDraft: true);
                        error = UIInterceptor.DescribeManagedTagMismatch(original, formattingRejectedText) +
                            AutoTranslatorMod.WfText("自动重试也没拿到格式一致的译文。可以换个模型再试。",
                                " Automatic retries did not produce a translation with matching formatting. Try another model.");
                    }
                    if (error == null && translation != null)
                    {
                        bool keepDraft = !string.Equals(initialDraft, _translationDraft, StringComparison.Ordinal);
                        if (UIInterceptor.TrySaveModelTranslation(original, translation, out error, out bool showDraft))
                        {
                            UpdateCurrentEntry(keepDraft);
                            Messages.Message("ATC_UIManager_Saved".Translate(), MessageTypeDefOf.PositiveEvent, false);
                        }
                        else if (showDraft && !keepDraft)
                            _translationDraft = translation;
                    }
                    if (error != null)
                        Messages.Message(error, MessageTypeDefOf.RejectInput, false);
                }
                finally
                {
                    request.Dispose();
                }
            });
        }

        private static string DescribeModelRequestFailure(Exception failure)
        {
            if (failure is LegacyUiResponseException reply)
                return AutoTranslatorMod.WfText(reply.ChineseMessage, reply.Message);
            if (failure is JsonException)
                return AutoTranslatorMod.WfText("翻译服务返回的内容读不了。可以再试一次，或换个模型。",
                    "The translation service sent an unreadable response. Try again or switch models.");
            if (failure is AutoTranslatorAPI.WorkflowModelRequestException request)
            {
                switch (request.Kind)
                {
                    case AutoTranslatorAPI.TranslationRequestFailureKind.Configuration:
                        return AutoTranslatorMod.WfText("当前没有可用的翻译模型。到「大模型配置」里启用一个可用的模型后再试。",
                            "No translation model is ready. Enable one in the model settings and try again.");
                    case AutoTranslatorAPI.TranslationRequestFailureKind.ResponseTimeout:
                        return AutoTranslatorMod.WfText("等到超时也没收到完整回复。可以再试一次，或在设置里延长等待时间。",
                            "The model did not finish replying before the timeout. Try again or increase the timeout in settings.");
                    case AutoTranslatorAPI.TranslationRequestFailureKind.InvalidResponse:
                        return AutoTranslatorMod.WfText("翻译服务没有返回可读取的译文。可以再试一次，或换个模型。",
                            "The translation service did not return readable text. Try again or switch models.");
                    case AutoTranslatorAPI.TranslationRequestFailureKind.BudgetDenied:
                        return AutoTranslatorMod.WfText("这次请求被本地用量上限拦下了。可以到设置里查看翻译用量和上限。",
                            "The local usage limit blocked the request. Check your translation usage and limits in settings.");
                    case AutoTranslatorAPI.TranslationRequestFailureKind.QuotaExhausted:
                        return AutoTranslatorMod.WfText("翻译服务的额度用完了。可以查看服务商的额度，或换个模型。",
                            "The provider quota is exhausted. Check your provider quota or switch models.");
                    case AutoTranslatorAPI.TranslationRequestFailureKind.ConcurrencyLimit:
                        return AutoTranslatorMod.WfText("翻译服务正忙，暂时接不了更多请求。等一会儿再试。",
                            "The translation service cannot handle more requests right now. Wait a moment and try again.");
                }
                if (request.HttpCode == 401 || request.HttpCode == 403)
                    return AutoTranslatorMod.WfText("翻译服务拒绝了访问。到「大模型配置」检查接口密钥和模型权限后再试。",
                        "The provider denied access. Check the API key and model permissions in settings.");
                if (request.HttpCode >= 400)
                    return AutoTranslatorMod.WfText($"翻译服务返回错误 {request.HttpCode}。可以再试一次，或到「大模型配置」换个模型。",
                        $"The provider returned error {request.HttpCode}. Try again or switch models in settings.");
                if (request.Kind == AutoTranslatorAPI.TranslationRequestFailureKind.Transport)
                    return AutoTranslatorMod.WfText("请求没有收到翻译服务的回复。检查网络或接口地址后再试。",
                        "The request got no reply. Check your connection or API URL and try again.");
            }
            return AutoTranslatorMod.WfText("这次翻译中断了，程序没有拿到明确的原因。可以再试一次。",
                "Translation stopped without a reported reason. Try again.");
        }

        private async void TranslateModEntries(string packageId)
        {
            if (!AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Precision) ||
                AutoTranslatorSettings.IsCancellationRequested)
            {
                Messages.Message(AutoTranslatorMod.WfText("已开启此 Mod 的界面翻译，当前无法调用模型。",
                    "UI translation is on for this mod. The model is currently unavailable."), MessageTypeDefOf.RejectInput, false);
                return;
            }

            string modName = GetPackageDisplayName(packageId);
            TargetLanguage language = AutoTranslatorMod.Settings.TargetLang;
            Messages.Message(AutoTranslatorMod.WfText($"正在补译 {modName} 的界面文字。",
                $"Translating remaining UI text for {modName}."), MessageTypeDefOf.NeutralEvent, false);
            try
            {
                var result = await UIInterceptor.TranslateManagedModAsync(packageId).ConfigureAwait(false);
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (language != AutoTranslatorMod.Settings.TargetLang) return;
                    if (!_closed) UpdateModEntries(packageId);
                    string message = result.Saved == 0 && result.Unchanged == 0 && result.Failed == 0
                        ? AutoTranslatorMod.WfText($"{modName} 没有需要补译的已记录界面文字。",
                            $"No recorded UI text needs translation for {modName}.")
                        : AutoTranslatorMod.WfText($"{modName} 界面补译结束。已保存 {result.Saved} 条，模型原样返回 {result.Unchanged} 条，校验未通过 {result.Failed} 条。",
                            $"UI translation finished for {modName}. Saved {result.Saved}, unchanged {result.Unchanged}, failed checks {result.Failed}.");
                    Messages.Message(message, MessageTypeDefOf.NeutralEvent, false);
                });
            }
            catch (OperationCanceledException)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (!_closed && language == AutoTranslatorMod.Settings.TargetLang)
                        UpdateModEntries(packageId);
                });
            }
            catch (Exception ex)
            {
                AutoTranslatorSettings.AddWarningLog("Mod 界面补译中断（" + ex.GetType().Name + "）。");
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (language != AutoTranslatorMod.Settings.TargetLang) return;
                    if (!_closed) UpdateModEntries(packageId);
                    string message = AutoTranslatorMod.WfText($"{modName} 的界面补译中断。", $"UI translation stopped for {modName}. ");
                    Messages.Message(message + DescribeModelRequestFailure(ex), MessageTypeDefOf.RejectInput, false);
                });
            }
        }

        private void CancelDraftTranslation()
        {
            CancellationTokenSource request = _translationRequest;
            _translationRequest = null;
            request?.Cancel();
        }

        private void SaveTranslation()
        {
            if (_selected == null) return;
            if (!UIInterceptor.TrySetManualTranslation(_selected.Original, _translationDraft, out string error))
            {
                Messages.Message(error, MessageTypeDefOf.RejectInput, false);
                return;
            }
            Messages.Message("ATC_UIManager_Saved".Translate(), MessageTypeDefOf.PositiveEvent, false);
            CancelDraftTranslation();
            UpdateCurrentEntry();
        }

        private void SelectEntry(UITranslationManagedEntry entry)
        {
            CancelDraftTranslation();
            _selected = entry;
            _translationDraft = GetSavedDraft(entry);
        }

        private void RefreshEntries(bool retainEditor = false)
        {
            if (!retainEditor) CancelDraftTranslation();
            string selectedOriginal = _selected?.Original;
            bool keepDraft = retainEditor && _selected != null &&
                !string.Equals(_translationDraft, GetSavedDraft(_selected), StringComparison.Ordinal);
            _allEntries = UIInterceptor.GetManagedEntries();
            _selected = _allEntries.FirstOrDefault(entry => string.Equals(entry.Original, selectedOriginal, StringComparison.Ordinal));
            if (!keepDraft) _translationDraft = GetSavedDraft(_selected);
            RebuildDisplayEntries();
        }

        private void UpdateCurrentEntry(bool keepDraft = false)
        {
            if (_selected == null) return;
            UIInterceptor.UpdateManagedEntry(_selected);
            if (!keepDraft) _translationDraft = GetSavedDraft(_selected);
        }

        private void UpdateModEntries(string packageId)
        {
            bool keepDraft = _selected != null &&
                !string.Equals(_translationDraft, GetSavedDraft(_selected), StringComparison.Ordinal);
            foreach (UITranslationManagedEntry entry in _allEntries)
                if (string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                    UIInterceptor.UpdateManagedEntry(entry);
            if (!keepDraft) _translationDraft = GetSavedDraft(_selected);
        }

        private static string GetSavedDraft(UITranslationManagedEntry entry)
        {
            return string.IsNullOrWhiteSpace(entry?.Translation) ? entry?.Original ?? string.Empty : entry.Translation;
        }

        private void RebuildDisplayEntries()
        {
            string search = (_searchText ?? string.Empty).Trim();
            _displayEntries = _allEntries.Where(entry =>
                (string.IsNullOrWhiteSpace(_packageFilter) || string.Equals(entry.PackageId, _packageFilter, StringComparison.OrdinalIgnoreCase)) &&
                (_statusFilter == EntryStatus.All || GetEntryStatus(entry) == _statusFilter) &&
                (search.Length == 0 ||
                 (entry.Original ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (entry.Translation ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (entry.PackageId ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
            if (_selected != null && !_displayEntries.Contains(_selected))
            {
                CancelDraftTranslation();
                _selected = null;
                _translationDraft = string.Empty;
            }
            _scrollPosition = Vector2.zero;
        }

        private static EntryStatus GetEntryStatus(UITranslationManagedEntry entry)
        {
            if (entry.IsMarkedNoTranslationNeeded) return EntryStatus.NoTranslationNeeded;
            if (entry.IsIgnored) return EntryStatus.Ignored;
            if (!string.IsNullOrWhiteSpace(entry.Translation)) return EntryStatus.Translated;
            return entry.IsAlreadyTargetLanguage ? EntryStatus.NoTranslationNeeded : EntryStatus.Pending;
        }

        private void ShowEntryStatusMenu(UITranslationManagedEntry entry)
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("ATC_UIManager_StatusAutomatic".Translate(),
                    () => ChangeEntryStatus(entry.Original, UITranslationStatusOverride.Automatic))
            };
            if (string.IsNullOrWhiteSpace(entry.Translation))
                options.Add(new FloatMenuOption(GetStatusLabel(EntryStatus.Pending),
                    () => ChangeEntryStatus(entry.Original, UITranslationStatusOverride.Pending)));
            options.Add(new FloatMenuOption(GetStatusLabel(EntryStatus.NoTranslationNeeded),
                () => ChangeEntryStatus(entry.Original, UITranslationStatusOverride.NoTranslationNeeded)));
            options.Add(new FloatMenuOption(GetStatusLabel(EntryStatus.Ignored),
                () => ChangeEntryStatus(entry.Original, UITranslationStatusOverride.Ignored)));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void ChangeEntryStatus(string original, UITranslationStatusOverride status)
        {
            CancelDraftTranslation();
            UIInterceptor.SetManagedStatus(original, status);
            UpdateCurrentEntry(keepDraft: true);
        }

        private static string GetStatusLabel(EntryStatus status)
        {
            switch (status)
            {
                case EntryStatus.Translated: return "ATC_UIManager_StatusTranslated".Translate();
                case EntryStatus.Pending: return "ATC_UIManager_StatusPending".Translate();
                case EntryStatus.Ignored: return "ATC_UIManager_StatusIgnored".Translate();
                case EntryStatus.NoTranslationNeeded: return "ATC_UIManager_StatusNotNeeded".Translate();
                default: return "ATC_UIManager_AllStatuses".Translate();
            }
        }

        private void ShowStatusFilterMenu()
        {
            var options = new List<FloatMenuOption>();
            foreach (EntryStatus status in Enum.GetValues(typeof(EntryStatus)))
            {
                options.Add(new FloatMenuOption(GetStatusLabel(status), () =>
                {
                    _statusFilter = status;
                    RefreshEntries(retainEditor: true);
                }));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private void ShowPackageFilterMenu()
        {
            var options = new List<FloatMenuOption>
            {
                new FloatMenuOption("ATC_UIManager_AllMods".Translate(), () => { _packageFilter = string.Empty; RefreshEntries(retainEditor: true); })
            };
            foreach (string packageId in _allEntries.Select(entry => entry.PackageId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(GetPackageDisplayName, StringComparer.OrdinalIgnoreCase))
            {
                string captured = packageId;
                options.Add(new FloatMenuOption(GetPackageDisplayName(captured), () => { _packageFilter = captured; RefreshEntries(retainEditor: true); }));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static string GetPackageDisplayName(string packageId)
        {
            ModMetaData mod = ModLister.AllInstalledMods.FirstOrDefault(candidate => candidate != null && string.Equals(candidate.PackageId, packageId, StringComparison.OrdinalIgnoreCase));
            return mod == null || string.IsNullOrWhiteSpace(mod.Name) ? packageId : mod.Name + " (" + packageId + ")";
        }

        private static string Compact(string text, int maxLength)
        {
            string value = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Replace('<', '‹').Replace('>', '›').Trim();
            return value.Length <= maxLength ? value : value.Substring(0, maxLength - 3) + "...";
        }

        private static void OpenCacheFolder()
        {
            string path = UIInterceptor.GetManagedCacheDirectory();
            DesktopFileOpener.OpenFolder(path, createIfMissing: true);
        }
    }
}
