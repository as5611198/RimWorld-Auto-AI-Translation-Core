using System;
using System.Collections.Generic;
using System.Linq;
using AutoTranslator_Core.Workflow;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    public sealed class Window_ReferenceDictionary : Window
    {
        private enum Filter { All, Custom, BuiltIn, Disabled }
        private const float RowHeight = 46f;
        private readonly WorkflowBackend _backend;
        private readonly string _language;
        private readonly HashSet<string> _selected = new HashSet<string>(StringComparer.Ordinal);
        private readonly WorkflowListSelection _selection;
        private readonly List<ReferenceDictionaryEntry> _entries = new List<ReferenceDictionaryEntry>();
        private readonly Dictionary<string, WorkflowModMetadataSnapshot> _mods =
            new Dictionary<string, WorkflowModMetadataSnapshot>(StringComparer.Ordinal);
        private List<ReferenceDictionaryEntry> _visible = new List<ReferenceDictionaryEntry>();
        private List<string> _selectable = new List<string>();
        private ReferenceDictionaryEntry _editing;
        private Vector2 _scroll, _editorScroll;
        private string _search = string.Empty;
        private Filter _filter;
        private bool _sortByTarget, _descending;
        private string _message = string.Empty;
        private bool _failed, _loaded;

        public Window_ReferenceDictionary()
        {
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            closeOnAccept = false;
            draggable = true;
            _backend = WorkflowBackendRuntime.GetOrCreate();
            _language = WorkflowRuntimeSettings.GetTargetLanguageFolder();
            _selection = new WorkflowListSelection(_selected);
            Edit(new ReferenceDictionaryEntry { TargetLanguage = _language });
            try
            {
                foreach (var mod in _backend.GetReferenceDictionaryScopes())
                    _mods[mod.ModIdentity] = mod;
                _entries.AddRange(_backend.GetReferenceDictionaryEntries(_language));
                Refilter();
                _loaded = true;
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }

        public override Vector2 InitialSize => new Vector2(1120f, 680f);
        private static string T(string chinese, string english) => AutoTranslatorMod.WfText(chinese, english);

        private void Edit(ReferenceDictionaryEntry entry)
        {
            _editing = entry.CopyForEditing();
            _editorScroll = Vector2.zero;
            _selection.StopDrag();
            if (_loaded) Report(string.Empty);
        }

        private void Report(string message, bool failed = false)
        {
            _message = message;
            _failed = failed;
        }

        private string ScopeName(string identity)
        {
            if (string.IsNullOrEmpty(identity)) return T("全部 Mod 共用", "All mods");
            return _mods.TryGetValue(identity, out var mod) ? mod.DisplayName : identity;
        }

        private static string FilterLabel(Filter filter)
        {
            switch (filter)
            {
                case Filter.Custom: return T("自建", "Custom");
                case Filter.BuiltIn: return T("内置", "Built-in");
                case Filter.Disabled: return T("已停用", "Disabled");
                default: return T("全部", "All");
            }
        }

        private void Refilter(bool resetScroll = true)
        {
            _selection.StopDrag();
            if (resetScroll) _scroll = Vector2.zero;
            string term = _search.Trim();
            bool Contains(string value) => value != null && value.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            bool Matches(ReferenceDictionaryEntry item)
            {
                if ((_filter == Filter.Custom && !item.CanDelete) ||
                    (_filter == Filter.BuiltIn && item.CanDelete) ||
                    (_filter == Filter.Disabled && item.Enabled)) return false;
                return term.Length == 0 || Contains(item.SourceForm) || Contains(item.TargetForm) ||
                    Contains(item.ContextHint) || Contains(item.PartOfSpeech) || Contains(item.ExampleText) ||
                    Contains(ScopeName(item.ScopeModIdentity)) || Contains(item.ScopeModIdentity) ||
                    (_mods.TryGetValue(item.ScopeModIdentity ?? string.Empty, out var mod) && Contains(mod.PackageId));
            }
            string SortValue(ReferenceDictionaryEntry item) => _sortByTarget ? item.TargetForm : item.SourceForm;
            var matches = _entries.Where(Matches);
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            var ordered = _descending ? matches.OrderByDescending(SortValue, comparer) : matches.OrderBy(SortValue, comparer);
            _visible = ordered.ThenBy(item => item.ContextHint, comparer)
                .ThenBy(item => item.EntryId, StringComparer.Ordinal).ToList();
            _selectable = _visible.Where(item => item.CanDelete).Select(item => item.EntryId).ToList();
        }

        public override void DoWindowContents(Rect rect)
        {
            bool canEdit = _loaded && !AutoTranslatorSettings.IsRunning;
            _selection.Update(canEdit);
            Text.Font = GameFont.Small;
            Rect header = new Rect(0f, 0f, rect.width, 38f);
            Widgets.DrawBoxSolid(header, WorkflowUiStyle.Header);
            Widgets.DrawBoxSolid(new Rect(0f, 0f, 4f, header.height), WorkflowUiStyle.GoodText);
            WorkflowUiStyle.SingleLineLabel(new Rect(14f, 0f, rect.width - 50f, header.height),
                T("参考字典", "Reference dictionary") + " · " + _language, GameFont.Medium);

            float leftWidth = Mathf.Min(rect.width * 0.61f, Mathf.Max(rect.width * 0.54f, rect.width - 355f));
            Rect left = new Rect(0f, 46f, leftWidth, rect.height - 96f);
            Rect right = new Rect(left.xMax + 12f, left.y, rect.width - leftWidth - 12f, left.height);
            DrawSearch(new Rect(left.x, left.y, left.width, 32f));
            float selectionHeight = left.width < 490f ? 54f : 30f;
            DrawSelectionBar(new Rect(left.x, left.y + 38f, left.width, selectionHeight), canEdit);
            float listTop = 44f + selectionHeight;
            DrawList(new Rect(left.x, left.y + listTop, left.width, left.height - listTop), canEdit);
            DrawEditor(right, canEdit);
            DrawFooter(new Rect(0f, rect.height - 40f, rect.width, 36f), canEdit);
        }

        private void DrawSearch(Rect rect)
        {
            const float label = 62f;
            var filter = new Rect(rect.xMax - 166f, rect.y, 166f, rect.height);
            var clear = new Rect(filter.x - 36f, rect.y + 1f, 28f, 30f);
            var field = new Rect(rect.x + label, clear.y, clear.x - rect.x - label - 4f, clear.height);
            WorkflowUiStyle.SingleLineLabel(new Rect(rect.x, rect.y, label, rect.height),
                T("搜索", "Search"), GameFont.Small);
            string search = Widgets.TextField(field, _search);
            TooltipHandler.TipRegion(field, T("搜索原词、译名、词性、语境、例句或 Mod 名称与包 ID。",
                "Search terms, translations, parts of speech, context, examples, mod names or package IDs."));
            if (WorkflowUiStyle.Button(clear, "×", WorkflowButtonStyle.Quiet, search.Length > 0))
                search = string.Empty;
            TooltipHandler.TipRegion(clear, T("清除搜索", "Clear search"));
            if (search != _search)
            {
                _search = search;
                Refilter();
            }
            if (WorkflowUiStyle.LabeledDropdown(filter, T("显示", "Show"), FilterLabel(_filter), 52f))
            {
                var options = new List<FloatMenuOption>();
                foreach (Filter value in Enum.GetValues(typeof(Filter)))
                {
                    Filter captured = value;
                    options.Add(new FloatMenuOption(FilterLabel(value), () => { _filter = captured; Refilter(); }));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
        }

        private void DrawSelectionBar(Rect rect, bool canEdit)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.RaisedPanel);
            string all = T("全选", "Select all"), invert = T("反选", "Invert"), clear = T("清空", "Clear");
            float width = Mathf.Max(WorkflowUiStyle.ButtonWidth(all, GameFont.Tiny),
                Mathf.Max(WorkflowUiStyle.ButtonWidth(invert, GameFont.Tiny), WorkflowUiStyle.ButtonWidth(clear, GameFont.Tiny)));
            var clearRect = new Rect(rect.xMax - width - 4f, rect.yMax - 27f, width, 24f);
            var invertRect = new Rect(clearRect.x - width - 4f, clearRect.y, width, 24f);
            var allRect = new Rect(invertRect.x - width - 4f, clearRect.y, width, 24f);
            int checkedHere = _selectable.Count(_selected.Contains);
            int hidden = _selected.Count - checkedHere;
            if (WorkflowUiStyle.Button(allRect, all, WorkflowButtonStyle.Quiet,
                canEdit && checkedHere < _selectable.Count, GameFont.Tiny))
                _selected.UnionWith(_selectable);
            if (WorkflowUiStyle.Button(invertRect, invert, WorkflowButtonStyle.Quiet,
                canEdit && _selectable.Count > 0, GameFont.Tiny))
                _selected.SymmetricExceptWith(_selectable);
            if (WorkflowUiStyle.Button(clearRect, clear, WorkflowButtonStyle.Quiet,
                canEdit && _selected.Count > 0, GameFont.Tiny))
            {
                _selection.StopDrag();
                _selected.Clear();
                hidden = 0;
            }
            TooltipHandler.TipRegion(allRect, T("选中筛选结果中的全部自建词条。", "Select all matching custom entries."));
            TooltipHandler.TipRegion(invertRect, T("反转筛选结果中自建词条的勾选。", "Invert matching custom entries."));
            TooltipHandler.TipRegion(clearRect, T("取消所有勾选，包括筛选外的词条。", "Clear all selections, including hidden entries."));
            string count = T($"显示 {_visible.Count}/{_entries.Count}　已选 {_selected.Count}",
                $"Showing {_visible.Count}/{_entries.Count} · Selected {_selected.Count}");
            if (hidden > 0) count += T($"（筛选外 {hidden}）", $" ({hidden} hidden)");
            var summary = rect.height > 30f
                ? new Rect(rect.x + 6f, rect.y, rect.width - 12f, 24f)
                : new Rect(rect.x + 6f, rect.y, allRect.x - rect.x - 10f, rect.height);
            GUI.color = hidden > 0 ? WorkflowUiStyle.WarningText : WorkflowUiStyle.GoodText;
            WorkflowUiStyle.SingleLineLabel(summary, count, GameFont.Tiny);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(summary, count);
        }

        private void DrawColumn(Rect rect, bool target)
        {
            string heading = target ? T("建议译名", "Translation") : T("原词／短语", "Source");
            string arrow = target != _sortByTarget ? "⇅" : _descending ? "↓" : "↑";
            WorkflowUiStyle.SingleLineLabel(rect, heading + "  " + arrow, GameFont.Tiny);
            if (!Widgets.ButtonInvisible(rect)) return;
            _descending = target == _sortByTarget && !_descending;
            _sortByTarget = target;
            Refilter();
        }

        private void DrawList(Rect rect, bool canEdit)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, WorkflowUiStyle.Header);
            var header = new Rect(rect.x, rect.y, rect.width, 25f);
            Widgets.DrawBoxSolid(header, WorkflowUiStyle.Header);
            var list = new Rect(rect.x + 2f, header.yMax, rect.width - 4f, rect.height - header.height - 2f);
            float width = list.width - 16f;
            float column = (width - 34f - 76f) * 0.5f;
            DrawColumn(new Rect(list.x + 34f, header.y, column, header.height), false);
            DrawColumn(new Rect(list.x + 34f + column, header.y, column, header.height), true);
            WorkflowUiStyle.SingleLineLabel(new Rect(list.x + width - 76f, header.y, 76f, header.height),
                T("状态", "Status"), GameFont.Tiny);
            if (_visible.Count == 0)
            {
                WorkflowUiStyle.SingleLineLabel(list, !_loaded ? T("读取失败", "Load failed") :
                    _entries.Count == 0 ? T("暂无词条，点击新增。", "No entries yet. Click Add.") :
                    T("没有匹配的词条。", "No matching entries."), GameFont.Small, TextAnchor.MiddleCenter);
                return;
            }

            float height = Mathf.Max(list.height, _visible.Count * RowHeight);
            float maxScroll = height - list.height;
            _scroll.y = Mathf.Clamp(_scroll.y, 0f, maxScroll);
            _selection.AutoScroll(list, _visible, item => item.CanDelete ? item.EntryId : null,
                RowHeight, maxScroll, ref _scroll);
            bool insideList = list.Contains(Event.current.mousePosition);
            Widgets.BeginScrollView(list, ref _scroll, new Rect(0f, 0f, width, height));
            int first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / RowHeight));
            int end = Mathf.Min(_visible.Count, Mathf.CeilToInt((_scroll.y + list.height) / RowHeight));
            for (int i = first; i < end; i++)
            {
                var item = _visible[i];
                var row = new Rect(0f, i * RowHeight, width, RowHeight);
                var mark = new Rect(0f, row.y, 32f, row.height);
                var body = new Rect(34f, row.y, width - 34f, row.height);
                _selection.Handle(mark, item.EntryId, insideList && canEdit && item.CanDelete);
                bool selected = _selected.Contains(item.EntryId);
                if (selected) Widgets.DrawBoxSolid(row, WorkflowUiStyle.Selection);
                else if ((i & 1) != 0) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.025f));
                Widgets.DrawHighlightIfMouseover(body);
                if (item.EntryId == _editing.EntryId)
                    Widgets.DrawBoxSolid(new Rect(0f, row.y, 3f, row.height), WorkflowUiStyle.LinkText);
                WorkflowListSelection.DrawMark(mark, selected, canEdit, !item.CanDelete);
                TooltipHandler.TipRegion(mark, item.CanDelete
                    ? T("点击或拖动勾选。", "Click or drag to select.")
                    : T("内置词条可编辑或停用，不能删除。", "Built-in entries can be edited or disabled, but cannot be deleted."));
                WorkflowUiStyle.SingleLineLabel(new Rect(body.x, row.y, column - 5f, 24f), item.SourceForm, GameFont.Small);
                WorkflowUiStyle.SingleLineLabel(new Rect(body.x + column, row.y, column - 5f, 24f), item.TargetForm, GameFont.Small);
                GUI.color = item.Enabled ? WorkflowUiStyle.GoodText : WorkflowUiStyle.WarningText;
                WorkflowUiStyle.SingleLineLabel(new Rect(width - 76f, row.y, 76f, 24f),
                    item.Enabled ? T("启用", "Enabled") : T("停用", "Disabled"), GameFont.Tiny);
                GUI.color = WorkflowUiStyle.MutedText;
                string detail = FilterLabel(item.CanDelete ? Filter.Custom : Filter.BuiltIn) + " · " + ScopeName(item.ScopeModIdentity);
                if (!string.IsNullOrEmpty(item.ContextHint)) detail += " · " + item.ContextHint;
                WorkflowUiStyle.SingleLineLabel(new Rect(body.x, row.y + 23f, body.width, 20f), detail, GameFont.Tiny);
                GUI.color = Color.white;
                TooltipHandler.TipRegion(body, item.SourceForm + " → " + item.TargetForm + "\n" + detail);
                if (Widgets.ButtonInvisible(body) && item.EntryId != _editing.EntryId) Edit(item);
                Widgets.DrawLineHorizontal(row.x, row.yMax - 1f, row.width);
            }
            Widgets.EndScrollView();
        }

        private void DrawEditor(Rect rect, bool canEdit)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            var inner = rect.ContractedBy(8f);
            var add = new Rect(inner.xMax - 76f, inner.y, 76f, 30f);
            var copy = new Rect(add.x - 82f, inner.y, 76f, 30f);
            WorkflowUiStyle.SingleLineLabel(new Rect(inner.x, inner.y, copy.x - inner.x - 4f, 30f),
                string.IsNullOrEmpty(_editing.EntryId) ? T("新词条", "New entry") : T("编辑词条", "Edit entry"), GameFont.Small);
            if (WorkflowUiStyle.Button(add, T("新增", "Add"), WorkflowButtonStyle.Quiet, canEdit))
                Edit(new ReferenceDictionaryEntry { TargetLanguage = _language });
            if (WorkflowUiStyle.Button(copy, T("复制", "Copy"), WorkflowButtonStyle.Quiet,
                canEdit && !string.IsNullOrWhiteSpace(_editing.SourceForm)))
            {
                var copyEntry = _editing.CopyForEditing();
                copyEntry.EntryId = string.Empty;
                copyEntry.IsBuiltIn = false;
                Edit(copyEntry);
            }
            TooltipHandler.TipRegion(copy, T("复制当前编辑的词条，保存后成为独立的自建词条。",
                "Copy the entry in the editor. Save to create a separate custom entry."));

            var scroll = new Rect(inner.x, inner.y + 36f, inner.width, inner.height - 76f);
            float width = scroll.width - 18f;
            float y = 0f;
            bool previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && canEdit;
            Widgets.BeginScrollView(scroll, ref _editorScroll, new Rect(0f, 0f, width, Mathf.Max(410f, scroll.height)));
            _editing.SourceForm = Field(ref y, width, T("原词／短语", "Source term / phrase"), _editing.SourceForm);
            _editing.TargetForm = Field(ref y, width, T("建议译名", "Suggested translation"), _editing.TargetForm);
            _editing.PartOfSpeech = Field(ref y, width, T("词性（可选）", "Part of speech (optional)"), _editing.PartOfSpeech);
            _editing.ContextHint = Field(ref y, width, T("适用语境／含义（可选）", "Context / meaning (optional)"), _editing.ContextHint);
            _editing.ExampleText = Field(ref y, width, T("例句（可选）", "Example (optional)"), _editing.ExampleText);
            var scope = new Rect(0f, y, width, 34f);
            if (WorkflowUiStyle.LabeledDropdown(scope, T("适用范围", "Scope"),
                ScopeName(_editing.ScopeModIdentity), 82f, canEdit))
            {
                var options = new List<FloatMenuOption>
                {
                    new FloatMenuOption(ScopeName(string.Empty), () => _editing.ScopeModIdentity = string.Empty)
                };
                foreach (var mod in _mods.Values.OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                {
                    string identity = mod.ModIdentity;
                    options.Add(new FloatMenuOption(mod.DisplayName + " · " + mod.PackageId,
                        () => _editing.ScopeModIdentity = identity));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(scope, ScopeName(_editing.ScopeModIdentity));
            y += 40f;
            string enable = T("启用此词条", "Enable this entry");
            if (WorkflowUiStyle.ToggleButton(new Rect(0f, y, Mathf.Min(width,
                WorkflowUiStyle.ToggleButtonWidth(enable)), 30f), enable, _editing.Enabled, canEdit))
                _editing.Enabled = !_editing.Enabled;
            if (!string.IsNullOrEmpty(_editing.SourceReference))
            {
                var source = new Rect(0f, y + 36f, width, 24f);
                string label = T("来源　", "Source  ") + _editing.SourceReference;
                WorkflowUiStyle.SingleLineLabel(source, label, GameFont.Tiny);
                TooltipHandler.TipRegion(source, label);
            }
            Widgets.EndScrollView();
            GUI.enabled = previousEnabled;
            if (WorkflowUiStyle.Button(new Rect(inner.x, inner.yMax - 32f, inner.width, 32f),
                T("保存", "Save"), WorkflowButtonStyle.Primary, canEdit))
                Save();
        }

        private static string Field(ref float y, float width, string label, string value)
        {
            WorkflowUiStyle.SingleLineLabel(new Rect(0f, y, width, 22f), label, GameFont.Small);
            string result = Widgets.TextField(new Rect(0f, y + 22f, width, 28f), value ?? string.Empty);
            y += 56f;
            return result;
        }

        private void Save()
        {
            try
            {
                var saved = _editing.CopyForEditing();
                _backend.SaveReferenceDictionaryEntry(saved);
                int index = _entries.FindIndex(entry => entry.EntryId == saved.EntryId);
                if (index < 0) _entries.Add(saved);
                else _entries[index] = saved;
                Edit(saved);
                Refilter(false);
                Report(_visible.Contains(saved)
                    ? T("已保存。只影响后续翻译。", "Saved. Only future translations are affected.")
                    : T("已保存。此词条不在当前筛选结果中。", "Saved. This entry is outside the current filter."));
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }

        private void DrawFooter(Rect rect, bool canEdit)
        {
            string label = T("删除所选", "Delete selected");
            float width = WorkflowUiStyle.ButtonWidth(label);
            var delete = new Rect(rect.xMax - width, rect.y, width, rect.height);
            var message = new Rect(rect.x, rect.y, rect.width - width - 10f, rect.height);
            string text = _message;
            if (string.IsNullOrEmpty(text))
                text = !canEdit ? T("后台任务进行中，暂时只能查看。", "Read-only while a task is running.") :
                    T("拖动左侧勾选，点击文字编辑。内置词条可停用。修改不影响已有译文。",
                        "Drag over the marks to select. Click text to edit. Built-in entries can be disabled. Existing translations are kept.");
            GUI.color = _failed ? WorkflowUiStyle.ErrorText : WorkflowUiStyle.MutedText;
            WorkflowUiStyle.SingleLineLabel(message, text, GameFont.Tiny);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(message, text);
            if (WorkflowUiStyle.Button(delete, label, WorkflowButtonStyle.Stop, canEdit && _selected.Count > 0))
                ConfirmDeletion();
            TooltipHandler.TipRegion(delete, T("删除所有勾选的自建词条，包括筛选外的词条。",
                "Delete all checked custom entries, including those outside the filter."));
        }

        private void ConfirmDeletion()
        {
            _selection.StopDrag();
            var items = _entries.Where(item => item.CanDelete && _selected.Contains(item.EntryId)).ToList();
            if (items.Count == 0) return;
            int hidden = items.Count - _selectable.Count(_selected.Contains);
            string message = T($"将永久删除 {items.Count} 个自建词条。已有译文不变。",
                $"Permanently delete {items.Count} custom entries? Existing translations will be kept.");
            if (hidden > 0)
                message += T($"\n其中有 {hidden} 个不在当前筛选结果中。", $"\nThis includes {hidden} entries outside the current filter.");
            message += "\n\n" + string.Join("\n", items.Select(item =>
                item.SourceForm + " → " + item.TargetForm + " · " + ScopeName(item.ScopeModIdentity) +
                (string.IsNullOrEmpty(item.ContextHint) ? string.Empty : " · " + item.ContextHint)));
            Find.WindowStack.Add(new Window_AtcDialog(message, T("确认删除", "Confirm deletion"), () => Delete(items),
                T("取消", "Cancel"), title: T("删除参考词条", "Delete dictionary entries"),
                buttonADestructive: true, initialSize: new Vector2(640f, 410f)));
        }

        private void Delete(List<ReferenceDictionaryEntry> items)
        {
            try
            {
                var ids = new HashSet<string>(items.Select(item => item.EntryId), StringComparer.Ordinal);
                _backend.DeleteReferenceDictionaryEntries(_language, ids);
                _entries.RemoveAll(item => ids.Contains(item.EntryId));
                _selected.ExceptWith(ids);
                if (ids.Contains(_editing.EntryId))
                    Edit(new ReferenceDictionaryEntry { TargetLanguage = _language });
                Refilter(false);
                Report(T($"已删除 {ids.Count} 个自建词条。已有译文不变。",
                    $"Deleted {ids.Count} custom entries. Existing translations were kept."));
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }
    }
}
