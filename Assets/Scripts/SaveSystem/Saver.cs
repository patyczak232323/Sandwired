using System;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;

namespace DLS.SaveSystem
{
	public static class Saver
	{
		public static void SaveAppSettings(AppSettings settings)
		{
			string data = Serializer.SerializeAppSettings(settings);
			WriteToFile(data, SavePaths.AppSettingsPath);
		}

		// updateSaveTime is false when Sandwired rewrites a closed project on the user's
		// behalf (e.g. a global chip rename), so the project list keeps its real order.
		public static void SaveProjectDescription(ProjectDescription projectDescription, bool updateSaveTime = true)
		{
			if (updateSaveTime) projectDescription.LastSaveTime = DateTime.Now;
			projectDescription.DLSVersion_LastSaved = Main.DLSVersion.ToString();
			projectDescription.DLSVersion_EarliestCompatible = Main.DLSVersion_EarliestCompatible.ToString();

			string data = Serializer.SerializeProjectDescription(projectDescription);
			WriteToFile(data, SavePaths.GetProjectDescriptionPath(projectDescription.ProjectName));
		}

		public static void RenameProject(string nameOld, string nameNew)
		{
			WebStorage.MarkDirty();
			ProjectDescription desc = Loader.LoadProjectDescription(nameOld);
			desc.ProjectName = nameNew;

			string sourcePath = SavePaths.GetProjectPath(nameOld);
			string destinationPath = SavePaths.GetProjectPath(nameNew);
			MoveDirectorySupportingCaseOnlyRename(sourcePath, destinationPath);
			SaveProjectDescription(desc);
			RecoveryFile.Move(nameOld, nameNew);
		}

		// Moves a project to a new name without reading it, so a damaged project can be moved too.
		// The loader takes a project's name from its folder.
		public static void MoveProjectFolder(string nameOld, string nameNew)
		{
			WebStorage.MarkDirty();
			MoveDirectorySupportingCaseOnlyRename(SavePaths.GetProjectPath(nameOld), SavePaths.GetProjectPath(nameNew));
			RecoveryFile.Move(nameOld, nameNew);
		}

		public static void DuplicateProject(string nameOriginal, string nameDuplicate)
		{
			WebStorage.MarkDirty();
			SaveUtils.CopyDirectory(SavePaths.GetProjectPath(nameOriginal), SavePaths.GetProjectPath(nameDuplicate), true);
			CloudLink.Remove(nameDuplicate); // the copy is a project of its own
			ProjectDescription descNew = Loader.LoadProjectDescription(nameDuplicate);
			descNew.ProjectName = nameDuplicate;
			SaveProjectDescription(descNew);
		}

		public static void SaveChip(ChipDescription chipDescription, string projectName)
		{
			string serializedDescription = CreateSerializedChipDescription(chipDescription);
			WriteToFile(serializedDescription, GetChipFilePath(chipDescription.Name, projectName));
		}

		public static void SaveGlobalChip(ChipDescription chipDescription)
		{
			string serializedDescription = CreateSerializedChipDescription(chipDescription);
			WriteToFile(serializedDescription, SavePaths.GetGlobalChipPath(chipDescription.Name));
		}

		public static void SaveChip(ChipDescription chipDescription, string projectName, bool global)
		{
			if (global) SaveGlobalChip(chipDescription);
			else SaveChip(chipDescription, projectName);
		}

		public static void RenameChip(string oldName, ChipDescription chipDescription, string projectName)
		{
			RenameChip(oldName, chipDescription, projectName, false, false);
		}

