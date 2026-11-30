using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoTranslator_Core.TranslationPolicy;
using Verse;

namespace AutoTranslator_Core.Workflow.Analysis
{
    internal sealed class WorkflowDefXmlScope
    {
        internal IReadOnlyList<string> Files { get; private set; }
        internal int LoadOrder { get; private set; }
        internal string Fingerprint { get; private set; }
        internal Lazy<DefXmlInheritanceResolver.Index> ParentIndex { get; private set; }
        internal Func<string, string, bool> Applies { get; private set; }

        private sealed class LoadedMod
        {
            internal string Root;
            internal string PackageId;
            internal string PlayerFacingPackageId;
            internal string[] ContentRoots;
        }

        internal static async Task AttachAsync(
            IList<ModAnalysisTarget> targets, CancellationToken cancellationToken)
        {
            if (targets.Count == 0) return;
            var captured = new TaskCompletionSource<(List<LoadedMod> Mods, string[] DuplicateListFields)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ATC_Dispatcher.RunOnMainThread(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    List<LoadedMod> mods = LoadedModManager.RunningModsListForReading
                        .Where(mod => mod != null)
                        .OrderBy(mod => mod.loadOrder)
                        .Select(mod => new LoadedMod
                        {
                            Root = NormalizePath(mod.RootDir),
                            PackageId = mod.PackageId,
                            PlayerFacingPackageId = mod.PackageIdPlayerFacing,
                            ContentRoots = mod.foldersToLoadDescendingOrder?.Select(NormalizePath).ToArray()
                        }).ToList();
                    captured.SetResult((mods,
                        XmlInheritance.allowDuplicateNodesFieldNames?.ToArray() ?? Array.Empty<string>()));
                }
                catch (OperationCanceledException) { captured.SetCanceled(); }
                catch (Exception ex) { captured.SetException(ex); }
            });
            var loaded = await captured.Task;
            await Task.Run(() => AttachScopes(
                targets, loaded.Mods, loaded.DuplicateListFields, cancellationToken), cancellationToken);
        }

        private static void AttachScopes(
            IList<ModAnalysisTarget> targets,
            List<LoadedMod> loaded,
            string[] duplicateListFields,
            CancellationToken cancellationToken)
        {
            var selected = targets.ToLookup(
                target => NormalizePath(target.Snapshot.RootPath), WorkflowPath.Comparer);
            int lastSelected = loaded.FindLastIndex(mod => selected.Contains(mod.Root));
            if (lastSelected < 0) return;

            var activeIds = new HashSet<string>(loaded
                .SelectMany(mod => new[] { mod.PackageId, mod.PlayerFacingPackageId })
                .Where(id => !string.IsNullOrEmpty(id)), StringComparer.OrdinalIgnoreCase);
            bool AppliesToLoadedMods(string all, string any)
            {
                return (all == null || all.Split(',').All(id => activeIds.Contains(id.Trim()))) &&
                       (any == null || any.Split(',').Any(id => activeIds.Contains(id.Trim())));
            }

            var filesByLoadOrder = new List<List<string>>();
            var parentIndex = new Lazy<DefXmlInheritanceResolver.Index>(() =>
            {
                var index = new DefXmlInheritanceResolver.Index(duplicateListFields);
                for (int order = 0; order < filesByLoadOrder.Count; order++)
                    TranslationPolicyXmlScanner.AddNamedDefs(
                        index, filesByLoadOrder[order], order, AppliesToLoadedMods, cancellationToken,
                        warning => AutoTranslatorSettings.AddDebugLog("Def inheritance: " + warning));
                return index;
            });
            string fingerprint = WorkflowIdentity.HashText(string.Join("\n",
                activeIds.Select(id => id.ToLowerInvariant()).OrderBy(id => id, StringComparer.Ordinal)) +
                "\nlist-fields=" + string.Join("|", duplicateListFields.OrderBy(field => field, StringComparer.Ordinal)));
            for (int order = 0; order <= lastSelected; order++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LoadedMod mod = loaded[order];
                List<string> files = FindEffectiveDefFiles(mod.ContentRoots, cancellationToken);
                filesByLoadOrder.Add(files);
                fingerprint = IncludeModFiles(fingerprint, mod, files, cancellationToken);
                if (mod.ContentRoots == null) continue;
                foreach (ModAnalysisTarget target in selected[mod.Root])
                {
                    target.DefXmlScope = new WorkflowDefXmlScope
                    {
                        Files = files,
                        LoadOrder = order,
                        Fingerprint = files.Count == 0 ? string.Empty : fingerprint,
                        ParentIndex = parentIndex,
                        Applies = AppliesToLoadedMods
                    };
                }
            }
        }

        private static List<string> FindEffectiveDefFiles(
            IEnumerable<string> contentRoots, CancellationToken cancellationToken)
        {
            var files = new List<string>();
            var selectedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (string root in contentRoots ?? Array.Empty<string>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(root)) continue;
                string defs = Path.Combine(root, "Defs");
                if (!Directory.Exists(defs)) continue;
                foreach (string file in Directory.EnumerateFiles(defs, "*.xml", SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Path.GetFileName(file).StartsWith(".", StringComparison.Ordinal)) continue;
                    string relative = file.Substring(defs.Length + 1).Replace('\\', '/');
                    // The game searches higher-priority content roots first.
                    if (selectedPaths.Add(relative)) files.Add(file);
                }
            }
            return files;
        }

        private static string IncludeModFiles(
            string previous, LoadedMod mod, List<string> files, CancellationToken cancellationToken)
        {
            var input = new StringBuilder(previous).Append('\n').Append(mod.PackageId).Append('\n')
                .Append(mod.Root).Append('\n').Append(string.Join("\n", mod.ContentRoots ?? Array.Empty<string>()));
            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(file);
                input.Append('\n').Append(file);
                if (info.Exists)
                    input.Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
            }
            return WorkflowIdentity.HashText(input.ToString());
        }

        private static string NormalizePath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
