using System;
using System.Data.Common;
using Newtonsoft.Json;

namespace AutoTranslator_Core.Workflow.Persistence
{
    internal sealed class ReusableTranslation
    {
        public string Text { get; set; }
        public TranslationOrigin Origin { get; set; }
        public string SourcePackage { get; set; }
        public string SourceFile { get; set; }
        public string SourceKey { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public string PromptVersion { get; set; }
        public string RunId { get; set; }
        public int BatchIndex { get; set; }
    }

    internal sealed partial class WorkflowRepository
    {
        private static void RestoreReuseProvenance(DbConnection connection, DbTransaction transaction,
            PendingTranslationCompletion completion)
        {
            string json;
            using (DbCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT reuse_provenance_json FROM PendingFileOperations WHERE operation_id=@operation;";
                Add(read, "@operation", completion.OperationId.ToString("N"));
                json = Convert.ToString(read.ExecuteScalar());
            }
            if (string.IsNullOrEmpty(json)) return;
            ReusableTranslation source = JsonConvert.DeserializeObject<ReusableTranslation>(json);
            if (source == null) throw new InvalidOperationException("Missing reused translation provenance.");
            using (DbCommand update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = @"UPDATE TranslationResults SET translation_origin=@origin,
                    source_package_id=@package,source_file_relative_path=@file,source_entry_key=@key,
                    ai_provider=@provider,ai_model=@model,ai_prompt_version=@prompt,ai_run_id=@run,ai_batch_index=@batch
                    WHERE candidate_id=@id AND target_language=@target;";
                Add(update, "@origin", (int)source.Origin);
                Add(update, "@package", source.SourcePackage ?? "");
                Add(update, "@file", source.SourceFile ?? "");
                Add(update, "@key", source.SourceKey ?? "");
                Add(update, "@provider", source.Provider ?? "");
                Add(update, "@model", source.Model ?? "");
                Add(update, "@prompt", source.PromptVersion ?? "");
                Add(update, "@run", source.RunId ?? "");
                Add(update, "@batch", source.BatchIndex);
                Add(update, "@id", completion.CandidateId);
                Add(update, "@target", completion.TargetLanguage);
                update.ExecuteNonQuery();
            }
        }
    }
}
