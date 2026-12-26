using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DLS.Description;
using DLS.Game;
using UnityEngine;

namespace DLS.SaveSystem
{
        public class ProjectBackupInfo
        {
                public string Name;
                public DateTime Time;
                public string DisplayTime => Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        // Copies of a project taken while it is open. They stay on this computer, outside the project
        // folder, so bundles and the cloud never include them. The newest MaxBackups are kept.
        public static class ProjectBackups
        {
                public const int MaxBackups = 10;
                public const int DefaultIntervalMinutes = AppSettings.DefaultBackupIntervalMinutes;
                public static readonly int[] IntervalMinutesOptions = AppSettings.BackupIntervalMinutesOptions;

                static readonly string[] SkippedFolders = { "Exports", "Deleted Chips" };
                static readonly string[] SkippedFiles = { "Cloud.json" };

                static string Root => Path.Combine(SavePaths.AllData, "Backups");
                static string GetFolder(string projectName) => SavePaths.CombineContained(Root, projectName);
                static string BackupPath(string projectName, string backupName) => SavePaths.CombineContained(GetFolder(projectName), backupName);

                public static int ClampInterval(int minutes)
                {
                        if (Array.IndexOf(IntervalMinutesOptions, minutes) >= 0) return minutes;
                        return DefaultIntervalMinutes;
                }

                public static ProjectBackupInfo[] List(string projectName)
                {
                        try
                        {
                                string folder = GetFolder(projectName);
                                if (!Directory.Exists(folder)) return Array.Empty<ProjectBackupInfo>();

                                List<ProjectBackupInfo> backups = new();
                                foreach (string path in Directory.GetDirectories(folder))
                                {
                                        string name = Path.GetFileName(path);
                                        if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                                        if (!TryParseBackup(name, out DateTime time, out _)) continue;
                                        backups.Add(new ProjectBackupInfo { Name = name, Time = time });
                                }

                                return backups.OrderByDescending(b => b.Time).ThenByDescending(b => BackupSequence(b.Name)).ToArray();
                        }
                        catch (Exception e)
                        {
                                Debug.LogWarning("Project backups: " + e.Message);
                                return Array.Empty<ProjectBackupInfo>();
                        }
                }

                public static bool BackupIfChanged(string projectName, DateTime? time = null)
                {
                        try
                        {
                                string source = SavePaths.GetProjectPath(projectName);
                                if (!Directory.Exists(source)) return false;

                                string stamp = ComputeStamp(source);
                                ProjectBackupInfo[] existing = List(projectName);
                                if (existing.Length > 0 && ReadStamp(BackupPath(projectName, existing[0].Name)) == stamp) return false;
                                return Backup(projectName, time, stamp);
                        }
                        catch (Exception e)
                        {
                                Debug.LogWarning("Project backups: " + e.Message);
                                return false;
                        }
                }

                public static bool Backup(string projectName, DateTime? time = null)
                {
                        try
                        {
                                string source = SavePaths.GetProjectPath(projectName);
                                if (!Directory.Exists(source)) return false;
                                return Backup(projectName, time, ComputeStamp(source));
                        }
                        catch (Exception e)
                        {
                                Debug.LogWarning("Project backups: " + e.Message);
                                return false;
                        }
                }

                static bool Backup(string projectName, DateTime? time, string stamp)
                {
                        string source = SavePaths.GetProjectPath(projectName);
                        string folder = GetFolder(projectName);
                        Directory.CreateDirectory(folder);

                        DateTime created = time ?? DateTime.Now;
                        string baseName = created.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                        string backupName = baseName;
                        for (int i = 2; Directory.Exists(Path.Combine(folder, backupName)); i++) backupName = baseName + "-" + i;

                        string staging = Path.Combine(folder, ".backup-" + Guid.NewGuid().ToString("N"));
                        try
                        {
                                CopyProject(source, staging);
                                File.WriteAllText(Path.Combine(staging, ".stamp"), stamp);
                                Directory.Move(staging, Path.Combine(folder, backupName));
                        }
                        catch
                        {
                                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                                throw;
                        }

                        Prune(folder);
                        return true;
                }

                public static bool Restore(string projectName, string backupName, out string error)
                {
                        error = string.Empty;
                        string backup;
                        try
                        {
                                backup = BackupPath(projectName, backupName);
                        }
                        catch (Exception e)
                        {
                                error = e.Message;
                                return false;
                        }

                        if (!Directory.Exists(backup))
                        {
                                error = "Backup not found.";
                                return false;
                        }

                        string folder = GetFolder(projectName);
                        string current = SavePaths.GetProjectPath(projectName);
                        string staging = Path.Combine(folder, ".restore-" + Guid.NewGuid().ToString("N"));
                        string old = Path.Combine(folder, ".old-" + Guid.NewGuid().ToString("N"));
                        try
                        {
                                CopyProject(backup, staging);
                                KeepLocalFiles(current, staging);

                                // The state being replaced is kept too, so a restore can be undone.
                                if (Directory.Exists(current)) BackupIfChanged(projectName);

                                if (Directory.Exists(current)) Directory.Move(current, old);
                                try
                                {
                                        Directory.Move(staging, current);
                                }
                                catch
                                {
                                        if (Directory.Exists(old)) Directory.Move(old, current);
                                        throw;
                                }

                                if (Directory.Exists(old)) Directory.Delete(old, true);
                                WebStorage.MarkDirty();
                                return true;
                        }
                        catch (Exception e)
                        {
                                error = e.Message;
                                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                                return false;
                        }
                }

