using AutoTranslator_Core.Workflow.AI;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AutoTranslator_Core
{
    public static partial class AutoTranslatorAPI
    {
        private static async Task<WorkflowRawModelResponse> TranslateLibreWorkflowAsync(
            ApiKeyConfig config, ModelInvocationRequest request, CancellationToken cancellationToken)
        {
            if (request?.TranslationSources == null || request.TranslationSources.Length != request.ItemCount ||
                (request.RequestPurpose != "ai_translation" && request.RequestPurpose != "ai_translation_retry") ||
                !AutoTranslatorScanner.TryGetLanguageFromFolderName(request.TranslationLanguageFolder, out TargetLanguage target))
                throw new WorkflowModelRequestException(TranslationRequestFailureKind.Configuration,
                    "LibreTranslate requires a translation batch with a target language.");

            var texts = await TranslateLibreTextsAsync(config, request.TranslationSources, target, cancellationToken);
            // Rejoin the existing indexed validation, token restoration, retry and save path.
            return new WorkflowRawModelResponse
            {
                Content = JsonConvert.SerializeObject(new
                {
                    items = texts.Select((text, index) => new object[] { index, text })
                }),
                ProviderName = nameof(TranslatorProvider.LibreTranslate),
                ModelName = LibreTranslateApi.Source(config) + " → " + LibreTranslateApi.Code(target),
                FinishReason = "completed",
                // No language-model tokens. Do not substitute the unsent prompt's token estimate.
                InputTokens = 0,
                OutputTokens = 0
            };
        }

        internal static async Task<List<string>> TranslateLibreTextsAsync(
            ApiKeyConfig config, IList<string> originals, TargetLanguage targetLanguage,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string problem = GetWorkflowConfigurationProblem(config);
            if (problem != null || config.Provider != TranslatorProvider.LibreTranslate)
                throw new WorkflowModelRequestException(TranslationRequestFailureKind.Configuration,
                    problem ?? "LibreTranslate is not selected.");

            string endpoint = LibreTranslateApi.Endpoint(config.LibreTranslateBaseUrl);
            string source = LibreTranslateApi.Source(config);
            string target = LibreTranslateApi.Code(targetLanguage);
            string key = config.LibreTranslateKey;
            int timeout = WorkflowRequestTimeout.Resolve(AutoTranslatorMod.Settings?.TimeoutSeconds ?? 120);
            var batch = new LibreTranslateApi.Batch(originals);
            var translations = new List<string>(batch.Texts.Count);
            // Markup can turn one row into several text fragments. Keep the same
            // upper bound as ATC's normal translation batches and preserve order.
            int limit = AiPromptBatchPlanner.MaxBatchItems;
            while (translations.Count < batch.Texts.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(limit, batch.Texts.Count - translations.Count);
                var texts = batch.Texts.GetRange(translations.Count, count);
                string json = LibreTranslateApi.Payload(texts, source, target, key);
                var result = await SendLibreRequestAsync(config, endpoint, json, count, source, target, timeout, cancellationToken);
                if (result == null)
                {
                    // The server explicitly rejected the size. Retry just the
                    // unprocessed part; a one-text request cannot be split safely.
                    limit = Math.Max(1, count / 2);
                    continue;
                }
                translations.AddRange(result);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return batch.Restore(translations);
        }

        private static async Task<List<string>> SendLibreRequestAsync(
            ApiKeyConfig config, string endpoint, string json, int count, string source, string target,
            int timeout, CancellationToken cancellationToken)
        {
            const TranslatorProvider provider = TranslatorProvider.LibreTranslate;
            string pair = source + " → " + target;
            bool tracked = WorkflowRequestLog.Begin(config, "LibreTranslate / " + pair + " / " + timeout + "s");
            Exception error = null;
            Func<bool> cancelled = () => cancellationToken.IsCancellationRequested || AutoTranslatorSettings.IsCancellationRequested;
            try
            {
                bool tooLarge = false;
                ATC_WebResponse response = await SendTranslationRequestWithConcurrencyRecoveryAsync(
                    async () =>
                    {
                        // Authentication belongs exclusively in the JSON body.
                        ATC_WebResponse attempt = await SendJsonRequestAttemptAsync(
                            endpoint, json, string.Empty, provider, timeout, cancelled);
                        if (attempt != null && !attempt.IsSuccess)
                        {
                            tooLarge = attempt.HttpCode == 413 || (attempt.HttpCode == 400 &&
                                (attempt.ResponseBody ?? string.Empty).IndexOf("exceeds text limit",
                                    StringComparison.OrdinalIgnoreCase) >= 0);
                            // The shared failure recorder normally captures a response excerpt.
                            attempt.ResponseBody = string.Empty;
                        }
                        return attempt;
                    }, config, cancelled);
                cancellationToken.ThrowIfCancellationRequested();
                if (cancelled()) throw new OperationCanceledException();
                if (response != null && response.IsSuccess) return LibreTranslateApi.Parse(response.ResponseBody, count);

                long status = response?.HttpCode ?? 0;
                if (tooLarge && count > 1)
                {
                    AutoTranslatorSettings.AddDebugLog("LibreTranslate batch limit reached. Reducing text count from " +
                        count + " to " + count / 2 + ".");
                    return null;
                }
                string reason = tooLarge
                    ? AutoTranslatorMod.WfText("超出服务的文本长度或数量上限。", "Server text or batch limit exceeded.")
                    : status == 401 || status == 403
                        ? AutoTranslatorMod.WfText("请检查 API Key。", "Check your API key.")
                    : status == 400
                        ? AutoTranslatorMod.WfText("请检查服务是否安装了所需语言包。", "Check the installed language pairs.")
                    : status == 429
                        ? AutoTranslatorMod.WfText("请求过于频繁，请稍后再试。", "Too many requests. Try again later.")
                    : response?.BudgetDenied == true
                        ? AutoTranslatorMod.WfText("本轮翻译已停止发送请求。", "No more requests will be sent for this run.")
                    : response?.FailureKind == TranslationRequestFailureKind.ResponseTimeout
                        ? AutoTranslatorMod.WfText("等待译文超时。", "Translation timed out.")
                    : AutoTranslatorMod.WfText("请检查服务地址和运行状态。", "Check the server address and availability.");
                throw new WorkflowModelRequestException(response?.FailureKind ?? TranslationRequestFailureKind.Transport,
                    "LibreTranslate " + pair + (status > 0 ? " HTTP " + status : string.Empty) + " — " + reason, status);
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally
            {
                if (tracked) WorkflowRequestLog.Finish(provider, pair, error, cancelled());
            }
        }
    }
}
