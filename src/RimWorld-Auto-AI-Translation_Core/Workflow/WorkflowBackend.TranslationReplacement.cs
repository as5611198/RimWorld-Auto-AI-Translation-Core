using AutoTranslator_Core.Workflow.Output;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace AutoTranslator_Core.Workflow
{
    internal sealed class TranslationReplacementPreview
    {
        internal int EntryCount;
        internal int ModCount;
        internal int SkippedCount;
        internal string Fingerprint;
        internal readonly List<TranslationReplacementExample> Examples = new List<TranslationReplacementExample>();
    }

    internal sealed class TranslationReplacementExample
    {
        internal string ModIdentity;
        internal string Before;
        internal string After;
    }

    internal sealed class TranslationReplacementResult
    {
        public int SavedCount { get; set; }
        public int SkippedCount { get; set; }
        public bool RuntimeRefreshed { get; set; } = true;
    }

    public sealed partial class WorkflowBackend
    {
        internal TranslationReplacementPreview PreviewTranslationReplacement(
            ICollection<string> modIdentities, string targetLanguage, string findText, string replacement,
            CancellationToken cancellationToken)
        {
            EnsureDatabaseInitialized();
            return PrepareTranslationReplacement(
                modIdentities, targetLanguage, findText, replacement, new List<TranslationOutputWrite>(),
                cancellationToken);
        }

        internal Task<TranslationReplacementResult> ApplyTranslationReplacementAsync(
            ICollection<string> modIdentities, string targetLanguage, string findText, string replacement,
            TranslationReplacementPreview approved)
        {
            return RunExclusiveAsync(
                WorkflowTaskKind.ManualTranslationEdit,
                AutoTranslatorMod.WfText("批量替换译文", "Replace translations"),
                async token =>
                {
                    if (!string.Equals(targetLanguage, WorkflowRuntimeSettings.GetTargetLanguageFolder(),
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(AutoTranslatorMod.WfText(
                            "目标语种已切换，请重新打开替换窗口。", "The target language has changed. Reopen the replace window."));

                    var writes = new List<TranslationOutputWrite>();
                    TranslationReplacementPreview current = PrepareTranslationReplacement(
                        modIdentities, targetLanguage, findText, replacement, writes, token);
                    if (approved.EntryCount != current.EntryCount || approved.SkippedCount != current.SkippedCount ||
                        !string.Equals(approved.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
                        throw new InvalidOperationException(AutoTranslatorMod.WfText(
                            "预览后译文有变化，请重新预览。", "Translations changed after the preview. Preview again."));

                    return await SaveTranslationReplacementAsync(writes, targetLanguage, current.SkippedCount, token);
                },
                CancellationToken.None,
                JsonConvert.SerializeObject(new { operation = "replace", targetLanguage, approved.EntryCount }));
        }

        private TranslationReplacementPreview PrepareTranslationReplacement(
            ICollection<string> modIdentities, string targetLanguage, string findText, string replacement,
            List<TranslationOutputWrite> writes, CancellationToken cancellationToken)
        {
            var preview = new TranslationReplacementPreview();
            if (string.IsNullOrEmpty(findText) || string.Equals(findText, replacement, StringComparison.Ordinal))
                return preview;

            foreach (CandidateRecord candidate in _repository.GetEditorTranslationsContaining(
                         modIdentities, targetLanguage, findText))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string updated = candidate.TranslationText.Replace(findText, replacement);
                // Validate the edited text as-is so normalization cannot change unrelated words.
                if (!AutoTranslatorScanner.CanApplyLiteralTranslationEdit(
                        candidate.TranslationText, updated, candidate.SourceText))
                {
                    preview.SkippedCount++;
                    continue;
                }
                try
                {
                    if (candidate.SourceDomain == CandidateSourceDomain.Xml) XmlConvert.VerifyXmlChars(updated);
                    TranslationWriteTarget target = candidate.SourceDomain == CandidateSourceDomain.Xml &&
                        !string.IsNullOrEmpty(candidate.TranslationFileRelativePath) &&
                        !string.IsNullOrEmpty(candidate.TranslationEntryKey)
                        ? new TranslationWriteTarget
                        {
                            RelativePath = candidate.TranslationFileRelativePath.Replace('\\', '/'),
                            EntryKey = candidate.TranslationEntryKey
                        }
                        : _output.Resolve(candidate, targetLanguage);
                    writes.Add(new TranslationOutputWrite
                    {
                        Candidate = candidate,
                        TranslatedText = updated,
                        Origin = TranslationOrigin.Manual,
                        Target = target
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is JsonException || ex is XmlException)
                {
                    preview.SkippedCount++;
                }
            }

            // A physical file entry can only hold one value, even if multiple candidates resolve to it.
            var conflicts = new HashSet<TranslationOutputWrite>();
            foreach (var file in writes.GroupBy(write => write.Target.RelativePath, WorkflowPath.Comparer))
                foreach (var entry in file.GroupBy(write => write.Target.EntryKey, StringComparer.Ordinal))
                    if (entry.Select(write => write.TranslatedText).Distinct(StringComparer.Ordinal).Skip(1).Any())
                        conflicts.UnionWith(entry);
            preview.SkippedCount += writes.RemoveAll(conflicts.Contains);

            var matchedMods = new HashSet<string>(StringComparer.Ordinal);
            var snapshot = new StringBuilder();
            foreach (TranslationOutputWrite write in writes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandidateRecord candidate = write.Candidate;
                matchedMods.Add(candidate.ModIdentity);
                snapshot.Append(candidate.CandidateId).Append('\n')
                    .Append(candidate.ModVersionFingerprint).Append('\n')
                    .Append(candidate.ContentFingerprint).Append('\n')
                    .Append(WorkflowIdentity.HashText(candidate.TranslationText)).Append('\n')
                    .Append(WorkflowIdentity.HashText(write.TranslatedText)).Append('\n')
                    .Append(WorkflowIdentity.HashText(write.Target.RelativePath + "\n" + write.Target.EntryKey))
                    .Append('\n');
                if (preview.Examples.Count < 5)
                    preview.Examples.Add(new TranslationReplacementExample
                    {
                        ModIdentity = candidate.ModIdentity,
                        Before = candidate.TranslationText,
                        After = write.TranslatedText
                    });
            }
            preview.EntryCount = writes.Count;
            preview.ModCount = matchedMods.Count;
            preview.Fingerprint = WorkflowIdentity.HashText(snapshot.ToString());
            return preview;
        }

        private async Task<TranslationReplacementResult> SaveTranslationReplacementAsync(
            List<TranslationOutputWrite> writes, string targetLanguage, int skippedCount, CancellationToken token)
        {
            var result = new TranslationReplacementResult { SkippedCount = skippedCount };
            var savedDomains = new HashSet<CandidateSourceDomain>();
            Exception unfinished = null;
            try
            {
                foreach (var file in writes.GroupBy(write => write.Target.RelativePath, WorkflowPath.Comparer))
                {
                    token.ThrowIfCancellationRequested();
                    List<TranslationOutputWrite> fileWrites = file.ToList();
                    _manualTranslation.SaveBatch(fileWrites, targetLanguage, markManualClassification: false);
                    result.SavedCount += fileWrites.Count;
                    savedDomains.Add(fileWrites[0].Candidate.SourceDomain);
                    WorkflowTaskCoordinator.Instance.ReportProgress(
                        result.SavedCount, writes.Count, string.Empty,
                        AutoTranslatorMod.WfText("保存替换后的译文", "Saving replaced translations"), writeRuntimeLog: false);
                }
            }
            catch (Exception ex) when (result.SavedCount > 0)
            {
                unfinished = ex;
            }

            if (result.SavedCount > 0)
                AutoTranslatorSettings.AddLog(AutoTranslatorMod.WfText(
                    $"已保存 {result.SavedCount:N0} 条替换结果。", $"Saved {result.SavedCount:N0} replaced translations."),
                    resultSaved: true);

            foreach (CandidateSourceDomain domain in savedDomains)
            {
                if (domain == CandidateSourceDomain.Dll &&
                    AutoTranslatorMod.Settings?.EnableHardcodedUiPrototype != true)
                    continue;
                try
                {
                    if (domain == CandidateSourceDomain.Xml)
                        AutoTranslatorScanner.NotifyTranslationFilesChanged(
                            Path.Combine(_generatedPackRoot, "Languages", targetLanguage));
                    result.RuntimeRefreshed &= await RefreshEditedTranslationAsync(domain);
                }
                catch (Exception ex)
                {
                    result.RuntimeRefreshed = false;
                    AutoTranslatorSettings.AddWarningLog("workflow.translation-replacement refresh: " + ex.Message);
                }
            }
            if (unfinished != null)
                throw new WorkflowPartialFailureException(AutoTranslatorMod.WfText(
                    $"替换已保存 {result.SavedCount:N0} / {writes.Count:N0} 条。其余条目未完成。",
                    $"Saved {result.SavedCount:N0} of {writes.Count:N0} replacements. The remaining entries were not completed."),
                    new[] { unfinished }, result);
            return result;
        }
    }
}