		public static void RenameChip(string oldName, ChipDescription chipDescription, string projectName, bool wasGlobal, bool makeGlobal)
		{
			string oldPath = wasGlobal ? SavePaths.GetGlobalChipPath(oldName) : GetChipFilePath(oldName, projectName);
			string newPath = makeGlobal ? SavePaths.GetGlobalChipPath(chipDescription.Name) : GetChipFilePath(chipDescription.Name, projectName);
			string serializedDescription = CreateSerializedChipDescription(chipDescription);

			// A case-only rename maps to the same path on Windows/macOS. First update
			// the contents safely, then use a temporary name to make the casing stick.
			if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
			{
				WriteToFile(serializedDescription, oldPath);
				if (!string.Equals(oldPath, newPath, StringComparison.Ordinal))
				{
					MoveFileSupportingCaseOnlyRename(oldPath, newPath);
					if (File.Exists(oldPath + ".bak"))
					{
						MoveFileSupportingCaseOnlyRename(oldPath + ".bak", newPath + ".bak");
					}
				}

				return;
			}

			// Write the new file before removing the old one, so a failed save never
			// destroys the last usable copy.
			WriteToFile(serializedDescription, newPath);
			if (File.Exists(oldPath)) File.Delete(oldPath);
			// Global chips are discovered by enumerating both primaries and backups.
			// Leaving the old backup behind would resurrect a renamed/demoted chip.
			if (wasGlobal && File.Exists(oldPath + ".bak")) File.Delete(oldPath + ".bak");
		}


		// Recorded truth-table tests live next to the project, keyed by chip name, so they
		// never change the chip file format. Global chips keep tests per project.
		public static void SaveChipTests(ChipTestSuite suite, string projectName)
		{
			WriteToFile(Serializer.SerializeChipTestSuite(suite), SavePaths.GetChipTestsPath(projectName, suite.ChipName));
		}

		public static void DeleteChipTests(string chipName, string projectName)
		{
			WebStorage.MarkDirty();
			string path = SavePaths.GetChipTestsPath(projectName, chipName);
			if (File.Exists(path)) File.Delete(path);
			if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
			if (File.Exists(path + ".bak.next")) File.Delete(path + ".bak.next");
		}

		public static void RenameChipTests(string oldName, string newName, string projectName)
		{
			ChipTestSuite suite = Loader.LoadChipTests(projectName, oldName);
			if (suite == null) return;

			suite.ChipName = newName;
			string oldPath = SavePaths.GetChipTestsPath(projectName, oldName);
			string newPath = SavePaths.GetChipTestsPath(projectName, newName);

			// As with chips: a case-only rename is the same file on Windows/macOS but a different
			// one on Linux/Android, so update the file in place and then fix its casing.
			if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
			{
				WriteToFile(Serializer.SerializeChipTestSuite(suite), oldPath);
				MoveFileSupportingCaseOnlyRename(oldPath, newPath);
				if (File.Exists(oldPath + ".bak")) MoveFileSupportingCaseOnlyRename(oldPath + ".bak", newPath + ".bak");
				return;
			}

			SaveChipTests(suite, projectName);
			DeleteChipTests(oldName, projectName);
		}


		public static ChipDescription CloneChipDescription(ChipDescription desc)
		{
			if (desc == null) return null;
			return Serializer.DeserializeChipDescription(Serializer.SerializeChipDescription(desc));
		}


		public static string CreateSerializedChipDescription(ChipDescription chipDescription) => Serializer.SerializeChipDescription(chipDescription);


		// Delete chip save file, with option to keep backup in a DeletedChips folder.
		public static void DeleteChip(string chipName, string projectName, bool backupInDeletedFolder = true)
		{
			WebStorage.MarkDirty();
			string filePath = GetChipFilePath(chipName, projectName);
			if (!File.Exists(filePath)) return;
			if (backupInDeletedFolder)
			{
				string deletedChipDirectoryPath = SavePaths.GetDeletedChipsPath(projectName);
				string deletedFilePath = SaveUtils.EnsureUniqueFileName(Path.Combine(deletedChipDirectoryPath, chipName + ".json"));
				SavePaths.EnsureDirectoryExists(Path.GetDirectoryName(deletedFilePath));
				File.Move(filePath, deletedFilePath);
			}
			else
			{
				File.Delete(filePath);
			}

			// A stale backup would otherwise be "recovered" into a future chip that reuses this name.
			if (File.Exists(filePath + ".bak")) File.Delete(filePath + ".bak");
		}

