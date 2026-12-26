using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DLS.SaveSystem
{
	public static class SavePaths
	{
		const bool UseBuildPathInEditor = false;

		// Sandwired keeps its data in its own folder inside Unity's persistentDataPath
		// (on Android, the app's package folder itself).
		const string DataFolderName = "Sandwired";

		public const string ProjectFileName = "ProjectDescription.json";
		static readonly string persistentRoot = Application.persistentDataPath;
		public static readonly string dataPath_Build = Application.platform == RuntimePlatform.Android
			? persistentRoot
			: Path.Combine(persistentRoot, DataFolderName);
		static readonly string dataPath_Editor = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "TestData");
		public static readonly string AllData = Application.isEditor && !UseBuildPathInEditor ? dataPath_Editor : dataPath_Build;

		// Path to save folder for all projects
		public static readonly string ProjectsPath = Path.Combine(AllData, "Projects");
		public static readonly string DeletedProjectsPath = Path.Combine(AllData, "Deleted Projects");
		public static readonly string AppSettingsPath = Path.Combine(AllData, "AppSettings.json");

		public static void EnsureDirectoryExists(string directoryPath) => Directory.CreateDirectory(directoryPath);

		static readonly string[] DataDirectories = { "Projects", "Deleted Projects" };
		static readonly string[] DataFiles = { "AppSettings.json", "AppSettings.json.bak" };

		// Folders where earlier versions kept their data, the most likely first:
		// - JANGS (this app's name until 1.1.0) ran under the company and product name "JANGS"
		//   and saved into a "JANGS" folder there (in the browser, next to ours);
		// - Rewired (an even older name) saved into a "Rewired" folder next to ours;
		// - on desktop, Rewired ran under the original Digital Logic Sim's company and product
		//   name, first in a "Rewired" subfolder, before that in the original app's own folder;
		// - in the browser, Unity keeps each page address in its own /idbfs/<hash> folder, and
		//   the page moved when the project was renamed, so look at the site's other pages too.
		public static List<string> LegacyDataFolders(string persistentRoot, RuntimePlatform platform)
		{
			List<string> folders = new() { Path.Combine(persistentRoot, "JANGS"), Path.Combine(persistentRoot, "Rewired") };
			string parent = Path.GetDirectoryName(persistentRoot);
			string unityRoot = parent == null ? null : Path.GetDirectoryName(parent);
			if (platform != RuntimePlatform.WebGLPlayer && unityRoot != null)
			{
				folders.Insert(0, Path.Combine(unityRoot, "JANGS", "JANGS", "JANGS"));
			}

			if (platform == RuntimePlatform.WebGLPlayer)
			{
				if (parent != null && Directory.Exists(parent))
				{
					folders.AddRange(Directory.GetDirectories(parent)
						.Where(dir => !string.Equals(dir, persistentRoot, StringComparison.Ordinal))
						.SelectMany(dir => new[] { Path.Combine(dir, "JANGS"), Path.Combine(dir, "Rewired") })
						.Where(HasSaveData)
						.OrderByDescending(LastSaveTime));
				}
			}
			else
			{
				if (unityRoot != null)
				{
					string original = Path.Combine(unityRoot, "SebastianLague", "Digital-Logic-Sim");
					folders.Add(Path.Combine(original, "Rewired"));
					folders.Add(original);
				}
			}

			folders.Add(persistentRoot);
			return folders;
		}

		public static bool HasSaveData(string folder) =>
			Directory.Exists(folder) && (File.Exists(Path.Combine(folder, "AppSettings.json")) || DataDirectories.Any(name => Directory.Exists(Path.Combine(folder, name))));

		static DateTime LastSaveTime(string folder)
		{
			string settings = Path.Combine(folder, "AppSettings.json");
			return File.Exists(settings) ? File.GetLastWriteTimeUtc(settings) : Directory.GetLastWriteTimeUtc(folder);
		}

		// On the first launch after an update, copy (never move) the data of an earlier
		// version into Sandwired's folder, so players keep their projects and settings and
		// the old folder stays as it was.
		public static void MigrateLegacyDataIfNeeded()
		{
			if (Application.isEditor && !UseBuildPathInEditor) return;
			if (string.Equals(AllData, persistentRoot, StringComparison.Ordinal)) return;
			if (Directory.Exists(AllData)) return;

			try
			{
				string source = LegacyDataFolders(persistentRoot, Application.platform).FirstOrDefault(HasSaveData);
				if (source == null) return;
				CopySaveData(source, AllData);
				WebStorage.MarkDirty();
				Debug.Log($"Copied existing save data from {source} into {AllData}");
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not copy existing save data into the Sandwired data folder: " + e.Message);
			}
		}

		// Copies into a staging folder first, so an interrupted copy is retried on the next
		// launch instead of leaving a partial data folder behind.
		public static void CopySaveData(string source, string target)
		{
			string stagingPath = target + "_migrating";
			if (Directory.Exists(stagingPath)) Directory.Delete(stagingPath, true);
			Directory.CreateDirectory(stagingPath);

			foreach (string name in DataDirectories)
			{
				string from = Path.Combine(source, name);
				if (Directory.Exists(from)) SaveUtils.CopyDirectory(from, Path.Combine(stagingPath, name), true);
			}

			foreach (string fileName in DataFiles)
			{
				string from = Path.Combine(source, fileName);
				if (File.Exists(from)) File.Copy(from, Path.Combine(stagingPath, fileName));
			}

			Directory.Move(stagingPath, target);
		}

		// ---- Path to save folder for a specific project ----
		public static string GetProjectPath(string projectName) => CombineContained(ProjectsPath, projectName);
		public static string GetDeletedProjectPath(string projectName) => CombineContained(DeletedProjectsPath, projectName);
		public static string GetChipsPath(string projectName) => Path.Combine(GetProjectPath(projectName), "Chips");
		public static string GetDeletedChipsPath(string projectName) => Path.Combine(GetProjectPath(projectName), "Deleted Chips");
		public static string GetProjectDescriptionPath(string projectName) => Path.Combine(GetProjectPath(projectName), ProjectFileName);
		public static string GetProjectChipPath(string projectName, string chipName) => CombineContained(GetChipsPath(projectName), chipName + ".json");
		public static string GetExportsPath(string projectName) => Path.Combine(GetProjectPath(projectName), "Exports");
		public static string GetChipTestsPath(string projectName, string chipName) => CombineContained(Path.Combine(GetProjectPath(projectName), "Chip Tests"), chipName + ".json");

		// Project and chip names come from JSON files that users share. Never let such a
		// name (e.g. "..\\..\\x") resolve to a path outside the directory it belongs to.
		public static string CombineContained(string directory, string name)
		{
			if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
			{
				throw new InvalidDataException("Invalid save name: " + name);
			}

			string path = Path.Combine(directory, name);
			string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			string fullPath = Path.GetFullPath(path);
			if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || fullPath.Length == root.Length)
			{
				throw new InvalidDataException("Save name resolves outside its folder: " + name);
			}

			return path;
		}
	}
}
