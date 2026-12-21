using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AutoTranslator_Core
{
    internal sealed class TranslationUsageRequestContext
    {
        public string PackageId;
        public string Purpose;
        public string ScopeId;
        public long SourceCharacters;
        public int ItemCount;
        internal TranslationUsageLedger Ledger;
    }

    internal static class TranslationUsageCoordinator
    {
        private sealed class Scope<T> : IDisposable where T : class
        {
            private readonly AsyncLocal<T> _slot;
            private readonly T _previous;
            private bool _disposed;

            internal Scope(AsyncLocal<T> slot, T value)
            {
                _slot = slot;
                _previous = slot.Value;
                slot.Value = value;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _slot.Value = _previous;
            }
        }

        private static readonly AsyncLocal<TranslationUsageLedger> CurrentRun =
            new AsyncLocal<TranslationUsageLedger>();
        private static readonly AsyncLocal<TranslationUsageRequestContext> CurrentContext =
            new AsyncLocal<TranslationUsageRequestContext>();

        internal static IDisposable BeginRun(long? maximumTokens)
        {
            return new Scope<TranslationUsageLedger>(
                CurrentRun,
                maximumTokens.HasValue ? new TranslationUsageLedger(maximumTokens.Value) : null);
        }

        internal static TranslationUsageStopReason StopReason =>
            CurrentRun.Value?.StopReason ?? TranslationUsageStopReason.None;

        internal static bool IsPausedByBudget => StopReason != TranslationUsageStopReason.None;

        internal static IDisposable PushRequestContext(
            string packageId,
            string purpose,
            string scopeId,
            long sourceCharacters,
            bool exempt = false,
            int itemCount = 0)
        {
            return new Scope<TranslationUsageRequestContext>(CurrentContext, new TranslationUsageRequestContext
            {
                PackageId = packageId ?? string.Empty,
                Purpose = purpose ?? "translation",
                ScopeId = scopeId ?? string.Empty,
                SourceCharacters = Math.Max(0L, sourceCharacters),
                ItemCount = Math.Max(0, itemCount),
                Ledger = exempt ? null : CurrentRun.Value
            });
        }

        internal static TranslationUsageRequestContext GetCurrentRequestContext() => CurrentContext.Value;

        internal static bool TryBeginRequest(
            TranslationUsageRequestContext context,
            TranslatorProvider provider,
            string jsonPayload,
            out TranslationUsageRequestHandle request,
            out string denialReason)
        {
            if (context?.Ledger == null)
            {
                request = null;
                denialReason = string.Empty;
                return true;
            }

            string identity = string.Join("\n", context.PackageId, context.Purpose, context.ScopeId,
                provider.ToString(), jsonPayload ?? string.Empty);
            string requestId;
            using (SHA256 sha = SHA256.Create())
                requestId = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(identity)));

            return context.Ledger.TryBeginRequest(requestId, out request, out denialReason);
        }

        internal static void Reconcile(
            TranslationUsageRequestHandle request,
            TranslatorProvider provider,
            bool requestWasDispatched,
            bool isSuccess,
            string responseBody)
        {
            if (request == null) return;
            long? tokens = requestWasDispatched ? ReportedTokenUsage.ReadTotal(provider, responseBody) : null;
            request.Ledger.Reconcile(request, tokens, requestWasDispatched && isSuccess);
        }
    }
}
