using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Verse;
using static AutoTranslator_Core.DeleteTranslationWindow;

namespace AutoTranslator_Core
{
    public static partial class AutoTranslatorAPI
    {
#if !RIMWORLD_1_7
        private const int UnityTransportCleanupGraceSeconds = 15;
#endif

        private static async Task<ATC_WebResponse> SendJsonRequestAttemptAsync(
            string url,
            string jsonPayload,
            string apiKey,
            TranslatorProvider provider,
            int timeoutSeconds,
            Func<bool> additionalCancellation = null,
            string player2GameClientId = null)
        {
            int safeTimeoutSeconds = Math.Max(1, timeoutSeconds);
            TranslationUsageRequestContext requestContext =
                TranslationUsageCoordinator.GetCurrentRequestContext();
            long estimatedInputTokens = TranslationUsageCoordinator.EstimateInputTokens(jsonPayload);
            if (IsRequestCancellationRequested(additionalCancellation))
            {
                AutoTranslatorSettings.AddDebugLog(
                    "Request cancelled before budget reservation. Provider=" + provider + ".");
                return CreateRequestTimeoutResponse(provider, 0);
            }

            if (!TranslationUsageCoordinator.TryReserve(
                    provider,
                    jsonPayload,
                    out TranslationUsageReservationHandle usageReservation,
                    out string budgetDenialReason))
            {
                string denialText;
                if (string.Equals(budgetDenialReason, "request_in_flight", StringComparison.Ordinal))
                    denialText = AutoTranslatorMod.WfText(
                        "相同的模型请求仍在进行中，本次重复请求未发送：",
                        "An identical model request is already in flight and the duplicate was not sent: ") +
                        budgetDenialReason;
                else if (string.Equals(budgetDenialReason, "source_character_budget", StringComparison.Ordinal))
                    denialText = AutoTranslatorMod.WfText(
                        "翻译任务已达到原文字符用量上限：",
                        "Translation source-character budget reached: ") + budgetDenialReason;
                else if (string.Equals(budgetDenialReason, "estimated_token_budget", StringComparison.Ordinal))
                    denialText = AutoTranslatorMod.WfText(
                        "翻译任务已达到预计 Token 用量上限：",
                        "Translation estimated-token budget reached: ") + budgetDenialReason;
                else if (string.Equals(budgetDenialReason, "run_paused_by_budget", StringComparison.Ordinal))
                    denialText = AutoTranslatorMod.WfText(
                        "本次翻译任务已经因达到用量上限而暂停：",
                        "This translation run is already paused by its usage budget: ") + budgetDenialReason;
                else
                    denialText = "Translation budget paused: " + budgetDenialReason;
                AutoTranslatorSettings.AddDebugLog(
                    "Request reservation denied. Provider=" + provider +
                    ", Items=" + (requestContext != null ? requestContext.ItemCount : 0) +
                    ", Reason=" + budgetDenialReason + ".");
                return new ATC_WebResponse
                {
                    IsSuccess = false,
                    HttpCode = 0,
                    ErrorText = denialText,
                    ResponseBody = string.Empty,
                    BudgetDenied = true,
                    BudgetDenialReason = budgetDenialReason,
                    FailureKind = TranslationRequestFailureKind.BudgetDenied,
                    FailureStage = "LocalUsageBudget"
                };
            }

#if !RIMWORLD_1_7
            TaskCompletionSource<ATC_WebResponse> completion =
                new TaskCompletionSource<ATC_WebResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> dispatchStarted =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> networkSendStarted =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // 0 = queued, 1 = main-thread callback owns dispatch, 2 = cancelled before dispatch.
            int dispatchState = 0;
#endif
            TranslationRequestActivity.RequestLease activity = TranslationRequestActivity.CreateRequest();
            int requestId = -1;
            bool networkRequestStarted = false;
            Stopwatch requestTimer = null;
            bool perfRequestStarted = false;
            ATC_WebResponse response = null;
            IDisposable concurrencySlot = null;

            try
            {
                activity.MarkQueued();
                int maximumConcurrency = Math.Max(
                    1,
                    AutoTranslatorMod.Settings != null
                        ? AutoTranslatorMod.Settings.MaxThreads
                        : 1);
                maximumConcurrency = GetEffectiveTranslationConcurrency(maximumConcurrency);
                AutoTranslatorSettings.AddDebugLog(
                    "Request queued. Provider=" + provider +
                    ", PayloadBytes=" + System.Text.Encoding.UTF8.GetByteCount(jsonPayload ?? string.Empty) +
                    ", Items=" + (requestContext != null ? requestContext.ItemCount : 0) +
                    ", Concurrency=" + maximumConcurrency + ".");
                concurrencySlot = await TranslationRequestConcurrencyGate.AcquireAsync(
                    maximumConcurrency,
                    () => IsRequestCancellationRequested(additionalCancellation));
                if (concurrencySlot == null)
                {
                    activity.MarkCancelled();
                    response = CreateRequestTimeoutResponse(provider, 0);
                    return response;
                }
                activity.MarkDispatching();
                AutoTranslatorSettings.AddDebugLog(
                    "Request acquired concurrency slot. Provider=" + provider + ".");
#if RIMWORLD_1_7
                // Keep usage reservation, duplicate suppression and concurrency above this
                // boundary. The native task completes only after its request is disposed.
                response = await NativeHttpTransport.SendAsync(
                    url, "POST", System.Text.Encoding.UTF8.GetBytes(jsonPayload ?? string.Empty),
                    ApiRequestHeaders.Build(provider, apiKey, player2GameClientId),
                    safeTimeoutSeconds, () => IsRequestCancellationRequested(additionalCancellation),
                    translationRequest: true,
                    onSendStarted: () =>
                    {
                        networkRequestStarted = true;
                        activity.MarkSent();
                        requestTimer = Stopwatch.StartNew();
                        perfRequestStarted = true;
                        AutoTranslatorPerf.BeginApiRequest();
                        activity.MarkWaitingResponse();
                    });
#else
                ATC_Dispatcher.RunOnMainThread(() =>
                {
                    if (System.Threading.Interlocked.CompareExchange(ref dispatchState, 1, 0) != 0)
                    {
                        dispatchStarted.TrySetResult(false);
                        return;
                    }
                    if (completion.Task.IsCompleted)
                    {
                        dispatchStarted.TrySetResult(false);
                        return;
                    }

                    if (IsRequestCancellationRequested(additionalCancellation))
                    {
                        completion.TrySetResult(CreateRequestTimeoutResponse(provider, 0));
                        dispatchStarted.TrySetResult(false);
                        return;
                    }

                    try
                    {
                        activity.MarkDispatching();
                        requestId = ATC_WebRequestEngine.Instance.FireRequest(
                            url,
                            jsonPayload,
                            apiKey,
                            provider,
                            safeTimeoutSeconds,
                            completion,
                            networkSendStarted,
                            player2GameClientId);
                        AutoTranslatorSettings.AddDebugLog(
                            "Request dispatched to Unity transport. Provider=" + provider +
                            ", RequestId=" + requestId + ", TimeoutSeconds=" + safeTimeoutSeconds + ".");
                        if (requestId > 0 &&
                            (completion.Task.IsCompleted || IsRequestCancellationRequested(additionalCancellation)))
                        {
                            AbortTranslationRequest(requestId, "Request completed or cancelled during dispatch");
                            dispatchStarted.TrySetResult(false);
                            return;
                        }
                        dispatchStarted.TrySetResult(requestId > 0);
                    }
                    catch (Exception ex)
                    {
                        bool wasSent = networkSendStarted.Task.Status == TaskStatus.RanToCompletion &&
                                       networkSendStarted.Task.Result;
                        completion.TrySetResult(new ATC_WebResponse
                        {
                            IsSuccess = false,
                            HttpCode = 0,
                            ErrorText = "Unity request dispatch failed. ExceptionType=" + ex.GetType().Name,
                            ResponseBody = string.Empty,
                            FailureKind = wasSent ? TranslationRequestFailureKind.Transport : TranslationRequestFailureKind.LocalDispatch,
                            FailureStage = wasSent ? "Transport" : "Dispatching"
                        });
                        if (requestId > 0) AbortTranslationRequest(requestId, "Dispatch failed");
                    }
                    finally
                    {
                        // Also acknowledge a callback whose cleanup itself throws.
                        dispatchStarted.TrySetResult(false);
                    }
                });

                if (!await TranslationRequestSignalWaiter.WaitAsync(
                        dispatchStarted.Task,
                        () => IsRequestCancellationRequested(additionalCancellation)))
                {
                    activity.MarkCancelled();
                    response = CreateRequestTimeoutResponse(provider, 0);
                    completion.TrySetResult(response);
                    // Cancel a queued callback atomically. If it already started, wait for its
                    // cleanup acknowledgement before releasing the slot and usage reservation.
                    if (System.Threading.Interlocked.CompareExchange(ref dispatchState, 2, 0) == 1)
                        await dispatchStarted.Task;
                    if (requestId > 0)
                        await AbortTranslationRequestAsync(
                            requestId,
                            "Request cancelled while dispatch signal was completing");
                    return response;
                }

                if (!await dispatchStarted.Task)
                {
                    response = completion.Task.IsCompleted
                        ? await completion.Task
                        : CreateRequestDispatchFailureResponse(provider);
                    return response;
                }

                if (!await TranslationRequestSignalWaiter.WaitAsync(
                        networkSendStarted.Task,
                        () => IsRequestCancellationRequested(additionalCancellation)))
                {
                    activity.MarkCancelled();
                    response = CreateRequestTimeoutResponse(provider, 0);
                    completion.TrySetResult(response);
                    await AbortTranslationRequestAsync(requestId, "Request cancelled before network send");
                    return response;
                }

                if (!await networkSendStarted.Task)
                {
                    activity.MarkFailed();
                    response = completion.Task.IsCompleted
                        ? await completion.Task
                        : CreateRequestDispatchFailureResponse(provider);
                    return response;
                }

                networkRequestStarted = true;
                activity.MarkSent();
                AutoTranslatorSettings.AddDebugLog(
                    "Request started on network transport. Provider=" + provider +
                    ", RequestId=" + requestId + ".");
                requestTimer = Stopwatch.StartNew();
                perfRequestStarted = true;
                AutoTranslatorPerf.BeginApiRequest();
                activity.MarkWaitingResponse();
                int hardTimeoutSeconds = safeTimeoutSeconds + UnityTransportCleanupGraceSeconds;
                Stopwatch hardTimer = Stopwatch.StartNew();
                while (!completion.Task.IsCompleted)
                {
                    if (IsRequestCancellationRequested(additionalCancellation))
                    {
                        response = CreateRequestTimeoutResponse(provider, 0);
                        activity.MarkCancelled();
                        completion.TrySetResult(response);
                        await AbortTranslationRequestAsync(requestId, "Request cancelled");
                        return response;
                    }

                    if (hardTimer.ElapsedMilliseconds >= hardTimeoutSeconds * 1000L)
                    {
                        response = CreateUnityTransportStallResponse(
                            provider,
                            safeTimeoutSeconds,
                            UnityTransportCleanupGraceSeconds);
                        UnityRequestTransferSnapshot transferSnapshot;
                        if (requestId > 0 &&
                            ATC_WebRequestEngine.Instance.TryGetRequestDiagnostics(
                                requestId,
                                out transferSnapshot))
                        {
                            ApplyUnityTransferSnapshot(response, transferSnapshot);
                        }
                        activity.MarkFailed();
                        completion.TrySetResult(response);
                        await AbortTranslationRequestAsync(
                            requestId,
                            "UnityWebRequest did not finish during the post-timeout cleanup grace period");
                        return response;
                    }

                    await Task.Delay(100);
                }

                response = await completion.Task;
#endif
                PopulateRequestDiagnostics(
                    response,
                    requestContext,
                    estimatedInputTokens,
                    safeTimeoutSeconds);
                if (response != null && !response.IsSuccess && response.FailureKind == TranslationRequestFailureKind.None)
                {
                    if (response.HttpCode >= 400) response.FailureKind = TranslationRequestFailureKind.Http;
                    else if (IsResponseTimeoutError(response.ErrorText))
                        response.FailureKind = TranslationRequestFailureKind.ResponseTimeout;
                    else response.FailureKind = TranslationRequestFailureKind.Transport;
                    response.FailureStage = response.FailureKind == TranslationRequestFailureKind.ResponseTimeout
                        ? "WaitingResponse"
                        : "Transport";
                }
                if (response != null && response.IsSuccess) activity.MarkCompleted();
                else if (response?.FailureKind == TranslationRequestFailureKind.Cancelled ||
                         IsRequestCancellationRequested(additionalCancellation)) activity.MarkCancelled();
                else activity.MarkFailed();
                AutoTranslatorSettings.AddDebugLog(
                    "Request completed. Provider=" + provider +
                    ", RequestId=" + requestId +
                    ", Success=" + (response != null && response.IsSuccess) +
                    ", Http=" + (response != null ? response.HttpCode : 0L) +
                    ", FailureKind=" + (response != null ? response.FailureKind.ToString() : "NoResponse") +
                    ", Stage=" + (response != null ? response.FailureStage : "Unknown") +
#if RIMWORLD_1_7
                    ", RequestBodyBytes=" + (response != null ? response.RequestBodyBytes : 0L) +
#else
                    ", Upload=" + (response != null ? response.UploadedBytes : 0L) +
                    "/" + (response != null ? response.RequestBodyBytes : 0L) +
#endif
                    ", Download=" + (response != null ? response.DownloadedBytes : 0L) +
#if RIMWORLD_1_7
                    ", Transport=SocketsHttpHandler.");
#else
                    ", UnityResult=" + (response != null ? response.UnityResult : "Unknown") + ".");
#endif
                return response;
            }
            finally
            {
#if !RIMWORLD_1_7
                // StartCoroutine may send and complete synchronously, before the ordinary
                // waiting-response branch is reached. Account for that real send as well.
                networkRequestStarted |= networkSendStarted.Task.Status == TaskStatus.RanToCompletion &&
                                         networkSendStarted.Task.Result;
#endif
                PopulateRequestDiagnostics(
                    response,
                    requestContext,
                    estimatedInputTokens,
                    safeTimeoutSeconds);
                activity.Dispose();
                concurrencySlot?.Dispose();
                TranslationUsageCoordinator.Reconcile(
                    usageReservation,
                    networkRequestStarted,
                    response != null ? response.HttpCode : 0L,
                    response != null && response.IsSuccess,
                    response != null ? response.ResponseBody : string.Empty);
                if (perfRequestStarted && requestTimer != null)
                {
                    requestTimer.Stop();
                    AutoTranslatorPerf.EndApiRequest(
                        requestTimer.ElapsedMilliseconds,
                        response != null && response.IsSuccess);
                }
                if (requestTimer != null)
                    AutoTranslatorSettings.AddDebugLog(
                        "Request finalized. Provider=" + provider +
                        ", RequestId=" + requestId +
                        ", ElapsedMs=" + requestTimer.ElapsedMilliseconds + ".");
            }
        }

        private static void PopulateRequestDiagnostics(
            ATC_WebResponse response,
            TranslationUsageRequestContext context,
            long estimatedInputTokens,
            int timeoutSeconds)
        {
            if (response == null) return;
            response.ItemCount = context != null ? context.ItemCount : 0;
            response.SourceCharacters = context != null ? context.SourceCharacters : 0L;
            response.EstimatedInputTokens = Math.Max(0L, estimatedInputTokens);
            if (response.TimeoutSeconds <= 0 &&
                response.FailureKind == TranslationRequestFailureKind.ResponseTimeout)
                response.TimeoutSeconds = Math.Max(0, timeoutSeconds);
        }

        private static bool IsResponseTimeoutError(string errorText)
        {
            string value = errorText ?? string.Empty;
            return value.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   value.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsRequestCancellationRequested(Func<bool> additionalCancellation)
        {
            if (AutoTranslatorSettings.IsCancellationRequested) return true;
            if (additionalCancellation == null) return false;

            try
            {
                return additionalCancellation();
            }
            catch
            {
                return true;
            }
        }
    }
}
