using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace AutoTranslator_Core
{
    public static partial class AutoTranslatorAPI
    {
        private static class WorkflowRequestLog
        {
            private static readonly object Gate = new object();
            private static readonly TimeSpan SummaryInterval = TimeSpan.FromMinutes(1);
            private static readonly ConditionalWeakTable<ApiKeyConfig, ConfigurationLog> LastConfigurations =
                new ConditionalWeakTable<ApiKeyConfig, ConfigurationLog>();
            private static readonly HashSet<string> ConfigurationsInWindow =
                new HashSet<string>(StringComparer.Ordinal);
            private static readonly HashSet<(TranslatorProvider Provider, string Model, TranslationRequestFailureKind Kind, long HttpCode)>
                FailuresInWindow = new HashSet<(TranslatorProvider, string, TranslationRequestFailureKind, long)>();

            private static bool _summaryScheduled;
            private static int _started;
            private static int _returned;
            private static int _failed;
            private static int _cancelled;
            private static int _inFlight;

            private sealed class ConfigurationLog
            {
                internal string Parameters;
            }

            internal static bool Begin(ApiKeyConfig config, string parameters)
            {
                if ((AutoTranslatorMod.Settings?.LogLevel ?? AtcLogLevel.Info) < AtcLogLevel.Info)
                    return false;

                string configurationLog = null;
                lock (Gate)
                {
                    ConfigurationLog previous = LastConfigurations.GetValue(config, _ => new ConfigurationLog());
                    if (!string.Equals(previous.Parameters, parameters, StringComparison.Ordinal))
                    {
                        string heading = previous.Parameters == null ? "模型请求配置" : "模型请求配置已变更";
                        string message = $"{heading}　{parameters}";
                        if (ConfigurationsInWindow.Add(message))
                            configurationLog = message;
                        previous.Parameters = parameters;
                    }

                    _started++;
                    _inFlight++;
                    ScheduleSummary();
                }

                if (configurationLog != null) AutoTranslatorSettings.AddLog(configurationLog);
                return true;
            }

            internal static void Finish(TranslatorProvider provider, string model, Exception error, bool cancellationRequested)
            {
                var requestError = error as WorkflowModelRequestException;
                TranslationRequestFailureKind failureKind = requestError?.Kind ??
                    (error is JsonException ? TranslationRequestFailureKind.InvalidResponse : TranslationRequestFailureKind.Transport);
                long httpCode = requestError?.HttpCode ?? 0;

                bool reportFailure = false;
                lock (Gate)
                {
                    _inFlight--;
                    if (error == null)
                        _returned++;
                    else if (cancellationRequested || error is OperationCanceledException ||
                             failureKind == TranslationRequestFailureKind.Cancelled ||
                             failureKind == TranslationRequestFailureKind.BudgetDenied)
                        _cancelled++;
                    else
                    {
                        _failed++;
                        reportFailure = FailuresInWindow.Add((provider, model, failureKind, httpCode));
                    }

                    ScheduleSummary();
                }

                if (reportFailure)
                {
                    string category = TranslateText(TranslationFailureDiagnosticPolicy.GetCategoryKey(
                        new TranslationFailureDiagnosticData { FailureKind = failureKind }));
                    string status = httpCode > 0 ? $"（HTTP {httpCode}）" : string.Empty;
                    AutoTranslatorSettings.AddWarningLog($"模型请求失败　{provider} / {model}，{category}{status}");
                }
            }

            // Called with Gate held, so concurrent requests share one summary window.
            private static void ScheduleSummary()
            {
                if (_summaryScheduled) return;
                _summaryScheduled = true;
                _ = WriteSummaryAsync();
            }

            private static async Task WriteSummaryAsync()
            {
                await Task.Delay(SummaryInterval).ConfigureAwait(false);

                string summary;
                lock (Gate)
                {
                    summary = $"模型请求汇总（最近 1 分钟）发起 {_started}，返回 {_returned}，" +
                              $"失败 {_failed}，取消 {_cancelled}，进行中 {_inFlight}";
                    _started = 0;
                    _returned = 0;
                    _failed = 0;
                    _cancelled = 0;
                    ConfigurationsInWindow.Clear();
                    FailuresInWindow.Clear();
                    _summaryScheduled = false;
                }

                AutoTranslatorSettings.AddLog(summary);
            }
        }
    }
}
