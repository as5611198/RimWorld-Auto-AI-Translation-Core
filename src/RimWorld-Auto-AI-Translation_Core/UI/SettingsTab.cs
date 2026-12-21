using RimWorld;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
// 這個檔案負責設定分頁的 UI 與參數編輯。
// EN: This file draws the settings tab and edits runtime options.

namespace AutoTranslator_Core
{
    // 這個類別負責 自動翻譯器模組 的主要流程與狀態。
    // EN: This class manages the main workflow and state for AutoTranslatorMod.
    public partial class AutoTranslatorMod : Mod
    {
        private static bool _settingsLegacyRepairRunning;
        private static bool _settingsRestoreBackupRunning;
        private static bool _settingsManualBackupRunning;
        private const float CompatibilityRowHeight = 32f;
        private const float CompatibilityRowGap = 6f;
        private const float CompatibilityButtonGap = 8f;
        private readonly HashSet<ApiKeyConfig> _visibleApiKeys = new HashSet<ApiKeyConfig>();
        private static readonly Vector2[] OpenEyeOutline =
        {
            new Vector2(-9f, 0f), new Vector2(-5f, -4f), new Vector2(0f, -5.5f),
            new Vector2(5f, -4f), new Vector2(9f, 0f), new Vector2(5f, 4f),
            new Vector2(0f, 5.5f), new Vector2(-5f, 4f), new Vector2(-9f, 0f)
        };
        private static readonly Vector2[] ClosedEyeOutline =
        {
            new Vector2(-9f, -2f), new Vector2(-5f, 1f), new Vector2(0f, 2.5f),
            new Vector2(5f, 1f), new Vector2(9f, -2f)
        };
#if RIMWORLD_1_7
        private static GUIStyle _apiKeyInputStyleSource;
        private static GUIStyle _maskedApiKeyInputStyle;
#endif


        // 這個方法負責繪製 設定分頁 介面。
        // EN: This method draws config tab.
        private void DrawConfigTab(Listing_Standard l, Rect viewRect)
        {
            if (DrawSettingsSectionHeader(l, WfText("常用与界面显示", "General and display"),
                    ref Settings.SettingsGeneralExpanded))
                DrawGeneralDisplaySettings(l);
            l.Gap(12f);

            if (DrawSettingsSectionHeader(l, WfText("大模型配置", "Language model settings"),
                    ref Settings.SettingsAiExpanded))
                DrawAiProviderSettings(l, viewRect.width);
            else
                HideApiKeys();


            l.Gap(12f);
            if (DrawSettingsSectionHeader(l, WfText("性能与诊断", "Performance and diagnostics"),
                    ref Settings.SettingsPerformanceExpanded))
                DrawPerformanceAndDiagnosticsSettings(l, viewRect);
            l.Gap(12f);

            if (DrawSettingsSectionHeader(l, WfText("界面翻译模式", "UI translation mode"),
                    ref Settings.SettingsCompatibilityExpanded))
                DrawCompatibilitySettings(l, viewRect.width);
            l.Gap(12f);

            if (DrawSettingsSectionHeader(l, WfText("维护与恢复", "Maintenance and recovery"),
                    ref Settings.SettingsMaintenanceExpanded))
                DrawMaintenanceSettings(l);
            GUI.color = Color.white;
        }

        private void DrawAiProviderSettings(Listing_Standard l, float availableWidth)
        {
            float sectionStartY = l.CurHeight;
            DrawTranslationUsageBudgetSettings(l, false);
            l.Gap(10f);
            Rect preferencesRow = l.GetRect(34f);
            string preferencesLabel = WfText("额外翻译要求", "Translation preferences");
            if (WorkflowUiStyle.Button(new Rect(preferencesRow.x + 14f, preferencesRow.y,
                    Mathf.Min(preferencesRow.width - 14f, WorkflowUiStyle.ButtonWidth(preferencesLabel)), 32f),
                    preferencesLabel,
                    WorkflowButtonStyle.Quiet, !AutoTranslatorSettings.IsRunning))
                Find.WindowStack.Add(new Window_TranslationPreferences(
                    Settings.ExtraTranslationInstructions, value =>
                    {
                        Settings.ExtraTranslationInstructions = value;
                        WriteSettings();
                    }));
            l.Gap(8f);
            DrawSettingsSubsectionHeader(l,
                WfText("API 接口设置（支持多组并发轮询）", "API providers (supports concurrent rotation)"));

            for (int i = 0; i < Settings.ApiConfigs.Count; i++)
            {
                if (!DrawApiConfigCard(l, Settings.ApiConfigs[i], i, availableWidth)) break;
                l.Gap(12f);
            }

            Rect addApiRow = l.GetRect(34f);
            string addApiLabel = "ATC_AddApiBtn".Translate();
            float addApiWidth = Mathf.Min(addApiRow.width - 14f, WorkflowUiStyle.ButtonWidth(addApiLabel));
            if (WorkflowUiStyle.Button(
                    new Rect(addApiRow.x + 14f, addApiRow.y, addApiWidth, 32f),
                    addApiLabel,
                    WorkflowButtonStyle.Primary,
                    !AutoTranslatorSettings.IsRunning))
            {
                Settings.ApiConfigs.Add(new ApiKeyConfig());
            }

            // 预算、所有模型配置与新增按钮共用一条章节色轨。
            Widgets.DrawBoxSolid(
                new Rect(0f, sectionStartY, 4f, Mathf.Max(0f, l.CurHeight - sectionStartY)),
                WorkflowUiStyle.GoodText);
            GUI.color = Color.white;
        }

        private static void DrawSettingsSubsectionHeader(Listing_Standard l, string title)
        {
            Rect rect = l.GetRect(30f);
            TextAnchor previousAnchor = Text.Anchor;
            GameFont previousFont = Text.Font;
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(rect.x + 14f, rect.y, rect.width - 14f, rect.height), title ?? string.Empty);
            Widgets.DrawLineHorizontal(rect.x + 14f, rect.yMax - 1f, rect.width - 14f);
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }

        private bool DrawApiConfigCard(Listing_Standard l, ApiKeyConfig config, int index, float availableWidth)
        {
            bool canEdit = !AutoTranslatorSettings.IsRunning;
            bool player2 = Player2LocalApi.IsEnabled(config);
            bool libre = config.Provider == TranslatorProvider.LibreTranslate;
            const float fieldHeight = 36f;
            bool stacked = availableWidth < 880f;
            bool separateNote = availableWidth - 24f < 420f;
            float fieldsHeight = fieldHeight * (player2 || libre ? 3 : 5);
            float rightOffset = stacked ? fieldsHeight + 8f : 0f;
            string libreHint = libre ? WfText(
                "目标语言为" + GetLangLabel(Settings.TargetLang) + "。密钥可选。仅翻译原文，不使用参考字典、额外要求或大模型 Token。仅配置此服务时，请关闭一键翻译的 AI 复核。",
                "Translating into " + GetLangLabel(Settings.TargetLang) + ". Key optional. Text only, no dictionary, custom instructions or model tokens. Turn off AI review for one-click translation if this is your only provider.") : null;
            float hintHeight = libre ? MeasureCompatibilityText(libreHint, Mathf.Max(1f, availableWidth - 24f)) : 0f;
            Rect card = l.GetRect(80f + fieldsHeight + rightOffset + (separateNote ? fieldHeight : 0f)
                + hintHeight);
            Widgets.DrawBoxSolid(card, WorkflowUiStyle.Panel);
            WorkflowUiStyle.DrawBorder(card, new Color(0.31f, 0.35f, 0.38f));
            Rect content = card.ContractedBy(12f);

            Rect header = new Rect(content.x, content.y, content.width, 32f);
            const float deleteWidth = 36f;
            const float enabledWidth = 112f;
            const float headerGap = 10f;
            if (separateNote) header.height += fieldHeight;
            Rect deleteRect = new Rect(header.xMax - deleteWidth, header.y + 3f, deleteWidth, 27f);
            Rect enabledRect = new Rect(deleteRect.x - headerGap - enabledWidth, header.y, enabledWidth, 32f);
            Rect apiTitleRect = new Rect(header.x, header.y, 74f, 32f);
            DrawSettingsThirdLevelTitle(apiTitleRect, WfText("API ", "API ") + (index + 1));

            const float noteLabelWidth = 50f;
            float noteX = separateNote ? content.x : apiTitleRect.xMax + 12f;
            float noteY = separateNote ? apiTitleRect.yMax + 4f : header.y;
            float noteRight = separateNote ? content.xMax : enabledRect.x - 8f;
            float noteWidth = Mathf.Clamp(noteRight - noteX - noteLabelWidth, 0f, 340f);
            Rect noteLabelRect = new Rect(noteX, noteY, noteLabelWidth, 32f);
            Rect noteRect = new Rect(noteLabelRect.xMax, noteY + 2f, noteWidth, 28f);
            DrawSettingsFieldLabel(noteLabelRect, WfText("备注", "Note"));
            GUI.color = canEdit ? Color.white : Color.grey;
            config.Label = Widgets.TextField(noteRect, config.Label ?? string.Empty);
            if (string.IsNullOrEmpty(config.Label))
            {
                GUI.color = Color.gray;
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(noteRect.x + 5f, noteRect.y + 3f, noteRect.width - 10f, noteRect.height),
                    "ATC_ApiKeyNoteHint".Translate());
                Text.Font = GameFont.Small;
            }
            GUI.color = Color.white;

            bool enabled = config.Enabled;
            if (WorkflowUiStyle.ToggleButton(enabledRect,
                    enabled ? WfText("已启用", "Enabled") : WfText("已停用", "Disabled"), enabled, canEdit))
                config.Enabled = !enabled;

            bool canDelete = Settings.ApiConfigs.Count > 1 && canEdit;
            bool deleteClicked = WorkflowUiStyle.Button(
                deleteRect, string.Empty, WorkflowButtonStyle.Stop, canDelete, GameFont.Small);
            DrawTrashCanIcon(deleteRect, canDelete ? Color.white : new Color(1f, 1f, 1f, 0.38f));
            TooltipHandler.TipRegion(deleteRect,
                Settings.ApiConfigs.Count > 1 ? WfText("删除此 API", "Delete this API") :
                    WfText("至少保留一个 API", "At least one API must remain"));
            if (deleteClicked)
            {
                _visibleApiKeys.Remove(config);
                Settings.ApiConfigs.RemoveAt(index);
                GUI.color = Color.white;
                return false;
            }

            GUI.color = config.Enabled ? (canEdit ? Color.white : Color.grey) :
                new Color(0.55f, 0.55f, 0.55f, 0.85f);
            const float columnGap = 28f;
            float leftWidth = stacked ? content.width : Mathf.Clamp(content.width * 0.40f, 380f, 500f);
            float rightX = stacked ? content.x : content.x + leftWidth + columnGap;
            float rightWidth = content.xMax - rightX;
            float leftLabelWidth = Mathf.Min(250f, leftWidth * 0.53f);
            float rightLabelWidth = stacked ? leftLabelWidth : 105f;
            float firstRowY = header.yMax + 6f;

