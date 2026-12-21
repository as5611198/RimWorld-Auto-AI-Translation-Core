using AutoTranslator_Core;
using System;

namespace TranslationUsageLedgerSelfTest
{
    internal static class Program
    {
        private const string Payload = "{\"model\":\"flash\",\"max_tokens\":1000000}";

        private static int Main()
        {
            try
            {
                TestReportedTokenFormats();
                TestOnlyActualUsageStopsTheRun();
                TestNewRunStartsFromZero();
                TestUnsentAndUnreportedFailures();
                TestMissingUsageFromSuccessfulResponseStopsTheRun();
                TestDisabledLimitAndExemptRequests();
                TestLateSettlementDoesNotCountTwice();
                Console.WriteLine("PASS: reported translation token usage");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL: " + ex);
                return 1;
            }
        }

        private static void TestReportedTokenFormats()
        {
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.DeepSeek,
                       "{\"usage\":{\"total_tokens\":52,\"prompt_tokens\":11,\"completion_tokens\":41," +
                       "\"completion_tokens_details\":{\"reasoning_tokens\":30}}}") == 52,
                "the reported total already includes reasoning");
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.Custom_OpenAI,
                       "{\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":7}}") == 18,
                "a complete pair of reported counts can be added");
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.Google,
                       "{\"usageMetadata\":{\"promptTokenCount\":50,\"candidatesTokenCount\":10," +
                       "\"thoughtsTokenCount\":30,\"toolUsePromptTokenCount\":10,\"totalTokenCount\":100}}") == 100,
                "Google total includes candidates, thoughts and tool prompts");
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.Google,
                       "{\"usageMetadata\":{\"promptTokenCount\":50,\"candidatesTokenCount\":10," +
                       "\"thoughtsTokenCount\":30,\"toolUsePromptTokenCount\":10}}") == 100,
                "Google fallback adds distinct reported counts");
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.DeepSeek, "{\"usage\":{\"total_tokens\":0}}") == 0,
                "an explicitly reported zero is valid");
            Assert(ReportedTokenUsage.ReadTotal(TranslatorProvider.DeepSeek, "{\"usage\":{\"prompt_tokens\":11}}") == null,
                "a partial report is not a total");
        }

        private static void TestOnlyActualUsageStopsTheRun()
        {
            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("first", out var first, out _), "source characters and requested max tokens do not reserve allowance");
                Assert(TryBegin("in flight", out var inFlight, out _), "can start requests before receiving usage");
                Report(first, 99);
                Assert(!TranslationUsageCoordinator.IsPausedByBudget, "99 actual tokens leaves this run active");
                Report(inFlight, 2);
                Assert(TranslationUsageCoordinator.StopReason == TranslationUsageStopReason.TokenLimitReached,
                    "reported total reached the limit");
                Assert(!TryBegin("later", out _, out string reason) && reason == "run_paused_by_budget",
                    "future dispatch stops after receiving the over-limit response");
            }
        }

        private static void TestNewRunStartsFromZero()
        {
            TranslationUsageRequestHandle previous;
            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("same", out previous, out _), "first run starts the request");
                Assert(TryBegin("other", out var other, out _), "first run starts another request");
                Report(other, 100);
                Assert(TranslationUsageCoordinator.IsPausedByBudget, "first run reached its limit");
            }

            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("same", out var current, out _), "same input can run with a fresh allowance");
                Report(previous, 100);
                Assert(!TranslationUsageCoordinator.IsPausedByBudget, "late usage belongs to the first run");
                Report(current, 100);
                Assert(TranslationUsageCoordinator.IsPausedByBudget, "the new run uses its own tally");
            }
        }

        private static void TestUnsentAndUnreportedFailures()
        {
            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("unsent", out var unsent, out _), "track an attempt before dispatch");
                TranslationUsageCoordinator.Reconcile(unsent, TranslatorProvider.DeepSeek, false, false, null);
                Assert(TryBegin("rejected", out var rejected, out _), "an unsent request does not use tokens");
                TranslationUsageCoordinator.Reconcile(rejected, TranslatorProvider.DeepSeek, true, false, "{}");
                Assert(TryBegin("failed with usage", out var failed, out _), "ordinary rejections can still retry");
                TranslationUsageCoordinator.Reconcile(failed, TranslatorProvider.DeepSeek, true, false,
                    "{\"usage\":{\"total_tokens\":100}}");
                Assert(TranslationUsageCoordinator.StopReason == TranslationUsageStopReason.TokenLimitReached,
                    "usage reported by a failed request still counts");
            }
        }

        private static void TestMissingUsageFromSuccessfulResponseStopsTheRun()
        {
            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("unreported success", out var request, out _), "successful response can arrive without usage");
                TranslationUsageCoordinator.Reconcile(request, TranslatorProvider.DeepSeek, true, true, "{}");
                Assert(TranslationUsageCoordinator.StopReason == TranslationUsageStopReason.TokenUsageUnavailable,
                    "a successful request without usage cannot be metered");
                Assert(!TryBegin("later", out _, out _), "no further metered requests without a reliable total");
            }
        }

        private static void TestDisabledLimitAndExemptRequests()
        {
            using (TranslationUsageCoordinator.BeginRun(1))
            {
                Assert(TryBegin("workbench", out var first, out _), "workbench request starts");
                Report(first, 1);
                using (TranslationUsageCoordinator.PushRequestContext(null, "legacy_ui", null, 101, exempt: true))
                {
                    Assert(TranslationUsageCoordinator.TryBeginRequest(
                               TranslationUsageCoordinator.GetCurrentRequestContext(), TranslatorProvider.DeepSeek,
                               Payload, out var intercepted, out _) && intercepted == null,
                        "UI interception is independent of the stopped workbench run");
                }
            }

            using (TranslationUsageCoordinator.BeginRun(null))
            {
                Assert(TryBegin("unlimited", out var unlimited, out _) && unlimited == null,
                    "a disabled limit leaves the request unmetered");
            }
        }

        private static void TestLateSettlementDoesNotCountTwice()
        {
            using (TranslationUsageCoordinator.BeginRun(100))
            {
                Assert(TryBegin("retry", out var first, out _), "first physical attempt starts");
                Report(first, 40);
                Assert(TryBegin("retry", out var retry, out _), "a later retry has its own request handle");
                Report(first, 40);
                Assert(!TryBegin("retry", out _, out string reason) && reason == "request_in_flight",
                    "a stale callback cannot release a newer request");
                Report(retry, 20);
                Assert(!TranslationUsageCoordinator.IsPausedByBudget, "usage from the first response counted once");
            }
        }

        private static bool TryBegin(string scope, out TranslationUsageRequestHandle request, out string denialReason)
        {
            using (TranslationUsageCoordinator.PushRequestContext("mod", "ai_translation", scope, 10000001))
                return TranslationUsageCoordinator.TryBeginRequest(TranslationUsageCoordinator.GetCurrentRequestContext(),
                    TranslatorProvider.DeepSeek, Payload, out request, out denialReason);
        }

        private static void Report(TranslationUsageRequestHandle request, long tokens)
        {
            TranslationUsageCoordinator.Reconcile(request, TranslatorProvider.DeepSeek, true, true,
                "{\"usage\":{\"total_tokens\":" + tokens + "}}");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
