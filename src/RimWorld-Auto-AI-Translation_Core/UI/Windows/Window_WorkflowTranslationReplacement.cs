using AutoTranslator_Core.Workflow;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using static AutoTranslator_Core.AutoTranslatorMod;

namespace AutoTranslator_Core
{
    internal sealed class Window_WorkflowTranslationReplacement : Window
    {
        private readonly Dictionary<string, string> _mods;
        private readonly string[] _modIdentities;
        private readonly string _scope;
        private readonly string _targetLanguage;
        private readonly Action _refreshEditor;
        private readonly CancellationTokenSource _previewCancellation = new CancellationTokenSource();
        private string _findText;
        private string _replacement = string.Empty;
        private string _previewText = string.Empty;
        private TranslationReplacementPreview _preview;
        private Vector2 _scroll;
        private GUIStyle _previewStyle;
        private GUIStyle _previewStyleSource;
        private bool _previewing;
        private bool _saving;
        private bool _focusField = true;
        private bool _closed;

        public override Vector2 InitialSize => new Vector2(710f, 480f);

        internal Window_WorkflowTranslationReplacement(
            Dictionary<string, string> mods, string scope, string targetLanguage, string findText, Action refreshEditor)
        {
            _mods = mods;
            _modIdentities = mods.Keys.ToArray();
            _scope = scope;
            _targetLanguage = targetLanguage;
            _findText = findText ?? string.Empty;
            _refreshEditor = refreshEditor;
            doCloseX = true;
            closeOnAccept = false;
            closeOnCancel = true;
            closeOnClickedOutside = false;
            forcePause = true;
            absorbInputAroundWindow = true;
        }

        public override void PostClose()
        {
            _closed = true;
            _previewCancellation.Cancel();
            _previewCancellation.Dispose();
            base.PostClose();
        }

        public override void DoWindowContents(Rect rect)
        {
            bool previousBypass = Patch_GUI_Label_GUIContent.BypassInterceptor;
            GameFont previousFont = Text.Font;
            bool previousEnabled = GUI.enabled;
            Patch_GUI_Label_GUIContent.BypassInterceptor = true;
            try
            {
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(0f, 0f, rect.width, 32f), WfText("批量替换译文", "Replace translations"));
                Text.Font = GameFont.Small;
                string scopeText = WfText("范围  " + _scope, "Scope  " + _scope);
                Rect scopeRect = new Rect(0f, 37f, rect.width, 25f);
                WorkflowUiStyle.SingleLineLabel(scopeRect, scopeText, GameFont.Small);
                TooltipHandler.TipRegion(scopeRect, scopeText);

                const string findControl = "ATC.Replace.Find";
                const string replacementControl = "ATC.Replace.With";
                bool canEdit = !_previewing && !_saving && !AutoTranslatorSettings.IsRunning;
                GUI.enabled &= canEdit;
                string find = DrawField(rect.width, 69f, WfText("查找", "Find"), _findText, findControl);
                string replacement = DrawField(rect.width, 105f, WfText("替换为", "Replace with"),
                    _replacement, replacementControl);
                if (_focusField && canEdit && Event.current.type == EventType.Repaint)
                {
                    GUI.FocusControl(string.IsNullOrEmpty(_findText) ? findControl : replacementControl);
                    _focusField = false;
                }
                GUI.enabled = previousEnabled;
                TooltipHandler.TipRegion(new Rect(112f, 105f, rect.width - 112f, 30f),
                    WfText("留空会删除匹配到的文字。", "Leave this blank to remove the matching text."));
                if (find != _findText || replacement != _replacement)
                {
                    _findText = find;
                    _replacement = replacement;
                    _preview = null;
                    _previewText = string.Empty;
                    _scroll = Vector2.zero;
                }

                float buttonY = rect.height - 36f;
                DrawPreview(new Rect(0f, 148f, rect.width, buttonY - 158f));

                string confirm = WfText("全部替换", "Replace all");
                float confirmWidth = WorkflowUiStyle.ButtonWidth(confirm);
                Rect confirmRect = new Rect(rect.width - confirmWidth, buttonY, confirmWidth, 36f);
                string preview = WfText("预览", "Preview");
                float previewWidth = WorkflowUiStyle.ButtonWidth(preview);
                Rect previewRect = new Rect(confirmRect.x - 8f - previewWidth, buttonY, previewWidth, 36f);
                string cancel = _saving ? WfText("关闭", "Close") : WfText("取消", "Cancel");
                if (WorkflowUiStyle.Button(new Rect(0f, buttonY, WorkflowUiStyle.ButtonWidth(cancel), 36f),
                        cancel, WorkflowButtonStyle.Quiet))
                {
                    Close();
                    return;
                }
                if (WorkflowUiStyle.Button(previewRect, preview, WorkflowButtonStyle.Quiet,
                        canEdit && _findText.Length > 0 && _findText != _replacement))
                    PreviewReplacement();
                if (WorkflowUiStyle.Button(confirmRect, confirm, WorkflowButtonStyle.Primary,
                        canEdit && _preview != null && _preview.EntryCount > 0))
                    ApplyReplacement();
            }
            finally
            {
                GUI.enabled = previousEnabled;
                Text.Font = previousFont;
                Patch_GUI_Label_GUIContent.BypassInterceptor = previousBypass;
            }
        }