            Rect rowA = new Rect(content.x, firstRowY, content.width, 36f);
            Rect leftA = new Rect(rowA.x, rowA.y, leftWidth, rowA.height);
            Rect rightA = new Rect(rightX, rowA.y + rightOffset, rightWidth, rowA.height);
            if (DrawSettingsDropdown(leftA, "ATC_Provider".Translate(),
                    ApiProviderDisplayName(config.Provider), leftLabelWidth, canEdit))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (TranslatorProvider provider in Enum.GetValues(typeof(TranslatorProvider)))
                {
                    TranslatorProvider captured = provider;
                    options.Add(new FloatMenuOption(ApiProviderDisplayName(captured), () =>
                    {
                        config.Provider = captured;
                        config.SelectedModel = string.Empty;
                        _visibleApiKeys.Remove(config);
                        AutoTranslatorAPI.ResetModelFetchState(config, clearModels: true);
                    }));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            Rect urlRect = DrawFixedLabeledControl(rightA, "Base URL", rightLabelWidth);
            if (libre)
            {
                DrawLibreTranslateSettings(config, canEdit, leftA, rightA, urlRect, leftLabelWidth, rightLabelWidth);
                DrawCompatibilityText(new Rect(content.x, content.yMax - hintHeight, content.width, hintHeight), libreHint);
                GUI.color = Color.white;
                return true;
            }
            if (config.Provider != TranslatorProvider.Google)
            {
                config.CustomBaseUrl = Widgets.TextField(urlRect, config.CustomBaseUrl);
                if (string.IsNullOrEmpty(config.CustomBaseUrl))
                    Widgets.Label(urlRect, "  " + (player2
                        ? Player2LocalApi.DefaultBaseUrl : "ATC_CustomUrlOptional".Translate().ToString()));
            }

            float tierRowY = rowA.yMax;
            if (!player2)
            {
                Rect modeRow = new Rect(content.x, tierRowY, leftWidth, fieldHeight);
                DrawStructuredOutputSelector(
                    DrawFixedLabeledControl(modeRow, "ATC_StructuredOutput_Label".Translate(), leftLabelWidth),
                    config, canEdit);
                Rect keyRow = new Rect(rightX, tierRowY + rightOffset, rightWidth, fieldHeight);
                DrawApiKeyField(DrawFixedLabeledControl(keyRow, "API Key", rightLabelWidth), config);
                tierRowY += fieldHeight;
            }

            Rect tierRow = new Rect(content.x, tierRowY, leftWidth, fieldHeight);
            Rect modelOrClientRow = new Rect(rightX, tierRowY + rightOffset, rightWidth, fieldHeight);
            DrawTranslationTaskTierSelector(
                DrawFixedLabeledControl(tierRow, "ATC_TaskTier_Label".Translate(), leftLabelWidth),
                config, canEdit, false);
            if (player2)
            {
                Rect idRect = DrawFixedLabeledControl(modelOrClientRow, "Game Client ID", rightLabelWidth);
                float hintSize = Mathf.Min(20f, idRect.width * 0.25f);
                Rect hintRect = new Rect(idRect.xMax - hintSize, idRect.center.y - hintSize * 0.5f,
                    hintSize, hintSize);
                idRect.xMax = hintRect.xMin - Mathf.Min(5f, hintSize);
                string editedId = Widgets.TextField(idRect, config.Player2GameClientId ?? string.Empty);
                if (canEdit) config.Player2GameClientId = editedId;
                Widgets.DrawBoxSolid(hintRect, WorkflowUiStyle.RaisedPanel);
                WorkflowUiStyle.DrawBorder(hintRect, WorkflowUiStyle.LinkText);
                Color previousColor = GUI.color;
                GUI.color = WorkflowUiStyle.LinkText;
                WorkflowUiStyle.SingleLineLabel(hintRect, "!", GameFont.Small, TextAnchor.MiddleCenter);
                GUI.color = previousColor;
                TooltipHandler.TipRegion(modelOrClientRow, WfText(
                    "用自己的 Player2 账号登录 player2.game/profile/developer。\n从自己的游戏项目复制 Game Client ID，粘贴到这里。还没有项目就先创建游戏草稿。",
                    "Sign in with your Player2 account at player2.game/profile/developer.\nCopy the Game Client ID from your game project and paste it here. Create a draft if needed."));
            }
            else
            {
                DrawApiModelRow(modelOrClientRow, config, canEdit, rightLabelWidth);
            }

            Rect outputRow = new Rect(content.x, tierRow.yMax, leftWidth, fieldHeight);
            Rect testRow = new Rect(rightX, outputRow.y + rightOffset, rightWidth, fieldHeight);
            DrawOutputTokenLimitControl(outputRow, config, canEdit, leftLabelWidth);
            DrawApiConnectionTestButton(testRow, config, canEdit);

            if (!player2)
            {
                Rect thinkingRow = new Rect(content.x, outputRow.yMax, leftWidth, fieldHeight);
                Rect thinkingControl = DrawFixedLabeledControl(
                    thinkingRow, WfText("思考模式", "Reasoning mode"), leftLabelWidth);
                DrawThinkingModeSelector(thinkingControl, config, canEdit);
            }

            GUI.color = Color.white;
            return true;
        }

