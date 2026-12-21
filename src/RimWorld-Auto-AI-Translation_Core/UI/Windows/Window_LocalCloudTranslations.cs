using AutoTranslator_Core.Workflow;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    internal sealed class Window_LocalCloudTranslations : Window
    {
        private enum SortOrder { DownloadTime, NameAscending, NameDescending }

        private const float RowHeight = 40f;
        private readonly Func<TargetLanguage, string> _languageLabel;
        private readonly HashSet<string> _selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly WorkflowListSelection _selection;
        private Task<List<LocalCloudDownload>> _loadTask;
        private Task<LocalCloudDeleteResult> _deleteTask;
        private List<LocalCloudDownload> _downloads = new List<LocalCloudDownload>();
        private List<LocalCloudDownload> _visible = new List<LocalCloudDownload>();
        private SortOrder _sort = SortOrder.DownloadTime;
        private Vector2 _scroll;
        private string _search = string.Empty;
        private string _status;
        private bool _hasTime;
        private bool _statusIsError;
        private bool _reloadWhenIdle;

        public override Vector2 InitialSize => new Vector2(820f, 620f);

        internal Window_LocalCloudTranslations(Func<TargetLanguage, string> languageLabel)
        {
            _languageLabel = languageLabel;
            _selection = new WorkflowListSelection(_selected);
            forcePause = true;
            absorbInputAroundWindow = true;
            draggable = true;
            closeOnAccept = false;
            BeginLoad();
        }

        private static string T(string chinese, string english) => AutoTranslatorMod.WfText(chinese, english);

        private void BeginLoad()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (CloudModRecord record in AutoTranslatorSettings.CloudRegistry ?? new List<CloudModRecord>())
                if (record != null && !string.IsNullOrWhiteSpace(record.PackageId) && !string.IsNullOrWhiteSpace(record.ModName))
                    names[record.PackageId] = record.ModName;
            foreach (ModMetaData mod in ModLister.AllInstalledMods)
                if (mod != null && !string.IsNullOrWhiteSpace(mod.PackageId) && !string.IsNullOrWhiteSpace(mod.Name))
                    names[mod.PackageId] = mod.Name;
            _loadTask = Task.Run(() => AutoTranslatorScanner.FindLocalCloudDownloads(names));
        }

        private void ObserveTasks(bool busy)
        {
            if (_deleteTask != null && _deleteTask.IsCompleted)
            {
                try
                {
                    LocalCloudDeleteResult result = _deleteTask.GetAwaiter().GetResult();
                    _statusIsError = result.Errors.Count > 0;
                    _status = T($"已删除 {result.DeletedDownloads} 个译包。", $"Deleted {result.DeletedDownloads} downloads.");
                    if (_statusIsError) _status += " " + result.Errors[0];
                }
                catch (OperationCanceledException)
                {
                    _statusIsError = false;
                    _status = T("已停止删除。列表会显示剩余译包。", "Deletion stopped. The list will show the remaining downloads.");
                }
                catch (Exception ex)
                {
                    _statusIsError = true;
                    _status = T("删除未完成。", "Deletion did not finish.") + " " + ex.Message;
                }
                _deleteTask = null;
                _reloadWhenIdle = true;
            }

            if (_loadTask != null && _loadTask.IsCompleted)
            {
                try
                {
                    _downloads = _loadTask.GetAwaiter().GetResult();
                    _selected.IntersectWith(_downloads.Select(download => download.Identity));
                    _hasTime = _downloads.Any(download => download.DownloadedAtUtc.HasValue);
                    Refilter();
                }
                catch (Exception ex)
                {
                    _statusIsError = true;
                    _status = T("读取本地译包失败。", "Could not read local downloads.") + " " + ex.Message;
                }
                _loadTask = null;
            }

            if (busy) _reloadWhenIdle = true;
            if (_reloadWhenIdle && !busy && _loadTask == null && _deleteTask == null)
            {
                _reloadWhenIdle = false;
                BeginLoad();
            }
        }

        private void Refilter()
        {
            string search = _search.Trim();
            IEnumerable<LocalCloudDownload> matches = _downloads.Where(download =>
                download.DisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                download.PackageId.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
            StringComparer names = StringComparer.CurrentCultureIgnoreCase;
            IOrderedEnumerable<LocalCloudDownload> sorted;
            if (_sort == SortOrder.DownloadTime && _hasTime)
                sorted = matches.OrderByDescending(download => download.DownloadedAtUtc)
                    .ThenBy(download => download.DisplayName, names);
            else if (_sort == SortOrder.NameDescending)
                sorted = matches.OrderByDescending(download => download.DisplayName, names);
            else
                sorted = matches.OrderBy(download => download.DisplayName, names);
            _visible = sorted.ThenBy(download => download.PackageId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(download => download.Language, StringComparer.OrdinalIgnoreCase).ToList();
            _selection.StopDrag();
            _scroll = Vector2.zero;
        }

        public override void DoWindowContents(Rect rect)
        {
            bool busy = AutoTranslatorSettings.IsRunning;
            ObserveTasks(busy);
            closeOnCancel = _deleteTask == null;
            var title = new Rect(0f, 0f, rect.width, 38f);
            Widgets.DrawBoxSolid(title, WorkflowUiStyle.Header);
            Widgets.DrawBoxSolid(new Rect(0f, 0f, 4f, title.height), WorkflowUiStyle.GoodText);
            WorkflowUiStyle.SingleLineLabel(new Rect(16f, 0f, rect.width - 28f, title.height),
                T("本地云翻译管理", "Manage downloaded translations"), GameFont.Medium);
            Text.Font = GameFont.Small;

            bool canSelect = !busy && _loadTask == null && _deleteTask == null;
            _selection.Update(canSelect);
            const float searchLabelWidth = 135f;
            WorkflowUiStyle.SingleLineLabel(new Rect(0f, 44f, searchLabelWidth, 30f),
                T("搜索 Mod 名称", "Search mod names"), GameFont.Small);
            Rect searchRect = new Rect(searchLabelWidth, 44f, rect.width - searchLabelWidth, 30f);
            string search = Widgets.TextField(searchRect, _search);
            if (!string.Equals(search, _search, StringComparison.Ordinal))
            {
                _search = search;
                Refilter();
            }

            DrawSelectionBar(new Rect(0f, 82f, rect.width, 28f), canSelect);
            DrawDownloads(new Rect(0f, 118f, rect.width, rect.height - 213f), canSelect);
            DrawFooter(rect, canSelect);
        }

        private void DrawSelectionBar(Rect rect, bool enabled)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.RaisedPanel);
            Widgets.DrawBoxSolid(new Rect(rect.x, rect.y, 3f, rect.height), WorkflowUiStyle.GoodText);
            string select = T("全选", "Select all");
            string invert = T("反选", "Invert");
            string clear = T("清空", "Clear");
            float width = Mathf.Max(WorkflowUiStyle.ButtonWidth(select, GameFont.Tiny),
                WorkflowUiStyle.ButtonWidth(invert, GameFont.Tiny), WorkflowUiStyle.ButtonWidth(clear, GameFont.Tiny));
            Rect clearRect = new Rect(rect.xMax - width - 5f, rect.y + 3f, width, 22f);
            Rect invertRect = new Rect(clearRect.x - width - 6f, clearRect.y, width, clearRect.height);
            Rect selectRect = new Rect(invertRect.x - width - 6f, clearRect.y, width, clearRect.height);
            int hidden = _selected.Count - _visible.Count(download => _selected.Contains(download.Identity));
            string count = T($"已选择 {_selected.Count} 个译包", $"Selected {_selected.Count} downloads");
            if (hidden > 0) count += T($"（筛选外 {hidden} 个）", $" ({hidden} outside filter)");
            GUI.color = _selected.Count == 0 ? WorkflowUiStyle.MutedText : WorkflowUiStyle.GoodText;
            WorkflowUiStyle.SingleLineLabel(new Rect(rect.x + 9f, rect.y, selectRect.x - rect.x - 15f, rect.height), count, GameFont.Tiny);
            GUI.color = Color.white;
            if (WorkflowUiStyle.Button(selectRect, select, WorkflowButtonStyle.Quiet,
                    enabled && _visible.Any(download => !_selected.Contains(download.Identity)), GameFont.Tiny))
                _selected.UnionWith(_visible.Select(download => download.Identity));
            if (WorkflowUiStyle.Button(invertRect, invert, WorkflowButtonStyle.Quiet,
                    enabled && _visible.Count > 0, GameFont.Tiny))
                _selected.SymmetricExceptWith(_visible.Select(download => download.Identity));
            if (WorkflowUiStyle.Button(clearRect, clear, WorkflowButtonStyle.Quiet,
                    enabled && _selected.Count > 0, GameFont.Tiny))
            {
                _selected.Clear();
                _selection.StopDrag();
            }
            TooltipHandler.TipRegion(selectRect, T("选中当前搜索结果。", "Select all search results."));
            TooltipHandler.TipRegion(invertRect, T("反转当前搜索结果的勾选。", "Invert selection for search results."));
            TooltipHandler.TipRegion(clearRect, T("取消所有勾选。", "Clear all selections."));
        }

        private void DrawDownloads(Rect rect, bool enabled)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.28f, 0.31f, 0.33f));
            var header = new Rect(rect.x, rect.y, rect.width, 26f);
            Widgets.DrawBoxSolid(header, WorkflowUiStyle.Header);
            var list = new Rect(rect.x + 2f, header.yMax, rect.width - 4f, rect.height - header.height - 2f);
            float viewWidth = list.width - 16f;
            float timeX = viewWidth - 176f;
            float languageX = timeX - 120f;
            bool byTime = _sort == SortOrder.DownloadTime && _hasTime;
            string nameArrow = byTime ? "⇅" : _sort == SortOrder.NameDescending ? "↓" : "↑";
            var nameHeader = new Rect(list.x + 34f, header.y, languageX - 34f, header.height);
            var languageHeader = new Rect(list.x + languageX, header.y, 120f, header.height);
            var timeHeader = new Rect(list.x + timeX, header.y, viewWidth - timeX, header.height);
            WorkflowUiStyle.SingleLineLabel(nameHeader, T("Mod 名称", "Mod name") + "  " + nameArrow, GameFont.Tiny);
            WorkflowUiStyle.SingleLineLabel(languageHeader, T("译文语言", "Language"), GameFont.Tiny);
            WorkflowUiStyle.SingleLineLabel(timeHeader, T("下载时间", "Downloaded") + (byTime ? "  ↓" : ""), GameFont.Tiny);
            if (enabled && Widgets.ButtonInvisible(nameHeader))
            {
                _sort = !byTime && _sort != SortOrder.NameDescending ? SortOrder.NameDescending : SortOrder.NameAscending;
                Refilter();
            }
            if (enabled && _hasTime && !byTime && Widgets.ButtonInvisible(timeHeader))
            {
                _sort = SortOrder.DownloadTime;
                Refilter();
            }

            float height = Mathf.Max(list.height, RowHeight * _visible.Count);
            float maximumScroll = Mathf.Max(0f, height - list.height);
            _scroll.y = Mathf.Clamp(_scroll.y, 0f, maximumScroll);
            _selection.AutoScroll(list, _visible, download => download.Identity, RowHeight, maximumScroll, ref _scroll);
            if (_visible.Count == 0)
            {
                GUI.color = WorkflowUiStyle.MutedText;
                WorkflowUiStyle.SingleLineLabel(new Rect(list.x + 8f, list.y + 4f, list.width - 16f, 30f),
                    _loadTask != null ? T("正在读取本地译包……", "Reading local downloads...") :
                    _downloads.Count == 0 ? T("没有可管理的本地云端译包。", "No local cloud downloads to manage.") :
                    T("没有匹配的译包。", "No downloads match your search."), GameFont.Small);
                GUI.color = Color.white;
                return;
            }

            Widgets.BeginScrollView(list, ref _scroll, new Rect(0f, 0f, viewWidth, height));
            int first = Mathf.FloorToInt(_scroll.y / RowHeight);
            int end = Mathf.Min(_visible.Count, Mathf.CeilToInt((_scroll.y + list.height) / RowHeight));
            for (int i = first; i < end; i++)
            {
                LocalCloudDownload download = _visible[i];
                var row = new Rect(0f, i * RowHeight, viewWidth, RowHeight);
                var mark = new Rect(4f, row.y + 4f, 25f, 30f);
                _selection.Handle(mark, download.Identity, enabled);
                bool selected = _selected.Contains(download.Identity);
                if ((i & 1) != 0) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.025f));
                if (selected) Widgets.DrawBoxSolid(row, WorkflowUiStyle.Selection);
                else Widgets.DrawHighlightIfMouseover(row);
                WorkflowListSelection.DrawMark(mark, selected, enabled);
                var name = new Rect(34f, row.y, languageX - 42f, 23f);
                WorkflowUiStyle.SingleLineLabel(name, download.DisplayName, GameFont.Small);
                TooltipHandler.TipRegion(name, download.DisplayName);
                GUI.color = WorkflowUiStyle.MutedText;
                WorkflowUiStyle.SingleLineLabel(new Rect(name.x, row.y + 22f, name.width, 15f), download.PackageId, GameFont.Tiny);
                var date = new Rect(timeX, row.y, viewWidth - timeX, RowHeight);
                WorkflowUiStyle.SingleLineLabel(date, download.DownloadedAtUtc?.ToLocalTime().ToString("g") ??
                    T("未记录", "Not recorded"), GameFont.Tiny);
                GUI.color = Color.white;
                WorkflowUiStyle.SingleLineLabel(new Rect(languageX, row.y, 112f, RowHeight), LanguageName(download), GameFont.Small);
                Widgets.DrawLineHorizontal(row.x, row.yMax - 1f, row.width);
            }
            Widgets.EndScrollView();
        }

        private void DrawFooter(Rect rect, bool canSelect)
        {
            string status = _deleteTask != null ? T("正在删除并更新译文状态……", "Deleting downloads and updating translation status...") : _status;
            Rect message = new Rect(0f, rect.yMax - 86f, rect.width, 42f);
            Text.Font = GameFont.Small;
            GUI.color = _statusIsError && _deleteTask == null ? WorkflowUiStyle.ErrorText : WorkflowUiStyle.MutedText;
            Widgets.Label(message, status ?? string.Empty);
            GUI.color = Color.white;
            if (_statusIsError) TooltipHandler.TipRegion(message, status ?? string.Empty);

            string delete = T("删除所选", "Delete selected");
            float deleteWidth = WorkflowUiStyle.ButtonWidth(delete);
            var deleteRect = new Rect(rect.xMax - deleteWidth, rect.yMax - 36f, deleteWidth, 34f);
            string close = T("关闭", "Close");
            float closeWidth = WorkflowUiStyle.ButtonWidth(close);
            var closeRect = new Rect(deleteRect.x - closeWidth - 8f, deleteRect.y, closeWidth, deleteRect.height);
            if (WorkflowUiStyle.Button(closeRect, close, WorkflowButtonStyle.Quiet, _deleteTask == null))
                Close();
            if (WorkflowUiStyle.Button(deleteRect, delete, WorkflowButtonStyle.Stop, canSelect && _selected.Count > 0))
                ConfirmDeletion();
        }

        private string LanguageName(LocalCloudDownload download) =>
            AutoTranslatorScanner.TryGetLanguageFromFolderName(download.Language, out TargetLanguage target)
                ? _languageLabel(target) : download.Language;

        private void ConfirmDeletion()
        {
            _selection.StopDrag();
            List<LocalCloudDownload> selected = _downloads.Where(download => _selected.Contains(download.Identity)).ToList();
            int hidden = selected.Count - _visible.Count(download => _selected.Contains(download.Identity));
            string message = T($"将删除 {selected.Count} 个本地译包。手动译文和上传工作区会保留。",
                $"This will delete {selected.Count} local downloads. Manual translations and the upload workspace will be kept.");
            if (hidden > 0) message += T($" 包括搜索结果外的 {hidden} 个。", $" Includes {hidden} outside the search results.");
            message += "\n\n" + string.Join("\n", selected.Select(download => download.DisplayName + " · " + LanguageName(download)));
            Find.WindowStack.Add(new Window_AtcDialog(message, T("确认删除", "Confirm deletion"), () => BeginDelete(selected),
                T("取消", "Cancel"), title: T("删除本地云端译文", "Delete local cloud translations"),
                buttonADestructive: true, initialSize: new Vector2(620f, 370f)));
        }

        private void BeginDelete(List<LocalCloudDownload> selected)
        {
            if (!selected.All(_downloads.Contains) || _loadTask != null)
            {
                _statusIsError = true;
                _status = T("译包列表已更新，请重新选择。", "The download list changed. Select the downloads again.");
                return;
            }
            try { _deleteTask = WorkflowBackendRuntime.GetOrCreate().DeleteLocalCloudDownloadsAsync(selected); }
            catch (Exception ex)
            {
                _statusIsError = true;
                _status = T("无法开始删除。", "Could not start deletion.") + " " + ex.Message;
            }
        }
    }
}