        private static string DrawField(float width, float y, string label, string value, string controlName)
        {
            WorkflowUiStyle.SingleLineLabel(new Rect(0f, y, 108f, 30f), label, GameFont.Small);
            GUI.SetNextControlName(controlName);
            return Widgets.TextField(new Rect(112f, y, width - 112f, 30f), value);
        }

        private void DrawPreview(Rect rect)
        {
            Widgets.DrawBoxSolid(rect, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(rect, new Color(0.31f, 0.35f, 0.38f));
            Rect area = rect.ContractedBy(10f);
            GUIStyle source = Text.CurFontStyle;
            if (_previewStyle == null || !ReferenceEquals(_previewStyleSource, source))
            {
                _previewStyleSource = source;
                _previewStyle = new GUIStyle(source)
                {
                    alignment = TextAnchor.UpperLeft, richText = false, wordWrap = true, fixedHeight = 0f
                };
            }
            var content = new GUIContent(_previewText);
            float width = area.width - 16f;
            var view = new Rect(0f, 0f, width, Mathf.Max(area.height, _previewStyle.CalcHeight(content, width)));
            Widgets.BeginScrollView(area, ref _scroll, view);
            GUI.Label(view, content, _previewStyle);
            Widgets.EndScrollView();
        }

        private async void PreviewReplacement()
        {
            _previewing = true;
            _preview = null;
            _scroll = Vector2.zero;
            _previewText = WfText("正在查找已有译文…", "Finding saved translations…");
            string find = _findText;
            string replacement = _replacement;
            CancellationToken token = _previewCancellation.Token;
            try
            {
                WorkflowBackend backend = WorkflowBackendRuntime.GetOrCreate();
                TranslationReplacementPreview preview = await Task.Run(() => backend.PreviewTranslationReplacement(
                    _modIdentities, _targetLanguage, find, replacement, token), token).ConfigureAwait(false);
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (_closed) return;
                    _preview = preview;
                    _previewText = FormatPreview(preview);
                    _previewing = false;
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ATC_Dispatcher.RunOnMainThread(() => ShowFailure(ex));
            }
        }

        private string FormatPreview(TranslationReplacementPreview preview)
        {
            var text = new StringBuilder(preview.EntryCount == 0
                ? WfText("没有可替换的译文。", "No translations can be replaced.")
                : WfText($"将修改 {preview.EntryCount:N0} 条译文，涉及 {preview.ModCount:N0} 个 Mod。",
                    $"Will change {preview.EntryCount:N0} translations across {preview.ModCount:N0} mods."));
            if (preview.SkippedCount > 0)
                text.AppendLine().AppendLine(WfText(
                    $"另有 {preview.SkippedCount:N0} 条因内容为空、格式有误或保存位置无法使用而跳过。",
                    $"{preview.SkippedCount:N0} entries will be skipped because of empty text, formatting, or output conflicts."));
            foreach (TranslationReplacementExample example in preview.Examples)
            {
                text.AppendLine().AppendLine().AppendLine(_mods[example.ModIdentity])
                    .Append(WfText("替换前  ", "Before  ")).AppendLine(example.Before)
                    .Append(WfText("替换后  ", "After  ")).Append(example.After);
            }
            return text.ToString();
        }

        private async void ApplyReplacement()
        {
            _saving = true;
            _scroll = Vector2.zero;
            _previewText = WfText("正在保存替换结果…", "Saving replacements…");
            try
            {
                TranslationReplacementResult result = await WorkflowBackendRuntime.GetOrCreate()
                    .ApplyTranslationReplacementAsync(_modIdentities, _targetLanguage, _findText, _replacement, _preview)
                    .ConfigureAwait(false);
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    _refreshEditor();
                    string message = WfText($"已替换 {result.SavedCount:N0} 条译文。",
                        $"Replaced {result.SavedCount:N0} translations.");
                    if (!result.RuntimeRefreshed)
                        message += WfText("游戏内刷新失败，可点「热重载」。",
                            " The in-game refresh failed. Use Hot reload to retry.");
                    Messages.Message(message,
                        result.RuntimeRefreshed ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                    if (!_closed) Close();
                });
            }
            catch (Exception ex)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (ex is WorkflowPartialFailureException) _refreshEditor();
                    ShowFailure(ex);
                });
            }
        }

        private void ShowFailure(Exception error)
        {
            string message = error is WorkflowPartialFailureException partial ? partial.UserSummary :
                error is OperationCanceledException ? WfText("批量替换已停止。", "Replacement stopped.") : error.Message;
            if (!(error is OperationCanceledException))
                AutoTranslatorSettings.AddErrorLog("workflow.translation-replacement: " + error.Message,
                    showMessage: _closed);
            if (_closed) return;
            _preview = null;
            _previewText = message;
            _previewing = _saving = false;
        }
    }
}
