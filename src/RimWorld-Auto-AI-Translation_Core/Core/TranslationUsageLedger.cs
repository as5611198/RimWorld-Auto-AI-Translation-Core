using System;
using System.Collections.Generic;

namespace AutoTranslator_Core
{
    internal enum TranslationUsageStopReason
    {
        None,
        TokenLimitReached,
        TokenUsageUnavailable
    }

    internal sealed class TranslationUsageRequestHandle
    {
        internal TranslationUsageRequestHandle(TranslationUsageLedger ledger, string requestId)
        {
            Ledger = ledger;
            RequestId = requestId;
        }

        internal TranslationUsageLedger Ledger { get; }
        internal string RequestId { get; }
    }

    internal sealed class TranslationUsageLedger
    {
        private readonly object _gate = new object();
        private readonly long _maximumTokens;
        private readonly Dictionary<string, TranslationUsageRequestHandle> _inFlight =
            new Dictionary<string, TranslationUsageRequestHandle>(StringComparer.Ordinal);

        private long _usedTokens;
        private TranslationUsageStopReason _stopReason;

        internal TranslationUsageLedger(long maximumTokens)
        {
            _maximumTokens = Math.Max(0L, maximumTokens);
            if (_maximumTokens == 0) _stopReason = TranslationUsageStopReason.TokenLimitReached;
        }

        internal TranslationUsageStopReason StopReason
        {
            get { lock (_gate) return _stopReason; }
        }

        internal bool IsPausedByBudget => StopReason != TranslationUsageStopReason.None;

        internal bool TryBeginRequest(
            string requestId,
            out TranslationUsageRequestHandle request,
            out string denialReason)
        {
            request = null;
            denialReason = string.Empty;
            lock (_gate)
            {
                if (_stopReason != TranslationUsageStopReason.None)
                {
                    denialReason = "run_paused_by_budget";
                    return false;
                }

                if (_inFlight.ContainsKey(requestId))
                {
                    denialReason = "request_in_flight";
                    return false;
                }

                request = new TranslationUsageRequestHandle(this, requestId);
                _inFlight.Add(requestId, request);
                return true;
            }
        }

        internal void Reconcile(TranslationUsageRequestHandle request, long? reportedTokens, bool usageExpected)
        {
            lock (_gate)
            {
                // Match the request instance so a late notification cannot settle a retry.
                if (!_inFlight.TryGetValue(request.RequestId, out TranslationUsageRequestHandle current) ||
                    current != request)
                    return;

                _inFlight.Remove(request.RequestId);
                if (reportedTokens.HasValue)
                    _usedTokens += Math.Min(reportedTokens.Value, long.MaxValue - _usedTokens);

                if (_stopReason != TranslationUsageStopReason.None) return;
                if (_usedTokens >= _maximumTokens)
                    _stopReason = TranslationUsageStopReason.TokenLimitReached;
                else if (usageExpected && !reportedTokens.HasValue)
                    _stopReason = TranslationUsageStopReason.TokenUsageUnavailable;
            }
        }
    }
}
