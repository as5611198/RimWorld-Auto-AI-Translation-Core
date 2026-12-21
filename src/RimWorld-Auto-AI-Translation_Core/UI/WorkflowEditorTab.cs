using AutoTranslator_Core.Workflow;
using AutoTranslator_Core.Workflow.AI;
using AutoTranslator_Core.Workflow.Analysis;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    public partial class AutoTranslatorMod : Mod
    {
        private enum WorkflowEditorClassificationFilter
        {
            All,
            NeedsTranslation,
            Undetermined,
            NoTranslationNeeded,
            ManualClassified
        }

        private enum WorkflowEditorTranslationFilter
        {
            All,
            Untranslated,
            Translated,
            Failed
        }

        private static string _workflowEditorModSearch = string.Empty;
        private static string _workflowEditorSearchDraft = string.Empty;
        private static string _workflowEditorCandidateSearch = string.Empty;
        private static Vector2 _workflowEditorModScroll = Vector2.zero;
        private static Vector2 _workflowEditorCandidateScroll = Vector2.zero;
        private static WorkflowEditorClassificationFilter _workflowEditorClassificationFilter;
        private static WorkflowEditorTranslationFilter _workflowEditorTranslationFilter;
        private static bool _workflowEditorAllMods = true;
        private static string _workflowEditorSelectedModIdentity = string.Empty;
        private static string _workflowEditorSelectedModPackageId = string.Empty;
        private static string _workflowEditorSelectedModDisplayName = string.Empty;
        private static WorkflowEditorSnapshot _workflowEditorSnapshot;
        private static Task<WorkflowEditorSnapshot> _workflowEditorLoadTask;
        private static string _workflowEditorLoadError = string.Empty;
        private static string _workflowEditorSelectedCandidateId = string.Empty;
        private static bool _workflowEditorMultiSelectMode;
        private static readonly HashSet<string> _workflowEditorSelectedCandidateIds =
            new HashSet<string>(StringComparer.Ordinal);
        private static readonly WorkflowListSelection _workflowEditorListSelection =
            new WorkflowListSelection(_workflowEditorSelectedCandidateIds);
        private static Task<List<string>> _workflowEditorSelectAllTask;
        private static string _workflowEditorTranslationBuffer = string.Empty;
        private static bool _workflowEditorRefreshRequested;
        private static bool _workflowEditorPreviouslyBusy;
        private static bool _workflowEditorSuppressNextIdleRefresh;
        private static int _workflowEditorPageIndex;
        private static int _workflowEditorQueryVersion;
        private static int _workflowEditorLoadQueryVersion;
        private static int _workflowEditorScopeModVersion = -1;
        private static string _workflowEditorTargetLanguage = string.Empty;
        private const int WorkflowEditorPageSize = 100;
        private const string WorkflowEditorModSearchControl = "ATC.Editor.ModSearch";
        private const string WorkflowEditorTranslationSearchControl = "ATC.Editor.TranslationSearch";

        private void DrawWorkflowEditorTab(Listing_Standard listing, Rect viewRect)
        {
            EndWorkflowSelectionGesture();
            UpdateWorkflowEditorSnapshot();
            float height = Mathf.Max(502f, viewRect.height - listing.CurHeight - 4f);
            Rect full = listing.GetRect(height);
            const float gap = 10f;
            float leftWidth = Mathf.Min(Mathf.Clamp(full.width * 0.25f, 220f, 300f), full.width * 0.32f);
            Rect left = new Rect(full.x, full.y, leftWidth, full.height);
            Rect right = new Rect(left.xMax + gap, full.y, full.width - leftWidth - gap, full.height);
            DrawWorkflowEditorModPane(left);
            DrawWorkflowEditorCandidatePane(right);
        }

        private void DrawWorkflowEditorModPane(Rect rect)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.28f, 0.31f, 0.33f));
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(rect.x + 7f, rect.y + 6f, rect.width - 14f, 19f),
                WfText("选择要编辑的 Mod", "Select a mod to edit"));
            Rect search = new Rect(rect.x + 6f, rect.y + 28f, rect.width - 12f, 27f);
            GUI.SetNextControlName(WorkflowEditorModSearchControl);
            _workflowEditorModSearch = Widgets.TextField(search, _workflowEditorModSearch);
            Rect allMods = new Rect(rect.x + 4f, search.yMax + 6f, rect.width - 8f, 34f);
            if (DrawWorkflowEditorScopeButton(allMods, WfText("全部", "All"), string.Empty, _workflowEditorAllMods)
                && !_workflowEditorAllMods)
                SelectWorkflowEditorScope(string.Empty, string.Empty, string.Empty);
            TooltipHandler.TipRegion(allMods, WfText("搜索所有已加载 Mod 的条目。",
                "Search entries across all loaded mods."));

            List<WorkflowModMetadataSnapshot> mods = GetWorkflowEditorEditableMods()
                .Where(mod => string.IsNullOrWhiteSpace(_workflowEditorModSearch) ||
                     (mod.DisplayName ?? string.Empty).IndexOf(_workflowEditorModSearch, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (mod.PackageId ?? string.Empty).IndexOf(_workflowEditorModSearch, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(mod => mod.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            Rect outRect = new Rect(rect.x + 4f, allMods.yMax + 5f, rect.width - 8f, rect.yMax - allMods.yMax - 9f);
            const float rowHeight = 38f;
            const float rowGap = 3f;
            float rowStride = rowHeight + rowGap;
            Rect view = new Rect(0f, 0f, outRect.width - 16f,
                Mathf.Max(outRect.height, mods.Count * rowStride - rowGap));
            Widgets.BeginScrollView(outRect, ref _workflowEditorModScroll, view);
            for (int i = 0; i < mods.Count; i++)
            {
                WorkflowModMetadataSnapshot mod = mods[i];
                Rect row = new Rect(0f, i * rowStride, view.width, rowHeight);
                if (row.yMax < _workflowEditorModScroll.y || row.y > _workflowEditorModScroll.y + outRect.height) continue;
                bool selected = string.Equals(
                    _workflowEditorSelectedModIdentity, mod.ModIdentity, StringComparison.Ordinal);
                if (DrawWorkflowEditorScopeButton(row, mod.DisplayName, mod.PackageId, selected) && !selected &&
                    _workflowModsByIdentity.TryGetValue(mod.ModIdentity, out ModMetaData boundMod))
                    SelectWorkflowEditorMod(boundMod, mod.ModIdentity);
            }
            Widgets.EndScrollView();
            Text.Font = GameFont.Small;
        }

        private static bool DrawWorkflowEditorScopeButton(Rect rect, string label, string packageId, bool selected)
        {
            bool hovered = GUI.enabled && Mouse.IsOver(rect);
            Widgets.DrawBoxSolid(rect, selected ? new Color(0.24f, 0.33f, 0.17f) : WorkflowUiStyle.RaisedPanel);
            if (hovered) Widgets.DrawHighlight(rect);
            WorkflowUiStyle.DrawBorder(rect, selected ? WorkflowUiStyle.GoodText :
                hovered ? WorkflowUiStyle.LinkText : new Color(0.38f, 0.44f, 0.49f));

            Color previousColor = GUI.color;
            if (selected)
            {
                Widgets.DrawBoxSolid(new Rect(rect.x, rect.y, 4f, rect.height), WorkflowUiStyle.GoodText);
                GUI.color = WorkflowUiStyle.GoodText;
                WorkflowUiStyle.SingleLineLabel(new Rect(rect.xMax - 25f, rect.y, 21f, rect.height),
                    "✓", GameFont.Small, TextAnchor.MiddleCenter);
                GUI.color = previousColor;
            }

            float labelWidth = rect.width - (selected ? 37f : 18f);
            if (string.IsNullOrEmpty(packageId))
                WorkflowUiStyle.SingleLineLabel(new Rect(rect.x + 9f, rect.y, labelWidth, rect.height), label, GameFont.Small);
            else
            {
                WorkflowUiStyle.SingleLineLabel(new Rect(rect.x + 9f, rect.y + 3f, labelWidth, 17f), label, GameFont.Tiny);
                GUI.color = WorkflowUiStyle.MutedText;
                WorkflowUiStyle.SingleLineLabel(new Rect(rect.x + 9f, rect.y + 19f, labelWidth, 16f), packageId, GameFont.Tiny);
                GUI.color = previousColor;
            }
            return GUI.enabled && Widgets.ButtonInvisible(rect);
        }

        private void DrawWorkflowEditorCandidatePane(Rect rect)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.28f, 0.31f, 0.33f));
            bool allMods = _workflowEditorAllMods;

            const float headerButtonGap = 5f;
            string modeLabel = _workflowEditorMultiSelectMode
                ? WfText("返回单选", "Single select")
                : WfText("多选", "Multi-select");
            string cleanupLabel = WfText("清除分类数据", "Clear classifications");
            string reloadLabel = WfText("热重载", "Hot reload");
            float modeButtonWidth = WorkflowUiStyle.ButtonWidth(modeLabel, GameFont.Tiny);
            float classificationCleanupButtonWidth = WorkflowUiStyle.ButtonWidth(cleanupLabel, GameFont.Tiny);
            float hotReloadButtonWidth = WorkflowUiStyle.ButtonWidth(reloadLabel, GameFont.Tiny);
            float headerActionsWidth = hotReloadButtonWidth + (allMods
                ? 0f : modeButtonWidth + classificationCleanupButtonWidth + headerButtonGap * 2f);
            bool separateHeaderActions = rect.width - headerActionsWidth < 160f;
            float headerActionY = rect.y + (separateHeaderActions ? 28f : 3f);
            Rect hotReloadButton = new Rect(rect.xMax - headerActionsWidth - 7f,
                headerActionY, hotReloadButtonWidth, 24f);
            Rect title = new Rect(rect.x + 7f, rect.y + 5f,
                separateHeaderActions ? rect.width - 14f : hotReloadButton.x - rect.x - 14f, 22f);
            Text.Font = GameFont.Tiny;
            string modTitle = allMods
                ? WfText("全部 Mod", "All mods")
                : _workflowEditorSelectedModDisplayName + "　" + _workflowEditorSelectedModPackageId;
            WorkflowUiStyle.SingleLineLabel(title, modTitle, GameFont.Tiny);
            TooltipHandler.TipRegion(title, modTitle);
            bool headerActionsEnabled = !AutoTranslatorSettings.IsRunning;
            if (!allMods)
            {
                Rect classificationCleanupButton = new Rect(hotReloadButton.xMax + headerButtonGap,
                    headerActionY, classificationCleanupButtonWidth, hotReloadButton.height);
                Rect modeButton = new Rect(classificationCleanupButton.xMax + headerButtonGap,
                    headerActionY, modeButtonWidth, hotReloadButton.height);
                if (WorkflowUiStyle.Button(
                        modeButton,
                        modeLabel,
                        _workflowEditorMultiSelectMode ? WorkflowButtonStyle.ActiveTab : WorkflowButtonStyle.Quiet,
                        headerActionsEnabled,
                        GameFont.Tiny))
                    ToggleWorkflowEditorSelectionMode();
                if (WorkflowUiStyle.Button(
                        classificationCleanupButton,
                        cleanupLabel,
                        WorkflowButtonStyle.Stop,
                        headerActionsEnabled,
                        GameFont.Tiny))
                    OpenWorkflowEditorClassificationCleanup();
                TooltipHandler.TipRegion(classificationCleanupButton, WfText(
                    "选择清除当前 Mod 的 AI 复核结果、手动分类，或同时清除两者。",
                    "Choose whether to clear AI review results, manual classifications, or both for the current mod."));
            }
            if (WorkflowUiStyle.Button(
                    hotReloadButton,
                    reloadLabel,
                    WorkflowButtonStyle.Warning,
                    headerActionsEnabled,
                    GameFont.Tiny))
                StartWorkflowEditorOperation(
                    backend => backend.RunRuntimeTranslationReloadAsync(),
                    WfText("热重载 XML／DLL 译文", "Hot reload XML/DLL translations"));
            TooltipHandler.TipRegion(hotReloadButton, WfText(
                "重新加载已保存的 XML 和 DLL UI 译文。\n不会重新分析，也不会调用 AI。",
                "Reload saved XML and DLL UI translations.\nDoes not run analysis or call AI."));
            float filterY = Mathf.Max(title.yMax, hotReloadButton.yMax) + 3f;
            bool separateFilters = rect.width < 650f;
            Rect search = new Rect(rect.x + 7f, filterY,
                separateFilters ? rect.width - 14f : rect.width * 0.46f, 27f);
            string searchLabel = WfText("搜索", "Search");
            string replaceLabel = WfText("替换", "Replace");
            float searchButtonWidth = WorkflowUiStyle.ButtonWidth(searchLabel, GameFont.Tiny);
            float replaceButtonWidth = WorkflowUiStyle.ButtonWidth(replaceLabel, GameFont.Tiny);
            Rect replaceButton = new Rect(search.xMax - replaceButtonWidth, search.y, replaceButtonWidth, search.height);
            Rect searchButton = new Rect(replaceButton.x - 5f - searchButtonWidth, search.y, searchButtonWidth, search.height);
            Rect searchField = new Rect(search.x, search.y, searchButton.x - search.x - 5f, search.height);
            GUI.SetNextControlName(WorkflowEditorTranslationSearchControl);
            _workflowEditorSearchDraft = Widgets.TextField(searchField, _workflowEditorSearchDraft);
            TooltipHandler.TipRegion(searchField, WfText(
                "输入关键词后按回车或点搜索。可搜原文、译文、条目键和来源文件路径。",
                "Press Enter or click Search. Search source text, translations, entry keys, and source file paths."));
            if (WorkflowUiStyle.Button(searchButton, searchLabel, WorkflowButtonStyle.Accent, font: GameFont.Tiny))
                SubmitWorkflowEditorSearch();
            if (WorkflowUiStyle.Button(replaceButton, replaceLabel, WorkflowButtonStyle.Quiet,
                    CanOpenWorkflowEditorReplacement(), GameFont.Tiny))
                TryOpenWorkflowEditorReplacement();
            TooltipHandler.TipRegion(replaceButton,
                WfText("批量替换已有译文（Ctrl+H）", "Replace text in saved translations (Ctrl+H)"));
            Rect classification = separateFilters
                ? new Rect(search.x, search.yMax + 4f, (search.width - 7f) / 2f, 27f)
                : new Rect(search.xMax + 7f, filterY, rect.width * 0.25f, 27f);
            Rect translation = new Rect(classification.xMax + 7f, classification.y,
                rect.xMax - classification.xMax - 14f, 27f);
            string classificationLabel = WfText("分类", "Class");
            string translationLabel = WfText("译文", "Translation");
            if (WorkflowUiStyle.LabeledDropdown(classification, classificationLabel,
                    GetEditorClassificationFilterLabel(), GetWorkflowOptionCaptionWidth(classificationLabel), font: GameFont.Tiny))
                OpenWorkflowEditorClassificationFilterMenu();
            if (WorkflowUiStyle.LabeledDropdown(translation, translationLabel,
                    GetEditorTranslationFilterLabel(), GetWorkflowOptionCaptionWidth(translationLabel), font: GameFont.Tiny))
                OpenWorkflowEditorTranslationFilterMenu();
            TooltipHandler.TipRegion(classification, GetEditorClassificationFilterLabel());
            TooltipHandler.TipRegion(translation, GetEditorTranslationFilterLabel());

            bool multiSelect = !allMods && _workflowEditorMultiSelectMode;
            float detailHeight = multiSelect ? 0f : 205f;
            Rect list = new Rect(rect.x + 6f, classification.yMax + 5f, rect.width - 12f,
                rect.height - (classification.yMax - rect.y) - detailHeight -
                (multiSelect ? 7f : 12f));
            DrawWorkflowEditorCandidateList(list, multiSelect);
            if (!multiSelect)
            {
                Rect detail = new Rect(rect.x + 6f, list.yMax + 6f, rect.width - 12f, detailHeight);
                DrawWorkflowEditorDetail(detail);
            }
            Text.Font = GameFont.Small;
        }

        private void DrawWorkflowEditorCandidateList(Rect rect, bool multiSelect)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.28f, 0.31f, 0.33f));
            const float headerHeight = 22f;
            float paginationHeight = multiSelect ? 64f : 34f;
            bool allMods = _workflowEditorAllMods;
            float rowHeight = allMods ? 42f : 34f;
            Rect header = new Rect(rect.x, rect.y, rect.width, headerHeight);
            Widgets.DrawBoxSolid(header, WorkflowUiStyle.Header);
            float selectionWidth = multiSelect ? 30f : 0f;
            float availableWidth = rect.width - 18f - selectionWidth;
            const float columnGap = 9f;
            float columnContentWidth = Mathf.Max(0f, availableWidth - columnGap * 3f);
            float classificationWidth = Mathf.Clamp(columnContentWidth * 0.145f, 112f, 142f);
            float translationWidth = Mathf.Clamp(columnContentWidth * 0.135f, 104f, 134f);
            float sourceFileWidth = Mathf.Clamp(columnContentWidth * 0.27f, 210f, 300f);
            float scale = Mathf.Min(1f, columnContentWidth * 0.75f /
                (classificationWidth + translationWidth + sourceFileWidth));
            classificationWidth *= scale;
            translationWidth *= scale;
            sourceFileWidth *= scale;
            float sourceTextWidth = columnContentWidth - classificationWidth -
                                    translationWidth - sourceFileWidth;
            float[] widths =
            {
                sourceTextWidth, classificationWidth, translationWidth, sourceFileWidth
            };
            string[] labels =
            {
                WfText("原文", "Source text"), WfText("有效分类", "Classification"),
                WfText("翻译状态", "Translation"),
                allMods ? WfText("所属 Mod／来源文件", "Mod / source file") : WfText("来源文件", "Source file")
            };
            float x = header.x + 5f + selectionWidth;
            if (multiSelect)
                Widgets.Label(new Rect(header.x + 5f, header.y + 3f, selectionWidth, 17f), "✓");
            for (int i = 0; i < labels.Length; i++)
            {
                Rect headerCell = new Rect(x, header.y + 3f, widths[i], 17f);
                GUI.BeginGroup(headerCell);
                Widgets.Label(new Rect(0f, 0f, headerCell.width, headerCell.height), labels[i]);
                GUI.EndGroup();
                x += widths[i] + (i + 1 < labels.Length ? columnGap : 0f);
            }

            List<WorkflowCandidateEditorItem> items = GetFilteredWorkflowEditorCandidates();
            Rect outRect = new Rect(
                rect.x + 2f,
                header.yMax,
                rect.width - 4f,
                rect.height - headerHeight - paginationHeight - 3f);
            Rect view = new Rect(0f, 0f, outRect.width - 16f, Mathf.Max(outRect.height, items.Count * rowHeight));
            float maximumScroll = view.height - outRect.height;
            _workflowEditorCandidateScroll.y = Mathf.Clamp(_workflowEditorCandidateScroll.y, 0f, maximumScroll);
            bool canSelect = multiSelect && GUI.enabled && !AutoTranslatorSettings.IsRunning &&
                             _workflowEditorSelectAllTask == null;
            _workflowEditorListSelection.Update(canSelect);
            _workflowEditorListSelection.AutoScroll(outRect, items, item => item.CandidateId,
                rowHeight, maximumScroll, ref _workflowEditorCandidateScroll);
            Widgets.BeginScrollView(outRect, ref _workflowEditorCandidateScroll, view);
            for (int i = 0; i < items.Count; i++)
            {
                WorkflowCandidateEditorItem item = items[i];
                Rect row = new Rect(0f, i * rowHeight, view.width, rowHeight);
                if (row.yMax < _workflowEditorCandidateScroll.y || row.y > _workflowEditorCandidateScroll.y + outRect.height) continue;
                Rect selectionMark = new Rect(row.x + 4f, row.y + 2f, 25f, row.height - 4f);
                if (multiSelect)
                    _workflowEditorListSelection.Handle(selectionMark, item.CandidateId, canSelect);
                bool selected = multiSelect
                    ? _workflowEditorSelectedCandidateIds.Contains(item.CandidateId)
                    : string.Equals(_workflowEditorSelectedCandidateId, item.CandidateId, StringComparison.Ordinal);
                if (selected)
                    Widgets.DrawBoxSolid(row, WorkflowUiStyle.Selection);
                else if ((i & 1) == 1) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.025f));
                Widgets.DrawLineHorizontal(row.x, row.yMax - 1f, row.width);
                string[] values =
                {
                    item.SourceText ?? string.Empty,
                    GetClassificationLabel(item.EffectiveClassification) + " · " + GetLayerLabel(item.EffectiveLayer),
                    GetTranslationStateLabel(item)
                };
                if (multiSelect)
                    WorkflowListSelection.DrawMark(selectionMark, selected, canSelect);
                float cellX = row.x + 5f + selectionWidth;
                bool previousWordWrap = Text.WordWrap;
                Text.WordWrap = false;
                for (int column = 0; column < values.Length; column++)
                {
                    Rect cell = new Rect(cellX, row.y + (rowHeight - 18f) * 0.5f, widths[column], 18f);
                    GUI.BeginGroup(cell);
                    Widgets.Label(new Rect(0f, 0f, cell.width, cell.height), values[column]);
                    GUI.EndGroup();
                    cellX += widths[column] + columnGap;
                }
                Text.WordWrap = previousWordWrap;
                Rect sourceFileCell = new Rect(cellX, row.y + 3f, sourceFileWidth, row.height - 6f);
                string sourceFile = item.SourceFileRelativePath +
                    (item.SourceLineNumber > 0 ? ":" + item.SourceLineNumber : string.Empty);
                if (allMods)
                {
                    string modName = _workflowModsByIdentity.TryGetValue(item.ModIdentity, out ModMetaData mod)
                        ? mod.Name ?? item.PackageId : item.PackageId;
                    float halfHeight = sourceFileCell.height * 0.5f;
                    WorkflowUiStyle.SingleLineLabel(new Rect(sourceFileCell.x, sourceFileCell.y,
                        sourceFileCell.width, halfHeight), modName, GameFont.Tiny);
                    WorkflowUiStyle.SingleLineLabel(new Rect(sourceFileCell.x, sourceFileCell.y + halfHeight,
                        sourceFileCell.width, halfHeight), sourceFile, GameFont.Tiny);
                    if (Mouse.IsOver(sourceFileCell))
                        TooltipHandler.TipRegion(sourceFileCell, modName + "\n" + item.PackageId + "\n" + sourceFile);
                }
                else
                {
                    WorkflowUiStyle.SingleLineLabel(sourceFileCell, sourceFile, GameFont.Tiny);
                    if (Mouse.IsOver(sourceFileCell) && !string.IsNullOrWhiteSpace(sourceFile))
                        TooltipHandler.TipRegion(sourceFileCell, sourceFile);
                }
                Rect rowClickRect = new Rect(row.x + selectionWidth, row.y,
                    row.width - selectionWidth, row.height);
                if ((!multiSelect || canSelect) && Widgets.ButtonInvisible(rowClickRect))
                {
                    if (multiSelect)
                        SetWorkflowEditorCandidateSelected(item.CandidateId, !selected);
                    else
                        SelectWorkflowEditorCandidate(item);
                }
                Rect originalCell = new Rect(
                    row.x + 5f + selectionWidth, row.y + 3f,
                    widths[0], row.height - 6f);
                if (Mouse.IsOver(originalCell) && !string.IsNullOrWhiteSpace(item.SourceText))
                    TooltipHandler.TipRegion(originalCell, item.SourceText);
            }
            if (items.Count == 0)
            {
                string message = !string.IsNullOrWhiteSpace(_workflowEditorLoadError)
                    ? WfText("读取失败：", "Load failed: ") + _workflowEditorLoadError
                    : _workflowEditorLoadTask != null || _workflowEditorRefreshRequested
                        ? WfText("正在读取条目……", "Loading entries...")
                        : WfText("当前筛选范围没有条目。", "No candidates match the current filters.");
                Widgets.Label(new Rect(8f, 9f, view.width - 16f, 25f), message);
            }
            Widgets.EndScrollView();
            DrawWorkflowEditorPagination(new Rect(
                rect.x + 2f,
                rect.yMax - paginationHeight - 1f,
                rect.width - 4f,
                paginationHeight), multiSelect, items);
        }

        private static void DrawWorkflowEditorPagination(Rect rect, bool multiSelect,
            List<WorkflowCandidateEditorItem> items)
        {
            int totalItems = _workflowEditorSnapshot?.TotalCount ?? 0;
            int pageCount = totalItems == 0
                ? 0
                : (totalItems + WorkflowEditorPageSize - 1) / WorkflowEditorPageSize;
            int currentPage = pageCount == 0
                ? 0
                : Mathf.Clamp(_workflowEditorPageIndex, 0, pageCount - 1);

            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.RaisedPanel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.28f, 0.31f, 0.33f));

            const float gap = 4f;
            string counter = _workflowEditorSnapshot == null
                ? "—"
                : WfText("共 ", "Total ") + totalItems + WfText(" 条 · ", " · ") +
                    (pageCount == 0 ? "0 / 0" : (currentPage + 1) + " / " + pageCount);
            float counterWidth = WorkflowUiStyle.ButtonWidth(counter, GameFont.Tiny);
            const float edgeWidth = 28f;
            bool compact = rect.width < 500f;
            float navWidth = compact ? 28f : 72f;
            const float pageWidth = 34f;
            float fixedWidth = counterWidth + edgeWidth * 2f + navWidth * 2f + gap * 5f;
            int visiblePageCount = Math.Min(pageCount,
                Mathf.Clamp(Mathf.FloorToInt((rect.width - fixedWidth - 8f) / (pageWidth + gap)), 0, 5));
            float contentWidth = counterWidth + edgeWidth * 2f + navWidth * 2f +
                                 pageWidth * visiblePageCount + gap * (5 + visiblePageCount);
            float x = rect.x + Mathf.Max(4f, (rect.width - contentWidth) * 0.5f);
            float y = rect.y + 4f;
            const float height = 26f;

            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = WorkflowUiStyle.MutedText;
            WorkflowUiStyle.SingleLineLabel(new Rect(x, y, counterWidth, height), counter,
                GameFont.Tiny, TextAnchor.MiddleCenter);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            x += counterWidth + gap;

            bool hasPrevious = currentPage > 0;
            bool hasNext = currentPage + 1 < pageCount;
            if (WorkflowUiStyle.Button(new Rect(x, y, edgeWidth, height), "«",
                    WorkflowButtonStyle.Quiet, hasPrevious, GameFont.Tiny))
                SetWorkflowEditorPage(0, pageCount);
            TooltipHandler.TipRegion(new Rect(x, y, edgeWidth, height), WfText("第一页", "First page"));
            x += edgeWidth + gap;
            Rect previousRect = new Rect(x, y, navWidth, height);
            if (WorkflowUiStyle.Button(previousRect, compact ? "‹" : WfText("‹ 上一页", "‹ Previous"),
                    WorkflowButtonStyle.Quiet, hasPrevious, GameFont.Tiny))
                SetWorkflowEditorPage(currentPage - 1, pageCount);
            TooltipHandler.TipRegion(previousRect, WfText("上一页", "Previous page"));
            x += navWidth + gap;

            int firstVisiblePage = pageCount <= visiblePageCount
                ? 0
                : Mathf.Clamp(currentPage - 2, 0, pageCount - visiblePageCount);
            for (int i = 0; i < visiblePageCount; i++)
            {
                int pageIndex = firstVisiblePage + i;
                if (WorkflowUiStyle.Button(
                        new Rect(x, y, pageWidth, height),
                        (pageIndex + 1).ToString(),
                        pageIndex == currentPage ? WorkflowButtonStyle.ActiveTab : WorkflowButtonStyle.Quiet,
                        true,
                        GameFont.Tiny))
                    SetWorkflowEditorPage(pageIndex, pageCount);
                x += pageWidth + gap;
            }

            Rect nextRect = new Rect(x, y, navWidth, height);
            if (WorkflowUiStyle.Button(nextRect, compact ? "›" : WfText("下一页 ›", "Next ›"),
                    WorkflowButtonStyle.Quiet, hasNext, GameFont.Tiny))
                SetWorkflowEditorPage(currentPage + 1, pageCount);
            TooltipHandler.TipRegion(nextRect, WfText("下一页", "Next page"));
            x += navWidth + gap;
            if (WorkflowUiStyle.Button(new Rect(x, y, edgeWidth, height), "»",
                    WorkflowButtonStyle.Quiet, hasNext, GameFont.Tiny))
                SetWorkflowEditorPage(pageCount - 1, pageCount);
            TooltipHandler.TipRegion(new Rect(x, y, edgeWidth, height), WfText("最后一页", "Last page"));

            if (multiSelect)
            {
                float actionY = y + height + gap;
                bool selectingAll = _workflowEditorSelectAllTask != null;
                bool canSelect = !selectingAll && !AutoTranslatorSettings.IsRunning;
                string selectAllLabel = selectingAll
                    ? WfText("正在全选…", "Selecting…")
                    : WfText("全选", "Select all");
                Rect selectAllRect = new Rect(rect.x + gap, actionY,
                    WorkflowUiStyle.ButtonWidth(selectAllLabel, GameFont.Tiny), height);
                bool hasUnselected = totalItems > _workflowEditorSelectedCandidateIds.Count ||
                    items.Any(item => !_workflowEditorSelectedCandidateIds.Contains(item.CandidateId));
                if (WorkflowUiStyle.Button(selectAllRect, selectAllLabel, WorkflowButtonStyle.Quiet,
                        canSelect && hasUnselected, GameFont.Tiny))
                    SelectAllWorkflowEditorCandidates(items, totalItems);
                TooltipHandler.TipRegion(selectAllRect, WfText(
                    "选中当前筛选结果中的所有条目，包括其他页。",
                    "Select all entries matching the current filters, including other pages."));

                int selectedCount = _workflowEditorSelectedCandidateIds.Count;
                string batchLabel = WfText("AI 批量翻译", "AI batch translate") + " (" + selectedCount + ")";
                float batchButtonWidth = WorkflowUiStyle.ButtonWidth(batchLabel, GameFont.Tiny);
                Rect batchRect = new Rect(rect.xMax - batchButtonWidth - gap, actionY,
                    batchButtonWidth, height);
                bool modelReady = AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Bulk);
                if (WorkflowUiStyle.Button(
                        batchRect,
                        batchLabel,
                        WorkflowButtonStyle.Primary,
                        selectedCount > 0 && canSelect && modelReady,
                        GameFont.Tiny))
                    StartWorkflowEditorAiTranslation(
                        _workflowEditorSelectedModIdentity, _workflowEditorSelectedCandidateIds.ToList(), true);
                if (!modelReady)
                    TooltipHandler.TipRegion(batchRect, WfText("未配置大模型", "No language model configured"));
            }
        }

        private static void SetWorkflowEditorPage(int pageIndex, int pageCount)
        {
            if (pageCount <= 0) return;
            int nextPage = Mathf.Clamp(pageIndex, 0, pageCount - 1);
            if (nextPage == _workflowEditorPageIndex) return;
            _workflowEditorPageIndex = nextPage;
            RequestWorkflowEditorPage();
        }

        private void DrawWorkflowEditorDetail(Rect rect)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.RaisedPanel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.31f, 0.35f, 0.38f));
            WorkflowCandidateEditorItem item = GetSelectedWorkflowEditorCandidate();
            if (item == null)
            {
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(rect, WfText("选择一个条目后在这里查看和编辑。", "Select an entry to inspect and edit."));
                Text.Anchor = TextAnchor.UpperLeft;
                return;
            }

            Text.Font = GameFont.Tiny;
            CandidateClassification localClassification = item.SourceDomain == CandidateSourceDomain.Dll
                ? item.DllClassification
                : item.XmlClassification;
            ClassificationLayer localLayer = item.SourceDomain == CandidateSourceDomain.Dll
                ? ClassificationLayer.Dll
                : ClassificationLayer.Xml;
            string localLabel = (item.SourceDomain == CandidateSourceDomain.Dll ? "DLL" : "XML") +
                " · " + GetClassificationLabel(localClassification);
            string aiLabel = "AI · " + GetClassificationLabel(item.AiClassification);
            string manualCaption = WfText("手动", "Manual");
            string manualLabel = item.ManualClassification == CandidateClassification.NotAnalyzed
                ? WfText("未设置", "Not set")
                : GetClassificationLabel(item.ManualClassification);
            string clearLabel = WfText("清除 AI 复核", "Clear AI review");
            const float layerGap = 5f;
            float innerWidth = rect.width - 14f;
            float localWidth = WorkflowUiStyle.ButtonWidth(localLabel, GameFont.Tiny);
            float aiWidth = WorkflowUiStyle.ButtonWidth(aiLabel, GameFont.Tiny);
            float manualCaptionWidth = WorkflowUiStyle.ButtonWidth(manualCaption, GameFont.Tiny) - 12f;
            float manualWidth = manualCaptionWidth + WorkflowUiStyle.ButtonWidth(manualLabel + "  ▾", GameFont.Tiny);
            float clearWidth = WorkflowUiStyle.ButtonWidth(clearLabel, GameFont.Tiny);
            bool separateLayerActions = localWidth + aiWidth + manualWidth + clearWidth + layerGap * 3f > innerWidth;
            Rect localLayerRect = new Rect(rect.x + 7f, rect.y + 4f, localWidth, 27f);
            Rect aiLayerRect = new Rect(localLayerRect.xMax + layerGap, localLayerRect.y, aiWidth, 27f);
            Rect manualLayerRect = new Rect(separateLayerActions ? localLayerRect.x : aiLayerRect.xMax + layerGap,
                separateLayerActions ? localLayerRect.yMax + 3f : localLayerRect.y, manualWidth, 27f);
            Rect clearItemAiRect = new Rect(
                manualLayerRect.xMax + layerGap,
                manualLayerRect.y,
                clearWidth,
                27f);
            DrawWorkflowEditorLayer(localLayerRect, localLabel, item.EffectiveLayer == localLayer);
            DrawWorkflowEditorLayer(aiLayerRect, aiLabel,
                item.EffectiveLayer == ClassificationLayer.AiReview);
            if (WorkflowUiStyle.LabeledDropdown(manualLayerRect, manualCaption,
                    manualLabel, manualCaptionWidth, !AutoTranslatorSettings.IsRunning, font: GameFont.Tiny))
                OpenWorkflowEditorManualClassificationMenu(item);
            if (item.EffectiveLayer == ClassificationLayer.Manual)
                Widgets.DrawBoxSolid(new Rect(manualLayerRect.x, manualLayerRect.yMax - 3f,
                    manualLayerRect.width, 3f), WorkflowUiStyle.GoodText);
            TooltipHandler.TipRegion(manualLayerRect, WfText("手动分类：", "Manual classification: ") + manualLabel);
            if (WorkflowUiStyle.Button(
                    clearItemAiRect,
                    clearLabel,
                    WorkflowButtonStyle.Stop,
                    !AutoTranslatorSettings.IsRunning &&
                    item.AiClassification != CandidateClassification.NotAnalyzed,
                    GameFont.Tiny))
                StartWorkflowEditorOperation(
                    backend => backend.ClearAiReviewAsync(new[] { item.CandidateId }),
                    WfText("清除本条 AI 复核结果", "Clear this AI review result"),
                    () => ApplyWorkflowEditorAiClassification(
                        item, CandidateClassification.NotAnalyzed),
                    true);
            TooltipHandler.TipRegion(clearItemAiRect, WfText(
                "只清除当前条目的 AI 复核结果；下次 AI 复核可以重新提交本条。",
                "Clear only this entry's AI review result so it can be submitted again."));
            float half = (rect.width - 21f) * 0.5f;
            Rect sourceLabel = new Rect(rect.x + 7f, manualLayerRect.yMax + 8f, half, 18f);
            Rect translationLabel = new Rect(sourceLabel.xMax + 7f, sourceLabel.y, half, 18f);
            Widgets.Label(sourceLabel, WfText("原文（只读）", "Source (read-only)"));
            string translationLabelText = item.TranslationState == CandidateTranslationState.Failed &&
                                          !item.TranslationIsCurrent &&
                                          !string.IsNullOrWhiteSpace(item.TranslationText)
                ? WfText("现存译文（本次失败）", "Existing translation (latest attempt failed)")
                : WfText("译文", "Translation");
            Widgets.Label(translationLabel, translationLabelText);
            if (item.EffectiveClassification == CandidateClassification.NeedsTranslation &&
                item.TranslationState == CandidateTranslationState.Failed &&
                !item.TranslationIsCurrent &&
                !string.IsNullOrWhiteSpace(item.TranslationError))
            {
                float titleWidth = Text.CalcSize(translationLabelText).x + 8f;
                Rect failureRect = new Rect(
                    translationLabel.x + titleWidth,
                    translationLabel.y,
                    Mathf.Max(0f, translationLabel.width - titleWidth),
                    translationLabel.height);
                string failureText = WfText("失败原因：", "Failure: ") +
                                     GetTranslationFailureDisplayText(item.TranslationError);
                Color previousColor = GUI.color;
                bool previousWordWrap = Text.WordWrap;
                GUI.color = WorkflowUiStyle.ErrorText;
                Text.WordWrap = false;
                GUI.BeginGroup(failureRect);
                Widgets.Label(new Rect(0f, 0f, failureRect.width, failureRect.height), failureText);
                GUI.EndGroup();
                Text.WordWrap = previousWordWrap;
                GUI.color = previousColor;
                TooltipHandler.TipRegion(failureRect, failureText);
            }
            float buttonY = rect.yMax - 38f;
            float textBoxY = sourceLabel.yMax + 2f;
            float textBoxHeight = Mathf.Max(54f, buttonY - textBoxY - 7f);
            Rect sourceBox = new Rect(sourceLabel.x, textBoxY, half, textBoxHeight);
            Rect translationBox = new Rect(translationLabel.x, textBoxY, half, textBoxHeight);
            Widgets.DrawBoxSolid(sourceBox, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(sourceBox, new Color(0.28f, 0.31f, 0.33f));
            Widgets.Label(sourceBox.ContractedBy(5f), item.SourceText ?? string.Empty);
            bool busy = AutoTranslatorSettings.IsRunning;
            GUI.color = busy ? Color.grey : Color.white;
            _workflowEditorTranslationBuffer = WorkflowTextInput.Area(
                translationBox, _workflowEditorTranslationBuffer ?? string.Empty);
            GUI.color = Color.white;

            const float buttonGap = 5f;
            float buttonWidth = (rect.width - 14f - buttonGap * 2f) / 3f;
            string[] labels =
            {
                WfText("保存译文", "Save translation"),
                WfText("删除译文", "Delete translation"),
                WfText("AI 翻译", "AI translate")
            };
            for (int i = 0; i < labels.Length; i++)
            {
                Rect button = new Rect(rect.x + 7f + i * (buttonWidth + buttonGap), buttonY, buttonWidth, 31f);
                WorkflowButtonStyle style = i == 0
                    ? WorkflowButtonStyle.Primary
                    : i == 1 ? WorkflowButtonStyle.Stop : WorkflowButtonStyle.Quiet;
                bool modelReady = i != 2 || AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Bulk);
                bool clicked = WorkflowUiStyle.Button(button, labels[i], style, !busy && modelReady, GameFont.Tiny);
                if (!modelReady)
                    TooltipHandler.TipRegion(button, WfText("未配置大模型", "No language model configured"));
                if (!clicked || busy) continue;
                switch (i)
                {
                    case 0:
                        StartWorkflowEditorOperation(backend => backend.SaveManualTranslationAsync(
                            item.CandidateId, _workflowEditorTranslationBuffer), WfText("保存译文", "Save translation"));
                        break;
                    case 1:
                        StartWorkflowEditorOperation(backend => backend.DeleteTranslationAsync(item.CandidateId),
                            WfText("删除译文", "Delete translation"));
                        break;
                    case 2:
                        StartWorkflowEditorAiTranslation(item.ModIdentity, new[] { item.CandidateId }, false);
                        break;
                }
            }
        }

        private static void DrawWorkflowEditorLayer(Rect rect, string label, bool isEffective)
        {
            Widgets.DrawBoxSolid(rect, isEffective
                ? new Color(0.12f, 0.145f, 0.165f, 1f)
                : new Color(0.10f, 0.12f, 0.135f, 0.95f));
            WorkflowUiStyle.DrawBorder(rect, new Color(0.31f, 0.35f, 0.38f));
            if (isEffective)
                Widgets.DrawBoxSolid(new Rect(rect.x, rect.yMax - 3f, rect.width, 3f),
                    WorkflowUiStyle.GoodText);
            GUI.color = isEffective ? Color.white : WorkflowUiStyle.MutedText;
            bool previousWordWrap = Text.WordWrap;
            Text.WordWrap = false;
            Widgets.Label(new Rect(rect.x + 5f, rect.y + 3f, rect.width - 10f, rect.height - 6f), label);
            Text.WordWrap = previousWordWrap;
            GUI.color = Color.white;
            TooltipHandler.TipRegion(
                rect,
                isEffective
                    ? WfText("当前生效的有效分类结果。", "This is the effective classification result.")
                    : WfText("此分类层当前仅作为参考，未覆盖有效分类。",
                        "This classification layer is currently reference-only."));
        }

        private static void SelectWorkflowEditorMod(ModMetaData mod, string modIdentity = null)
        {
            if (mod == null) return;
            string identity = !string.IsNullOrWhiteSpace(modIdentity)
                ? modIdentity
                : ModAnalysisTargetFactory.CreateModIdentity(mod);
            SelectWorkflowEditorScope(identity, mod.PackageId ?? string.Empty,
                mod.Name ?? mod.PackageId ?? string.Empty);
        }

        private static void SelectWorkflowEditorScope(string modIdentity, string packageId, string displayName)
        {
            _workflowEditorAllMods = string.IsNullOrEmpty(modIdentity);
            _workflowEditorSelectedModIdentity = modIdentity;
            _workflowEditorSelectedModPackageId = packageId;
            _workflowEditorSelectedModDisplayName = displayName;
            ResetWorkflowEditorQuery();
        }

        private static void SelectWorkflowEditorCandidate(WorkflowCandidateEditorItem item)
        {
            if (item == null) return;
            _workflowEditorSelectedCandidateId = item.CandidateId;
            _workflowEditorTranslationBuffer = item.TranslationText ?? string.Empty;
        }

        private static void ToggleWorkflowEditorSelectionMode()
        {
            _workflowEditorListSelection.StopDrag();
            _workflowEditorSelectAllTask = null;
            if (_workflowEditorMultiSelectMode)
            {
                if (_workflowEditorSelectedCandidateIds.Count == 1)
                {
                    string candidateId = _workflowEditorSelectedCandidateIds.First();
                    WorkflowCandidateEditorItem item = _workflowEditorSnapshot?.Candidates?
                        .FirstOrDefault(candidate => string.Equals(
                            candidate.CandidateId, candidateId, StringComparison.Ordinal));
                    if (item != null) SelectWorkflowEditorCandidate(item);
                }
                _workflowEditorSelectedCandidateIds.Clear();
                _workflowEditorMultiSelectMode = false;
                return;
            }

            _workflowEditorSelectedCandidateIds.Clear();
            if (!string.IsNullOrWhiteSpace(_workflowEditorSelectedCandidateId))
                _workflowEditorSelectedCandidateIds.Add(_workflowEditorSelectedCandidateId);
            _workflowEditorMultiSelectMode = true;
        }

        private static void OpenWorkflowEditorClassificationCleanup()
        {
            string modIdentity = _workflowEditorSelectedModIdentity;
            if (string.IsNullOrWhiteSpace(modIdentity)) return;
            Find.WindowStack.Add(new Window_WorkflowResultCleanup(
                new[] { modIdentity },
                options => StartWorkflowEditorOperation(
                    async backend =>
                    {
                        WorkflowResultCleanupSummary result = await backend.ClearModResultsAsync(
                            new[] { modIdentity }, options);
                        ATC_Dispatcher.RunOnMainThread(() => Messages.Message(
                            WfText(
                                "已清除当前 Mod 的分类数据：AI 复核 " +
                                result.AiReviewCandidateCount.ToString("N0") + " 条，手动分类 " +
                                result.ManualClassificationCandidateCount.ToString("N0") + " 条。",
                                "Cleared classification data for the current mod: AI review " +
                                result.AiReviewCandidateCount.ToString("N0") + ", manual classifications " +
                                result.ManualClassificationCandidateCount.ToString("N0") + "."),
                            MessageTypeDefOf.PositiveEvent,
                            false));
                    },
                    WfText("清除当前 Mod 的分类数据", "Clear classifications for current mod")),
                false,
                WfText("清除当前 Mod 的分类数据", "Clear current mod classifications")));
        }

        private static void SetWorkflowEditorCandidateSelected(string candidateId, bool selected)
        {
            if (string.IsNullOrWhiteSpace(candidateId)) return;
            if (selected) _workflowEditorSelectedCandidateIds.Add(candidateId);
            else _workflowEditorSelectedCandidateIds.Remove(candidateId);
        }

        private static async void SelectAllWorkflowEditorCandidates(
            List<WorkflowCandidateEditorItem> items, int totalItems)
        {
            _workflowEditorListSelection.StopDrag();
            string[] pageIds = items.Select(item => item.CandidateId).ToArray();
            if (pageIds.Length >= totalItems)
            {
                _workflowEditorSelectedCandidateIds.UnionWith(pageIds);
                return;
            }

            Task<List<string>> request = null;
            List<string> matchingIds = null;
            string error = null;
            try
            {
                WorkflowBackend backend = WorkflowBackendRuntime.GetOrCreate();
                string modIdentity = _workflowEditorSelectedModIdentity;
                string targetLanguage = _workflowEditorTargetLanguage;
                string search = _workflowEditorCandidateSearch;
                CandidateClassification? classification = GetWorkflowEditorClassificationQuery();
                int translationFilter = (int)_workflowEditorTranslationFilter;
                bool requireManualClassification =
                    _workflowEditorClassificationFilter == WorkflowEditorClassificationFilter.ManualClassified;
                request = Task.Run(() => backend.GetEditorCandidateIds(modIdentity, targetLanguage,
                    search, classification, translationFilter, requireManualClassification));
                _workflowEditorSelectAllTask = request;
                matchingIds = await request.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex.GetBaseException().Message;
            }

            ATC_Dispatcher.RunOnMainThread(() =>
            {
                if (_workflowEditorSelectAllTask != request) return;
                _workflowEditorSelectAllTask = null;
                if (matchingIds != null)
                {
                    _workflowEditorSelectedCandidateIds.UnionWith(matchingIds);
                    // Single-entry edits can leave a row in the current page snapshot.
                    _workflowEditorSelectedCandidateIds.UnionWith(pageIds);
                    return;
                }
                string message = WfText("全选失败", "Could not select all entries") + "\n" + error;
                AutoTranslatorSettings.AddErrorLog(message);
                Messages.Message(message, MessageTypeDefOf.RejectInput, false);
            });
        }

        private static void StartWorkflowEditorAiTranslation(
            string modIdentity,
            ICollection<string> candidateIds,
            bool clearSelectionAfterStart)
        {
            List<string> selected = (candidateIds ?? Array.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal).ToList();
            if (selected.Count == 0) return;
            if (!_workflowModsByIdentity.TryGetValue(modIdentity, out ModMetaData mod) || mod == null)
            {
                AutoTranslatorSettings.AddErrorLog(
                    WfText("无法找到当前 Mod，不能开始 AI 翻译。",
                        "The current Mod could not be resolved for AI translation."));
                return;
            }

            HashSet<string> selectedSet = new HashSet<string>(selected, StringComparer.Ordinal);
            StartWorkflowEditorOperation(
                backend => backend.RunCandidateAiTranslationAsync(mod, selected),
                selected.Count == 1
                    ? WfText("AI 翻译当前条目", "AI translate selected entry")
                    : WfText("AI 批量翻译所选条目", "AI translate selected entries"),
                () =>
                {
                    foreach (WorkflowCandidateEditorItem item in
                             _workflowEditorSnapshot?.Candidates ??
                             new List<WorkflowCandidateEditorItem>())
                    {
                        if (selectedSet.Contains(item.CandidateId))
                        {
                            if (item.EffectiveClassification != CandidateClassification.NeedsTranslation)
                            {
                                ApplyWorkflowEditorManualClassification(
                                    item, CandidateClassification.NeedsTranslation);
                            }
                        }
                    }
                    if (clearSelectionAfterStart)
                        _workflowEditorSelectedCandidateIds.Clear();
                });
            Messages.Message(
                selected.Count == 1
                    ? WfText("已提交当前条目的 AI 翻译。", "AI translation submitted for the current entry.")
                    : WfText("已提交 ", "Submitted ") + selected.Count +
                      WfText(" 个条目的 AI 翻译。", " entries for AI translation."),
                MessageTypeDefOf.NeutralEvent,
                false);
        }

        private static WorkflowCandidateEditorItem GetSelectedWorkflowEditorCandidate()
        {
            return _workflowEditorSnapshot?.Candidates?.FirstOrDefault(item =>
                string.Equals(item.CandidateId, _workflowEditorSelectedCandidateId, StringComparison.Ordinal));
        }

        private static List<WorkflowCandidateEditorItem> GetFilteredWorkflowEditorCandidates()
        {
            return (_workflowEditorSnapshot?.Candidates ?? new List<WorkflowCandidateEditorItem>())
                .Take(WorkflowEditorPageSize).ToList();
        }

        private static IEnumerable<WorkflowModMetadataSnapshot> GetWorkflowEditorEditableMods()
        {
            return _workflowModMetadataCache.Where(mod => mod != null && !mod.IsProtectedSystemPackage);
        }

        private static bool CanOpenWorkflowEditorReplacement()
        {
            return !AutoTranslatorSettings.IsRunning &&
                (_workflowEditorAllMods ? GetWorkflowEditorEditableMods().Any() :
                    !string.IsNullOrEmpty(_workflowEditorSelectedModIdentity));
        }

        internal static bool IsWorkflowEditorReplaceShortcut()
        {
            Event input = Event.current;
            return AutoTranslatorSettings.ActiveTab == AutoTranslatorSettings.EditorTabIndex &&
                input != null && input.type == EventType.KeyDown && input.keyCode == KeyCode.H &&
                input.control && !input.shift && !input.alt && string.IsNullOrEmpty(Input.compositionString);
        }

        internal static bool TryOpenWorkflowEditorReplacement()
        {
            if (!CanOpenWorkflowEditorReplacement()) return false;
            var mods = GetWorkflowEditorEditableMods()
                .Where(mod => _workflowEditorAllMods || mod.ModIdentity == _workflowEditorSelectedModIdentity)
                .ToDictionary(mod => mod.ModIdentity, mod => mod.DisplayName, StringComparer.Ordinal);
            if (mods.Count == 0) return false;

            string scope = _workflowEditorAllMods ? WfText("全部 Mod", "All mods") : mods.Values.First();
            Find.WindowStack.Add(new Window_WorkflowTranslationReplacement(
                mods, scope, WorkflowRuntimeSettings.GetTargetLanguageFolder(), _workflowEditorSearchDraft,
                () =>
                {
                    _workflowEditorRefreshRequested = true;
                    _workflowOperationCompletionPendingRefresh = true;
                }));
            return true;
        }

        internal static bool IsWorkflowEditorSearchEnter(out bool translationSearchFocused)
        {
            translationSearchFocused = false;
            Event input = Event.current;
            if (input == null || input.type != EventType.KeyDown ||
                (input.keyCode != KeyCode.Return && input.keyCode != KeyCode.KeypadEnter) ||
                AutoTranslatorSettings.ActiveTab != AutoTranslatorSettings.EditorTabIndex) return false;
            string focusedControl = GUI.GetNameOfFocusedControl();
            translationSearchFocused = focusedControl == WorkflowEditorTranslationSearchControl;
            return translationSearchFocused || focusedControl == WorkflowEditorModSearchControl;
        }

        internal static void HandleWorkflowEditorSearchEnter(bool translationSearchFocused)
        {
            // The first Enter can belong to the input method while it is composing text.
            if (!string.IsNullOrEmpty(Input.compositionString)) return;
            if (translationSearchFocused) SubmitWorkflowEditorSearch();
            Event.current.Use();
        }

        private static void SubmitWorkflowEditorSearch()
        {
            string search = _workflowEditorSearchDraft.Trim();
            bool pending = _workflowEditorRefreshRequested ||
                (_workflowEditorLoadTask != null && _workflowEditorLoadQueryVersion == _workflowEditorQueryVersion);
            if (pending && _workflowEditorPageIndex == 0 &&
                string.Equals(search, _workflowEditorCandidateSearch, StringComparison.Ordinal)) return;

            _workflowEditorCandidateSearch = search;
            ResetWorkflowEditorQuery();
        }

        private static void UpdateWorkflowEditorSnapshot()
        {
            RefreshWorkflowModMetadataCacheIfNeeded();
            string targetLanguage = WorkflowRuntimeSettings.GetTargetLanguageFolder();
            if (!string.Equals(targetLanguage, _workflowEditorTargetLanguage, StringComparison.Ordinal) ||
                (_workflowEditorAllMods && _workflowEditorScopeModVersion != _workflowModMetadataVersion))
            {
                _workflowEditorTargetLanguage = targetLanguage;
                _workflowEditorScopeModVersion = _workflowModMetadataVersion;
                ResetWorkflowEditorQuery();
            }

            bool busy = AutoTranslatorSettings.IsRunning;
            if (_workflowEditorPreviouslyBusy && !busy)
            {
                if (_workflowEditorSuppressNextIdleRefresh)
                    _workflowEditorSuppressNextIdleRefresh = false;
                else
                    _workflowEditorRefreshRequested = true;
            }
            _workflowEditorPreviouslyBusy = busy;
            if (_workflowEditorLoadTask != null && _workflowEditorLoadTask.IsCompleted)
            {
                bool isCurrentQuery = _workflowEditorLoadQueryVersion == _workflowEditorQueryVersion;
                try
                {
                    WorkflowEditorSnapshot loaded = _workflowEditorLoadTask.GetAwaiter().GetResult();
                    if (isCurrentQuery)
                    {
                        int lastPage = Math.Max(0, loaded.TotalCount - 1) / WorkflowEditorPageSize;
                        if (_workflowEditorPageIndex > lastPage)
                            SetWorkflowEditorPage(lastPage, lastPage + 1);
                        else
                        {
                            _workflowEditorSnapshot = loaded;
                            WorkflowCandidateEditorItem selected = GetSelectedWorkflowEditorCandidate();
                            _workflowEditorTranslationBuffer = selected?.TranslationText ?? string.Empty;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (isCurrentQuery) _workflowEditorLoadError = ex.GetBaseException().Message;
                }
                _workflowEditorLoadTask = null;
            }
            if (_workflowEditorLoadTask != null || !_workflowEditorRefreshRequested) return;

            _workflowEditorRefreshRequested = false;
            _workflowEditorLoadError = string.Empty;
            WorkflowBackend backend;
            try { backend = WorkflowBackendRuntime.GetOrCreate(); }
            catch (Exception ex)
            {
                _workflowEditorLoadError = ex.GetBaseException().Message;
                return;
            }

            string selectedModIdentity = _workflowEditorSelectedModIdentity;
            string selectedPackageId = _workflowEditorSelectedModPackageId;
            string selectedDisplayName = _workflowEditorSelectedModDisplayName;
            string[] allModIdentities = _workflowEditorAllMods
                ? GetWorkflowEditorEditableMods().Select(mod => mod.ModIdentity).ToArray()
                : null;
            string search = _workflowEditorCandidateSearch;
            CandidateClassification? classification = GetWorkflowEditorClassificationQuery();
            bool requireManualClassification =
                _workflowEditorClassificationFilter == WorkflowEditorClassificationFilter.ManualClassified;
            int translationFilter = (int)_workflowEditorTranslationFilter;
            int pageIndex = _workflowEditorPageIndex;
            _workflowEditorLoadQueryVersion = _workflowEditorQueryVersion;
            _workflowEditorLoadTask = Task.Run(() => backend.GetEditorSnapshot(
                selectedModIdentity, selectedPackageId, selectedDisplayName,
                search, classification, translationFilter, pageIndex, WorkflowEditorPageSize,
                requireManualClassification, allModIdentities, targetLanguage));
        }

        private static CandidateClassification? GetWorkflowEditorClassificationQuery()
        {
            switch (_workflowEditorClassificationFilter)
            {
                case WorkflowEditorClassificationFilter.NeedsTranslation: return CandidateClassification.NeedsTranslation;
                case WorkflowEditorClassificationFilter.Undetermined: return CandidateClassification.Undetermined;
                case WorkflowEditorClassificationFilter.NoTranslationNeeded: return CandidateClassification.NoTranslationNeeded;
                default: return null;
            }
        }

        private static void ResetWorkflowEditorQuery()
        {
            _workflowEditorPageIndex = 0;
            _workflowEditorSelectAllTask = null;
            _workflowEditorSelectedCandidateIds.Clear();
            RequestWorkflowEditorPage();
        }

        private static void RequestWorkflowEditorPage()
        {
            _workflowEditorListSelection.StopDrag();
            _workflowEditorQueryVersion++;
            _workflowEditorSnapshot = null;
            _workflowEditorLoadError = string.Empty;
            _workflowEditorCandidateScroll = Vector2.zero;
            _workflowEditorSelectedCandidateId = string.Empty;
            _workflowEditorTranslationBuffer = string.Empty;
            _workflowEditorRefreshRequested = true;
        }

        private static async void StartWorkflowEditorOperation(
            Func<WorkflowBackend, Task> operation,
            string displayName,
            Action applySnapshotChange = null,
            bool preserveFilterSnapshot = false)
        {
            try
            {
                if (preserveFilterSnapshot) _workflowEditorSuppressNextIdleRefresh = true;
                Stopwatch submitTimer = Stopwatch.StartNew();
                WorkflowBackend backend = WorkflowBackendRuntime.GetOrCreate();
                Task workflowTask = operation(backend);
                submitTimer.Stop();
                AutoTranslatorSettings.AddLog(
                    "⏱ " + displayName + WfText("：主线程提交耗时 ", ": UI submission took ") +
                    submitTimer.ElapsedMilliseconds + " ms");
                await workflowTask;
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (!(workflowTask is Task<AiStepEstimate> aiTask) || aiTask.Result.FailedCount == 0)
                        AutoTranslatorSettings.AddLog("✅ " + displayName);
                    applySnapshotChange?.Invoke();
                    if (!preserveFilterSnapshot) _workflowEditorRefreshRequested = true;
                    else if (!_workflowEditorPreviouslyBusy) _workflowEditorSuppressNextIdleRefresh = false;
                    _workflowOperationCompletionPendingRefresh = true;
                });
            }
            catch (WorkflowTokenBudgetStoppedException ex)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    _workflowEditorRefreshRequested = true;
                    _workflowOperationCompletionPendingRefresh = true;
                    ShowWorkflowTranslationStopped(ex.Message);
                });
            }
            catch (OperationCanceledException)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (!_workflowEditorPreviouslyBusy) _workflowEditorSuppressNextIdleRefresh = false;
                    AutoTranslatorSettings.AddLog("🛑 " + displayName + " " + WfText("已停止", "stopped"));
                });
            }
            catch (Exception ex)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (!_workflowEditorPreviouslyBusy) _workflowEditorSuppressNextIdleRefresh = false;
                    string message = displayName + ": " + ex.Message;
                    AutoTranslatorSettings.AddErrorLog(message);
                    Messages.Message(message, MessageTypeDefOf.RejectInput, false);
                });
            }
        }

        private static void SetWorkflowEditorClassification(
            WorkflowCandidateEditorItem item,
            CandidateClassification classification)
        {
            StartWorkflowEditorOperation(
                backend => backend.SetManualClassificationAsync(new[] { item.CandidateId }, classification),
                WfText("更新手动分类", "Update manual classification"),
                () => ApplyWorkflowEditorManualClassification(item, classification),
                true);
        }

        private static void ApplyWorkflowEditorManualClassification(
            WorkflowCandidateEditorItem item,
            CandidateClassification classification)
        {
            item.ManualClassification = classification;
            RefreshWorkflowEditorEffectiveClassification(item);
        }

        private static void ApplyWorkflowEditorAiClassification(
            WorkflowCandidateEditorItem item,
            CandidateClassification classification)
        {
            item.AiClassification = classification;
            item.AiClassificationIsCurrent = classification != CandidateClassification.NotAnalyzed;
            RefreshWorkflowEditorEffectiveClassification(item);
        }

        private static void RefreshWorkflowEditorEffectiveClassification(WorkflowCandidateEditorItem item)
        {
            if (item.ManualClassification != CandidateClassification.NotAnalyzed)
            {
                item.EffectiveClassification = item.ManualClassification;
                item.EffectiveLayer = ClassificationLayer.Manual;
                return;
            }
            if (item.OfficialKeyedLocalization || item.SourceAlreadyTargetLanguage)
            {
                item.EffectiveClassification = item.XmlClassification;
                item.EffectiveLayer = ClassificationLayer.Xml;
                return;
            }
            if (item.AiClassificationIsCurrent &&
                item.AiClassification != CandidateClassification.NotAnalyzed)
            {
                item.EffectiveClassification = item.AiClassification;
                item.EffectiveLayer = ClassificationLayer.AiReview;
                return;
            }
            CandidateClassification local = item.SourceDomain == CandidateSourceDomain.Dll
                ? item.DllClassification
                : item.XmlClassification;
            item.EffectiveClassification = local == CandidateClassification.NotAnalyzed
                ? CandidateClassification.Undetermined
                : local;
            item.EffectiveLayer = local == CandidateClassification.NotAnalyzed
                ? (ClassificationLayer?)null
                : item.SourceDomain == CandidateSourceDomain.Dll
                    ? ClassificationLayer.Dll
                    : ClassificationLayer.Xml;
        }

        private static void OpenWorkflowEditorManualClassificationMenu(WorkflowCandidateEditorItem item)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            AddWorkflowEditorManualClassificationOption(options, item,
                CandidateClassification.NotAnalyzed,
                WfText("未设置（跟随自动结果）", "Not set (follow automatic result)"));
            AddWorkflowEditorManualClassificationOption(options, item,
                CandidateClassification.NeedsTranslation, WfText("需要翻译", "Needs translation"));
            AddWorkflowEditorManualClassificationOption(options, item,
                CandidateClassification.Undetermined, WfText("待复核", "Needs review"));
            AddWorkflowEditorManualClassificationOption(options, item,
                CandidateClassification.NoTranslationNeeded, WfText("无需翻译", "No translation needed"));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void AddWorkflowEditorManualClassificationOption(
            ICollection<FloatMenuOption> options,
            WorkflowCandidateEditorItem item,
            CandidateClassification classification,
            string label)
        {
            string prefix = item.ManualClassification == classification ? "✓ " : "   ";
            options.Add(new FloatMenuOption(prefix + label, () =>
            {
                if (classification == CandidateClassification.NotAnalyzed)
                {
                    StartWorkflowEditorOperation(
                        backend => backend.ClearManualClassificationAsync(new[] { item.CandidateId }),
                        WfText("清除手动分类", "Clear manual classification"),
                        () => ApplyWorkflowEditorManualClassification(item, classification),
                        true);
                    return;
                }
                SetWorkflowEditorClassification(item, classification);
            }));
        }

        private static string GetEditorClassificationFilterLabel()
        {
            switch (_workflowEditorClassificationFilter)
            {
                case WorkflowEditorClassificationFilter.NeedsTranslation: return WfText("需要翻译", "Needs translation");
                case WorkflowEditorClassificationFilter.Undetermined: return WfText("待判定", "Undetermined");
                case WorkflowEditorClassificationFilter.NoTranslationNeeded: return WfText("无需翻译", "No translation");
                case WorkflowEditorClassificationFilter.ManualClassified: return WfText("有手动分类", "Manual");
                default: return WfText("全部", "All");
            }
        }

        private static void OpenWorkflowEditorClassificationFilterMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            AddWorkflowEditorClassificationFilterOption(options,
                WorkflowEditorClassificationFilter.All, WfText("全部", "All"));
            AddWorkflowEditorClassificationFilterOption(options,
                WorkflowEditorClassificationFilter.NeedsTranslation, WfText("需要翻译", "Needs translation"));
            AddWorkflowEditorClassificationFilterOption(options,
                WorkflowEditorClassificationFilter.Undetermined, WfText("待判定", "Undetermined"));
            AddWorkflowEditorClassificationFilterOption(options,
                WorkflowEditorClassificationFilter.NoTranslationNeeded, WfText("无需翻译", "No translation"));
            AddWorkflowEditorClassificationFilterOption(options,
                WorkflowEditorClassificationFilter.ManualClassified, WfText("有手动分类", "Has manual classification"));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void AddWorkflowEditorClassificationFilterOption(
            ICollection<FloatMenuOption> options,
            WorkflowEditorClassificationFilter filter,
            string label)
        {
            string prefix = _workflowEditorClassificationFilter == filter ? "✓ " : "   ";
            options.Add(new FloatMenuOption(prefix + label, () =>
            {
                if (_workflowEditorClassificationFilter == filter) return;
                _workflowEditorClassificationFilter = filter;
                ResetWorkflowEditorQuery();
            }));
        }

        private static string GetEditorTranslationFilterLabel()
        {
            switch (_workflowEditorTranslationFilter)
            {
                case WorkflowEditorTranslationFilter.Untranslated: return WfText("未翻译", "Untranslated");
                case WorkflowEditorTranslationFilter.Translated: return WfText("已翻译", "Translated");
                case WorkflowEditorTranslationFilter.Failed: return WfText("失败", "Failed");
                default: return WfText("全部", "All");
            }
        }

        private static void OpenWorkflowEditorTranslationFilterMenu()
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            AddWorkflowEditorTranslationFilterOption(options,
                WorkflowEditorTranslationFilter.All, WfText("全部", "All"));
            AddWorkflowEditorTranslationFilterOption(options,
                WorkflowEditorTranslationFilter.Untranslated, WfText("未翻译", "Untranslated"));
            AddWorkflowEditorTranslationFilterOption(options,
                WorkflowEditorTranslationFilter.Translated, WfText("已翻译", "Translated"));
            AddWorkflowEditorTranslationFilterOption(options,
                WorkflowEditorTranslationFilter.Failed, WfText("失败", "Failed"));
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void AddWorkflowEditorTranslationFilterOption(
            ICollection<FloatMenuOption> options,
            WorkflowEditorTranslationFilter filter,
            string label)
        {
            string prefix = _workflowEditorTranslationFilter == filter ? "✓ " : "   ";
            options.Add(new FloatMenuOption(prefix + label, () =>
            {
                if (_workflowEditorTranslationFilter == filter) return;
                _workflowEditorTranslationFilter = filter;
                ResetWorkflowEditorQuery();
            }));
        }

        private static string GetClassificationLabel(CandidateClassification value)
        {
            switch (value)
            {
                case CandidateClassification.NeedsTranslation: return WfText("需要翻译", "Needs");
                case CandidateClassification.NoTranslationNeeded: return WfText("无需翻译", "No translation");
                case CandidateClassification.Undetermined: return WfText("待判定", "Undetermined");
                default: return WfText("未分析", "Not analyzed");
            }
        }

        private static string GetLayerLabel(ClassificationLayer? layer)
        {
            if (!layer.HasValue) return WfText("系统回退", "Fallback");
            switch (layer.Value)
            {
                case ClassificationLayer.Manual: return WfText("手动", "Manual");
                case ClassificationLayer.AiReview: return "AI";
                case ClassificationLayer.Dll: return "DLL";
                default: return "XML";
            }
        }

        private static string GetTranslationStateLabel(WorkflowCandidateEditorItem item)
        {
            if (item.EffectiveClassification != CandidateClassification.NeedsTranslation)
                return WfText("不适用", "Not applicable");
            if (item.TranslationIsCurrent && !string.IsNullOrWhiteSpace(item.TranslationText))
                return WfText("已翻译", "Translated") + " · " + GetTranslationOriginLabel(item.TranslationOrigin);
            if (item.TranslationState == CandidateTranslationState.Failed) return WfText("失败", "Failed");
            if (item.TranslationState == CandidateTranslationState.Translating) return WfText("翻译中", "Translating");
            return WfText("未翻译", "Untranslated");
        }

        private static string GetTranslationFailureDisplayText(string storedError)
        {
            string reason = storedError ?? string.Empty;
            string rejectedOutput = string.Empty;
            if (reason.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    JObject payload = JObject.Parse(reason);
                    if (string.Equals(payload["format"]?.ToString(),
                            "atc-translation-failure-v1", StringComparison.Ordinal))
                    {
                        reason = payload["reason"]?.ToString() ?? string.Empty;
                        rejectedOutput = payload["rejectedOutput"]?.ToString() ?? string.Empty;
                    }
                }
                catch { }
            }

            string localized = LocalizeTranslationFailureReason(reason);
            if (!string.IsNullOrWhiteSpace(rejectedOutput))
                localized += WfText("；本次被拒绝的译文：", "; rejected translation: ") + rejectedOutput;
            return localized;
        }

        private static string LocalizeTranslationFailureReason(string reason)
        {
            switch ((reason ?? string.Empty).Trim())
            {
                case "The provider returned an empty or unusable translation.":
                    return WfText("模型没有返回可用译文。", "The model returned no usable translation.");
                case "The provider returned the unchanged protected-token source text.":
                    return WfText("模型原样返回了含占位符的外语原文。", "The model returned the unchanged foreign source containing placeholders.");
                case "A protected token was changed or lost.":
                    return WfText("占位符或语法变量被改动、丢失或次数不一致。", "A placeholder or grammar variable was changed, lost, or repeated the wrong number of times.");
                case "A format argument such as {0} was changed or lost.":
                    return WfText("{0} 一类格式参数被改动或丢失。", "A format argument such as {0} was changed or lost.");
                case "A [title:] tag was changed or lost.":
                    return WfText("[title:] 标签被改动或丢失。", "A [title:] tag was changed or lost.");
                case "The result uses the wrong Chinese writing variant.":
                    return WfText("译文使用了错误的简繁体。", "The result uses the wrong Chinese writing variant.");
                case "The result contains unexpected text from another writing system.":
                    return WfText("译文中残留了不应出现的其他文字体系。", "The result contains unexpected text from another writing system.");
                case "The result still appears to contain untranslated English.":
                    return WfText("译文中仍有疑似未翻译的英文。", "The result still appears to contain untranslated English.");
                case "The result did not pass language-quality validation.":
                    return WfText("译文未通过目标语言质量检查。", "The result did not pass language-quality validation.");
                default:
                    return string.IsNullOrWhiteSpace(reason)
                        ? WfText("未记录具体原因。", "No detailed reason was recorded.")
                        : reason;
            }
        }

        private static string GetTranslationOriginLabel(TranslationOrigin origin)
        {
            switch (origin)
            {
                case TranslationOrigin.AiTranslation: return WfText("AI 翻译", "AI translation");
                case TranslationOrigin.Cloud: return WfText("云端下载", "Cloud download");
                case TranslationOrigin.ModNative: return WfText("Mod 自带", "Mod native");
                case TranslationOrigin.ThirdParty: return WfText("第三方译文", "Third-party");
                case TranslationOrigin.Manual: return WfText("手工翻译", "Manual");
                default: return WfText("未知来源", "Unknown origin");
            }
        }
    }
}
