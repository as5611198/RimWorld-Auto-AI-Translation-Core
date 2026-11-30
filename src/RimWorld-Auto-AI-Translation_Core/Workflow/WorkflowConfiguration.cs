using AutoTranslator_Core.Workflow.AI;
using AutoTranslator_Core.Workflow.Persistence;
using Newtonsoft.Json;
using RimWorld;
using System;
using System.Collections.Generic;

namespace AutoTranslator_Core.Workflow
{
    internal static class WorkflowRuntimeSettings
    {
        internal static bool DllWorkflowApplicable =>
            AutoTranslatorMod.Settings?.UseLegacyUIInterception != true;

        internal static ICollection<CandidateSourceDomain> GetExcludedSourceDomains(
            WorkflowExecutionOptions options, string modIdentity, bool includeDll)
        {
            ICollection<CandidateSourceDomain> failedDomains = options?.GetFailedAnalysisDomains(modIdentity);
            if (includeDll) return failedDomains;
            // Mode exclusions and analysis failures share only the query filter.
            // No saved preference, failure record, candidate or translation is changed.
            HashSet<CandidateSourceDomain> excluded = failedDomains == null
                ? new HashSet<CandidateSourceDomain>()
                : new HashSet<CandidateSourceDomain>(failedDomains);
            excluded.Add(CandidateSourceDomain.Dll);
            return excluded;
        }

        public static TargetLanguage GetTargetLanguage()
        {
            if (AutoTranslatorMod.Settings == null)
                throw new InvalidOperationException("Translation settings are unavailable.");
            return AutoTranslatorMod.Settings.TargetLang;
        }

        public static string GetTargetLanguageFolder()
        {
            return AutoTranslatorScanner.GetFolderNameByLanguage(GetTargetLanguage());
        }

    }

    public sealed class WorkflowConfiguration
    {
        public bool EnableDllAnalysis { get; set; }
        public AiReviewScope AiReviewScope { get; set; } = new AiReviewScope();
        public double DryRunUndeterminedTranslationRatio { get; set; } = 0.5d;
    }

    public sealed class WorkflowExecutionOptions
    {
        public bool? OneClickAiReviewEnabled { get; set; }
        public AiReviewScope TemporaryAiReviewScope { get; set; }
        public double? TemporaryUndeterminedTranslationRatio { get; set; }
        public ICollection<string> CandidateIds { get; set; }

        // Per-run exclusions never change saved analysis or the user's selection.
        [JsonIgnore]
        internal Dictionary<string, HashSet<CandidateSourceDomain>> FailedAnalysisDomains { get; set; }

        internal ICollection<CandidateSourceDomain> GetFailedAnalysisDomains(string modIdentity)
        {
            return FailedAnalysisDomains != null &&
                FailedAnalysisDomains.TryGetValue(modIdentity, out HashSet<CandidateSourceDomain> domains)
                ? domains : null;
        }
    }

    internal sealed class WorkflowConfigurationStore
    {
        private const string ConfigurationKey = "workflow.execution.v1";
        private readonly WorkflowRepository _repository;

        public WorkflowConfigurationStore(WorkflowRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public WorkflowConfiguration Load()
        {
            string json = _repository.GetWorkflowSettingJson(ConfigurationKey);
            WorkflowConfiguration configuration;
            try
            {
                configuration = string.IsNullOrWhiteSpace(json)
                    ? new WorkflowConfiguration()
                    : JsonConvert.DeserializeObject<WorkflowConfiguration>(json) ?? new WorkflowConfiguration();
            }
            catch (JsonException ex)
            {
                AutoTranslatorSettings.AddDebugLog(
                    "workflow.configuration invalid-json; defaults-used error=" + ex.Message);
                configuration = new WorkflowConfiguration();
            }
            Normalize(configuration);
            return configuration;
        }

        public void Save(WorkflowConfiguration configuration)
        {
            configuration = configuration ?? new WorkflowConfiguration();
            Normalize(configuration);
            _repository.SaveWorkflowSettingJson(
                ConfigurationKey, JsonConvert.SerializeObject(configuration));
        }

        public AiReviewScope ResolveAiReviewScope(WorkflowExecutionOptions options)
        {
            return CloneScope(options?.TemporaryAiReviewScope ?? Load().AiReviewScope);
        }

        public double ResolveDryRunUndeterminedRatio(WorkflowExecutionOptions options)
        {
            double value = options?.TemporaryUndeterminedTranslationRatio ??
                           Load().DryRunUndeterminedTranslationRatio;
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0.5d;
            return Math.Max(0d, Math.Min(1d, value));
        }

        private static void Normalize(WorkflowConfiguration configuration)
        {
            if (configuration.AiReviewScope == null) configuration.AiReviewScope = new AiReviewScope();
            if (double.IsNaN(configuration.DryRunUndeterminedTranslationRatio) ||
                double.IsInfinity(configuration.DryRunUndeterminedTranslationRatio))
                configuration.DryRunUndeterminedTranslationRatio = 0.5d;
            configuration.DryRunUndeterminedTranslationRatio = Math.Max(
                0d, Math.Min(1d, configuration.DryRunUndeterminedTranslationRatio));
        }

        private static AiReviewScope CloneScope(AiReviewScope source)
        {
            source = source ?? new AiReviewScope();
            return new AiReviewScope
            {
                IncludeNeedsTranslation = source.IncludeNeedsTranslation,
                IncludeUndetermined = source.IncludeUndetermined,
                IncludeNoTranslationNeeded = source.IncludeNoTranslationNeeded
            };
        }
    }
}
