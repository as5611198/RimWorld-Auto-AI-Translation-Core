using RimWorld;
using System;
using System.Threading.Tasks;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    public partial class AutoTranslatorMod
    {
        private static bool _diagnosticExportRunning;

        private static void DrawDiagnosticExportHeader(Rect inRect)
        {
            string label = WfText("导出日志", "Export logs");
            string busyLabel = WfText("正在导出…", "Exporting...");
            float width = Mathf.Min(inRect.width, Mathf.Max(
                WorkflowUiStyle.ButtonWidth(label), WorkflowUiStyle.ButtonWidth(busyLabel)));
            Rect button = new Rect(inRect.xMax - width, inRect.y, width, 32f);
            Rect title = new Rect(inRect.x, inRect.y, Mathf.Max(0f, inRect.width - width - 12f), 32f);
            string titleText = WfText("AI 智能汉化网络", "AI Translation Network") + "  " + BuildVersion;
            if (WorkflowUiStyle.ButtonWidth(titleText) > title.width) titleText = BuildVersion;
            if (WorkflowUiStyle.ButtonWidth(titleText) <= title.width) Widgets.Label(title, titleText);
            if (WorkflowUiStyle.Button(button, _diagnosticExportRunning ? busyLabel : label,
                    WorkflowButtonStyle.Quiet, !_diagnosticExportRunning))
                StartDiagnosticExport();
            TooltipHandler.TipRegion(button, WfText(
                "将游戏和模组的相关日志打包到桌面，完成后打开文件夹并选中文件。",
                "Save game and mod logs as a ZIP on your desktop, then reveal the file."));
        }

        private static void StartDiagnosticExport()
        {
            if (_diagnosticExportRunning) return;
            _diagnosticExportRunning = true;
            try
            {
                ATC_Dispatcher.EnsureAlive();
                // Capture game/UI state on the main thread; file IO runs independently
                // of translation jobs so an API failure cannot block log export.
                DiagnosticLogExporter.Snapshot snapshot = DiagnosticLogExporter.Capture();
                Task.Run(() =>
                {
                    try
                    {
                        string path = DiagnosticLogExporter.Export(snapshot);
                        ATC_Dispatcher.RunOnMainThread(() =>
                        {
                            _diagnosticExportRunning = false;
                            Messages.Message(WfText("日志已导出：", "Logs exported: ") + path,
                                MessageTypeDefOf.PositiveEvent, false);
                            DesktopFileOpener.RevealFile(path);
                        });
                    }
                    catch (Exception error)
                    {
                        ATC_Dispatcher.RunOnMainThread(() => ReportDiagnosticExportFailure(error));
                    }
                });
            }
            catch (Exception error) { ReportDiagnosticExportFailure(error); }
        }

        private static void ReportDiagnosticExportFailure(Exception error)
        {
            _diagnosticExportRunning = false;
            AutoTranslatorSettings.AddWarningLog("日志导出失败：" + error.GetType().Name);
            Messages.Message(WfText("日志导出失败，请检查桌面是否可写及磁盘空间。",
                "Could not export logs. Check desktop access and free disk space."),
                MessageTypeDefOf.RejectInput, false);
        }
    }
}
