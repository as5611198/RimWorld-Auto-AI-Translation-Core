using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using Verse;

namespace AutoTranslator_Core
{
    public static partial class AutoTranslatorScanner
    {
        private static readonly object TranslationIndexCacheLock = new object();
        private static readonly Dictionary<string, XmlParseCacheEntry> XmlParseCache =
            new Dictionary<string, XmlParseCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, XmlFileListCacheEntry> XmlFileListCache =
            new Dictionary<string, XmlFileListCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ModPathIndexCacheEntry> ModPathIndexCache =
            new Dictionary<string, ModPathIndexCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, LanguageFolderResolveCacheEntry> LanguageFolderResolveCache =
            new Dictionary<string, LanguageFolderResolveCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private static int _translationFilesRevision;

        internal static int TranslationFilesRevision => Volatile.Read(ref _translationFilesRevision);

        private class XmlParseCacheEntry
        {
            public long Length;
            public long LastWriteTicks;
            public bool ParseFailed;
            public Dictionary<string, string> Data;
        }

        private class XmlFileListCacheEntry
        {
            public string Fingerprint;
            public List<string> Files;
        }

        private class ModPathIndexCacheEntry
        {
            public string Key;
            public List<string> EffectiveLangPaths;
            public List<string> TranslationPatchLangPaths;
            public List<string> EffectiveDefsPaths;
        }

        private class LanguageFolderResolveCacheEntry
        {
            public long LastWriteTicks;
            public List<string> Matches;
        }

        private static Dictionary<string, string> LoadRawXmlFileToDictCached(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return new Dictionary<string, string>();
            }

            string fullPath = NormalizeCachePath(filePath);
            FileInfo info;
            try
            {
                info = new FileInfo(fullPath);
            }
            catch
            {
                return new Dictionary<string, string>();
            }

            lock (TranslationIndexCacheLock)
            {
                if (XmlParseCache.TryGetValue(fullPath, out XmlParseCacheEntry cached) &&
                    cached.Length == info.Length &&
                    cached.LastWriteTicks == info.LastWriteTimeUtc.Ticks)
                {
                    return cached.ParseFailed || cached.Data == null
                        ? new Dictionary<string, string>()
                        : new Dictionary<string, string>(cached.Data);
                }
            }

            bool parsed = TryParseXmlFileToDict(fullPath, out Dictionary<string, string> parsedData);
            lock (TranslationIndexCacheLock)
            {
                XmlParseCache[fullPath] = new XmlParseCacheEntry
                {
                    Length = info.Length,
                    LastWriteTicks = info.LastWriteTimeUtc.Ticks,
                    ParseFailed = !parsed,
                    Data = parsed ? new Dictionary<string, string>(parsedData) : new Dictionary<string, string>()
                };
            }

            return parsed ? parsedData : new Dictionary<string, string>();
        }

        private static bool TryParseXmlFileToDict(string filePath, out Dictionary<string, string> dict)
        {
            dict = new Dictionary<string, string>();

            try
            {
                XmlReaderSettings settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                XmlDocument doc = new XmlDocument { XmlResolver = null };
                using (XmlReader reader = XmlReader.Create(filePath, settings))
                {
                    doc.Load(reader);
                }
                if (doc.DocumentElement == null ||
                    !doc.DocumentElement.Name.Equals("LanguageData", StringComparison.Ordinal))
                {
                    return false;
                }

                dict = TranslationXmlDictionaryParser.Parse(
                    doc.DocumentElement, TranslationXmlDictionaryParser.IsDefInjectedPath(filePath));

                return true;
            }
            catch
            {
                dict.Clear();
                return false;
            }
        }

        internal static bool TryLoadRawXmlFileToDict(
            string filePath,
            out Dictionary<string, string> dict)
        {
            dict = new Dictionary<string, string>();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

            try
            {
                return TryParseXmlFileToDict(NormalizeCachePath(filePath), out dict);
            }
            catch
            {
                dict.Clear();
                return false;
            }
        }

        internal static void SeedWorkflowTranslationXmlCache(
            string filePath,
            IEnumerable<KeyValuePair<string, string>> entries)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
            string fullPath;
            FileInfo info;
            try
            {
                fullPath = NormalizeCachePath(filePath);
                info = new FileInfo(fullPath);
            }
            catch
            {
                return;
            }

