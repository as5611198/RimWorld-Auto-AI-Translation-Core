using AutoTranslator_Core.TargetedHardcodedUi;
using AutoTranslator_Core.Workflow.Analysis;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace AutoTranslator_Core.Workflow.Output
{
    public sealed class TranslationWriteTarget
    {
        public string RelativePath { get; set; } = string.Empty;
        public string EntryKey { get; set; } = string.Empty;
    }

    public sealed class TranslationOutputWrite
    {
        public CandidateRecord Candidate { get; set; }
        public string TranslatedText { get; set; } = string.Empty;
        public TranslationOrigin Origin { get; set; }
        public TranslationWriteTarget Target { get; set; }
    }

    public interface ITranslationOutputStore
    {
        TranslationWriteTarget Resolve(CandidateRecord candidate, string targetLanguage);
        void Write(
            CandidateRecord candidate,
            string targetLanguage,
            string translatedText,
            TranslationOrigin origin,
            TranslationWriteTarget target);
        void WriteBatch(IList<TranslationOutputWrite> writes, string targetLanguage);
        void Delete(CandidateRecord candidate, string targetLanguage, TranslationWriteTarget target);
    }

    public sealed class CompositeTranslationOutputStore : ITranslationOutputStore
    {
        private readonly XmlTranslationOutputStore _xml;
        private readonly DllTranslationOutputStore _dll;

        public CompositeTranslationOutputStore(string generatedPackRoot)
        {
            _xml = new XmlTranslationOutputStore(generatedPackRoot);
            _dll = new DllTranslationOutputStore(generatedPackRoot);
        }

        public TranslationWriteTarget Resolve(CandidateRecord candidate, string targetLanguage)
        {
            return Select(candidate).Resolve(candidate, targetLanguage);
        }

        public void Write(CandidateRecord candidate, string targetLanguage, string translatedText, TranslationOrigin origin, TranslationWriteTarget target)
        {
            Select(candidate).Write(candidate, targetLanguage, translatedText, origin, target);
        }

        public void WriteBatch(IList<TranslationOutputWrite> writes, string targetLanguage)
        {
            foreach (IGrouping<CandidateSourceDomain, TranslationOutputWrite> group in
                     (writes ?? Array.Empty<TranslationOutputWrite>())
                     .Where(write => write?.Candidate != null)
                     .GroupBy(write => write.Candidate.SourceDomain))
            {
                ITranslationOutputStore store = group.Key == CandidateSourceDomain.Dll
                    ? (ITranslationOutputStore)_dll
                    : _xml;
                store.WriteBatch(group.ToList(), targetLanguage);
            }
        }

        internal string GetXmlOutputPath(string relativePath)
        {
            return _xml.ResolveInsidePack(relativePath);
        }

        internal void RebuildFiles(
            List<List<TranslationOutputWrite>> files,
            string targetLanguage,
            Action<CandidateSourceDomain, int> reportFileWritten,
            CancellationToken cancellationToken)
        {
            _xml.WriteFiles(files.Where(file => file[0].Candidate.SourceDomain == CandidateSourceDomain.Xml).ToList(),
                targetLanguage, cancellationToken, rebuilding: true,
                reportFileWritten: count => reportFileWritten(CandidateSourceDomain.Xml, count));
            foreach (List<TranslationOutputWrite> file in files.Where(
                         file => file[0].Candidate.SourceDomain == CandidateSourceDomain.Dll))
            {
                cancellationToken.ThrowIfCancellationRequested();
                _dll.WriteBatch(file, targetLanguage);
                reportFileWritten(CandidateSourceDomain.Dll, file.Count);
            }
        }

        public void Delete(CandidateRecord candidate, string targetLanguage, TranslationWriteTarget target)
        {
            Select(candidate).Delete(candidate, targetLanguage, target);
        }

        private ITranslationOutputStore Select(CandidateRecord candidate)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            return candidate.SourceDomain == CandidateSourceDomain.Dll
                ? (ITranslationOutputStore)_dll
                : _xml;
        }
    }

    public sealed class XmlTranslationOutputStore : ITranslationOutputStore
    {
        private readonly string _packRoot;

        public XmlTranslationOutputStore(string generatedPackRoot)
        {
            _packRoot = Path.GetFullPath(generatedPackRoot ?? throw new ArgumentNullException(nameof(generatedPackRoot)));
        }

        public TranslationWriteTarget Resolve(CandidateRecord candidate, string targetLanguage)
        {
            if (string.IsNullOrWhiteSpace(candidate.TranslationEntryKey))
                throw new InvalidOperationException("XML candidate has no verified generated-file entry key: " + candidate.CandidateId);
            if (!string.IsNullOrWhiteSpace(candidate.DefaultOutputFileRelativePath))
            {
                return new TranslationWriteTarget
                {
                    RelativePath = candidate.DefaultOutputFileRelativePath,
                    EntryKey = candidate.TranslationEntryKey
                };
            }
            string cleanPackageId = TranslationGeneratedOutputOwnership.GetCleanPackageId(candidate.PackageId);
            string relativePath;
            if (string.Equals(candidate.EntryKind, "Keyed", StringComparison.OrdinalIgnoreCase))
            {
                relativePath = Path.Combine("Languages", targetLanguage, "Keyed", cleanPackageId + "_AutoTranslated.xml");
            }
            else
            {
                XmlWorkflowCandidateContext context = JsonConvert.DeserializeObject<XmlWorkflowCandidateContext>(
                    candidate.ContextJson ?? string.Empty);
                string defType = context?.DefType;
                if (string.IsNullOrWhiteSpace(defType)) defType = GetDefType(candidate.SourceFileRelativePath);
                if (string.IsNullOrWhiteSpace(defType))
                    throw new InvalidOperationException("DefInjected candidate has no verified Def type: " + candidate.CandidateId);
                relativePath = Path.Combine(
                    "Languages", targetLanguage, "DefInjected", defType, cleanPackageId + "_AutoTranslated.xml");
            }
            return new TranslationWriteTarget
            {
                RelativePath = relativePath.Replace('\\', '/'),
                EntryKey = candidate.TranslationEntryKey
            };
        }

        public void Write(CandidateRecord candidate, string targetLanguage, string translatedText, TranslationOrigin origin, TranslationWriteTarget target)
        {
            WriteBatch(new[]
            {
                new TranslationOutputWrite
                {
                    Candidate = candidate,
                    TranslatedText = translatedText,
                    Origin = origin,
                    Target = target
                }
            }, targetLanguage);
        }

        public void WriteBatch(IList<TranslationOutputWrite> writes, string targetLanguage)
        {
            List<List<TranslationOutputWrite>> files = (writes ?? Array.Empty<TranslationOutputWrite>())
                .Where(write => write?.Candidate != null && write.Target != null)
                .GroupBy(write => write.Target.RelativePath, WorkflowPath.Comparer)
                .Select(group => group.ToList())
                .ToList();
            WriteFiles(files, targetLanguage, CancellationToken.None);
        }

        internal void WriteFiles(
            List<List<TranslationOutputWrite>> files,
            string targetLanguage,
            CancellationToken cancellationToken,
            bool rebuilding = false,
            Action<int> reportFileWritten = null)
        {
            if (files.Count == 0) return;
            Dictionary<string, string> questPaths = ResolveQuestOutputPaths(files, cancellationToken);
            void WriteFile(List<TranslationOutputWrite> writes)
            {
                WriteXmlFile(writes, targetLanguage, questPaths, rebuilding, cancellationToken);
                reportFileWritten?.Invoke(writes.Count);
            }

            if (rebuilding && files.Count > 1)
            {
                Parallel.ForEach(files, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount),
                    CancellationToken = cancellationToken
                }, WriteFile);
                return;
            }

            foreach (List<TranslationOutputWrite> writes in files)
                WriteFile(writes);
        }

        private void WriteXmlFile(
            List<TranslationOutputWrite> writes,
            string targetLanguage,
            Dictionary<string, string> questPaths,
            bool skipUnchanged,
            CancellationToken cancellationToken)
        {
            string relativePath = writes[0].Target.RelativePath;
            string fullPath = ResolveInsidePack(relativePath);
            bool defInjected = TranslationXmlDictionaryParser.IsDefInjectedPath(relativePath);
            bool isQuestFile = QuestTranslationPath.IsQuestDefFile(relativePath);
            lock (TranslationXmlAtomicFileStore.GetFileLock(fullPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                XDocument document = File.Exists(fullPath)
                    ? XDocument.Load(fullPath, LoadOptions.PreserveWhitespace)
                    : new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("LanguageData"));
                if (document.Root == null) document.Add(new XElement("LanguageData"));
                Dictionary<string, XElement> elements = IndexValueElements(document.Root, defInjected);
                var written = new Dictionary<string, TranslationOutputWrite>(StringComparer.Ordinal);
                bool fileChanged = !skipUnchanged;

                foreach (TranslationOutputWrite write in writes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string entryKey = write.Target.EntryKey ?? string.Empty;
                    if (isQuestFile && questPaths.TryGetValue(entryKey, out string questPath))
                        entryKey = questPath;
                    if (isQuestFile && QuestTranslationPath.HasSlateRefSuffix(entryKey))
                    {
                        string legacyKey = QuestTranslationPath.LegacyKey(entryKey);
                        if (elements.Remove(legacyKey))
                        {
                            document.Root.Elements().Where(item =>
                                TranslationXmlDictionaryParser.GetEntryKey(item, defInjected)
                                    .Equals(legacyKey, StringComparison.Ordinal)).Remove();
                            fileChanged = true;
                        }
                        written.Remove(legacyKey);
                    }

                    string value = write.TranslatedText ?? string.Empty;
                    if (!elements.TryGetValue(entryKey, out XElement element))
                    {
                        try
                        {
                            XElement entry = TranslationXmlDictionaryParser.CreateOutputEntry(entryKey, value, defInjected);
                            document.Root.Add(entry);
                            elements[entryKey] = TranslationXmlDictionaryParser.GetEntryValueElement(entry, defInjected, out _);
                        }
                        catch (XmlException ex)
                        {
                            throw new InvalidDataException("Invalid translation entry key: " + entryKey, ex);
                        }
                        fileChanged = true;
                    }
                    else if (element.HasElements || !string.Equals(element.Value, value, StringComparison.Ordinal))
                    {
                        element.Value = value;
                        fileChanged = true;
                    }
                    written[entryKey] = write;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (fileChanged)
                {
                    TranslationXmlAtomicFileStore.Save(fullPath, stream =>
                    {
                        XmlWriterSettings settings = new XmlWriterSettings
                        {
                            Encoding = new UTF8Encoding(false),
                            Indent = true,
                            CloseOutput = false
                        };
                        using (XmlWriter writer = XmlWriter.Create(stream, settings)) document.Save(writer);
                    });
                    XDocument verified = XDocument.Load(fullPath, LoadOptions.PreserveWhitespace);
                    Dictionary<string, XElement> actualByKey = IndexValueElements(verified.Root, defInjected);
                    foreach (KeyValuePair<string, TranslationOutputWrite> pair in written)
                    {
                        if (!actualByKey.TryGetValue(pair.Key, out XElement actual) || !string.Equals(
                                WorkflowIdentity.HashText(actual.Value),
                                WorkflowIdentity.HashText(pair.Value.TranslatedText),
                                StringComparison.Ordinal))
                            throw new InvalidDataException(
                                "Translation output verification failed: " + relativePath + " / " + pair.Key);
                    }
                }
                SaveProvenanceBatch(writes[0].Candidate, targetLanguage, fullPath, document, written, skipUnchanged);
            }
        }

        private static Dictionary<string, XElement> IndexValueElements(XElement root, bool defInjected)
        {
            var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
            if (root == null) return result;
            foreach (XElement entry in root.Elements())
            {
                XElement value = TranslationXmlDictionaryParser.GetEntryValueElement(entry, defInjected, out string key);
                if (!result.ContainsKey(key)) result.Add(key, value);
            }
            return result;
        }

        private static Dictionary<string, string> ResolveQuestOutputPaths(
            List<List<TranslationOutputWrite>> files,
            CancellationToken cancellationToken)
        {
            string[] keys = files.Where(file => QuestTranslationPath.IsQuestDefFile(file[0].Target.RelativePath))
                .SelectMany(file => file)
                .Select(write => write.Target.EntryKey)
                .Where(key => !string.IsNullOrEmpty(key) && !QuestTranslationPath.HasSlateRefSuffix(key))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var paths = new Dictionary<string, string>(keys.Length, StringComparer.Ordinal);
            if (keys.Length == 0) return paths;

            void ResolvePaths(int start, int end)
            {
                for (int index = start; index < end; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string key = keys[index];
                    paths.Add(key, AutoTranslatorScanner.GetQuestTranslationOutputPath(key));
                }
            }

            if (UnityData.IsInMainThread)
            {
                ResolvePaths(0, keys.Length);
                return paths;
            }

            // Large rebuild windows still resolve live Defs in short main-thread callbacks.
            const int keysPerCallback = 500;
            for (int offset = 0; offset < keys.Length; offset += keysPerCallback)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int start = offset;
                int end = Math.Min(start + keysPerCallback, keys.Length);
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellationToken.Register(() => completion.TrySetCanceled()))
                {
                    ATC_Dispatcher.RunOnMainThread(() =>
                    {
                        try
                        {
                            ResolvePaths(start, end);
                            completion.TrySetResult(true);
                        }
                        catch (Exception ex) { completion.TrySetException(ex); }
                    });
                    completion.Task.GetAwaiter().GetResult();
                }
            }
            return paths;
        }

        public void Delete(CandidateRecord candidate, string targetLanguage, TranslationWriteTarget target)
        {
            string fullPath = ResolveInsidePack(target.RelativePath);
            lock (TranslationXmlAtomicFileStore.GetFileLock(fullPath))
            {
                if (!File.Exists(fullPath)) return;
                XDocument document = XDocument.Load(fullPath, LoadOptions.PreserveWhitespace);
                bool defInjected = TranslationXmlDictionaryParser.IsDefInjectedPath(target.RelativePath);
                bool isQuestFile = QuestTranslationPath.IsQuestDefFile(target.RelativePath);
                string key = isQuestFile ? QuestTranslationPath.LegacyKey(target.EntryKey) : target.EntryKey;
                bool MatchesEntry(XElement item)
                {
                    string entryKey = TranslationXmlDictionaryParser.GetEntryKey(item, defInjected);
                    return string.Equals(isQuestFile ? QuestTranslationPath.LegacyKey(entryKey) : entryKey,
                        key, StringComparison.Ordinal);
                }
                IEnumerable<XElement> matching = document.Root?.Elements().Where(MatchesEntry);
                List<XElement> entries = (isQuestFile ? matching : matching?.Take(1))?.ToList();
                if (entries == null || entries.Count == 0) return;
                entries.Remove();
                if (document.Root == null || !document.Root.Elements().Any())
                {
                    File.Delete(fullPath);
                    AutoTranslatorScanner.SaveProvenanceForFile(
                        Path.Combine(_packRoot, "Languages", targetLanguage),
                        candidate.PackageId, fullPath,
                        new Dictionary<string, string>(), null);
                    if (File.Exists(fullPath))
                        throw new IOException("Empty translation output file could not be deleted: " + fullPath);
                    return;
                }
                TranslationXmlAtomicFileStore.Save(fullPath, stream => document.Save(stream));
                SaveProvenance(candidate, targetLanguage, fullPath, document, null, null, TranslationOrigin.None);
                XDocument verified = XDocument.Load(fullPath, LoadOptions.PreserveWhitespace);
                if (verified.Root?.Elements().Any(MatchesEntry) == true)
                    throw new InvalidDataException(
                        "Translation output deletion verification failed: " + target.RelativePath +
                        " / " + target.EntryKey);
            }
        }

        private void SaveProvenance(
            CandidateRecord candidate,
            string targetLanguage,
            string fullPath,
            XDocument document,
            string changedKey,
            string changedValue,
            TranslationOrigin origin)
        {
            Dictionary<string, string> values = ReadOutputValues(document, fullPath);
            Dictionary<string, AutoTranslatorScanner.TranslationProvenanceEntry> sources =
                new Dictionary<string, AutoTranslatorScanner.TranslationProvenanceEntry>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(changedKey))
            {
                sources[changedKey] = AutoTranslatorScanner.CreateProvenance(
                    ToProvenanceKind(origin), candidate.PackageId, candidate.PackageId,
                    fullPath, targetLanguage, changedValue ?? string.Empty);
            }
            AutoTranslatorScanner.SaveProvenanceForFile(
                Path.Combine(_packRoot, "Languages", targetLanguage),
                candidate.PackageId, fullPath, values, sources);
        }

        private void SaveProvenanceBatch(
            CandidateRecord representative,
            string targetLanguage,
            string fullPath,
            XDocument document,
            IDictionary<string, TranslationOutputWrite> changed,
            bool skipUnchanged)
        {
            Dictionary<string, string> values = ReadOutputValues(document, fullPath);
            Dictionary<string, AutoTranslatorScanner.TranslationProvenanceEntry> sources =
                new Dictionary<string, AutoTranslatorScanner.TranslationProvenanceEntry>(
                    StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, TranslationOutputWrite> pair in
                     changed ?? new Dictionary<string, TranslationOutputWrite>())
            {
                TranslationOutputWrite write = pair.Value;
                sources[pair.Key] = AutoTranslatorScanner.CreateProvenance(
                    ToProvenanceKind(write.Origin), write.Candidate.PackageId,
                    write.Candidate.PackageId, fullPath, targetLanguage,
                    write.TranslatedText ?? string.Empty);
            }
            AutoTranslatorScanner.SaveProvenanceForFile(
                Path.Combine(_packRoot, "Languages", targetLanguage),
                representative.PackageId, fullPath, values, sources, skipUnchanged);
        }

        private static Dictionary<string, string> ReadOutputValues(XDocument document, string path)
        {
            return TranslationXmlDictionaryParser.ReadFlatEntries(
                    document.Root, TranslationXmlDictionaryParser.IsDefInjectedPath(path))
                .GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
        }

        private static string ToProvenanceKind(TranslationOrigin origin)
        {
            switch (origin)
            {
                case TranslationOrigin.Manual: return AutoTranslatorScanner.ProvenanceKindManualEdit;
                case TranslationOrigin.Cloud: return AutoTranslatorScanner.ProvenanceKindCloud;
                case TranslationOrigin.ThirdParty: return AutoTranslatorScanner.ProvenanceKindExternalPatch;
                case TranslationOrigin.ModNative: return AutoTranslatorScanner.ProvenanceKindModNativeTarget;
                default: return AutoTranslatorScanner.ProvenanceKindAI;
            }
        }

        internal string ResolveInsidePack(string relativePath)
        {
            string full = Path.GetFullPath(Path.Combine(_packRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = _packRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, WorkflowPath.Comparison))
                throw new InvalidDataException("Translation output path escapes the generated pack.");
            return full;
        }

        private static string GetDefType(string sourceRelativePath)
        {
            string normalized = (sourceRelativePath ?? string.Empty).Replace('\\', '/');
            int marker = normalized.IndexOf("DefInjected/", StringComparison.OrdinalIgnoreCase);
            if (marker < 0) return string.Empty;
            string remainder = normalized.Substring(marker + "DefInjected/".Length);
            int slash = remainder.IndexOf('/');
            return slash > 0 ? remainder.Substring(0, slash) : string.Empty;
        }
    }

    public sealed class DllTranslationOutputStore : ITranslationOutputStore
    {
        private readonly string _packRoot;
        private readonly string _relativeManifestPath = "HardcodedUiPatchPrototype.json";
        private string ManifestPath => Path.Combine(_packRoot, _relativeManifestPath);

        public DllTranslationOutputStore(string generatedPackRoot)
        {
            _packRoot = Path.GetFullPath(generatedPackRoot ?? throw new ArgumentNullException(nameof(generatedPackRoot)));
        }

        public TranslationWriteTarget Resolve(CandidateRecord candidate, string targetLanguage)
        {
            HardcodedUiPatchEntry entry = DeserializeEntry(candidate);
            return new TranslationWriteTarget
            {
                RelativePath = _relativeManifestPath,
                EntryKey = entry.EntryId
            };
        }

        public void Write(CandidateRecord candidate, string targetLanguage, string translatedText, TranslationOrigin origin, TranslationWriteTarget target)
        {
            WriteBatch(new[]
            {
                new TranslationOutputWrite
                {
                    Candidate = candidate,
                    TranslatedText = translatedText,
                    Origin = origin,
                    Target = target
                }
            }, targetLanguage);
        }

        public void WriteBatch(IList<TranslationOutputWrite> writes, string targetLanguage)
        {
            List<TranslationOutputWrite> validWrites = (writes ?? Array.Empty<TranslationOutputWrite>())
                .Where(write => write?.Candidate != null)
                .ToList();
            if (validWrites.Count == 0) return;
            string path = ManifestPath;
            lock (TranslationXmlAtomicFileStore.GetFileLock(path))
            {
                HardcodedUiPatchManifest manifest = File.Exists(path)
                    ? JsonConvert.DeserializeObject<HardcodedUiPatchManifest>(File.ReadAllText(path)) ?? new HardcodedUiPatchManifest()
                    : new HardcodedUiPatchManifest();
                manifest.Approved = true;
                Dictionary<string, HardcodedUiPatchEntry> entries = (manifest.Entries ?? new List<HardcodedUiPatchEntry>())
                    .Where(item => item != null && !string.IsNullOrWhiteSpace(item.EntryId))
                    .GroupBy(item => item.EntryId, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                foreach (TranslationOutputWrite write in validWrites)
                {
                    HardcodedUiPatchEntry replacement = DeserializeEntry(write.Candidate);
                    if (replacement.Translations == null)
                        replacement.Translations =
                            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    replacement.Translations[targetLanguage] = write.TranslatedText ?? string.Empty;
                    replacement.Enabled = true;
                    if (entries.TryGetValue(
                            replacement.EntryId, out HardcodedUiPatchEntry existing) &&
                        existing.Translations != null)
                    {
                        foreach (KeyValuePair<string, string> pair in existing.Translations)
                            if (!replacement.Translations.ContainsKey(pair.Key))
                                replacement.Translations[pair.Key] = pair.Value;
                    }
                    entries[replacement.EntryId] = replacement;
                }
                manifest.Entries = entries.Values.OrderBy(item => item.EntryId, StringComparer.Ordinal).ToList();
                TranslationXmlAtomicFileStore.Save(path, stream =>
                {
                    using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                    using (JsonTextWriter jsonWriter = new JsonTextWriter(writer) { Formatting = Newtonsoft.Json.Formatting.Indented })
                    {
                        JsonSerializer.CreateDefault().Serialize(jsonWriter, manifest);
                        jsonWriter.Flush();
                    }
                });
                HardcodedUiPatchManifest verified =
                    JsonConvert.DeserializeObject<HardcodedUiPatchManifest>(File.ReadAllText(path));
                Dictionary<string, HardcodedUiPatchEntry> verifiedEntries =
                    (verified?.Entries ?? new List<HardcodedUiPatchEntry>())
                    .Where(item => item != null && !string.IsNullOrWhiteSpace(item.EntryId))
                    .ToDictionary(item => item.EntryId, StringComparer.Ordinal);
                foreach (TranslationOutputWrite write in validWrites)
                {
                    HardcodedUiPatchEntry expected = DeserializeEntry(write.Candidate);
                    if (!verifiedEntries.TryGetValue(expected.EntryId, out HardcodedUiPatchEntry actual) ||
                        actual.Translations == null ||
                        !actual.Translations.TryGetValue(targetLanguage, out string actualText) ||
                        !string.Equals(
                            WorkflowIdentity.HashText(actualText),
                            WorkflowIdentity.HashText(write.TranslatedText),
                            StringComparison.Ordinal))
                        throw new InvalidDataException(
                            "DLL translation output verification failed: " + expected.EntryId);
                }
            }
        }

        public void Delete(CandidateRecord candidate, string targetLanguage, TranslationWriteTarget target)
        {
            string path = ManifestPath;
            lock (TranslationXmlAtomicFileStore.GetFileLock(path))
            {
                if (!File.Exists(path)) return;
                HardcodedUiPatchManifest manifest = JsonConvert.DeserializeObject<HardcodedUiPatchManifest>(File.ReadAllText(path));
                HardcodedUiPatchEntry entry = manifest?.Entries?.FirstOrDefault(item =>
                    item != null && string.Equals(item.EntryId, target.EntryKey, StringComparison.Ordinal));
                if (entry?.Translations == null || !entry.Translations.Remove(targetLanguage)) return;
                TranslationXmlAtomicFileStore.Save(path, stream =>
                {
                    using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                    using (JsonTextWriter jsonWriter = new JsonTextWriter(writer) { Formatting = Newtonsoft.Json.Formatting.Indented })
                    {
                        JsonSerializer.CreateDefault().Serialize(jsonWriter, manifest);
                        jsonWriter.Flush();
                    }
                });
                HardcodedUiPatchManifest verified =
                    JsonConvert.DeserializeObject<HardcodedUiPatchManifest>(File.ReadAllText(path));
                HardcodedUiPatchEntry verifiedEntry = verified?.Entries?.FirstOrDefault(item =>
                    item != null && string.Equals(item.EntryId, target.EntryKey, StringComparison.Ordinal));
                if (verifiedEntry?.Translations != null &&
                    verifiedEntry.Translations.ContainsKey(targetLanguage))
                    throw new InvalidDataException(
                        "DLL translation deletion verification failed: " + target.EntryKey);
            }
        }

        private static HardcodedUiPatchEntry DeserializeEntry(CandidateRecord candidate)
        {
            HardcodedUiPatchEntry entry = JsonConvert.DeserializeObject<HardcodedUiPatchEntry>(candidate.ContextJson ?? string.Empty);
            if (entry == null || string.IsNullOrWhiteSpace(entry.EntryId))
                throw new InvalidOperationException("DLL candidate has no immutable patch context: " + candidate.CandidateId);
            return entry;
        }
    }
}