        private void DrawLibreTranslateSettings(ApiKeyConfig config, bool canEdit,
            Rect left, Rect right, Rect urlRect, float leftLabelWidth, float rightLabelWidth)
        {
            string url = Widgets.TextField(urlRect, config.LibreTranslateBaseUrl ?? string.Empty);
            if (canEdit) config.LibreTranslateBaseUrl = url;
            if (string.IsNullOrEmpty(url)) Widgets.Label(urlRect, "  " + LibreTranslateApi.DefaultBaseUrl);
            TooltipHandler.TipRegion(urlRect, WfText(
                "留空时连接本机 LibreTranslate。也可填写自建服务地址或完整的 /translate 地址。",
                "Leave blank for local LibreTranslate, or enter your server URL or full /translate endpoint."));
            left.y += left.height;
            right.y += right.height;
            DrawTranslationTaskTierSelector(
                DrawFixedLabeledControl(left, "ATC_TaskTier_Label".Translate(), leftLabelWidth), config, canEdit, false);
            DrawApiKeyField(DrawFixedLabeledControl(right, "API Key", rightLabelWidth), config);

            left.y += left.height;
            right.y += right.height;
            string auto = WfText("自动识别", "Auto-detect");
            string source = auto;
            foreach (TargetLanguage language in Enum.GetValues(typeof(TargetLanguage)))
                if (LibreTranslateApi.Code(language) == config.LibreTranslateSource) source = GetLangLabel(language);
            if (DrawSettingsDropdown(left, WfText("原文语言", "Source language"), source, leftLabelWidth, canEdit))
            {
                var options = new List<FloatMenuOption>
                {
                    new FloatMenuOption(auto, () => config.LibreTranslateSource = "auto")
                };
                foreach (TargetLanguage language in Enum.GetValues(typeof(TargetLanguage)))
                {
                    string code = LibreTranslateApi.Code(language);
                    options.Add(new FloatMenuOption(GetLangLabel(language), () => config.LibreTranslateSource = code));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            DrawApiConnectionTestButton(right, config, canEdit);
        }

        private static string ApiProviderDisplayName(TranslatorProvider provider)
        {
            return provider == TranslatorProvider.Player2
                ? WfText("Player2 本地客户端", "Player2 Desktop") : provider.ToString();
        }

        internal void HideApiKeys()
        {
            _visibleApiKeys.Clear();
        }

        private void DrawApiKeyField(Rect rect, ApiKeyConfig config)
        {
            if (rect.width <= 0f) return;
            float buttonWidth = Mathf.Min(38f, rect.width * 0.4f);
            float gap = Mathf.Min(6f, rect.width * 0.1f);
            Rect eyeRect = new Rect(rect.xMax - buttonWidth, rect.y, buttonWidth, rect.height);
            Rect inputRect = new Rect(rect.x, rect.y, rect.width - buttonWidth - gap, rect.height);

            bool visible = _visibleApiKeys.Contains(config);
            if (WorkflowUiStyle.Button(eyeRect, string.Empty))
            {
                if (visible) _visibleApiKeys.Remove(config);
                else _visibleApiKeys.Add(config);
                visible = !visible;
            }
            DrawApiKeyEyeIcon(eyeRect, visible);
            TooltipHandler.TipRegion(eyeRect, visible ? WfText("隐藏 API Key", "Hide API Key")
                : WfText("显示 API Key", "Show API Key"));

            bool libre = config.Provider == TranslatorProvider.LibreTranslate;
            string key = (libre ? config.LibreTranslateKey : config.Key) ?? string.Empty;
            string edited = visible ? Widgets.TextField(inputRect, key) : DrawMaskedApiKeyField(inputRect, key);
            if (!AutoTranslatorSettings.IsRunning)
            {
                if (libre) config.LibreTranslateKey = edited;
                else config.Key = edited;
            }
            if (string.IsNullOrEmpty(edited))
                Widgets.Label(inputRect, "  " + (libre ? WfText("可选", "Optional") : "ATC_PasteKey".Translate().ToString()));
        }

        private static string DrawMaskedApiKeyField(Rect rect, string key)
        {
#if RIMWORLD_1_7
            // Waylith's PasswordField passes the key through to its normal text renderer.
            GUIStyle source = Text.CurTextFieldStyle;
            if (!ReferenceEquals(source, _apiKeyInputStyleSource) ||
                !ReferenceEquals(_maskedApiKeyInputStyle?.font, source.font))
            {
                _apiKeyInputStyleSource = source;
                _maskedApiKeyInputStyle = new GUIStyle(source) { richText = false };
            }

            Color previousContentColor = GUI.contentColor;
            try
            {
                GUI.contentColor = Color.clear;
                key = GUI.TextField(rect, key, _maskedApiKeyInputStyle);
            }
            finally
            {
                GUI.contentColor = previousContentColor;
            }

            Rect maskRect = new Rect(rect.x + 5f, rect.y, Mathf.Max(0f, rect.width - 10f), rect.height);
            WorkflowUiStyle.SingleLineLabel(maskRect, new string('*', key.Length), Text.Font);
            return key;
#else
            return GUI.PasswordField(rect, key, '*', Text.CurTextFieldStyle);
#endif
        }

        private static void DrawApiKeyEyeIcon(Rect rect, bool visible)
        {
            Vector2 center = rect.center;
            float scale = Mathf.Min(1f, rect.width / 24f);
            Color color = GUI.enabled ? Color.white : WorkflowUiStyle.MutedText;
            Vector2[] outline = visible ? OpenEyeOutline : ClosedEyeOutline;
            for (int i = 1; i < outline.Length; i++)
                Widgets.DrawLine(center + outline[i - 1] * scale, center + outline[i] * scale, color, 1.5f * scale);
            if (visible)
            {
                Widgets.DrawBoxSolid(new Rect(center.x - 2f * scale, center.y - 2f * scale,
                    4f * scale, 4f * scale), color);
            }
            else
            {
                Widgets.DrawLine(center + new Vector2(-5f, 1f) * scale,
                    center + new Vector2(-7f, 4f) * scale, color, 1.5f * scale);
                Widgets.DrawLine(center + new Vector2(0f, 2.5f) * scale,
                    center + new Vector2(0f, 6f) * scale, color, 1.5f * scale);
                Widgets.DrawLine(center + new Vector2(5f, 1f) * scale,
                    center + new Vector2(7f, 4f) * scale, color, 1.5f * scale);
            }
        }

        private static void DrawSettingsThirdLevelTitle(Rect rect, string title)
        {
            TextAnchor previousAnchor = Text.Anchor;
            GameFont previousFont = Text.Font;
            Color previousColor = GUI.color;
            Text.Anchor = TextAnchor.MiddleLeft;
            Text.Font = GameFont.Small;
            GUI.color = WorkflowUiStyle.GoodText;
            Widgets.Label(rect, title ?? string.Empty);
            GUI.color = previousColor;
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }

        private void DrawApiModelRow(Rect row, ApiKeyConfig config, bool canEdit, float labelWidth)
        {
            Rect modelArea = DrawFixedLabeledControl(row, WfText("模型", "Model"), labelWidth);
            const float gap = 6f;
            const float selectWidth = 38f;
            const float refreshWidth = 38f;
            Rect refreshRect = new Rect(modelArea.xMax - refreshWidth, modelArea.y, refreshWidth, modelArea.height);
            Rect selectRect = new Rect(refreshRect.x - gap - selectWidth, modelArea.y, selectWidth, modelArea.height);
            Rect inputRect = new Rect(modelArea.x, modelArea.y,
                Mathf.Max(0f, selectRect.x - gap - modelArea.x), modelArea.height);

            if (config.IsFetching)
            {
                GUI.color = Color.yellow;
                Widgets.Label(inputRect, "📡 " + "ATC_FetchingModel".Translate());
            }
            else
            {
                GUI.color = canEdit ? Color.white : Color.grey;
                config.SelectedModel = Widgets.TextField(inputRect, config.SelectedModel);
                if (string.IsNullOrEmpty(config.SelectedModel))
                {
                    GUI.color = Color.gray;
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(new Rect(inputRect.x + 5f, inputRect.y + 2f, inputRect.width - 10f, inputRect.height),
                        "ATC_InputOrSelectModel".Translate());
                    Text.Font = GameFont.Small;
                }
            }

            GUI.color = canEdit ? Color.white : Color.grey;
            bool hasModels = config.FetchedModels.Count > 0;
            if (WorkflowUiStyle.Button(selectRect, "▼", WorkflowButtonStyle.Dropdown,
                    canEdit && !config.IsFetching && hasModels, GameFont.Tiny))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (string model in config.FetchedModels)
                {
                    string captured = model;
                    options.Add(new FloatMenuOption(captured, () => config.SelectedModel = captured));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(selectRect, hasModels
                ? WfText("选择模型", "Select model")
                : "ATC_Msg_NoModelListManualInput".Translate().ToString());

            bool canRequest = canEdit && !AutoTranslatorAPI.HasOutstandingTranslationWork;
            if (WorkflowUiStyle.Button(refreshRect, "↻", WorkflowButtonStyle.Quiet,
                    canRequest && !config.IsFetching, GameFont.Small))
            {
                if (!config.Enabled)
                    Messages.Message("ATC_Msg_ApiKeyDisabled".Translate().ToString(), MessageTypeDefOf.RejectInput, false);
                else if (string.IsNullOrWhiteSpace(config.Key) && config.Provider != TranslatorProvider.Custom_OpenAI)
                    Messages.Message("ATC_EmptyConfigWarning".Translate().ToString(), MessageTypeDefOf.RejectInput, false);
                else
                    AutoTranslatorAPI.AutoFetchForConfig(config, true);
            }
            TooltipHandler.TipRegion(refreshRect, "ATC_RefetchModels".Translate());
        }

        private void DrawApiConnectionTestButton(Rect row, ApiKeyConfig config, bool canEdit)
        {
            const float testWidth = 178f;
            Rect testRect = new Rect(row.xMax - testWidth, row.y + 2f, testWidth, row.height - 4f);
            bool canRequest = canEdit && !AutoTranslatorAPI.HasOutstandingTranslationWork;
            string configurationProblem = AutoTranslatorAPI.GetWorkflowConfigurationProblem(config);
            if (config.IsTesting)
            {
                GUI.color = Color.yellow;
                TextAnchor previousAnchor = Text.Anchor;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(testRect, "ATC_Testing".Translate());
                Text.Anchor = previousAnchor;
            }
            else if (WorkflowUiStyle.Button(testRect, "ATC_TestConnection".Translate(),
                         WorkflowButtonStyle.Primary, canRequest && configurationProblem == null, GameFont.Tiny))
            {
                AutoTranslatorAPI.RunConnectionTest(config);
            }
            if (configurationProblem != null)
                TooltipHandler.TipRegion(testRect, configurationProblem);
            else if (!canRequest)
                TooltipHandler.TipRegion(testRect, WfText(
                    "等当前任务结束后再测试连接。", "Wait for the current task to finish before testing."));
            else if (config.Provider == TranslatorProvider.LibreTranslate)
                TooltipHandler.TipRegion(testRect, WfText(
                    "把一句固定的问候语发给选定的 LibreTranslate 服务，检查能否收到译文。",
                    "Send a short greeting to the selected LibreTranslate service and check for a translation."));
        }

        private void DrawOutputTokenLimitControl(Rect row, ApiKeyConfig config, bool canEdit, float labelWidth)
        {
            Rect area = DrawFixedLabeledControl(row, "ATC_ApiMaxOutputTokens".Translate(), labelWidth);
            const float unitWidth = 62f;
            const float gap = 6f;
            Rect unitRect = new Rect(area.xMax - unitWidth, area.y, unitWidth, area.height);
            Rect inputRect = new Rect(area.x, area.y, Mathf.Max(50f, unitRect.x - gap - area.x), area.height);
            GUI.color = canEdit ? Color.white : Color.grey;
            string edited = Widgets.TextField(inputRect, config.AtcMaxOutputTokensBuffer ?? string.Empty);
            if (canEdit && edited != config.AtcMaxOutputTokensBuffer)
            {
                config.AtcMaxOutputTokensBuffer = edited;
                if (double.TryParse(edited, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
                    double.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    double tokens = value * GetOutputTokenUnitMultiplier(config.AtcMaxOutputTokenUnit);
                    config.AtcMaxOutputTokens = (int)Math.Max(1d, Math.Min(int.MaxValue, Math.Round(tokens)));
                }
            }

            if (WorkflowUiStyle.Button(unitRect,
                    GetOutputTokenUnitLabel(config.AtcMaxOutputTokenUnit) + "  ▾",
                    WorkflowButtonStyle.Dropdown, canEdit, GameFont.Tiny))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (OutputTokenDisplayUnit unit in Enum.GetValues(typeof(OutputTokenDisplayUnit)))
                {
                    OutputTokenDisplayUnit captured = unit;
                    options.Add(new FloatMenuOption(GetOutputTokenUnitLabel(captured), () =>
                    {
                        config.AtcMaxOutputTokenUnit = captured;
                        config.AtcMaxOutputTokensBuffer = FormatOutputTokenValue(config.AtcMaxOutputTokens, captured);
                    }));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(unitRect, WfText(
                "显示单位：个 = 原始数量，K = 千，M = 百万。切换单位不会改变实际 Token 总数。",
                "Display unit: 1 = tokens, K = thousands, M = millions. Changing units keeps the same token total."));

            int? known = config.GetKnownOutputTokenLimit(config.SelectedModel);
            TooltipHandler.TipRegion(row,
                "ATC_ApiMaxOutputTokensTooltip".Translate() + "\n" +
                (known.HasValue
                    ? "ATC_ModelOutputCapabilityKnown".Translate(
                        known.Value, config.ResolveActualOutputTokenLimit(config.SelectedModel))
                    : "ATC_ModelOutputCapabilityUnknown".Translate()));
        }

        private static double GetOutputTokenUnitMultiplier(OutputTokenDisplayUnit unit)
        {
            return unit == OutputTokenDisplayUnit.Millions ? 1000000d :
                unit == OutputTokenDisplayUnit.Thousands ? 1000d : 1d;
        }

        private static string GetOutputTokenUnitLabel(OutputTokenDisplayUnit unit)
        {
            return unit == OutputTokenDisplayUnit.Millions ? "M" :
                unit == OutputTokenDisplayUnit.Thousands ? "K" : WfText("个", "1");
        }

        private static string FormatOutputTokenValue(int tokens, OutputTokenDisplayUnit unit)
        {
            double value = Math.Max(1, tokens) / GetOutputTokenUnitMultiplier(unit);
            return value.ToString(value >= 100d ? "0" : value >= 10d ? "0.#" : "0.###",
                CultureInfo.CurrentCulture);
        }

        private void DrawMaintenanceSettings(Listing_Standard l)
        {
            Rect panel = l.GetRect(154f);
            Rect content = DrawSettingsSectionBody(panel);
            Rect repairRow = new Rect(content.x, content.y, content.width, 36f);
            GUI.color = _settingsLegacyRepairRunning ? Color.grey : new Color(0.6f, 0.9f, 0.75f);
            string repairLegacyLabel = _settingsLegacyRepairRunning
                ? "ATC_CheckingModStatus".Translate().ToString()
                : "🧰 " + "ATC_Btn_RepairLegacyTranslations".Translate().ToString();
            Rect repairLegacyBtnRect = DrawInlineLabeledControl(repairRow,
                WfText("修复旧译文格式", "Repair legacy translation format"),
                Mathf.Max(260f, Text.CalcSize(repairLegacyLabel).x + 28f), 210f);
            if (WorkflowUiStyle.Button(repairLegacyBtnRect, repairLegacyLabel,
                    WorkflowButtonStyle.Quiet, !_settingsLegacyRepairRunning) && !_settingsLegacyRepairRunning)
            {
                Find.WindowStack.Add(new Window_AtcDialog(
                    WfText(
                        "将检查并直接修改当前目标语系生成包中的旧格式 XML 译文；如果有文件发生变化，随后会执行热重载。\n\n该操作不会调用 AI，但可能改写多个译文文件。是否继续？",
                        "This checks and directly updates legacy XML translations in the current target-language pack, then hot-reloads changed files. No AI is used, but multiple translation files may be modified. Continue?"),
                    WfText("修复", "Repair"),
                    QueueLegacyRepairFromSettings,
                    WfText("取消", "Cancel"),
                    null,
                    WfText("确认修复旧译文格式", "Confirm legacy translation repair"),
                    true,
                    false,
                    new Vector2(720f, 420f)));
            }

            Rect restoreRow = new Rect(content.x, repairRow.yMax, content.width, 36f);
            GUI.color = _settingsRestoreBackupRunning ? Color.grey : new Color(0.5f, 0.8f, 1f);
            string restoreLabel = _settingsRestoreBackupRunning
                ? "ATC_CheckingModStatus".Translate().ToString()
                : WfText("还原替换前译文", "Restore translations from before replacement");
            Rect restoreBtnRect = DrawInlineLabeledControl(restoreRow,
                WfText("译文自动备份", "Automatic translation backups"),
                Mathf.Max(260f, Text.CalcSize(restoreLabel).x + 28f), 210f);
            TooltipHandler.TipRegion(restoreRow, WfText(
                "清除或替换某个 Mod 的译文前，会自动备份相关译文文件。此按钮分别还原各个已加载 Mod 最近的一份备份，各份时间可能不同；只覆盖备份内的文件，不包含数据库或大模型配置。",
                "Translation files are backed up before being cleared or replaced. Restores each loaded Mod's latest backup; backup times may differ. Only files in those archives are overwritten. The database and model settings are not included."));
            if (WorkflowUiStyle.Button(restoreBtnRect, restoreLabel,
                    WorkflowButtonStyle.Quiet, !_settingsRestoreBackupRunning && !AutoTranslatorSettings.IsRunning) && !_settingsRestoreBackupRunning)
            {
                Find.WindowStack.Add(new Window_AtcDialog(
                    WfText("将分别还原各个已加载 Mod 在清除或替换前保存的最近译文文件。各份备份时间可能不同，只会覆盖备份中包含的文件。\n\n是否继续？",
                        "Restore the latest pre-clear or pre-replacement translation files for each loaded Mod? Backup times may differ, and only archived files will be overwritten."),
                    WfText("确认还原", "Restore backup"),
                    () => {
                        QueueRestoreLatestBackupsFromSettings();
                    },
                    "ATC_Btn_Cancel".Translate(),
                    null,
                    WfText("还原替换前译文", "Restore translations from before replacement"),
                    true,
                    false,
                    new Vector2(720f, 420f)
                ));
            }
            Rect manualRow = new Rect(content.x, restoreRow.yMax + 4f, content.width, 36f);
            DrawSettingsFieldLabel(new Rect(manualRow.x, manualRow.y, 210f, manualRow.height),
                WfText("手动备份译文", "Manual translation backups"));
            float manualWidth = Mathf.Max(120f, (manualRow.width - 222f) * 0.5f);
            Rect backupButton = new Rect(manualRow.x + 210f, manualRow.y, manualWidth, manualRow.height);
            Rect restoreManualButton = new Rect(backupButton.xMax + 12f, manualRow.y, manualWidth, manualRow.height);
            bool canBackup = !_settingsManualBackupRunning && !AutoTranslatorSettings.IsRunning;
            if (WorkflowUiStyle.Button(backupButton, WfText("备份当前译文", "Back up current translations"),
                WorkflowButtonStyle.Quiet, canBackup))
                QueueManualTranslationBackup(null);
            if (WorkflowUiStyle.Button(restoreManualButton, WfText("恢复手动备份…", "Restore manual backup..."),
                WorkflowButtonStyle.Quiet, canBackup))
                OpenManualTranslationBackups();
            TooltipHandler.TipRegion(manualRow, WfText(
                "一起保存 XML、DLL 和 UI 拦截译文，包含所有目标语言。手动备份单独保存在 ManualBackups 中，不包含数据库和大模型配置；不会自动删除旧的手动备份。",
                "Saves XML, DLL and UI-interception translations for all target languages together. ManualBackups is separate from automatic backups; database and model settings are not included. Manual backups are kept until you remove them."));
            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(content.x, manualRow.yMax + 4f, content.width, 28f), WfText(
                "自动备份保存替换前的文件；手动备份保存当时的全部 XML、DLL 和 UI 拦截译文。",
                "Automatic backups keep files before replacement; manual backups keep all XML, DLL and UI-interception translations at that time."));
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
        }

        private static async void OpenManualTranslationBackups()
        {
            if (_settingsManualBackupRunning || AutoTranslatorSettings.IsRunning) return;
            _settingsManualBackupRunning = true;
            try
            {
                List<TranslationBackupInfo> backups = await Task.Run(TranslationBackupManager.ListBackups);
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (backups.Count == 0)
                    {
                        Messages.Message(WfText("还没有手动备份，请先点击“备份当前译文”。",
                            "No manual backup yet. Choose Back up current translations first."), MessageTypeDefOf.NeutralEvent, false);
                        return;
                    }
                    var options = new List<FloatMenuOption>();
                    foreach (TranslationBackupInfo backup in backups)
                    {
                        TranslationBackupInfo selected = backup;
                        string label = (backup.BeforeRestore
                            ? WfText("恢复前保存 · ", "Saved before restore · ")
                            : WfText("手动备份 · ", "Manual backup · ")) + backup.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss");
                        options.Add(new FloatMenuOption(label, () => Find.WindowStack.Add(new Window_AtcDialog(
                            WfText("将恢复这份备份中的 XML、DLL 和 UI 拦截译文，当前多出的译文文件也会移除。\n" +
                                "恢复前会另外保存当前译文，以便退回。数据库和大模型配置不在备份中。\n\n备份时间：",
                                "Restore this snapshot's XML, DLL and UI-interception translations. Translation files added later will be removed. " +
                                "A separate snapshot of the current translations will be saved before restoring. Database and model settings are not backed up.\n\nBackup time: ") +
                                selected.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss"),
                            WfText("恢复这份备份", "Restore this backup"),
                            () => QueueManualTranslationBackup(selected.Path),
                            WfText("取消", "Cancel"), null,
                            WfText("恢复手动备份", "Restore manual backup"), true, false, new Vector2(740f, 440f)))));
                    }
                    Find.WindowStack.Add(new FloatMenu(options));
                });
            }
            catch (Exception ex)
            {
                ATC_Dispatcher.RunOnMainThread(() => Messages.Message(
                    WfText("读取手动备份失败：", "Could not read manual backups: ") + ex.Message,
                    MessageTypeDefOf.CautionInput, false));
            }
            finally { _settingsManualBackupRunning = false; }
        }

        private static async void QueueManualTranslationBackup(string restorePath)
        {
            if (_settingsManualBackupRunning) return;
            _settingsManualBackupRunning = true;
            try
            {
                TranslationBackupResult result = restorePath == null
                    ? await TranslationBackupManager.CreateAsync()
                    : await TranslationBackupManager.RestoreAsync(restorePath);
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    string message = !string.IsNullOrWhiteSpace(result.Warning) ? result.Warning : restorePath == null
                        ? WfText("译文已手动备份：", "Translation backup saved: ") + Path.GetFileName(result.Path)
                        : WfText("手动备份已恢复。恢复前的译文也已另存，可在备份列表中选择“恢复前保存”。",
                            "Manual backup restored. The previous translations are also available as Saved before restore in the backup list.");
                    Messages.Message(message, string.IsNullOrWhiteSpace(result.Warning)
                        ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.CautionInput, false);
                    if (!string.IsNullOrWhiteSpace(result.Warning)) AutoTranslatorSettings.AddWarningLog(message);
                });
            }
            catch (OperationCanceledException)
            {
                ATC_Dispatcher.RunOnMainThread(() => Messages.Message(
                    WfText("备份操作已取消。", "Backup operation cancelled."), MessageTypeDefOf.NeutralEvent, false));
            }
            catch (Exception ex)
            {
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    string message = WfText("备份操作未完成：", "Backup operation could not finish: ") + ex.Message;
                    AutoTranslatorSettings.AddErrorLog(message);
                    Messages.Message(message, MessageTypeDefOf.CautionInput, false);
                });
            }
            finally { _settingsManualBackupRunning = false; }
        }

        private void DrawGeneralDisplaySettings(Listing_Standard l)
        {
            const int rowCount = 5;
            const float rowHeight = 34f;
            const float rowGap = 6f;
            string languageLabel = WfText("当前语言", "Language");
            string languageValue = GetLangLabel(Settings.TargetLang);
            string shortcutLabel = WfText("显示翻译快捷按钮", "Show translation shortcut");
            string modNameLabel = WfText("翻译 Mod 名称", "Translate Mod names");
            string reviewLabel = WfText("AI 复核", "AI review");
            string dictionaryLabel = WfText("参考字典", "Reference dictionary");
            float languageLabelWidth = WorkflowUiStyle.ButtonWidth(languageLabel);
            float languageValueWidth = Mathf.Max(128f, WorkflowUiStyle.ButtonWidth(languageValue + "  ▾"));
            Rect panel = l.GetRect(rowCount * rowHeight + (rowCount - 1) * rowGap + 6f);
            Rect content = DrawSettingsSectionBody(panel);
            float y = content.y;
            Rect NextRow(float width)
            {
                Rect row = new Rect(content.x, y, Mathf.Min(width, content.width), rowHeight);
                y += rowHeight + rowGap;
                return row;
            }

            Rect languageRect = NextRow(languageLabelWidth + languageValueWidth);
            Rect shortcutRect = NextRow(WorkflowUiStyle.ToggleButtonWidth(shortcutLabel));
            Rect modNameRect = NextRow(WorkflowUiStyle.ToggleButtonWidth(modNameLabel));
            Rect reviewRect = NextRow(WorkflowUiStyle.ToggleButtonWidth(reviewLabel));
            Rect dictionaryRect = NextRow(WorkflowUiStyle.ButtonWidth(dictionaryLabel));

            bool canEdit = !AutoTranslatorSettings.IsRunning;
            GUI.color = canEdit ? Color.white : Color.grey;
            if (DrawSettingsDropdown(languageRect, languageLabel, languageValue, languageLabelWidth, canEdit))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (TargetLanguage lang in Enum.GetValues(typeof(TargetLanguage)))
                {
                    TargetLanguage capturedLang = lang;
                    options.Add(new FloatMenuOption(GetLangLabel(lang), () => SetTargetLanguage(capturedLang)));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(languageRect, WfText(
                "本模组当前使用的语言。现阶段同时决定 AI 翻译与云端译文的目标语言；后续全部按钮、标题、提示和弹窗也将统一跟随这里切换。",
                "The language used by this mod. It currently also selects the target language for AI and cloud translations; all buttons, titles, tips, and dialogs will follow this setting in a future interface-language update."));
            GUI.color = Color.white;

            if (WorkflowUiStyle.ToggleButton(shortcutRect, shortcutLabel, Settings.ShowWorldMainButton))
            {
                Settings.ShowWorldMainButton = !Settings.ShowWorldMainButton;
                WriteSettings();
            }
            TooltipHandler.TipRegion(shortcutRect, WfText(
                "在游戏底部的主按钮栏显示“AI 翻译”按钮，点击可打开翻译界面。",
                "Show the AI Translation button on the main button bar at the bottom of the game to open the translation window."));

            bool translateNames = Settings.TranslateWorkbenchModNames;
            bool modelReady = AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Bulk);
            if (WorkflowUiStyle.ToggleButton(modNameRect, modNameLabel, translateNames,
                    (canEdit || ModNameTranslationCache.IsRunning) && (modelReady || translateNames)))
                translateNames = !translateNames;
            if (translateNames != Settings.TranslateWorkbenchModNames)
            {
                Settings.TranslateWorkbenchModNames = translateNames;
                if (!translateNames) ModNameTranslationCache.CancelPending();
                else AutoTranslatorSettings.ResetPipelineCancellation();
                WriteSettings();
            }
            TooltipHandler.TipRegion(modNameRect, !modelReady
                ? WfText("未配置大模型", "No language model configured")
                : WfText("翻译工作台中可见的 Mod 名称，译名与原名一起显示。使用大模型时会消耗 Token，已有译名保存在本地。",
                    "Translate visible Mod names in the workbench and display both names. Language model calls use tokens. Translations are cached locally."));

            if (WorkflowUiStyle.ToggleButton(reviewRect, reviewLabel, Settings.EnableOneClickAiReview, canEdit))
            {
                Settings.EnableOneClickAiReview = !Settings.EnableOneClickAiReview;
                WriteSettings();
            }
            TooltipHandler.TipRegion(reviewRect, WfText(
                "关闭后，一键翻译会跳过 AI 复核。仍可在工作台手动复核。",
                "When off, one-click translation skips AI review. You can still review manually in the workbench."));

            if (WorkflowUiStyle.Button(dictionaryRect, dictionaryLabel, WorkflowButtonStyle.Accent))
                Find.WindowStack.Add(new Window_ReferenceDictionary());
            TooltipHandler.TipRegion(dictionaryRect, WfText(
                "搜索、编辑和停用词条，或批量删除自建词条。只影响之后的大模型翻译。",
                "Search, edit or disable entries and delete custom entries in bulk. Changes affect future language model translations only."));
        }

        private static Rect DrawSettingsSectionBody(Rect panel, bool drawRail = true)
        {
            Widgets.DrawBoxSolid(panel, WorkflowUiStyle.Panel);
            if (drawRail)
                Widgets.DrawBoxSolid(new Rect(panel.x, panel.y, 4f, panel.height), WorkflowUiStyle.GoodText);
            return new Rect(panel.x + 16f, panel.y + 3f, panel.width - 28f, panel.height - 6f);
        }

        private static Rect DrawInlineLabeledControl(Rect row, string label, float controlWidth,
            float minimumLabelWidth = 0f)
        {
            float measuredLabelWidth = Text.CalcSize(label ?? string.Empty).x + 14f;
            float labelWidth = Mathf.Max(minimumLabelWidth, measuredLabelWidth);
            labelWidth = Mathf.Min(labelWidth, Mathf.Max(0f, row.width - controlWidth - 8f));
            DrawSettingsFieldLabel(new Rect(row.x, row.y, labelWidth, row.height), label);
            return new Rect(row.x + labelWidth, row.y + 2f,
                Mathf.Min(controlWidth, Mathf.Max(0f, row.width - labelWidth)), row.height - 4f);
        }

        private static Rect DrawFixedLabeledControl(Rect row, string label, float labelWidth,
            float maximumControlWidth = float.MaxValue)
        {
            labelWidth = Mathf.Min(labelWidth, Mathf.Max(0f, row.width - 8f));
            DrawSettingsFieldLabel(new Rect(row.x, row.y, labelWidth, row.height), label);
            return new Rect(row.x + labelWidth, row.y + 2f,
                Mathf.Min(maximumControlWidth, Mathf.Max(0f, row.width - labelWidth)), row.height - 4f);
        }

        private static bool DrawSettingsDropdown(Rect row, string label, string currentValue,
            float labelWidth, bool enabled = true, float maximumControlWidth = float.MaxValue)
        {
            return WorkflowUiStyle.LabeledDropdown(row, label, currentValue,
                labelWidth, enabled, maximumControlWidth);
        }

        private static void DrawSettingsFieldLabel(Rect rect, string label)
        {
            TextAnchor previousAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(rect.x, rect.y, rect.width - 6f, rect.height), label ?? string.Empty);
            Text.Anchor = previousAnchor;
        }

        private bool DrawSettingsSectionHeader(Listing_Standard l, string title, ref bool expanded)
        {
            Rect headerRect = l.GetRect(40f);
            Widgets.DrawBoxSolid(headerRect, WorkflowUiStyle.Header);
            WorkflowUiStyle.DrawBorder(
                headerRect,
                new Color(0.31f, 0.35f, 0.38f, 1f));
            Widgets.DrawBoxSolid(
                new Rect(headerRect.x, headerRect.y, 4f, headerRect.height),
                WorkflowUiStyle.GoodText);

            GameFont previousFont = Text.Font;
            TextAnchor previousAnchor = Text.Anchor;
            Color previousColor = GUI.color;
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = Color.white;
            const float toggleWidth = 46f;
            Widgets.Label(
                new Rect(
                    headerRect.x + 15f,
                    headerRect.y + 1f,
                    headerRect.width - toggleWidth - 30f,
                    headerRect.height - 2f),
                title ?? string.Empty);
            GUI.color = previousColor;
            Text.Anchor = previousAnchor;
            Text.Font = previousFont;

            Rect toggleRect = new Rect(
                headerRect.xMax - toggleWidth - 7f,
                headerRect.y + 5f,
                toggleWidth,
                headerRect.height - 10f);
            if (WorkflowUiStyle.Button(toggleRect, expanded ? "▼" : "▶",
                    WorkflowButtonStyle.Quiet, true, GameFont.Tiny) || Widgets.ButtonInvisible(headerRect))
            {
                expanded = !expanded;
                WriteSettings();
            }
            TooltipHandler.TipRegion(headerRect,
                expanded ? WfText("收起本章节", "Collapse section") :
                    WfText("展开本章节", "Expand section"));
            return expanded;
        }

        private static void DrawTrashCanIcon(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            float centerX = rect.x + rect.width * 0.5f;
            float top = rect.y + Mathf.Max(1f, (rect.height - 16f) * 0.5f - 1f);
            Widgets.DrawBoxSolid(new Rect(centerX - 6f, top + 3f, 12f, 2f), color);
            Widgets.DrawBoxSolid(new Rect(centerX - 3.5f, top, 7f, 2f), color);
            WorkflowUiStyle.DrawBorder(
                new Rect(centerX - 5f, top + 6f, 10f, 10f), color);
            Widgets.DrawBoxSolid(new Rect(centerX - 1.75f, top + 8f, 1f, 6f), color);
            Widgets.DrawBoxSolid(new Rect(centerX + 1.25f, top + 8f, 1f, 6f), color);
            GUI.color = previous;
        }

        private void DrawPerformanceAndDiagnosticsSettings(Listing_Standard l, Rect viewRect)
        {
            bool canEdit = !AutoTranslatorSettings.IsRunning;
            Rect panel = l.GetRect(158f);
            Rect content = DrawSettingsSectionBody(panel);
            GUI.color = canEdit ? Color.white : Color.grey;

            Rect threadRow = new Rect(content.x, content.y, content.width, 38f);
            Rect threadControl = DrawSettingsSliderRow(threadRow,
                WfText("AI API 并发请求数", "Concurrent AI API requests"), Settings.MaxThreads.ToString());
            int selectedThreads = (int)Widgets.HorizontalSlider(
                threadControl, Settings.MaxThreads, 1f, AutoTranslatorSettings.MaxAiRequestConcurrency,
                false, string.Empty);
            if (canEdit) Settings.MaxThreads = selectedThreads;

            Rect dllRow = new Rect(content.x, threadRow.yMax, content.width, 38f);
            int dllConcurrency = Settings.GetResolvedDllAnalysisMaxConcurrency();
            Rect dllControl = DrawSettingsSliderRow(dllRow,
                WfText("DLL 分析基础并发数", "Base DLL-analysis concurrency"), dllConcurrency.ToString());
            int selected = (int)Widgets.HorizontalSlider(
                dllControl, dllConcurrency, 1f, AutoTranslatorSettings.MaxAnalysisBaseConcurrency,
                false, string.Empty);
            if (canEdit) Settings.DllAnalysisMaxConcurrency = selected;
            TooltipHandler.TipRegion(
                dllRow,
                WfText(
                    "DLL 分析默认 6 路，这批每满 100 个 Mod 再加 1 路。每个 Mod 内的 DLL 依次分析，运行时 Harmony 扫描依次执行。",
                    "DLL analysis defaults to 6 workers and adds 1 for every 100 Mods in the batch. DLLs within a Mod and runtime Harmony scans run in sequence."));

            Rect timeoutRow = new Rect(content.x, dllRow.yMax, content.width, 38f);
            Rect timeoutControl = DrawSettingsSliderRow(timeoutRow,
                WfText("API 请求超时上限", "API request timeout"), Settings.TimeoutSeconds + WfText(" 秒", " s"));
            int selectedTimeout = (int)Widgets.HorizontalSlider(
                timeoutControl, Settings.TimeoutSeconds, 15f, 600f, false, string.Empty);
            if (canEdit) Settings.TimeoutSeconds = selectedTimeout;
            TooltipHandler.TipRegion(timeoutRow, "ATC_Setting_Timeout_Tooltip".Translate());

            Rect logRow = new Rect(content.x, timeoutRow.yMax, content.width, 34f);
            Rect logControl = DrawInlineLabeledControl(logRow,
                "ATC_LogLevel".Translate(), 240f, 120f);
            if (WorkflowUiStyle.Button(
                    logControl,
                    GetLogLevelLabel(Settings.LogLevel) + "  ▾",
                    WorkflowButtonStyle.Dropdown, canEdit))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (AtcLogLevel level in Enum.GetValues(typeof(AtcLogLevel)))
                {
                    AtcLogLevel captured = level;
                    options.Add(new FloatMenuOption(GetLogLevelLabel(captured), () =>
                    {
                        Settings.LogLevel = captured;
                        Settings.EnableDevelopmentDebugLogging = captured == AtcLogLevel.Debug;
                    }));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(logRow, "ATC_LogLevelTooltip".Translate());
            GUI.color = Color.white;

            if (Settings.LogLevel == AtcLogLevel.Debug)
            {
                l.Gap(10f);
                DrawRuntimeProfilePanel(l, viewRect);
            }
        }

        private static Rect DrawSettingsSliderRow(Rect row, string label, string value)
        {
            const float labelWidth = 275f;
            const float valueWidth = 72f;
            DrawSettingsFieldLabel(new Rect(row.x, row.y, labelWidth, row.height), label);
            TextAnchor previousAnchor = Text.Anchor;
            Color previousColor = GUI.color;
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = new Color(0.48f, 0.78f, 0.94f);
            Widgets.Label(new Rect(row.x + labelWidth, row.y, valueWidth, row.height), value ?? string.Empty);
            GUI.color = previousColor;
            Text.Anchor = previousAnchor;
            return new Rect(row.x + labelWidth + valueWidth + 18f, row.y + 6f,
                Mathf.Max(80f, row.width - labelWidth - valueWidth - 18f), row.height - 12f);
        }

        private void DrawCompatibilitySettings(Listing_Standard l, float availableWidth)
        {
            Text.Font = GameFont.Small;
            bool legacyMode = Settings.UseLegacyUIInterception;
            string manageLabel = legacyMode
                ? WfText("管理拦截译文", "Manage intercepted translations")
                : WfText("打开翻译编辑器", "Open translation editor");
            string secondaryLabel = legacyMode
                ? WfText("清理缓存与黑名单", "Clear cache and blacklist")
                : WfText("打开历史数据文件夹", "Open historical data folder");
            string note = legacyMode
                ? WfText(
                    "直接替换界面文字，可自动翻译新文字。此模式停止 DLL UI 临时采集并暂停 DLL 译文应用；XML 翻译照常。",
                    "Replaces UI text and can translate new text automatically. Temporary DLL UI capture stops and DLL translation application pauses; XML translation remains available.")
                : "ATC_HardcodedUi_Status".Translate(
                    TargetedHardcodedUi.HardcodedUiTargetedPatchManager.GetStatusLine()).ToString();
            string evidence = WfText("当前版本采集证据：", "Current-version observations: ") +
                TargetedHardcodedUi.HardcodedUiRuntimeObservationStore.GetObservationCount() +
                WfText(" 条；结束采集后重新运行 DLL 分析。", "; rerun DLL analysis after capture ends.");
            float contentWidth = Mathf.Max(1f, availableWidth - 28f);
            GetCompatibilityActionRects(new Rect(0f, 0f, contentWidth, CompatibilityRowHeight),
                manageLabel, secondaryLabel, out Rect measuredManage, out Rect measuredSecondary);
            float actionHeight = Mathf.Max(measuredManage.yMax, measuredSecondary.yMax);
            float noteHeight = MeasureCompatibilityText(note, contentWidth);
            float evidenceHeight = legacyMode ? 0f : MeasureCompatibilityText(evidence, contentWidth);
            float panelHeight = 6f + 36f + CompatibilityRowGap + CompatibilityRowHeight +
                CompatibilityRowGap + actionHeight + CompatibilityRowGap + noteHeight;
            if (!legacyMode)
                panelHeight += 36f + CompatibilityRowGap + evidenceHeight + CompatibilityRowGap;
            else if (AutoTranslatorSettings.IsCancellationRequested)
                panelHeight += CompatibilityRowGap + CompatibilityRowHeight;
            Rect panel = l.GetRect(panelHeight);
            Rect content = DrawSettingsSectionBody(panel);
            Rect selector = new Rect(content.x, content.y, content.width, 36f);
            if (DrawSettingsDropdown(selector, WfText("当前模式", "Current mode"),
                legacyMode ? WfText("UI 拦截模式", "UI interception mode")
                           : WfText("DLL 分析模式", "DLL analysis mode"),
                250f, maximumControlWidth: 330f))
            {
                Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
                {
                    new FloatMenuOption(WfText("DLL 分析模式", "DLL analysis mode"), () => SetUiInterceptionMode(false)),
                    new FloatMenuOption(WfText("UI 拦截模式", "UI interception mode"), () => SetUiInterceptionMode(true))
                }));
            }
            content.yMin = selector.yMax + CompatibilityRowGap;
            if (legacyMode)
            {
                DrawLegacyUiInterceptionSettings(content, manageLabel, secondaryLabel, note, noteHeight);
                return;
            }
            Rect modeRow = new Rect(content.x, content.y, content.width, CompatibilityRowHeight);
            const float modeGap = CompatibilityButtonGap;
            string captureLabel = WfText("UI 临时采集", "Temporary UI capture");
            string applyLabel = WfText("应用 DLL 译文", "Apply DLL translations");
            float captureWidth = Mathf.Min(WorkflowUiStyle.ToggleButtonWidth(captureLabel), modeRow.width * 0.42f);
            float applyWidth = Mathf.Min(WorkflowUiStyle.ToggleButtonWidth(applyLabel), modeRow.width - captureWidth - modeGap);
            Rect captureRect = new Rect(modeRow.x, modeRow.y, captureWidth, 32f);
            Rect applyRect = new Rect(captureRect.xMax + modeGap, modeRow.y, applyWidth, 32f);

            bool previousInterceptor = Settings.EnableUIInterceptor;
            bool captureEnabled = previousInterceptor;
            DrawSettingsModeToggle(captureRect, captureLabel, ref captureEnabled);
            if (previousInterceptor != captureEnabled)
            {
                Settings.EnableUIInterceptor = captureEnabled;
                TargetedHardcodedUi.HardcodedUiCaptureSession.NotifySettingsChanged(true);
                WriteSettings();
            }
            TooltipHandler.TipRegion(captureRect, WfText(
                "手动开启后采集 DLL 界面文字证据；切换模式前会停止，切回后保持关闭。可以与已保存译文同时启用，采集会增加界面调用开销。",
                "Manually collect DLL UI-text evidence. Capture stops before switching modes and stays off when returning. It can run alongside saved translations and adds UI overhead.") +
                "\n" + WfText("采集、Mod 匹配与归类流水线版本：", "Capture, Mod attribution and classification pipeline: ") +
                AutoTranslator_Core.Workflow.WorkflowIdentity.UiObservationPipelineVersion);

            bool previousApply = Settings.EnableHardcodedUiPrototype;
            bool applyEnabled = previousApply;
            DrawSettingsModeToggle(applyRect, applyLabel, ref applyEnabled);
            if (applyEnabled != previousApply)
            {
                Settings.EnableHardcodedUiPrototype = applyEnabled;
                TargetedHardcodedUi.HardcodedUiTargetedPatchManager.RequestReload();
                WriteSettings();
            }
            TooltipHandler.TipRegion(applyRect, "ATC_HardcodedUi_EnablePrototypeTooltip".Translate());

            GUI.color = captureEnabled ? Color.white : WorkflowUiStyle.MutedText;
            Rect timeoutRow = new Rect(content.x, modeRow.yMax + CompatibilityRowGap, content.width, 36f);
            Rect timeoutRect = DrawSettingsSliderRow(timeoutRow,
                WfText("采集时限", "Capture duration"),
                TargetedHardcodedUi.HardcodedUiCaptureSession.GetDurationLabel());
            int previousDuration = Settings.UIInterceptorAutoDisableMinutes;
            int selectedDuration = Mathf.RoundToInt(Widgets.HorizontalSlider(
                timeoutRect, previousDuration, 0f, 30f, false, string.Empty));
            if (selectedDuration == 1) selectedDuration = 2;
            if (selectedDuration != previousDuration)
            {
                Settings.UIInterceptorAutoDisableMinutes = selectedDuration;
                if (captureEnabled)
                    TargetedHardcodedUi.HardcodedUiCaptureSession.NotifySettingsChanged(true);
            }
            TooltipHandler.TipRegion(timeoutRow, WfText(
                "临时采集默认持续 5 分钟后自动停止。选择“不设时限”后会一直采集，直到你手动关闭。采集只记录 DLL 界面文字证据，不在渲染时翻译。",
                "Temporary capture stops after 5 minutes by default. With no time limit, it continues until you turn it off manually. It records DLL UI-text evidence only."));
            GUI.color = Color.white;

            Rect evidenceRow = new Rect(content.x, timeoutRow.yMax + CompatibilityRowGap, content.width, evidenceHeight);
            DrawCompatibilityText(evidenceRow, evidence);

            Rect actionRow = new Rect(content.x, evidenceRow.yMax + CompatibilityRowGap, content.width, actionHeight);
            GetCompatibilityActionRects(actionRow, manageLabel, secondaryLabel,
                out Rect uiManagerRect, out Rect historyRect);
            if (WorkflowUiStyle.Button(
                    uiManagerRect,
                    manageLabel,
                    WorkflowButtonStyle.Quiet))
            {
                AutoTranslatorSettings.ActiveTab = AutoTranslatorSettings.EditorTabIndex;
            }
            TooltipHandler.TipRegion(uiManagerRect, WfText("采集结束并完成 DLL 分析后，在翻译编辑器管理对应条目。", "After capture and DLL analysis, manage the corresponding entries in the translation editor."));

            if (WorkflowUiStyle.Button(historyRect, secondaryLabel, WorkflowButtonStyle.Quiet))
            {
                DesktopFileOpener.OpenFolder(AutoTranslatorScanner.GetLocalPackPath());
            }
            DrawCompatibilityText(new Rect(content.x, actionRow.yMax + CompatibilityRowGap,
                content.width, noteHeight), note);
        }

        private void SetUiInterceptionMode(bool legacy)
        {
            if (Settings.UseLegacyUIInterception == legacy) return;
            UIInterceptionModeController.Refresh(legacy);
            WriteSettings();
        }

        private void DrawLegacyUiInterceptionSettings(Rect content, string manageLabel,
            string clearLabel, string note, float noteHeight)
        {
            const float toggleGap = 8f;
            string[] toggleLabels =
            {
                WfText("启用 UI 拦截", "Enable UI interception"),
                WfText("自动翻译新文字", "Auto-translate new text"),
                WfText("悬停显示原文", "Show original on hover"),
                WfText("翻译日志窗口文字", "Translate log window text")
            };
            float[] toggleWidths = toggleLabels.Select(label => WorkflowUiStyle.ToggleButtonWidth(label)).ToArray();
            float availableWidth = Mathf.Max(0f, content.width - toggleGap * 3f);
            if (toggleWidths.Sum() > availableWidth)
            {
                toggleLabels = new[]
                {
                    WfText("UI 拦截", "UI interception"), WfText("自动翻译", "Auto-translate"),
                    WfText("显示原文", "Show original"), WfText("翻译日志", "Translate logs")
                };
                toggleWidths = toggleLabels.Select(label => WorkflowUiStyle.ToggleButtonWidth(label)).ToArray();
            }
            float widthScale = Mathf.Min(1f, availableWidth / Mathf.Max(1f, toggleWidths.Sum()));
            Rect[] toggles = new Rect[toggleLabels.Length];
            float toggleX = content.x;
            for (int i = 0; i < toggles.Length; i++)
            {
                toggles[i] = new Rect(toggleX, content.y, toggleWidths[i] * widthScale, 32f);
                toggleX = toggles[i].xMax + toggleGap;
            }
            bool enabled = Settings.EnableLegacyUIInterceptor;
            DrawSettingsModeToggle(toggles[0], toggleLabels[0], ref enabled);
            TooltipHandler.TipRegion(toggles[0], WfText("启用 UI 拦截", "Enable UI interception"));
            if (enabled != Settings.EnableLegacyUIInterceptor)
            {
                Settings.EnableLegacyUIInterceptor = enabled;
                UIInterceptionModeController.Refresh();
                WriteSettings();
            }
            bool translate = Settings.EnableUINewTranslation;
            bool modelReady = AutoTranslatorAPI.HasUsableWorkflowConfiguration(TranslationTaskTier.Bulk);
            DrawSettingsModeToggle(toggles[1], toggleLabels[1],
                ref translate, modelReady || translate);
            TooltipHandler.TipRegion(toggles[1], !modelReady
                ? WfText("未配置大模型", "No language model configured")
                : WfText("开启 UI 拦截后，此开关允许调用大模型翻译新文字，会消耗模型用量。",
                    "When UI interception is on, this allows model requests for new text and uses model quota."));
            if (translate != Settings.EnableUINewTranslation)
            {
                Settings.EnableUINewTranslation = translate;
                if (!translate) UIInterceptionModeController.CancelPendingWork();
                WriteSettings();
            }

            bool original = Settings.ShowOriginalUI;
            bool logs = Settings.EnableUIErrorLogInterception;
            DrawSettingsModeToggle(toggles[2], toggleLabels[2], ref original);
            DrawSettingsModeToggle(toggles[3], toggleLabels[3], ref logs);
            TooltipHandler.TipRegion(toggles[2], WfText("悬停显示原文", "Show original on hover"));
            TooltipHandler.TipRegion(toggles[3], WfText("翻译日志窗口文字", "Translate log window text"));
            if (original != Settings.ShowOriginalUI || logs != Settings.EnableUIErrorLogInterception)
            {
                Settings.ShowOriginalUI = original;
                Settings.EnableUIErrorLogInterception = logs;
                WriteSettings();
            }
            Rect manageRow = new Rect(content.x, content.y + CompatibilityRowHeight + CompatibilityRowGap,
                content.width, CompatibilityRowHeight);
            GetCompatibilityActionRects(manageRow, manageLabel, clearLabel,
                out Rect manageRect, out Rect clearRect);
            if (WorkflowUiStyle.Button(manageRect, manageLabel, WorkflowButtonStyle.Quiet))
                Find.WindowStack.Add(new LegacyInterception.Window_UITranslationManager());
            if (WorkflowUiStyle.Button(clearRect, clearLabel, WorkflowButtonStyle.Stop))
            {
                UIInterceptionModeController.EnsureLegacyDataInitialized();
                LegacyInterception.UIInterceptor.ClearUICache();
                Messages.Message("ATC_Msg_UICacheCleared".Translate(), MessageTypeDefOf.PositiveEvent, false);
            }
            TooltipHandler.TipRegion(clearRect, "ATC_Btn_ClearUICache".Translate());
            Rect noteRow = new Rect(content.x, Mathf.Max(manageRect.yMax, clearRect.yMax) + CompatibilityRowGap,
                content.width, noteHeight);
            DrawCompatibilityText(noteRow, note);
            if (AutoTranslatorSettings.IsCancellationRequested)
            {
                bool stopped = !AutoTranslatorSettings.IsStopping && !AutoTranslatorSettings.IsRunning;
                string resumeLabel = stopped ? WfText("恢复翻译", "Resume translation")
                    : WfText("正在停止翻译…", "Stopping translation…");
                Rect resumeRect = new Rect(content.x, noteRow.yMax + CompatibilityRowGap,
                    Mathf.Min(content.width, WorkflowUiStyle.ButtonWidth(resumeLabel)), CompatibilityRowHeight);
                if (WorkflowUiStyle.Button(resumeRect,
                    resumeLabel,
                    WorkflowButtonStyle.Quiet, stopped))
                    AutoTranslatorSettings.ResetPipelineCancellation();
            }
        }

        private static void GetCompatibilityActionRects(Rect row, string firstLabel, string secondLabel,
            out Rect first, out Rect second)
        {
            float firstWidth = Mathf.Min(row.width, WorkflowUiStyle.ButtonWidth(firstLabel));
            float secondWidth = Mathf.Min(row.width, WorkflowUiStyle.ButtonWidth(secondLabel));
            first = new Rect(row.x, row.y, firstWidth, CompatibilityRowHeight);
            second = firstWidth + CompatibilityButtonGap + secondWidth <= row.width
                ? new Rect(first.xMax + CompatibilityButtonGap, row.y, secondWidth, CompatibilityRowHeight)
                : new Rect(row.x, first.yMax + CompatibilityRowGap, secondWidth, CompatibilityRowHeight);
        }

        private static float MeasureCompatibilityText(string text, float width)
        {
            GameFont previousFont = Text.Font;
            bool previousWrap = Text.WordWrap;
            try
            {
                Text.Font = GameFont.Tiny;
                Text.WordWrap = true;
                return Mathf.Max(Text.LineHeight, Mathf.Ceil(Text.CalcHeight(text, width)));
            }
            finally { Text.Font = previousFont; Text.WordWrap = previousWrap; }
        }

        private static void DrawCompatibilityText(Rect rect, string text)
        {
            GameFont previousFont = Text.Font;
            bool previousWrap = Text.WordWrap;
            TextAnchor previousAnchor = Text.Anchor;
            Color previousColor = GUI.color;
            try
            {
                Text.Font = GameFont.Tiny;
                Text.WordWrap = true;
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = WorkflowUiStyle.MutedText;
                Widgets.Label(rect, text);
            }
            finally
            {
                GUI.color = previousColor;
                Text.Anchor = previousAnchor;
                Text.Font = previousFont;
                Text.WordWrap = previousWrap;
            }
        }

        private static void DrawSettingsModeToggle(Rect rect, string label, ref bool enabled, bool canEdit = true)
        {
            rect.width = Mathf.Min(rect.width, WorkflowUiStyle.ToggleButtonWidth(label));
            if (WorkflowUiStyle.ToggleButton(rect, label, enabled, canEdit))
                enabled = !enabled;
        }

        private void DrawTranslationUsageBudgetSettings(Listing_Standard l, bool drawRail = true)
        {
            bool canEdit = !AutoTranslatorSettings.IsRunning;
            bool enabled = Settings.EnableTranslationUsageBudget;
            const long minimum = AutoTranslatorSettings.MinimumTranslationBudgetTokens;
            const long maximum = AutoTranslatorSettings.MaximumTranslationBudgetTokens;
            long tokens = Math.Min(maximum, Math.Max(minimum, Settings.TranslationBudgetTokensPerRun));

            Rect panel = l.GetRect(102f);
            Rect content = DrawSettingsSectionBody(panel, drawRail);

            string enableLabel = "ATC_UsageBudget_Enable".Translate();
            Rect enableRect = new Rect(content.x, content.y,
                Mathf.Min(content.width, WorkflowUiStyle.ToggleButtonWidth(enableLabel)), 30f);
            if (WorkflowUiStyle.ToggleButton(enableRect, enableLabel, enabled, canEdit))
                enabled = !enabled;
            TooltipHandler.TipRegion(enableRect, "ATC_UsageBudget_EnableTooltip".Translate());

            GUI.color = canEdit && enabled ? Color.white : Color.grey;
            Rect tokenRow = new Rect(content.x, enableRect.yMax + 2f, content.width, 30f);
            Rect tokenRect = DrawInlineLabeledControl(tokenRow,
                WfText("本轮 Token 上限", "Token limit per run"), 620f, 210f);
            bool previousGuiEnabled = GUI.enabled;
            GUI.enabled = previousGuiEnabled && canEdit && enabled;
            float sliderValue = Widgets.HorizontalSlider(
                tokenRect,
                tokens,
                minimum,
                maximum,
                false,
                "ATC_UsageBudget_Tokens".Translate(FormatUsageTokenCount(tokens)),
                FormatUsageTokenCount(minimum),
                FormatUsageTokenCount(maximum));
            GUI.enabled = previousGuiEnabled;
            tokens = Math.Max(minimum, (long)Math.Round(sliderValue / minimum) * minimum);

            Text.Font = GameFont.Tiny;
            GUI.color = WorkflowUiStyle.MutedText;
            Widgets.Label(new Rect(content.x, tokenRow.yMax + 3f, content.width, 24f),
                "ATC_UsageBudget_Notice".Translate());
            Text.Font = GameFont.Small;

            if (canEdit)
            {
                Settings.EnableTranslationUsageBudget = enabled;
                if (enabled) Settings.TranslationBudgetTokensPerRun = tokens;
            }
            GUI.color = Color.white;
        }

        private static string FormatUsageTokenCount(long count)
        {
            string chinese = count >= 10000L
                ? (count / 10000d).ToString("0.##", CultureInfo.InvariantCulture) + "万"
                : count.ToString(CultureInfo.InvariantCulture);
            return WfText(chinese, count.ToString("N0", CultureInfo.InvariantCulture));
        }

        private static string GetLogLevelLabel(AtcLogLevel level)
        {
            switch (level)
            {
                case AtcLogLevel.Error: return "ATC_LogLevel_Error".Translate();
                case AtcLogLevel.Debug: return "ATC_LogLevel_Debug".Translate();
                default: return "ATC_LogLevel_Info".Translate();
            }
        }

        private static void DrawThinkingModeSelector(Rect rect, ApiKeyConfig config, bool canEdit)
        {
            string label = config.ThinkingMode == ApiThinkingMode.Enabled
                ? WfText("启用", "Enabled")
                : config.ThinkingMode == ApiThinkingMode.PreferOff
                    ? WfText("尽量关闭", "Prefer off") : WfText("自动", "Automatic");
            if (WorkflowUiStyle.Button(rect, label + "  ▾", WorkflowButtonStyle.Dropdown,
                    canEdit && config.Provider != TranslatorProvider.DeepL))
                Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
                {
                    new FloatMenuOption(WfText("自动", "Automatic"), () => config.ThinkingMode = ApiThinkingMode.Auto),
                    new FloatMenuOption(WfText("尽量关闭", "Prefer off"), () => config.ThinkingMode = ApiThinkingMode.PreferOff),
                    new FloatMenuOption(WfText("启用", "Enabled"), () => config.ThinkingMode = ApiThinkingMode.Enabled)
                }));
            TooltipHandler.TipRegion(rect,
                WfText("翻译：", "Translation: ") + AutoTranslatorAPI.GetThinkingStatus(config, false) + "\n" +
                WfText("复核：", "Review: ") + AutoTranslatorAPI.GetThinkingStatus(config, true));
        }

        private void DrawStructuredOutputSelector(Rect selectorRect, ApiKeyConfig config, bool canEdit)
        {
            if (config == null) return;

            bool supported = config.Provider != TranslatorProvider.DeepL;
            GUI.color = canEdit && supported ? Color.white : Color.grey;

            string preferenceLabel = GetStructuredOutputPreferenceLabel(config.StructuredOutput);
            if (WorkflowUiStyle.Button(
                    selectorRect,
                    preferenceLabel + "  ▾",
                    WorkflowButtonStyle.Dropdown, canEdit && supported, GameFont.Tiny) &&
                canEdit && supported)
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (StructuredOutputPreference value in Enum.GetValues(typeof(StructuredOutputPreference)))
                {
                    StructuredOutputPreference captured = value;
                    options.Add(new FloatMenuOption(
                        GetStructuredOutputPreferenceLabel(captured),
                        () => config.StructuredOutput = captured));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(selectorRect,
                "ATC_StructuredOutput_Tooltip".Translate() + "\n" +
                "ATC_StructuredOutput_Effective".Translate(GetEffectiveStructuredOutputLabel(config)));
            GUI.color = Color.white;
        }


        private void DrawTranslationTaskTierSelector(Rect row, ApiKeyConfig config, bool canEdit,
            bool includeLabel = true)
        {
            if (config == null) return;

            GUI.color = canEdit ? Color.white : Color.grey;
            if (WorkflowUiStyle.Button(
                    row,
                    (includeLabel ? "ATC_TaskTier_Label".Translate().ToString() + ": " : string.Empty) +
                    GetTranslationTaskTierLabel(config.TaskTier) + "  ▾",
                    WorkflowButtonStyle.Dropdown, canEdit, GameFont.Tiny) &&
                canEdit)
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>
                {
                    new FloatMenuOption(
                        GetTranslationTaskTierLabel(TranslationTaskTier.Bulk),
                        () => config.TaskTier = TranslationTaskTier.Bulk)
                };
                    options.Add(new FloatMenuOption(
                        GetTranslationTaskTierLabel(TranslationTaskTier.Standard),
                        () => config.TaskTier = TranslationTaskTier.Standard));
                    options.Add(new FloatMenuOption(
                        GetTranslationTaskTierLabel(TranslationTaskTier.Precision),
                        () => config.TaskTier = TranslationTaskTier.Precision));
                Find.WindowStack.Add(new FloatMenu(options));
            }
            TooltipHandler.TipRegion(
                row,
                "ATC_TaskTier_Tooltip".Translate());
            GUI.color = Color.white;
        }

        private static string GetTranslationTaskTierLabel(TranslationTaskTier tier)
        {
            switch (tier)
            {
                case TranslationTaskTier.Standard:
                    return "ATC_TaskTier_Standard".Translate();
                case TranslationTaskTier.Precision:
                    return "ATC_TaskTier_Precision".Translate();
                default:
                    return "ATC_TaskTier_Bulk".Translate();
            }
        }

        private static string GetStructuredOutputPreferenceLabel(StructuredOutputPreference preference)
        {
            switch (preference)
            {
                case StructuredOutputPreference.PromptOnly:
                    return "ATC_StructuredOutput_PromptOnly".Translate();
                case StructuredOutputPreference.JsonObject:
                    return "ATC_StructuredOutput_JsonObject".Translate();
                case StructuredOutputPreference.JsonSchema:
                    return "ATC_StructuredOutput_JsonSchema".Translate();
                default:
                    return "ATC_StructuredOutput_Auto".Translate();
            }
        }

        private static string GetEffectiveStructuredOutputLabel(ApiKeyConfig config)
        {
            if (config == null) return string.Empty;
            if (config.Provider == TranslatorProvider.DeepL)
                return WfText("不支持新版 JSON 工作流", "Unsupported by the JSON workflow");
            if (config.Provider == TranslatorProvider.Google)
                return WfText("JSON 响应", "JSON response");
            return StructuredTranslationProviderAdapter.ResolveMode(config) == StructuredTranslationMode.PromptOnly
                ? "ATC_StructuredOutput_PromptOnly".Translate().ToString()
                : "ATC_StructuredOutput_JsonObject".Translate().ToString();
        }


        private void DrawHardcodedUiPrototypeSettings(Listing_Standard l)
        {
            bool previousEnabled = Settings.EnableHardcodedUiPrototype;
            bool enabled = previousEnabled;
            Rect enableRect = l.GetRect(30f);
            Widgets.CheckboxLabeled(
                enableRect,
                WfText("应用已保存的 DLL UI 译文", "Apply saved DLL UI translations"),
                ref enabled);
            if (Mouse.IsOver(enableRect))
            {
                TooltipHandler.TipRegion(enableRect, "ATC_HardcodedUi_EnablePrototypeTooltip".Translate());
            }

            if (enabled != previousEnabled)
            {
                Settings.EnableHardcodedUiPrototype = enabled;
                TargetedHardcodedUi.HardcodedUiTargetedPatchManager.RequestReload();
                WriteSettings();
            }

            Text.Font = GameFont.Tiny;
            Widgets.Label(l.GetRect(24f), "ATC_HardcodedUi_Status".Translate(
                TargetedHardcodedUi.HardcodedUiTargetedPatchManager.GetStatusLine()));
            Text.Font = GameFont.Small;

        }

        private static void QueueLegacyRepairFromSettings()
        {
            if (_settingsLegacyRepairRunning) return;
            _settingsLegacyRepairRunning = true;

            Task.Run(async () =>
            {
                TranslationFileRepairService.RepairSummary summary = null;
                Exception failure = null;
                try
                {
                    summary = await AutoTranslator_Core.Workflow.WorkflowBackendRuntime.GetOrCreate().RunTranslationFileRepairAsync();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    _settingsLegacyRepairRunning = false;
                    if (failure != null)
                    {
                        Log.Warning($"[AutoTranslationCore] Legacy repair failed: {failure.Message}");
                        AutoTranslatorSettings.AddErrorLog("Legacy repair failed: " + failure.Message);
                        return;
                    }

                    summary = summary ?? new TranslationFileRepairService.RepairSummary();
                    Messages.Message(
                        "ATC_Msg_RepairLegacyTranslationsDone".Translate(summary.FilesTouched, summary.EntriesFixed, summary.StructureWarnings),
                        summary.FilesTouched > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NeutralEvent,
                        false);
                });
            });
        }

        private static void QueueRestoreLatestBackupsFromSettings()
        {
            if (_settingsRestoreBackupRunning) return;
            if (!AutoTranslator_Core.Workflow.WorkflowTaskCoordinator.Instance.TryBegin(
                AutoTranslator_Core.Workflow.WorkflowTaskKind.RuntimeTranslationReload,
                "Restore pre-replacement translations", out AutoTranslator_Core.Workflow.WorkflowTaskLease lease)) return;
            _settingsRestoreBackupRunning = true;

            List<AutoTranslatorScanner.LocalTranslationRestoreTarget> targets = Verse.ModLister.AllInstalledMods
                .Where(m => m != null && m.Active && !string.IsNullOrWhiteSpace(m.PackageId))
                .Select(m => new AutoTranslatorScanner.LocalTranslationRestoreTarget { PackageId = m.PackageId })
                .ToList();

            Task.Run(() =>
            {
                int restored = 0;
                Exception failure = null;
                try
                {
                    lease.CancellationToken.ThrowIfCancellationRequested();
                    restored = AutoTranslatorScanner.RestoreLatestBackups(targets);
                    AutoTranslator_Core.Workflow.WorkflowTaskCoordinator.Instance.MarkTerminal(
                        lease.RunId, AutoTranslator_Core.Workflow.WorkflowRunState.Completed);
                }
                catch (OperationCanceledException)
                {
                    AutoTranslator_Core.Workflow.WorkflowTaskCoordinator.Instance.MarkTerminal(
                        lease.RunId, AutoTranslator_Core.Workflow.WorkflowRunState.Cancelled);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    AutoTranslator_Core.Workflow.WorkflowTaskCoordinator.Instance.MarkTerminal(
                        lease.RunId, AutoTranslator_Core.Workflow.WorkflowRunState.Failed, ex.Message);
                }
                finally { lease.Dispose(); }

                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    _settingsRestoreBackupRunning = false;
                    if (failure != null)
                    {
                        Log.Warning($"[AutoTranslationCore] Restore latest backups failed: {failure.Message}");
                        AutoTranslatorSettings.AddErrorLog("Restore latest backups failed: " + failure.Message);
                        return;
                    }

                    Messages.Message("ATC_Msg_RestoreLatestBackupDone".Translate(restored), restored > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NeutralEvent, false);
                });
            });
        }


