using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using AutoTranslator_Core.Workflow.Analysis;
using Newtonsoft.Json;

namespace AutoTranslator_Core.Workflow.Persistence
{
    internal sealed class AnalysisRunCacheEntry
    {
        internal AnalysisRunCacheEntry(string versionFingerprint, string analysisFingerprint, string targetLanguage)
        {
            VersionFingerprint = versionFingerprint;
            AnalysisFingerprint = analysisFingerprint;
            TargetLanguage = targetLanguage;
        }

        internal string VersionFingerprint { get; }
        internal string AnalysisFingerprint { get; }
        internal string TargetLanguage { get; }
    }

    internal sealed class AnalysisTranslationState
    {
        internal readonly List<CandidateRecord> XmlCandidates = new List<CandidateRecord>();
        internal bool HasUnboundGeneratedTranslation;
    }

    internal sealed partial class WorkflowRepository
    {
        internal AnalysisTranslationState ReadAnalysisTranslationState(string modIdentity, string language)
        {
            using (DbConnection connection = _connections.OpenConnection())
                return ReadAnalysisTranslationState(connection, null, modIdentity, language);
        }

        private static AnalysisTranslationState ReadAnalysisTranslationState(DbConnection connection,
            DbTransaction transaction, string modIdentity, string language)
        {
            var result = new AnalysisTranslationState();
            using (DbCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"WITH LatestRuns(run_rowid) AS (
                        SELECT (SELECT rowid FROM AnalysisRuns WHERE mod_identity=@mod AND state=1
                            AND source_domain=0 ORDER BY rowid DESC LIMIT 1)
                        UNION ALL
                        SELECT (SELECT rowid FROM AnalysisRuns WHERE mod_identity=@mod AND state=1
                            AND source_domain=1 ORDER BY rowid DESC LIMIT 1)
                    )
                    SELECT c.candidate_id, c.source_domain, c.entry_kind,
                           CASE WHEN c.source_domain=0 THEN c.context_json ELSE '' END,
                           COALESCE(NULLIF(t.managed_output_key,''),c.output_entry_key,''),
                           c.source_text_hash, COALESCE(t.translation_state,0),
                           COALESCE(t.translation_origin,0), COALESCE(t.translation_hash,''),
                           COALESCE(t.source_text_hash_at_translation,''),
                           COALESCE(t.source_package_id,''), COALESCE(t.source_file_relative_path,''),
                           COALESCE(t.source_entry_key,''),
                           (t.candidate_id IS NULL AND EXISTS (
                               SELECT 1 FROM TranslationFileEntries f
                               WHERE f.target_language=@language AND f.relative_path=c.output_relative_path
                                 AND f.entry_key=c.output_entry_key
                                 AND c.output_relative_path<>'' AND c.output_entry_key<>'')) AS can_bind
                    FROM LatestRuns latest
                    JOIN AnalysisRuns r ON r.rowid=latest.run_rowid AND r.target_language=@language
                    JOIN Mods m ON m.mod_identity=r.mod_identity
                    JOIN Candidates c ON c.mod_identity=m.mod_identity AND c.source_domain=r.source_domain
                    LEFT JOIN TranslationResults t ON t.candidate_id=c.candidate_id AND t.target_language=@language
                    WHERE c.mod_identity=@mod AND c.is_present=1
                      AND c.mod_version_fingerprint=m.version_fingerprint
                      AND (c.source_domain=0 OR t.candidate_id IS NULL)
                      AND ((c.source_domain=0 AND c.xml_analyzer_version=@xml_version
                                AND c.xml_analysis_fingerprint=r.analysis_fingerprint)
                        OR (c.source_domain=1 AND c.dll_analyzer_version=@dll_version
                                AND c.dll_analysis_fingerprint=r.analysis_fingerprint));";
                Add(command, "@mod", modIdentity);
                Add(command, "@language", language);
                Add(command, "@xml_version", WorkflowIdentity.XmlAnalyzerVersion);
                Add(command, "@dll_version", WorkflowIdentity.DllAnalyzerVersion);
                using (DbDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        if (Convert.ToInt32(reader.GetValue(13)) != 0)
                            result.HasUnboundGeneratedTranslation = true;
                        if (Convert.ToInt32(reader.GetValue(1)) != (int)CandidateSourceDomain.Xml) continue;
                        result.XmlCandidates.Add(new CandidateRecord
                        {
                            CandidateId = reader.GetString(0),
                            SourceDomain = CandidateSourceDomain.Xml,
                            EntryKind = reader.GetString(2),
                            ContextJson = reader.GetString(3),
                            TranslationEntryKey = reader.GetString(4),
                            SourceTextHash = reader.GetString(5),
                            TranslationState = (CandidateTranslationState)Convert.ToByte(reader.GetValue(6)),
                            TranslationOrigin = (TranslationOrigin)Convert.ToByte(reader.GetValue(7)),
                            TranslationHash = reader.GetString(8),
                            SourceTextHashAtTranslation = reader.GetString(9),
                            TranslationSourcePackageId = reader.GetString(10),
                            TranslationSourceFileRelativePath = reader.GetString(11),
                            TranslationSourceEntryKey = reader.GetString(12)
                        });
                    }
                }
            }
            return result;
        }

        internal AnalysisWriter OpenAnalysisWriter(string targetLanguage, bool refreshTranslations)
        {
            HashSet<string> incompletePackages = refreshTranslations
                ? GetIncompleteNativeTranslationPackages(targetLanguage) : null;
            DbConnection connection = _connections.OpenConnection();
            try { return new AnalysisWriter(connection, targetLanguage, incompletePackages); }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        internal sealed class AnalysisWriter : IDisposable
        {
            private readonly DbConnection _connection;
            private readonly string _language;
            private readonly HashSet<string> _incompletePackages;
            private readonly DbCommand _upsertCandidate;
            private readonly DbCommand _invalidateTranslation;
            private readonly DbCommand _saveExternal;
            private readonly DbCommand _removeExternal;

            internal AnalysisWriter(DbConnection connection, string language, HashSet<string> incompletePackages)
            {
                _connection = connection;
                _language = language;
                _incompletePackages = incompletePackages;
                _upsertCandidate = CreateCandidateUpsertCommand(connection);
                _invalidateTranslation = connection.CreateCommand();
                _invalidateTranslation.CommandText = @"UPDATE TranslationResults SET
                    translation_state=0, translation_origin=0, translation_text='', translation_hash='',
                    source_package_id='', source_file_relative_path='', source_entry_key='',
                    validation_status='', error_text='', last_sync_status='SourceTextChanged',
                    last_sync_error='Source text changed', updated_utc=@updated
                    WHERE candidate_id=@id;";
                _saveExternal = connection.CreateCommand();
                _saveExternal.CommandText = @"INSERT INTO TranslationResults
                    (candidate_id, target_language, translation_state, translation_origin, translation_text,
                     translation_hash, source_text_hash_at_translation, source_file_relative_path,
                     source_entry_key, source_package_id, validation_status, last_sync_status,
                     last_sync_error, last_synced_utc, updated_utc)
                    SELECT candidate_id, @target, @state, @origin, @text, @hash, source_text_hash, @source_file,
                           @source_key, @source_package, 'Valid', 'Synced', '', @updated, @updated
                           FROM Candidates WHERE candidate_id=@id
                    ON CONFLICT(candidate_id, target_language) DO UPDATE SET
                    translation_state=excluded.translation_state, translation_origin=excluded.translation_origin,
                    translation_text=excluded.translation_text, translation_hash=excluded.translation_hash,
                    source_text_hash_at_translation=excluded.source_text_hash_at_translation,
                    source_file_relative_path=excluded.source_file_relative_path,
                    source_entry_key=excluded.source_entry_key,
                    source_package_id=excluded.source_package_id,
                    validation_status='Valid',
                    last_sync_status=CASE WHEN TranslationResults.managed_output_file<>''
                        THEN 'SourceChanged' ELSE 'Synced' END,
                    last_sync_error='', last_synced_utc=excluded.last_synced_utc,
                    error_text='', ai_provider='', ai_model='', ai_prompt_version='',
                    ai_run_id='', ai_batch_index=0, updated_utc=excluded.updated_utc
                    WHERE excluded.translation_origin >= TranslationResults.translation_origin
                      OR TranslationResults.translation_origin IN (@native, @third_party);";
                _removeExternal = connection.CreateCommand();
                _removeExternal.CommandText = @"UPDATE TranslationResults SET
                    translation_state=0, translation_origin=0, translation_text='', translation_hash='',
                    source_text_hash_at_translation='', source_package_id='', source_file_relative_path='',
                    source_entry_key='', validation_status='', last_sync_status='SourceMissing',
                    last_sync_error='External translation source is no longer present', updated_utc=@updated
                    WHERE candidate_id=@id AND target_language=@target
                      AND translation_origin IN (@native, @third_party);";
                foreach (DbCommand command in new[] { _saveExternal, _removeExternal })
                {
                    Add(command, "@target", language);
                    Add(command, "@native", (int)TranslationOrigin.ModNative);
                    Add(command, "@third_party", (int)TranslationOrigin.ThirdParty);
                }
                Add(_saveExternal, "@state", (int)CandidateTranslationState.Translated);
            }

            internal void Save(Guid runId, string modIdentity, string modVersion, CandidateSourceDomain domain,
                bool forced, AnalyzerResult result, string resultFingerprint, string diagnosticsJson,
                CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (DbTransaction transaction = _connection.BeginTransaction())
                {
                    string now = ToDbTime(DateTime.UtcNow);
                    var previousHashes = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (result.Candidates.Count != 0)
                    {
                        using (DbCommand read = _connection.CreateCommand())
                        {
                            read.Transaction = transaction;
                            read.CommandText = @"SELECT candidate_id, source_text_hash FROM Candidates
                                WHERE mod_identity=@mod AND source_domain=@domain;";
                            Add(read, "@mod", modIdentity);
                            Add(read, "@domain", (int)domain);
                            using (DbDataReader reader = read.ExecuteReader())
                                while (reader.Read())
                                {
                                    token.ThrowIfCancellationRequested();
                                    previousHashes.Add(reader.GetString(0), reader.GetString(1));
                                }
                        }
                    }
                    using (DbCommand markAbsent = _connection.CreateCommand())
                    {
                        markAbsent.Transaction = transaction;
                        markAbsent.CommandText = @"UPDATE Candidates SET is_present=0, updated_utc=@updated
                            WHERE mod_identity=@mod AND source_domain=@domain AND is_present=1;";
                        Add(markAbsent, "@updated", now);
                        Add(markAbsent, "@mod", modIdentity);
                        Add(markAbsent, "@domain", (int)domain);
                        markAbsent.ExecuteNonQuery();
                    }
                    ClassificationLayer layer = domain == CandidateSourceDomain.Xml
                        ? ClassificationLayer.Xml : ClassificationLayer.Dll;
                    int layerMask = 3 << ((int)layer * 2);
                    _upsertCandidate.Transaction = transaction;
                    _invalidateTranslation.Transaction = transaction;
                    try
                    {
                        foreach (CandidateRecord candidate in result.Candidates)
                        {
                            token.ThrowIfCancellationRequested();
                            if (previousHashes.TryGetValue(candidate.CandidateId, out string oldHash) &&
                                oldHash != candidate.SourceTextHash)
                            {
                                SetParameter(_invalidateTranslation, "@id", candidate.CandidateId);
                                SetParameter(_invalidateTranslation, "@updated", now);
                                _invalidateTranslation.ExecuteNonQuery();
                            }
                            UpsertCandidate(_upsertCandidate, candidate, layer, layerMask);
                        }
                    }
                    finally
                    {
                        _upsertCandidate.Transaction = null;
                        _invalidateTranslation.Transaction = null;
                    }

                    SaveAnalysisResult(_connection, transaction, runId, modIdentity, modVersion, domain,
                        result.AnalyzerVersion, result.AnalysisFingerprint, forced, result.Candidates.Count,
                        _language, resultFingerprint, diagnosticsJson);
                    if (domain == CandidateSourceDomain.Xml)
                    {
                        AnalysisTranslationState state = ReadAnalysisTranslationState(
                            _connection, transaction, modIdentity, _language);
                        TranslationChanges changes = PlanTranslations(state, result.DetectedTranslations, token);
                        ApplyTranslations(transaction, modIdentity, changes, token);
                    }
                    token.ThrowIfCancellationRequested();
                    transaction.Commit();
                }
            }

            internal TranslationChanges PlanTranslations(AnalysisTranslationState state,
                IList<DetectedTranslationRecord> detectedTranslations, CancellationToken token)
            {
                var changes = new TranslationChanges { BindGenerated = state.HasUnboundGeneratedTranslation };
                var detectedById = new Dictionary<string, DetectedTranslationRecord>(StringComparer.Ordinal);
                foreach (DetectedTranslationRecord detected in detectedTranslations)
                    detectedById[detected.CandidateId] = detected;

                foreach (CandidateRecord candidate in state.XmlCandidates)
                {
                    token.ThrowIfCancellationRequested();
                    bool currentExternal = candidate.TranslationOrigin == TranslationOrigin.ModNative ||
                                           candidate.TranslationOrigin == TranslationOrigin.ThirdParty;
                    bool sourceIncomplete = currentExternal &&
                        _incompletePackages.Contains(candidate.TranslationSourcePackageId);
                    if (!detectedById.TryGetValue(candidate.CandidateId, out DetectedTranslationRecord translation))
                    {
                        if (currentExternal && !sourceIncomplete) changes.Remove.Add(candidate.CandidateId);
                        continue;
                    }

                    bool sameSource = string.Equals(candidate.TranslationSourcePackageId,
                            translation.SourcePackageId, StringComparison.OrdinalIgnoreCase) &&
                        WorkflowPath.Comparer.Equals(candidate.TranslationSourceFileRelativePath,
                            translation.SourceFileRelativePath) &&
                        string.Equals(candidate.TranslationSourceEntryKey, translation.SourceEntryKey,
                            StringComparison.Ordinal);
                    bool currentSourceText = candidate.SourceTextHashAtTranslation == candidate.SourceTextHash;
                    bool currentTranslation = candidate.TranslationState == CandidateTranslationState.Translated &&
                                              currentSourceText;
                    if (sourceIncomplete && currentTranslation && !sameSource) continue;
                    if (!currentExternal && (int)candidate.TranslationOrigin > (int)translation.Origin) continue;
                    string hash = translation.TextHash ?? WorkflowIdentity.HashText(translation.Text);
                    if (sameSource && currentTranslation && candidate.TranslationOrigin == translation.Origin &&
                        candidate.TranslationHash == hash) continue;
                    changes.Save.Add(new KeyValuePair<DetectedTranslationRecord, string>(translation, hash));
                }
                return changes;
            }

            internal void SaveTranslations(string modIdentity, TranslationChanges changes, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (DbTransaction transaction = _connection.BeginTransaction())
                {
                    ApplyTranslations(transaction, modIdentity, changes, token);
                    token.ThrowIfCancellationRequested();
                    transaction.Commit();
                }
            }

            private void ApplyTranslations(DbTransaction transaction, string modIdentity,
                TranslationChanges changes, CancellationToken token)
            {
                string now = ToDbTime(DateTime.UtcNow);
                _removeExternal.Transaction = transaction;
                _saveExternal.Transaction = transaction;
                try
                {
                    foreach (string candidateId in changes.Remove)
                    {
                        token.ThrowIfCancellationRequested();
                        SetParameter(_removeExternal, "@id", candidateId);
                        SetParameter(_removeExternal, "@updated", now);
                        _removeExternal.ExecuteNonQuery();
                    }
                    foreach (var update in changes.Save)
                    {
                        token.ThrowIfCancellationRequested();
                        DetectedTranslationRecord translation = update.Key;
                        SetParameter(_saveExternal, "@id", translation.CandidateId);
                        SetParameter(_saveExternal, "@origin", (int)translation.Origin);
                        SetParameter(_saveExternal, "@text", translation.Text);
                        SetParameter(_saveExternal, "@hash", update.Value);
                        SetParameter(_saveExternal, "@source_file", translation.SourceFileRelativePath);
                        SetParameter(_saveExternal, "@source_key", translation.SourceEntryKey);
                        SetParameter(_saveExternal, "@source_package", translation.SourcePackageId);
                        SetParameter(_saveExternal, "@updated", now);
                        _saveExternal.ExecuteNonQuery();
                    }
                    if (changes.BindGenerated)
                        BindObservedGeneratedTranslations(_connection, transaction, modIdentity, _language);
                }
                finally
                {
                    _removeExternal.Transaction = null;
                    _saveExternal.Transaction = null;
                }
            }

            internal void SaveFailure(Guid runId, string modIdentity, string modVersion,
                CandidateSourceDomain domain, string analyzerVersion, string fingerprint, bool forced, Exception error)
            {
                SaveAnalysisFailure(_connection, runId, modIdentity, modVersion, domain,
                    analyzerVersion, fingerprint, forced, error, _language);
            }

            public void Dispose()
            {
                _removeExternal.Dispose();
                _saveExternal.Dispose();
                _invalidateTranslation.Dispose();
                _upsertCandidate.Dispose();
                _connection.Dispose();
            }
        }

        internal sealed class TranslationChanges
        {
            internal readonly List<string> Remove = new List<string>();
            internal readonly List<KeyValuePair<DetectedTranslationRecord, string>> Save =
                new List<KeyValuePair<DetectedTranslationRecord, string>>();
            internal bool BindGenerated;
            internal bool HasChanges => BindGenerated || Remove.Count != 0 || Save.Count != 0;
        }

        internal static string SerializeAnalysisDiagnostics(IList<string> diagnostics)
        {
            return JsonConvert.SerializeObject(
                (diagnostics ?? Array.Empty<string>()).Select(value => LimitText(value, 1000)).ToList());
        }

        private static void SetParameter(DbCommand command, string name, object value)
        {
            int index = command.Parameters.IndexOf(name);
            if (index < 0)
                Add(command, name, value);
            else
                command.Parameters[index].Value = value ?? DBNull.Value;
        }
    }
}
