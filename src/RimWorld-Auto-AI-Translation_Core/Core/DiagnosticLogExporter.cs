using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Verse;
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace AutoTranslator_Core
{
    internal static class DiagnosticLogExporter
    {
        internal sealed class Snapshot
        {
            internal string Desktop;
            internal string PackRoot;
            internal string SaveRoot;
            internal string PlayerLog;
            internal string Report;
            internal string GameMessages;
            internal string ModMessages;
            internal string[] Secrets;
            internal string[] AssemblyFiles;
        }

        internal static Snapshot Capture()
        {
            var snapshot = new Snapshot
            {
                Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                SaveRoot = GenFilePaths.SaveDataFolderPath,
                PackRoot = AutoTranslatorScanner.GetLocalPackPath(),
                PlayerLog = Application.consoleLogPath
            };
            var secrets = new List<string>();
            foreach (ApiKeyConfig config in AutoTranslatorMod.Settings?.ApiConfigs ?? new List<ApiKeyConfig>())
            {
                if (config == null) continue;
                secrets.Add(config.Key);
                secrets.Add(CleanCredential(config.Key));
                secrets.Add(config.LibreTranslateKey);
                secrets.Add(CleanCredential(config.LibreTranslateKey));
                secrets.Add(config.lastFetchedKey);
                secrets.Add(CleanCredential(config.lastFetchedKey));
                // Custom URLs may embed a token in a query or user-info component.
                if (Uri.TryCreate(config.CustomBaseUrl, UriKind.Absolute, out Uri uri))
                {
                    if (!string.IsNullOrEmpty(uri.UserInfo)) secrets.Add(uri.UserInfo);
                    foreach (string pair in uri.Query.TrimStart('?').Split('&'))
                    {
                        int equals = pair.IndexOf('=');
                        if (equals > 0 && Regex.IsMatch(pair.Substring(0, equals),
                                "key|token|secret|password|auth", RegexOptions.IgnoreCase))
                            secrets.Add(Uri.UnescapeDataString(pair.Substring(equals + 1)));
                    }
                }
            }
            secrets.Add(AutoTranslatorMod.Settings?.CloudAdminToken);
            snapshot.Secrets = secrets.Where(s => !string.IsNullOrEmpty(s))
                .SelectMany(s => new[] { s, s.Trim() }).Where(s => !string.IsNullOrEmpty(s))
                .SelectMany(s => new[] { s, Uri.EscapeDataString(s), s.Replace("\\", "\\\\").Replace("\"", "\\\"") })
                .Distinct().OrderByDescending(s => s.Length).ToArray();
            var report = new StringBuilder();
            report.AppendLine("Auto Translation Core diagnostic logs");
            report.AppendLine("Mod version " + AutoTranslatorMod.BuildVersion);
            report.AppendLine("Exported: " + DateTimeOffset.Now.ToString("o"));
            report.AppendLine("Game: " + Application.version);
            report.AppendLine("Platform: " + Application.platform);
            report.AppendLine("Runtime: " + Environment.Version);
            report.AppendLine("Mod root: " + AutoTranslatorMod.CoreModRoot);
            report.AppendLine("Save data: " + snapshot.SaveRoot);
            report.AppendLine("Player log: " + snapshot.PlayerLog);
            report.AppendLine("ATC data: " + snapshot.PackRoot);
            report.AppendLine();
            report.AppendLine("Loaded mods (load order):");
            foreach (ModContentPack mod in LoadedModManager.RunningModsListForReading)
                report.AppendLine(mod.PackageId + " | " + mod.Name + " | " + mod.RootDir);
            report.AppendLine();
            report.AppendLine("Relevant loaded assemblies:");
            var files = new List<string>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (name != "RimWorld_Auto_AI_Translation_Core" && name != "Newtonsoft.Json" &&
                    name != "Mono.Cecil" && name != "0Harmony" && name != "System.Data.SQLite") continue;
                try
                {
                    string location = assembly.IsDynamic ? "(dynamic)" : assembly.Location;
                    report.AppendLine(assembly.FullName + " | " + location + " | MVID " + assembly.ManifestModule.ModuleVersionId);
                    if (File.Exists(location)) files.Add(location);
                }
                catch (Exception error) { report.AppendLine(name + " | " + error.GetType().Name); }
            }
            snapshot.AssemblyFiles = files.Distinct().ToArray();
            snapshot.Report = report.ToString();
            lock (AutoTranslatorSettings.logLock)
            {
                snapshot.ModMessages = "Mod version " + AutoTranslatorMod.BuildVersion +
                    "\n\n=== Runtime ===\n" + string.Join("\n", AutoTranslatorSettings.RuntimeLogs) +
                    "\n\n=== Warnings ===\n" + string.Join("\n", AutoTranslatorSettings.WarningLogs) +
                    "\n\n=== Errors ===\n" + string.Join("\n", AutoTranslatorSettings.ErrorLogs);
            }
            // Includes stacks retained by the game's log window, even if the file
            // writer has not yet flushed them. This is a snapshot, not a log drain.
            try
            {
                snapshot.GameMessages = string.Join("\n\n", Log.Messages.Select(message =>
                    message.ToString() + "\n" + message.StackTrace));
            }
            catch (Exception error) { snapshot.GameMessages = "Snapshot unavailable: " + error.GetType().Name; }
            return snapshot;
        }

        internal static string Export(Snapshot snapshot)
        {
            if (string.IsNullOrEmpty(snapshot.Desktop) || !Directory.Exists(snapshot.Desktop))
                throw new DirectoryNotFoundException("Desktop directory unavailable.");
            string name = "ATC_Logs_" + AutoTranslatorMod.BuildVersion + "_" +
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string finalPath = Path.Combine(snapshot.Desktop, name + ".zip");
            string partialPath = finalPath + ".partial";
            var report = new StringBuilder(snapshot.Report);
            Func<string, string> redact = text => Redact(text, snapshot.Secrets);
            try
            {
                using (var output = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write))
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    WriteText(zip, "ATC/Current-session.txt", snapshot.ModMessages, redact);
                    WriteText(zip, "Game/Log-window.txt", snapshot.GameMessages, redact);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string[] roots = new[] {
                        string.IsNullOrEmpty(snapshot.PlayerLog) ? null : Path.GetDirectoryName(snapshot.PlayerLog),
                        snapshot.SaveRoot }
                        .Where(p => !string.IsNullOrEmpty(p)).Distinct().ToArray();
                    AddFile(zip, snapshot.PlayerLog, "Game/Current/" + SafeName(snapshot.PlayerLog), seen, report, redact);
                    for (int i = 0; i < roots.Length; i++)
                    {
                        foreach (string logName in new[] { "Player.log", "Player-prev.log", "output_log.txt" })
                            AddFile(zip, Path.Combine(roots[i], logName), "Game/Location" + i + "/" + logName,
                                seen, report, redact);
                        AddDirectory(zip, Path.Combine(roots[i], "Logs"), "Game/Location" + i + "/Logs",
                            "*.log", false, seen, report, redact);
                    }
                    AddFile(zip, Path.Combine(snapshot.PackRoot, "AutoTranslation_Log.txt"),
                        "ATC/AutoTranslation_Log.txt", seen, report, redact);
                    AddDirectory(zip, Path.Combine(snapshot.PackRoot, "Diagnostics", "ModelResponses"),
                        "ATC/ModelResponses", "*.txt", true, seen, report, redact);
                    report.AppendLine();
                    report.AppendLine("SHA-256 of relevant loaded assemblies (binaries are not included):");
                    foreach (string path in snapshot.AssemblyFiles)
                    {
                        try
                        {
                            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            using (var hash = SHA256.Create())
                                report.AppendLine(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") + " | " + path);
                        }
                        catch (Exception error) { report.AppendLine(path + " | " + error.GetType().Name); }
                    }
                    report.AppendLine();
                    report.AppendLine("Files are snapshots taken during export. Active logs may still be growing.");
                    report.AppendLine("Missing/unreadable files are listed above. An exported ZIP does not imply an error-free game.");
                    report.AppendLine("Configured credentials and common token fields are redacted from export copies.");
                    WriteText(zip, "Report.txt", report.ToString(), redact);
                }
                File.Move(partialPath, finalPath);
                return finalPath;
            }
            catch
            {
                try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
                throw;
            }
        }

        private static void AddDirectory(ZipArchive zip, string directory, string entryRoot, string pattern,
            bool recursive, HashSet<string> seen, StringBuilder report, Func<string, string> redact)
        {
            if (!Directory.Exists(directory)) { report.AppendLine("Not present: " + directory); return; }
            try
            {
                foreach (string path in Directory.GetFiles(directory, pattern,
                    recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                    AddFile(zip, path, entryRoot + "/" + path.Substring(directory.Length + 1).Replace('\\', '/'),
                        seen, report, redact);
            }
            catch (Exception error) { report.AppendLine("Cannot list: " + directory + " | " + error.GetType().Name); }
        }

        private static void AddFile(ZipArchive zip, string path, string entryName, HashSet<string> seen,
            StringBuilder report, Func<string, string> redact)
        {
            if (string.IsNullOrEmpty(path)) { report.AppendLine("Player log path unavailable."); return; }
            if (!seen.Add(Path.GetFullPath(path))) return;
            if (!File.Exists(path)) { report.AppendLine("Not present: " + path); return; }
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var bounded = new SnapshotReadStream(file))
                using (var reader = new StreamReader(bounded, Encoding.UTF8, true))
                using (var writer = new StreamWriter(zip.CreateEntry(entryName, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) writer.WriteLine(redact(line));
                }
                report.AppendLine("Included: " + path + " -> " + entryName);
            }
            catch (Exception error)
            {
                // Other files remain useful even when a game or another mod holds
                // one log exclusively. Partial entries are explicitly reported.
                report.AppendLine("Unreadable or incomplete: " + path + " | " + error.GetType().Name);
            }
        }

        private static string SafeName(string path) => string.IsNullOrEmpty(path) ? "Player.log" : Path.GetFileName(path);

        // Match API-key normalization without initializing the model-request class.
        private static string CleanCredential(string value) => new string((value ?? string.Empty)
            .Where(c => !char.IsWhiteSpace(c) && c >= 32 && c <= 126).ToArray());

        private static void WriteText(ZipArchive zip, string entry, string value, Func<string, string> redact)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(entry, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                writer.Write(redact(value ?? string.Empty));
        }

        private static string Redact(string value, string[] secrets)
        {
            foreach (string secret in secrets) value = value.Replace(secret, "[REDACTED]");
            value = Regex.Replace(value, @"(?i)(\b(?:Bearer|Basic)\s+)[^\s""'<>]+", "$1[REDACTED]");
            value = Regex.Replace(value,
                @"(?i)(\b(?:api[_-]?key|x-api-key|access[_-]?token|refresh[_-]?token|secret[_-]?key|password|cloudadmintoken|authorization)\b[""']?\s*[:=]\s*[""']?)[^\s""'&,<>]+",
                "$1[REDACTED]");
            value = Regex.Replace(value, @"\bsk-[A-Za-z0-9_-]{8,}", "[REDACTED]");
            return value;
        }

        // Freeze each source's byte length so export finishes even while the game
        // is appending logs. No copying/truncating of the live log is required.
        private sealed class SnapshotReadStream : Stream
        {
            private readonly Stream source;
            private long remaining;
            internal SnapshotReadStream(Stream source) { this.source = source; remaining = source.Length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = source.Read(buffer, offset, (int)Math.Min(count, remaining));
                remaining -= read;
                return read;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