// 這個方法負責繪製 執行期ProfilePanel 介面。
// EN: This method draws runtime profile panel.
        private void DrawRuntimeProfilePanel(Listing_Standard l, Rect viewRect)
        {
            Rect panelRect = l.GetRect(118f);
            Rect content = DrawSettingsSectionBody(panelRect);
            Widgets.Label(new Rect(content.x, content.y, content.width, 26f),
                WfText("运行统计", "Runtime statistics"));
            TooltipHandler.TipRegion(panelRect, WfText(
                "仅在调试日志级别显示，用于查看请求和译文刷新的耗时。这些是统计信息，无需设置。",
                "Shown with debug logging to help diagnose request and translation refresh delays. These are statistics, not settings."));

            Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(content.x, content.y + 30f, content.width, 72f),
                WfText("正在发送的请求：", "Active requests: ") + AutoTranslatorPerf.ActiveApiRequests +
                WfText("；平均耗时：", "; average time: ") + AutoTranslatorPerf.AverageApiMs + " ms" +
                WfText("；最近一次：", "; last request: ") + AutoTranslatorPerf.LastApiMs + " ms\n" +
                WfText("最近一次刷新译文：", "Last translation refresh: ") + AutoTranslatorPerf.LastMemoryDropMs + " ms" +
                WfText("；文字条目 ", "; text entries ") + AutoTranslatorPerf.LastMemoryDropKeyed +
                WfText("，物品等数据条目 ", ", game-data entries ") + AutoTranslatorPerf.LastMemoryDropDefs + "\n" +
                WfText("已采集的 DLL 界面文本：", "Captured DLL UI texts: ") +
                    TargetedHardcodedUi.HardcodedUiRuntimeObservationStore.GetObservationCount());

            Text.Font = GameFont.Small;
        }
    }
}