            Dictionary<string, string> data = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> entry in
                     entries ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                if (string.IsNullOrWhiteSpace(entry.Key)) continue;
                data[entry.Key] = entry.Value ?? string.Empty;
            }
            lock (TranslationIndexCacheLock)
            {
                XmlParseCache[fullPath] = new XmlParseCacheEntry
                {
                    Length = info.Length,
                    LastWriteTicks = info.LastWriteTimeUtc.Ticks,
                    ParseFailed = false,
                    Data = data
                };
            }
        }

        public static void NotifyTranslationFileChanged(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            Interlocked.Increment(ref _translationFilesRevision);
            NotifyEarlyStartupInputsChanged();

            InvalidateXmlFileCache(filePath);
            InvalidateXmlFileListCachesForChangedPath(filePath);
            InvalidateLanguageFolderResolveCachesForChangedPath(filePath);
            ResetKeyedMemoryDropStamp();
            InvalidateGlobalTranslationDatabaseCache();
        }

        public static void NotifyTranslationFilesChanged(string rootPath)
        {
            Interlocked.Increment(ref _translationFilesRevision);
            NotifyEarlyStartupInputsChanged();
            if (string.IsNullOrEmpty(rootPath))
            {
                ResetKeyedMemoryDropStamp();
                InvalidateGlobalTranslationDatabaseCache();
                return;
            }

            InvalidateXmlCachesUnder(rootPath);
            InvalidateXmlFileListCachesForChangedPath(rootPath);
            InvalidateLanguageFolderResolveCachesForChangedPath(rootPath);
            ResetKeyedMemoryDropStamp();
            InvalidateGlobalTranslationDatabaseCache();
        }

        public static List<string> GetXmlFilesForTranslationCache(string path, SearchOption searchOption)
        {
            return GetXmlFilesCached(path, searchOption);
        }

        private static void InvalidateXmlFileCache(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;

            string fullPath = NormalizeCachePath(filePath);
            lock (TranslationIndexCacheLock)
            {
                XmlParseCache.Remove(fullPath);
            }
        }

        private static void InvalidateXmlCachesUnder(string rootPath)
        {
            if (string.IsNullOrEmpty(rootPath)) return;

            string fullRoot = NormalizeCachePath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            lock (TranslationIndexCacheLock)
            {
                foreach (string key in XmlParseCache.Keys.Where(k => k.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    XmlParseCache.Remove(key);
                }
            }
        }

        private static List<string> GetXmlFilesCached(string path, SearchOption searchOption,
            TranslationFileOrderSnapshot order = null)
        {
            List<string> files = new List<string>();
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return files;

            string fullPath = NormalizeCachePath(path);
            string cacheKey = fullPath + "|" + searchOption;
            string fingerprint = BuildDirectoryListingFingerprint(fullPath, searchOption);

            lock (TranslationIndexCacheLock)
            {
                if (XmlFileListCache.TryGetValue(cacheKey, out XmlFileListCacheEntry cached) &&
                    string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    List<string> existingFiles = cached.Files.Where(File.Exists).ToList();
                    if (existingFiles.Count == cached.Files.Count)
                    {
                        return ApplyTranslationFileLoadOrder(fullPath, existingFiles, order);
                    }

                    XmlFileListCache.Remove(cacheKey);
                }
            }

            try
            {
                files = ApplyTranslationFileLoadOrder(
                    fullPath,
                    Directory.GetFiles(fullPath, "*.xml", searchOption), order);
            }
            catch
            {
                files = new List<string>();
            }

            lock (TranslationIndexCacheLock)
            {
                XmlFileListCache[cacheKey] = new XmlFileListCacheEntry
                {
                    Fingerprint = fingerprint,
                    Files = new List<string>(files)
                };
            }

            return files;
        }

        private static void InvalidateXmlFileListCachesForChangedPath(string changedPath)
        {
            if (string.IsNullOrEmpty(changedPath)) return;

            string fullChanged = NormalizeCachePath(changedPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(fullChanged)) return;

            string parentPath = fullChanged;
            try
            {
                string parent = Path.GetDirectoryName(fullChanged);
                if (!string.IsNullOrEmpty(parent)) parentPath = NormalizeCachePath(parent);
            }
            catch { }

            lock (TranslationIndexCacheLock)
            {
                foreach (string key in XmlFileListCache.Keys.ToList())
                {
                    string root = key;
                    int separator = key.LastIndexOf('|');
                    if (separator > 0) root = key.Substring(0, separator);

                    string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (IsSameOrAncestorPath(normalizedRoot, fullChanged) ||
                        IsSameOrAncestorPath(normalizedRoot, parentPath) ||
                        IsSameOrAncestorPath(fullChanged, normalizedRoot))
                    {
                        XmlFileListCache.Remove(key);
                    }
                }
            }
        }

        private static void InvalidateLanguageFolderResolveCachesForChangedPath(string changedPath)
        {
            if (string.IsNullOrEmpty(changedPath)) return;

            string fullChanged = NormalizeCachePath(changedPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(fullChanged)) return;

            lock (TranslationIndexCacheLock)
            {
                foreach (string key in LanguageFolderResolveCache.Keys.ToList())
                {
                    string root = key;
                    int separator = key.LastIndexOf('|');
                    if (separator > 0) root = key.Substring(0, separator);

                    string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (IsSameOrAncestorPath(normalizedRoot, fullChanged) ||
                        IsSameOrAncestorPath(fullChanged, normalizedRoot))
                    {
                        LanguageFolderResolveCache.Remove(key);
                    }
                }
            }
        }

        private static void ResetKeyedMemoryDropStamp()
        {
            lock (_memoryDropStampLock)
            {
                _lastKeyedMemoryDropStamp = null;
                _lastFullMemoryDropStamp = null;
            }
        }

        private static ModPathIndexCacheEntry GetModPathIndex(ModMetaData mod)
        {
            if (mod == null || mod.RootDir == null)
            {
                return new ModPathIndexCacheEntry
                {
                    Key = "",
                    EffectiveLangPaths = new List<string>(),
                    TranslationPatchLangPaths = new List<string>(),
                    EffectiveDefsPaths = new List<string>()
                };
            }

            return GetModPathIndex(mod.PackageId, mod.RootDir.FullName);
        }

        private static ModPathIndexCacheEntry GetModPathIndex(string packageId, string rootDir)
        {
            bool includeForcedPaths = AutoTranslatorMod.Settings != null &&
                AutoTranslatorMod.Settings.IsForceTranslationEnabled(packageId);
            return GetModPathIndex(packageId, rootDir, includeForcedPaths);
        }

        private static ModPathIndexCacheEntry GetModPathIndex(
            string packageId,
            string rootDir,
            bool includeForcedPaths)
        {
            if (string.IsNullOrWhiteSpace(rootDir))
            {
                return new ModPathIndexCacheEntry
                {
                    Key = "",
                    EffectiveLangPaths = new List<string>(),
                    TranslationPatchLangPaths = new List<string>(),
                    EffectiveDefsPaths = new List<string>()
                };
            }

            string normalizedRoot = NormalizeCachePath(rootDir);
            bool usedRunningModRoots;
            List<string> contentRoots = ResolveContentRootsForScanning(
                packageId,
                normalizedRoot,
                out usedRunningModRoots);
            string cacheId = (packageId ?? "") + "|" + normalizedRoot + "|forced=" + includeForcedPaths;
            string key = BuildModPathIndexKey(
                packageId,
                normalizedRoot,
                includeForcedPaths,
                usedRunningModRoots,
                contentRoots);

            lock (TranslationIndexCacheLock)
            {
                if (ModPathIndexCache.TryGetValue(cacheId, out ModPathIndexCacheEntry cached) &&
                    string.Equals(cached.Key, key, StringComparison.Ordinal))
                {
                    return new ModPathIndexCacheEntry
                    {
                        Key = cached.Key,
                        EffectiveLangPaths = new List<string>(cached.EffectiveLangPaths),
                        TranslationPatchLangPaths = new List<string>(cached.TranslationPatchLangPaths),
                        EffectiveDefsPaths = new List<string>(cached.EffectiveDefsPaths)
                    };
                }
            }

            List<string> effectiveLangPaths = BuildEffectiveLangPathsUncached(
                normalizedRoot,
                contentRoots,
                includeForcedPaths);
            var discoveredLangPaths = new List<string>();
            AddLanguageRootsFrom(normalizedRoot, normalizedRoot, discoveredLangPaths, true);
            List<string> inactiveContentRoots = GetInactiveManifestContentRoots(normalizedRoot, contentRoots);
            // Translation patches may use custom folders, but a different version's Languages is not a fallback.
            List<string> translationPatchLangPaths = effectiveLangPaths.Concat(discoveredLangPaths.Where(path =>
                    IsInEligibleContentBranch(normalizedRoot, path, contentRoots, inactiveContentRoots)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            ModPathIndexCacheEntry entry = new ModPathIndexCacheEntry
            {
                Key = key,
                EffectiveLangPaths = effectiveLangPaths,
                TranslationPatchLangPaths = translationPatchLangPaths,
                EffectiveDefsPaths = BuildEffectiveDefsPathsUncached(
                    normalizedRoot,
                    contentRoots,
                    includeForcedPaths)
            };

            lock (TranslationIndexCacheLock)
            {
                ModPathIndexCache[cacheId] = new ModPathIndexCacheEntry
                {
                    Key = entry.Key,
                    EffectiveLangPaths = new List<string>(entry.EffectiveLangPaths),
                    TranslationPatchLangPaths = new List<string>(entry.TranslationPatchLangPaths),
                    EffectiveDefsPaths = new List<string>(entry.EffectiveDefsPaths)
                };
            }

            return entry;
        }

        private static string BuildModPathIndexKey(ModMetaData mod)
        {
            bool includeForcedPaths = AutoTranslatorMod.Settings != null &&
                AutoTranslatorMod.Settings.IsForceTranslationEnabled(mod.PackageId);
            bool usedRunningModRoots;
            List<string> contentRoots = ResolveContentRootsForScanning(
                mod.PackageId,
                mod.RootDir.FullName,
                out usedRunningModRoots);
            return BuildModPathIndexKey(
                mod.PackageId,
                mod.RootDir.FullName,
                includeForcedPaths,
                usedRunningModRoots,
                contentRoots);
        }

        private static string BuildModPathIndexKey(
            string packageId,
            string rootDir,
            bool includeForcedPaths,
            bool usedRunningModRoots,
            List<string> contentRoots)
        {
            string root = NormalizeCachePath(rootDir);
            string loadFoldersPath = Path.Combine(root, "LoadFolders.xml");
            string loadFoldersSig = BuildFileSignature(loadFoldersPath);
            long rootTicks = Directory.Exists(root) ? Directory.GetLastWriteTimeUtc(root).Ticks : 0L;
            string rootsSignature = string.Join(";", contentRoots ?? new List<string>());
            return CurrentRimWorldVersion + "|" + (packageId ?? "") + "|" + root + "|" + rootTicks +
                   "|" + loadFoldersSig + "|running=" + usedRunningModRoots +
                   "|forced=" + includeForcedPaths + "|roots=" + rootsSignature;
        }

        private static List<string> BuildEffectiveLangPathsUncached(ModMetaData mod)
        {
            return mod == null || mod.RootDir == null
                ? new List<string>()
                : BuildEffectiveLangPathsUncached(mod.RootDir.FullName);
        }

        private static List<string> BuildEffectiveLangPathsUncached(string rootDir)
        {
            if (string.IsNullOrWhiteSpace(rootDir)) return new List<string>();
            bool usedRunningModRoots;
            List<string> contentRoots = ResolveContentRootsForScanning("", rootDir, out usedRunningModRoots);
            return BuildEffectiveLangPathsUncached(rootDir, contentRoots, false);
        }

        private static List<string> BuildEffectiveLangPathsUncached(
            string rootDir,
            List<string> contentRoots,
            bool includeForcedPaths)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrWhiteSpace(rootDir)) return result;

            foreach (string root in contentRoots ?? new List<string>())
            {
                AddDirectLanguageRoot(root, result);
            }

            if (includeForcedPaths)
            {
                result.AddRange(GetForceTranslationCandidateLangPaths(rootDir));
            }

            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<string> BuildEffectiveDefsPathsUncached(ModMetaData mod)
        {
            return mod == null || mod.RootDir == null
                ? new List<string>()
                : BuildEffectiveDefsPathsUncached(mod.RootDir.FullName);
        }

        private static List<string> BuildEffectiveDefsPathsUncached(string rootDir)
        {
            if (string.IsNullOrWhiteSpace(rootDir)) return new List<string>();
            bool usedRunningModRoots;
            List<string> contentRoots = ResolveContentRootsForScanning("", rootDir, out usedRunningModRoots);
            return BuildEffectiveDefsPathsUncached(rootDir, contentRoots, false);
        }

        private static List<string> BuildEffectiveDefsPathsUncached(
            string rootDir,
            List<string> contentRoots,
            bool includeForcedPaths)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrWhiteSpace(rootDir)) return result;

            foreach (string root in contentRoots ?? new List<string>())
            {
                AddDirectDefsRoot(root, result);
            }

            if (includeForcedPaths)
            {
                result.AddRange(GetForceTranslationCandidateDefsPaths(rootDir));
            }

            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<string> ResolveLanguageFoldersCached(string langRoot, string folderName)
        {
            List<string> matches = new List<string>();
            if (string.IsNullOrEmpty(langRoot) || string.IsNullOrEmpty(folderName) || !Directory.Exists(langRoot)) return matches;

            string fullRoot = NormalizeCachePath(langRoot);
            string cacheKey = fullRoot + "|" + folderName;
            long ticks = 0L;
            try
            {
                ticks = Directory.GetLastWriteTimeUtc(fullRoot).Ticks;
            }
            catch { }

            lock (TranslationIndexCacheLock)
            {
                if (LanguageFolderResolveCache.TryGetValue(cacheKey, out LanguageFolderResolveCacheEntry cached) &&
                    cached.LastWriteTicks == ticks)
                {
                    return new List<string>(cached.Matches);
                }
            }

            string direct = Path.Combine(fullRoot, folderName);
            if (Directory.Exists(direct)) matches.Add(direct);

            try
            {
                foreach (string dir in Directory.GetDirectories(fullRoot))
                {
                    if (IsLanguageFolderMatch(Path.GetFileName(dir), folderName) &&
                        !matches.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    {
                        matches.Add(dir);
                    }
                }
            }
            catch { }

            lock (TranslationIndexCacheLock)
            {
                LanguageFolderResolveCache[cacheKey] = new LanguageFolderResolveCacheEntry
                {
                    LastWriteTicks = ticks,
                    Matches = new List<string>(matches)
                };
            }

            return matches;
        }

        private static string BuildXmlTreeFingerprint(string rootPath)
        {
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath)) return "missing";

            unchecked
            {
                long count = 0L;
                long totalLength = 0L;
                long latestTicks = 0L;
                long hash = 1469598103934665603L;

                try
                {
                    foreach (string file in GetXmlFilesCached(rootPath, SearchOption.AllDirectories))
                    {
                        FileInfo info;
                        try
                        {
                            info = new FileInfo(file);
                        }
                        catch
                        {
                            continue;
                        }

                        count++;
                        totalLength += info.Length;
                        latestTicks = Math.Max(latestTicks, info.LastWriteTimeUtc.Ticks);

                        string normalized = NormalizeCachePath(file);
                        hash = (hash ^ StringComparer.OrdinalIgnoreCase.GetHashCode(normalized)) * 1099511628211L;
                        hash = (hash ^ info.Length) * 1099511628211L;
                        hash = (hash ^ info.LastWriteTimeUtc.Ticks) * 1099511628211L;
                    }
                }
                catch { }

                return count + ":" + totalLength + ":" + latestTicks + ":" + hash;
            }
        }

        private static string BuildDirectoryListingFingerprint(string rootPath, SearchOption searchOption)
        {
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath)) return "missing";

            unchecked
            {
                long count = 0L;
                long latestTicks = 0L;
                long hash = 1469598103934665603L;

                Action<string> addDirectory = dir =>
                {
                    try
                    {
                        DirectoryInfo info = new DirectoryInfo(dir);
                        count++;
                        latestTicks = Math.Max(latestTicks, info.LastWriteTimeUtc.Ticks);

                        string normalized = NormalizeCachePath(dir);
                        hash = (hash ^ StringComparer.OrdinalIgnoreCase.GetHashCode(normalized)) * 1099511628211L;
                        hash = (hash ^ info.LastWriteTimeUtc.Ticks) * 1099511628211L;
                    }
                    catch { }
                };

                try
                {
                    addDirectory(rootPath);
                    if (searchOption == SearchOption.AllDirectories)
                    {
                        foreach (string dir in Directory.GetDirectories(rootPath, "*", SearchOption.AllDirectories))
                        {
                            addDirectory(dir);
                        }
                    }
                }
                catch { }

                return searchOption + ":" + count + ":" + latestTicks + ":" + hash;
            }
        }

        private static string BuildFileSignature(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return "missing";

            try
            {
                FileInfo info = new FileInfo(filePath);
                return info.Length + ":" + info.LastWriteTimeUtc.Ticks;
            }
            catch
            {
                return "missing";
            }
        }

        private static string NormalizeCachePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }

        private static bool IsSameOrAncestorPath(string ancestor, string path)
        {
            if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(path)) return false;

            string normalizedAncestor = ancestor.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedPath = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(normalizedAncestor, normalizedPath, StringComparison.OrdinalIgnoreCase)) return true;

            normalizedAncestor += Path.DirectorySeparatorChar;
            return normalizedPath.StartsWith(normalizedAncestor, StringComparison.OrdinalIgnoreCase);
        }
    }
}
