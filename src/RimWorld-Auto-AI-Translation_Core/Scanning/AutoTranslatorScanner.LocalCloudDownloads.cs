using AutoTranslator_Core.Workflow;
using AutoTranslator_Core.Workflow.Synchronization;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Verse;

namespace AutoTranslator_Core
{
    internal sealed class LocalCloudDownload
    {
        internal readonly string PackageId;
        internal readonly string LanguageRoot;
        internal readonly string Language;
        internal readonly string Identity;
        internal string DisplayName;
        internal string MetadataPath;
        internal string WorkspaceDirectory;
        internal DateTime? DownloadedAtUtc;

        internal LocalCloudDownload(string packageId, string languageRoot)
        {
            PackageId = packageId;
            LanguageRoot = languageRoot;
            Language = Path.GetFileName(languageRoot);
            Identity = Language + "/" + PackageId;
        }
    }

    internal sealed class LocalCloudDeleteResult
    {
        public int DeletedDownloads { get; internal set; }
        public int ChangedFiles { get; internal set; }
        public List<string> Errors { get; } = new List<string>();
        internal readonly Dictionary<string, HashSet<string>> DeletedEntriesByLanguage =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, Dictionary<string, HashSet<string>>> RuntimeClearKeys =
            new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.OrdinalIgnoreCase);
    }

    public static partial class AutoTranslatorScanner
    {
        private const string LocalCloudMetadataSuffix = "_ATC_Meta.json";

        internal static List<LocalCloudDownload> FindLocalCloudDownloads(IReadOnlyDictionary<string, string> names,
            string targetLanguage = null, ISet<string> packageKeys = null)
        {
            string packRoot = GetLocalPackPath();
            string languages = Path.Combine(packRoot, "Languages");
            var result = new List<LocalCloudDownload>();
            if (!Directory.Exists(languages) || packageKeys?.Count == 0) return result;

            string workspaceRoot = Path.Combine(packRoot, "Upload_Workspace");
            var workspaces = (Directory.Exists(workspaceRoot) ? Directory.EnumerateDirectories(workspaceRoot)
                : Enumerable.Empty<string>()).ToLookup(path => TranslationLoadOrderPolicy.NormalizePackageId(Path.GetFileName(path)),
                    StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> roots = targetLanguage == null
                ? Directory.EnumerateDirectories(languages)
                : new[] { Path.Combine(languages, targetLanguage) };
            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                var downloads = new Dictionary<string, LocalCloudDownload>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in Directory.EnumerateFiles(root, "*" + LocalCloudMetadataSuffix))
                {
                    string fileName = Path.GetFileName(path);
                    string packageKey = fileName.Substring(0, fileName.Length - LocalCloudMetadataSuffix.Length);
                    if (packageKeys != null && !packageKeys.Contains(packageKey)) continue;

                    LocalModMeta meta;
                    try { meta = JsonConvert.DeserializeObject<LocalModMeta>(File.ReadAllText(path)); }
                    catch (Exception ex)
                    {
                        Log.Warning($"[AutoTranslationCore] Could not read cloud download metadata {path}: {ex.Message}");
                        continue;
                    }
                    if (meta == null || (!meta.DownloadedAtUtc.HasValue && string.IsNullOrWhiteSpace(meta.OriginalRecordId)))
                        continue;

                    string workspace = workspaces[packageKey].FirstOrDefault();
                    string language = Path.GetFileName(root);
                    string packageId = string.Equals(TranslationLoadOrderPolicy.NormalizePackageId(meta.PackageId),
                        packageKey, StringComparison.OrdinalIgnoreCase) ? meta.PackageId :
                        Path.GetFileName(workspace) ?? ReadLegacyCloudPackageId(meta, packageKey, language);
                    downloads[packageKey] = new LocalCloudDownload(packageId, root)
                    {
                        DisplayName = meta.ModName,
                        MetadataPath = path,
                        DownloadedAtUtc = meta.DownloadedAtUtc,
                        WorkspaceDirectory = workspace != null ? Path.Combine(workspace, language) : null
                    };
                }

                string provenance = Path.Combine(root, "ATC_Provenance");
                if (Directory.Exists(provenance))
                {
                    foreach (string path in Directory.EnumerateFiles(provenance, "*.json"))
                    {
                        string packageKey = Path.GetFileNameWithoutExtension(path);
                        if (downloads.ContainsKey(packageKey) || (packageKeys != null && !packageKeys.Contains(packageKey)))
                            continue;
                        string packageId = ReadCloudOrigins(path).Values.FirstOrDefault(entry =>
                            IsCloudOrigin(entry) && string.Equals(TranslationLoadOrderPolicy.NormalizePackageId(entry.SourcePackageId),
                                packageKey, StringComparison.OrdinalIgnoreCase))?.SourcePackageId;
                        if (!string.IsNullOrWhiteSpace(packageId))
                            downloads[packageKey] = new LocalCloudDownload(packageId, root);
                    }
                }

                foreach (LocalCloudDownload download in downloads.Values)
                {
                    if (names != null && names.TryGetValue(download.PackageId, out string name)) download.DisplayName = name;
                    if (string.IsNullOrWhiteSpace(download.DisplayName)) download.DisplayName = download.PackageId;
                    Dictionary<string, TranslationProvenanceEntry> origins = ReadCloudOrigins(
                        GetProvenancePath(root, download.PackageId));
                    if (FindCloudDownloadFiles(download, origins).Any(file => HasCloudDownloadEntries(download, file, origins)))
                        result.Add(download);
                }
            }
            return result;
        }

        private static string ReadLegacyCloudPackageId(LocalModMeta meta, string packageKey, string language)
        {
            string record = meta.OriginalRecordId ?? string.Empty;
            int split = record.LastIndexOf("_" + language + "_", StringComparison.OrdinalIgnoreCase);
            if (split > 0)
            {
                string packageId = record.Substring(0, split);
                if (string.Equals(TranslationLoadOrderPolicy.NormalizePackageId(packageId), packageKey,
                    StringComparison.OrdinalIgnoreCase)) return packageId;
            }
            return packageKey;
        }

        private static Dictionary<string, TranslationProvenanceEntry> ReadCloudOrigins(string path)
        {
            lock (TranslationXmlAtomicFileStore.GetFileLock(path))
                return new Dictionary<string, TranslationProvenanceEntry>(LoadProvenanceIndex(path), StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> FindCloudDownloadFiles(LocalCloudDownload download,
            Dictionary<string, TranslationProvenanceEntry> origins)
        {
            // The active XML path is the key. Older downloads may also have a matching archive copy in the upload workspace.
            var files = new Dictionary<string, string>(WorkflowPath.Comparer);
            foreach (string relative in origins.Where(entry => IsCloudOrigin(entry.Value))
                .Select(entry => entry.Key.Split('|')[0]).Distinct(WorkflowPath.Comparer))
            {
                if (CloudDownloadedFileScope.TryResolveXml(download.LanguageRoot,
                    Path.Combine(download.LanguageRoot, relative), out string file))
                    files[file] = null;
            }

            if ((!download.DownloadedAtUtc.HasValue || origins.Count == 0) && Directory.Exists(download.WorkspaceDirectory))
            {
                foreach (string copy in Directory.EnumerateFiles(download.WorkspaceDirectory, "*.xml", SearchOption.AllDirectories))
                {
                    string relative = GetRelativeTranslationPath(download.WorkspaceDirectory, copy);
                    if (CloudDownloadedFileScope.TryResolveXml(download.LanguageRoot,
                        Path.Combine(download.LanguageRoot, relative), out string file))
                        files[file] = copy;
                }
            }
            return files;
        }

        private static bool HasCloudDownloadEntries(LocalCloudDownload download, KeyValuePair<string, string> file,
            Dictionary<string, TranslationProvenanceEntry> origins)
        {
            // Leave unreadable known files visible so a deletion attempt can report the actual file error.
            if (!TryParseXmlFileToDict(file.Key, out Dictionary<string, string> values)) return true;
            string relative = GetRelativeTranslationPath(download.LanguageRoot, file.Key);
            Dictionary<string, string> archive = LoadXmlFileToDict(file.Value);
            return values.Any(entry => IsDownloadedValue(origins, archive, relative, entry.Key, entry.Value));
        }

        private static bool IsDownloadedValue(Dictionary<string, TranslationProvenanceEntry> origins,
            Dictionary<string, string> archive, string relative, string key, string value)
        {
            if (origins.TryGetValue(relative + "|" + key, out TranslationProvenanceEntry origin))
            {
                if (IsCloudOrigin(origin)) return HashMatches(origin, value);
                if (!string.Equals(origin?.SourceKind, ProvenanceKindUnknownLegacy, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return archive.TryGetValue(key, out string archived) && string.Equals(value, archived, StringComparison.Ordinal);
        }

        internal static LocalCloudDeleteResult DeleteLocalCloudDownloads(IList<LocalCloudDownload> downloads,
            string activeLanguage, CancellationToken cancellationToken)
        {
            var result = new LocalCloudDeleteResult();
            string packRoot = GetLocalPackPath();
            string languages = Path.Combine(packRoot, "Languages");
            foreach (LocalCloudDownload download in downloads)
            {
                if (cancellationToken.IsCancellationRequested) break;
                try
                {
                    string indexPath = GetProvenancePath(download.LanguageRoot, download.PackageId);
                    Dictionary<string, TranslationProvenanceEntry> origins = ReadCloudOrigins(indexPath);
                    int before = result.ChangedFiles;
                    int previousErrors = result.Errors.Count;
                    var removedOrigins = new List<string>();
                    foreach (KeyValuePair<string, string> file in FindCloudDownloadFiles(download, origins))
                    {
                        try
                        {
                            List<string> keys = DeleteDownloadedXmlEntries(download, file, origins);
                            if (keys.Count == 0) continue;
                            result.ChangedFiles++;
                            string relative = GetRelativeTranslationPath(download.LanguageRoot, file.Key);
                            removedOrigins.AddRange(keys.Select(key => relative + "|" + key));
                            if (!result.DeletedEntriesByLanguage.TryGetValue(download.Language, out var deletedEntries))
                            {
                                deletedEntries = new HashSet<string>(StringComparer.Ordinal);
                                result.DeletedEntriesByLanguage.Add(download.Language, deletedEntries);
                            }
                            string packRelative = GetRelativeTranslationPath(packRoot, file.Key);
                            foreach (string key in keys) deletedEntries.Add(TranslationFileIndexResult.CreateKey(packRelative, key));
                            NotifyTranslationFileChanged(file.Key);
                            if (!TryGetRuntimeClearBucket(languages, file.Key, activeLanguage, out string bucket)) continue;
                            if (!result.RuntimeClearKeys.TryGetValue(download.PackageId, out var clearKeys))
                            {
                                clearKeys = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                                result.RuntimeClearKeys.Add(download.PackageId, clearKeys);
                            }
                            foreach (string key in keys) AddClearKey(clearKeys, bucket, key);
                        }
                        catch (Exception ex)
                        {
                            AddCloudDeleteError(result, download, Path.GetFileName(file.Key) + " · " + ex.Message);
                        }
                    }

                    RemoveDeletedCloudOrigins(download, indexPath, removedOrigins);
                    if (result.Errors.Count == previousErrors)
                    {
                        RemoveLiveDownloadMetadata(download);
                        if (result.ChangedFiles > before) result.DeletedDownloads++;
                    }
                }
                catch (Exception ex) { AddCloudDeleteError(result, download, ex.Message); }
            }
            if (result.ChangedFiles > 0) QueueLocalTranslationDeleteRefresh(writeSettings: false);
            return result;
        }

        private static void AddCloudDeleteError(LocalCloudDeleteResult result, LocalCloudDownload download, string error)
        {
            string detail = $"{download.DisplayName} ({download.Language}) · {error}";
            result.Errors.Add(detail);
            Log.Warning("[AutoTranslationCore] Local cloud translation deletion: " + detail);
        }

        private static void RemoveLiveDownloadMetadata(LocalCloudDownload download)
        {
            if (download.MetadataPath == null || !File.Exists(download.MetadataPath)) return;
            if (Directory.Exists(download.WorkspaceDirectory))
            {
                // The contribution preview also uses this metadata for the separate draft.
                string draftMetadata = Path.Combine(download.WorkspaceDirectory, Path.GetFileName(download.MetadataPath));
                if (!File.Exists(draftMetadata)) File.Copy(download.MetadataPath, draftMetadata);
            }
            File.Delete(download.MetadataPath);
            Interlocked.Increment(ref _translationFilesRevision);
        }

        private static List<string> DeleteDownloadedXmlEntries(LocalCloudDownload download, KeyValuePair<string, string> file,
            Dictionary<string, TranslationProvenanceEntry> origins)
        {
            var removed = new List<string>();
            lock (TranslationXmlAtomicFileStore.GetFileLock(file.Key))
            {
                if (!File.Exists(file.Key)) return removed;
                XDocument document = XDocument.Load(file.Key, LoadOptions.PreserveWhitespace);
                if (document.Root?.Name != "LanguageData")
                    throw new InvalidDataException("Expected a LanguageData document.");

                string relative = GetRelativeTranslationPath(download.LanguageRoot, file.Key);
                bool defInjected = TranslationXmlDictionaryParser.IsDefInjectedPath(relative);
                Dictionary<string, string> archive = LoadXmlFileToDict(file.Value);
                foreach (XElement entry in document.Root.Elements().ToList())
                {
                    var kept = new List<KeyValuePair<string, string>>();
                    int previous = removed.Count;
                    TranslationXmlDictionaryParser.ReadEntry(entry, defInjected, (key, value) =>
                    {
                        string normalized = TranslationXmlDictionaryParser.NormalizeDefInjectedValue(value.Value);
                        if (IsDownloadedValue(origins, archive, relative, key, normalized)) removed.Add(key);
                        else kept.Add(new KeyValuePair<string, string>(key, value.Value));
                    });
                    if (previous == removed.Count) continue;
                    // Flatten only a partially removed list, keeping each surviving entry at its original index.
                    foreach (var item in kept)
                        entry.AddBeforeSelf(TranslationXmlDictionaryParser.CreateOutputEntry(item.Key, item.Value, defInjected));
                    entry.Remove();
                }

                if (removed.Count == 0) return removed;
                if (document.Root.HasElements) TranslationXmlAtomicFileStore.Save(file.Key, stream => document.Save(stream));
                else File.Delete(file.Key);
                return removed;
            }
        }

        private static void RemoveDeletedCloudOrigins(LocalCloudDownload download, string indexPath, List<string> removed)
        {
            if (removed.Count == 0 || !File.Exists(indexPath)) return;
            lock (TranslationXmlAtomicFileStore.GetFileLock(indexPath))
            {
                var index = new Dictionary<string, TranslationProvenanceEntry>(LoadProvenanceIndex(indexPath),
                    StringComparer.OrdinalIgnoreCase);
                bool changed = false;
                foreach (string key in removed)
                    if (index.TryGetValue(key, out TranslationProvenanceEntry origin) && IsCloudOrigin(origin))
                        changed |= index.Remove(key);
                if (changed) SaveProvenanceIndex(indexPath, download.LanguageRoot, download.PackageId, index);
            }
        }
    }
}
