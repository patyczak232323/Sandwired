using System;
using System.Globalization;
using System.IO;
using DLS.Description;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DLS.SaveSystem
{
	// The chip being edited, as it was a moment ago, for when the game ends before it is saved.
	// One file per project, outside the project's folder: it is not a saved change, so the cloud
	// and copies of the project know nothing of it.
	public class RecoveryFile
	{
		public ChipDescription Chip;
		public string SavedName; // null: the chip was never saved
		public DateTime Time;

		static string Folder => Path.Combine(SavePaths.AllData, "Recovery");
		static string GetPath(string projectName) => SavePaths.CombineContained(Folder, projectName + ".json");

		public static bool Exists(string projectName) => File.Exists(GetPath(projectName));

		public static void Write(string projectName, ChipDescription chip, string savedName, DateTime time)
		{
			JObject file = new()
			{
				{ "SavedName", savedName },
				{ "Time", time.ToString("s", CultureInfo.InvariantCulture) },
				{ "Chip", Serializer.SerializeChipDescription(chip) }
			};

			string path = GetPath(projectName);
			string temporaryPath = path + ".tmp";
			Directory.CreateDirectory(Folder);
			using (FileStream stream = new(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
			using (StreamWriter writer = new(stream))
			{
				writer.Write(file.ToString(Newtonsoft.Json.Formatting.None));
				writer.Flush();
				stream.Flush(true);
			}

			if (File.Exists(path)) File.Delete(path);
			File.Move(temporaryPath, path);
		}

		// Null if there is none, or it can't be read.
		public static RecoveryFile Read(string projectName)
		{
			string path = GetPath(projectName);
			// Interrupted between the two steps at the end of Write: the new file is complete.
			if (!File.Exists(path)) path += ".tmp";
			if (!File.Exists(path)) return null;

			try
			{
				JObject file = ProjectBundle.ReadObject(File.ReadAllText(path));
				ChipDescription chip = Serializer.DeserializeChipDescription((string)file["Chip"]);
				chip.Name ??= string.Empty;
				chip.InputPins ??= Array.Empty<PinDescription>();
				chip.OutputPins ??= Array.Empty<PinDescription>();
				chip.SubChips ??= Array.Empty<SubChipDescription>();
				chip.Wires ??= Array.Empty<WireDescription>();
				return new RecoveryFile
				{
					Chip = chip,
					SavedName = (string)file["SavedName"],
					Time = DateTime.ParseExact((string)file["Time"], "s", CultureInfo.InvariantCulture)
				};
			}
			catch (Exception e)
			{
				Debug.LogWarning($"Could not read the unsaved changes of '{projectName}': {e.Message}");
				return null;
			}
		}

		public static void Delete(string projectName)
		{
			string path = GetPath(projectName);
			if (File.Exists(path)) File.Delete(path);
			if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
		}

		// The project got a new name.
		public static void Move(string projectName, string newName)
		{
			if (!Exists(projectName) || string.Equals(projectName, newName, StringComparison.Ordinal)) return;
			string temporaryPath = GetPath(projectName) + ".rename"; // names may differ only in case
			File.Delete(temporaryPath);
			File.Move(GetPath(projectName), temporaryPath);
			Delete(newName);
			File.Move(temporaryPath, GetPath(newName));
		}
	}
}