		public static void DeleteGlobalChip(string chipName, bool backupInDeletedFolder = true)
		{
			WebStorage.MarkDirty();
			string filePath = SavePaths.GetGlobalChipPath(chipName);
			string backupPath = filePath + ".bak";
			bool primaryExists = File.Exists(filePath);
			bool backupExists = File.Exists(backupPath);
			if (!primaryExists && !backupExists) return;

			if (backupInDeletedFolder)
			{
				SavePaths.EnsureDirectoryExists(SavePaths.DeletedGlobalChipsPath);
				string deletedPath = SaveUtils.EnsureUniqueFileName(Path.Combine(SavePaths.DeletedGlobalChipsPath, chipName + ".json"));
				File.Move(primaryExists ? filePath : backupPath, deletedPath);
			}
			else if (primaryExists) File.Delete(filePath);

			// Unlike project chips, global chips have no manifest. An orphaned backup
			// would therefore be loaded as if the deleted chip still existed.
			if (File.Exists(backupPath)) File.Delete(backupPath);
		}

		public static void DeleteProject(string projectName, bool backupInDeletedFolder = true)
		{
			WebStorage.MarkDirty();
			string projectPath = SavePaths.GetProjectPath(projectName);
			CloudLink.OnProjectDeleted(projectName);
			RecoveryFile.Delete(projectName);

			if (backupInDeletedFolder)
			{
				SavePaths.EnsureDirectoryExists(SavePaths.DeletedProjectsPath);
				string deletedPath = SavePaths.GetDeletedProjectPath(projectName);
				deletedPath = SaveUtils.EnsureUniqueDirectoryName(deletedPath);
				Directory.Move(projectPath, deletedPath);
			}
			else
			{
				Directory.Delete(projectPath, true);
			}
		}

		// The editor never stores the colour of a chip's own output pins and stores the colour of
		// every output pin of every subchip (none for buses). The bundled examples and chips
		// written by RHDL in older versions do it the other way round. Returns the saved chip as the editor would
		// describe it right after loading it, so comparing the two finds only real changes.
		// Returns the description itself when it already matches.
		public static ChipDescription WithEditorPinColours(ChipDescription saved, ChipLibrary library)
		{
			if (saved == null || library == null) return saved;

			bool NeedsDefaults(SubChipDescription subChip) =>
				library.TryGetChipDescription(subChip.Name, out ChipDescription chip) &&
				(ChipTypeHelper.IsBusType(chip.ChipType)
					? subChip.OutputPinColourInfo != null
					: (subChip.OutputPinColourInfo == null || subChip.OutputPinColourInfo.Length == 0) && chip.OutputPins is { Length: > 0 });

			bool outputColoured = saved.OutputPins != null && saved.OutputPins.Any(p => p.Colour != default);
			bool subChipsIncomplete = saved.SubChips != null && saved.SubChips.Any(NeedsDefaults);
			if (!outputColoured && !subChipsIncomplete) return saved;

			ChipDescription normalized = CloneChipDescription(saved);
			if (normalized.OutputPins != null)
			{
				for (int i = 0; i < normalized.OutputPins.Length; i++) normalized.OutputPins[i].Colour = default;
			}

			if (normalized.SubChips != null)
			{
				for (int i = 0; i < normalized.SubChips.Length; i++)
				{
					if (!NeedsDefaults(normalized.SubChips[i])) continue;
					library.TryGetChipDescription(normalized.SubChips[i].Name, out ChipDescription chip);
					normalized.SubChips[i].OutputPinColourInfo = ChipTypeHelper.IsBusType(chip.ChipType)
						? null
						: chip.OutputPins.Select(p => new OutputPinColourInfo(p.Colour, p.ID)).ToArray();
				}
			}

			return normalized;
		}