                public static void RenameProject(string oldName, string newName)
                {
                        try
                        {
                                if (string.Equals(oldName, newName, StringComparison.Ordinal)) return;
                                string oldFolder = GetFolder(oldName);
                                if (!Directory.Exists(oldFolder)) return;
                                string newFolder = GetFolder(newName);
                                if (Directory.Exists(newFolder)) Directory.Delete(newFolder, true);
                                Directory.CreateDirectory(Root);
                                string temporary = oldFolder + ".rename-" + Guid.NewGuid().ToString("N");
                                Directory.Move(oldFolder, temporary);
                                Directory.Move(temporary, newFolder);
                        }
                        catch (Exception e)
                        {
                                Debug.LogWarning("Project backups: " + e.Message);
                        }
                }

                public static void DeleteProject(string projectName)
                {
                        try
                        {
                                string folder = GetFolder(projectName);
                                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                        }
                        catch (Exception e)
                        {
                                Debug.LogWarning("Project backups: " + e.Message);
                        }
                }

                // ---- While a project is open ----

                static string activeProject;
                static float nextBackupTime;

                public static void Update(Project project, AppSettings settings)
                {
                        if (project == null || string.IsNullOrEmpty(project.description.ProjectName)) return;
                        if (settings.AutoBackupsDisabled) return;

                        string name = project.description.ProjectName;
                        int minutes = ClampInterval(settings.BackupIntervalMinutes);
                        if (!string.Equals(activeProject, name, StringComparison.Ordinal))
                        {
                                activeProject = name;
                                nextBackupTime = Time.unscaledTime + minutes * 60f;
                                return;
                        }

                        if (Time.unscaledTime < nextBackupTime) return;
                        nextBackupTime = Time.unscaledTime + minutes * 60f;
                        BackupIfChanged(name);
                }

                public static void OnProjectClosed() => activeProject = null;

                // ---- Files ----

                static void Prune(string folder)
                {
                        string[] directories = Directory.GetDirectories(folder)
                                .Select(path => (path, name: Path.GetFileName(path)))
                                .Where(entry => !entry.name.StartsWith(".", StringComparison.Ordinal) && TryParseBackup(entry.name, out _, out _))
                                .OrderByDescending(entry => TryParseBackup(entry.name, out DateTime time, out _) ? time : default)
                                .ThenByDescending(entry => BackupSequence(entry.name))
                                .Select(entry => entry.path)
                                .ToArray();

                        for (int i = MaxBackups; i < directories.Length; i++)
                        {
                                try
                                {
                                        Directory.Delete(directories[i], true);
                                }
                                catch (Exception e)
                                {
                                        Debug.LogWarning("Project backups: " + e.Message);
                                }
                        }
                }

                static bool TryParseBackup(string name, out DateTime time, out int sequence)
                {
                        time = default;
                        sequence = 1;
                        if (name.Length < 15 || !DateTime.TryParseExact(name.Substring(0, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return false;
                        if (name.Length == 15) return true;
                        if (name.Length > 16 && name[15] == '-' && int.TryParse(name.Substring(16), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed > 1)
                        {
                                sequence = parsed;
                                return true;
                        }

                        return false;
                }

                static int BackupSequence(string name) => TryParseBackup(name, out _, out int sequence) ? sequence : 0;

                static string ReadStamp(string backupFolder)
                {
                        string path = Path.Combine(backupFolder, ".stamp");
                        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
                }

                static string ComputeStamp(string source)
                {
                        StringBuilder stamp = new();
                        foreach (string relative in RelativeFiles(source).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                        {
                                if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => SkippedFolders.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;
                                string name = Path.GetFileName(relative);
                                if (SkippedFiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                                if (relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".bak.next", StringComparison.OrdinalIgnoreCase)) continue;

                                FileInfo file = new(Path.Combine(source, relative));
                                stamp.Append(relative).Append('|').Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('\n');
                        }

                        return stamp.ToString();
                }

                static IEnumerable<string> RelativeFiles(string folder)
                {
                        foreach (string file in Directory.GetFiles(folder)) yield return Path.GetFileName(file);
                        foreach (string directory in Directory.GetDirectories(folder))
                        {
                                string name = Path.GetFileName(directory);
                                if (SkippedFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                                foreach (string inside in RelativeFiles(directory)) yield return Path.Combine(name, inside);
                        }
                }

                static void CopyProject(string source, string destination)
                {
                        Directory.CreateDirectory(destination);
                        foreach (string file in Directory.GetFiles(source))
                        {
                                string name = Path.GetFileName(file);
                                if (SkippedFiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bak.next", StringComparison.OrdinalIgnoreCase)) continue;
                                File.Copy(file, Path.Combine(destination, name));
                        }

                        foreach (string directory in Directory.GetDirectories(source))
                        {
                                string name = Path.GetFileName(directory);
                                if (SkippedFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                                CopyProject(directory, Path.Combine(destination, name));
                        }
                }

                static void KeepLocalFiles(string current, string staging)
                {
                        if (!Directory.Exists(current)) return;
                        foreach (string folder in SkippedFolders)
                        {
                                string from = Path.Combine(current, folder);
                                if (!Directory.Exists(from)) continue;
                                SaveUtils.CopyDirectory(from, Path.Combine(staging, folder), true);
                        }

                        string cloud = Path.Combine(current, CloudLink.FileName);
                        string cloudTarget = Path.Combine(staging, CloudLink.FileName);
                        if (File.Exists(cloud)) File.Copy(cloud, cloudTarget, true);
                        else if (File.Exists(cloudTarget)) File.Delete(cloudTarget);
                }
        }
}