		public static bool HasUnsavedChanges(ChipDescription lastSaved, ChipDescription current)
		{
			string jsonA = CreateSerializedChipDescription(lastSaved);
			string jsonB = CreateSerializedChipDescription(current);
			return !UnsavedChangeDetector.IsEquivalentJson(jsonA, jsonB);
		}

		static void WriteToFile(string data, string path)
		{
			WebStorage.MarkDirty();
			string directory = Path.GetDirectoryName(path);
			Directory.CreateDirectory(directory);

			string temporaryPath = path + ".tmp";
			string backupPath = path + ".bak";
			string stagedBackupPath = backupPath + ".next";
			bool temporaryComplete = false;

			try
			{
				using (FileStream stream = new(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
				using (StreamWriter writer = new(stream))
				{
					writer.Write(data);
					writer.Flush();
					stream.Flush(true);
				}

				temporaryComplete = true;

				if (File.Exists(path))
				{
					// Do not overwrite the last backup until the new primary is in place.
					// This guarantees that an interruption leaves at least one complete copy.
					File.Copy(path, stagedBackupPath, true);
					if (File.Exists(path)) File.Delete(path);
					File.Move(temporaryPath, path);
					if (File.Exists(backupPath)) File.Delete(backupPath);
					File.Move(stagedBackupPath, backupPath);
				}
				else
				{
					File.Move(temporaryPath, path);
				}
			}
			finally
			{
				// If the swap failed after the old primary was removed (e.g. the file was
				// locked by an antivirus/sync tool), put a complete copy back instead of
				// deleting both the new data and the previous version.
				if (!File.Exists(path))
				{
					TryMove(temporaryComplete ? temporaryPath : stagedBackupPath, path);
					if (!File.Exists(path)) TryMove(stagedBackupPath, path);
				}

				// Only clean up once a primary is in place; otherwise Loader can still
				// recover the previous version from the staged backup.
				if (File.Exists(path))
				{
					if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
					if (File.Exists(stagedBackupPath)) File.Delete(stagedBackupPath);
				}
			}
		}

		static void TryMove(string sourcePath, string destinationPath)
		{
			try
			{
				if (File.Exists(sourcePath)) File.Move(sourcePath, destinationPath);
			}
			catch (Exception)
			{
				// Best effort: the original exception from WriteToFile is still propagated.
			}
		}

		static void MoveDirectorySupportingCaseOnlyRename(string sourcePath, string destinationPath)
		{
			if (string.Equals(sourcePath, destinationPath, StringComparison.Ordinal)) return;

			if (!string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
			{
				Directory.Move(sourcePath, destinationPath);
				return;
			}

			string temporaryPath = SaveUtils.EnsureUniqueDirectoryName(sourcePath + "_rename");
			Directory.Move(sourcePath, temporaryPath);
			try
			{
				Directory.Move(temporaryPath, destinationPath);
			}
			catch
			{
				if (Directory.Exists(temporaryPath)) Directory.Move(temporaryPath, sourcePath);
				throw;
			}
		}

		static void MoveFileSupportingCaseOnlyRename(string sourcePath, string destinationPath)
		{
			if (string.Equals(sourcePath, destinationPath, StringComparison.Ordinal)) return;

			string temporaryPath = SaveUtils.EnsureUniqueFileName(sourcePath + ".rename");
			File.Move(sourcePath, temporaryPath);
			try
			{
				File.Move(temporaryPath, destinationPath);
			}
			catch
			{
				if (File.Exists(temporaryPath)) File.Move(temporaryPath, sourcePath);
				throw;
			}
		}

		static string GetChipFilePath(string chipName, string projectName)
		{
			return SavePaths.GetProjectChipPath(projectName, chipName);
		}
	}
}
