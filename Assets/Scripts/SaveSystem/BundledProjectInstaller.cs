using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;

namespace DLS.SaveSystem
{
	// Example projects that come with Sandwired. Their files live in
	// Assets/Resources/BundledProjects/<name> (ProjectDescription.json, Chips/*.json and
	// Programs/*.txt: programs for the ROMs). They are made by Tools/ExampleBuilder.
	public static class BundledProjectInstaller
	{
		public const string ResourcesFolder = "BundledProjects";
		public static readonly string[] ProjectNames = { "Basics", "Clock", "Computer", "Z80" };

		// Examples as they came with the versions before examples were stamped (1.0.0), so that
		// an example that has not changed since is left alone. See Stamp.
		static readonly (string name, string stamp)[] StampsBeforeStamping =
		{
			("Basics", "dbaf25348775754b"),
			("Clock", "cd8dde6638ba7f59"),
			("Computer", "e06efaed18c91d56")
		};

		// A short fingerprint of an example's files. A version of Sandwired with a changed example
		// has a different one, which is how a player's copy is known to be out of date.
		public static string Stamp(string projectJson, IEnumerable<string> chipJsons, IEnumerable<(string fileName, string text)> programs = null)
		{
			ulong hash = 14695981039346656037UL; // FNV-1a
			void Add(string text)
			{
				foreach (char c in Normalize(text))
				{
					hash ^= c;
					hash *= 1099511628211UL;
				}

				hash ^= 0xFF;
				hash *= 1099511628211UL;
			}

			Add(projectJson);
			foreach (string chip in chipJsons.Select(Normalize).OrderBy(text => text, StringComparer.Ordinal)) Add(chip);
			foreach ((string fileName, string text) in (programs ?? Enumerable.Empty<(string, string)>()).OrderBy(p => p.Item1, StringComparer.Ordinal))
			{
				Add(fileName);
				Add(text);
			}

			return hash.ToString("x16");
		}

		// The same file checked out with other line endings, or with a byte order mark, is the same.
		static string Normalize(string text) => (text ?? string.Empty).TrimStart('\uFEFF').Replace("\r\n", "\n");

		// How the app settings remember which version of an example the player got.
		public static string Entry(string projectName, string stamp) => projectName + "@" + stamp;

		// The stamp of the example the player got, from the app settings' list, or null if the
		// example was never installed.
		public static string InstalledStamp(IEnumerable<string> entries, string projectName)
		{
			foreach (string entry in entries ?? Enumerable.Empty<string>())
			{
				if (entry == projectName) return StampsBeforeStamping.FirstOrDefault(s => s.name == projectName).stamp ?? string.Empty;
				if (entry.StartsWith(projectName + "@", StringComparison.Ordinal)) return entry.Substring(projectName.Length + 1);
			}

			return null;
		}

		// Brings an example the player already has up to the version that comes with this
		// Sandwired. A copy the player never changed goes to the deleted projects (it can be got
		// back from there); a changed one stays, renamed "<name> (old)" (the word is given, so it
		// can be in the player's language), and that name is returned. An example the player deleted is left deleted: the start screen
		// brings the new one back when it is clicked.
		public static string Update(string projectName, string projectJson, IEnumerable<string> chipJsons, IEnumerable<(string fileName, string text)> programs = null, string oldWord = "old")
		{
			if (!Loader.ProjectExists(projectName)) return null;

			ProjectDescription old = default;
			bool readable = true;
			try
			{
				old = Loader.LoadProjectDescription(projectName);
			}
			catch (Exception)
			{
				readable = false; // damaged: kept under another name below, never thrown away
			}

			string kept = null;
			if (readable && WasNeverChanged(old) && !RecoveryFile.Exists(projectName)) Saver.DeleteProject(projectName);
			else
			{
				kept = NameForOldCopy(projectName, oldWord);
				Saver.MoveProjectFolder(projectName, kept);
			}

			Install(projectName, projectJson, chipJsons, programs);
			return kept;
		}

		// Installing saves the project right after it is created; any later save is the player's.
		static bool WasNeverChanged(ProjectDescription project) => (project.LastSaveTime - project.CreationTime).Duration() < TimeSpan.FromMinutes(1);

		static string NameForOldCopy(string projectName, string oldWord)
		{
			string name = $"{projectName} ({oldWord})";
			for (int i = 2; Loader.ProjectExists(name); i++) name = $"{projectName} ({oldWord} {i})";
			return name;
		}

		// Saves the project into the projects folder. Returns false, and changes nothing, if a
		// project with that name already exists.
		public static bool Install(string projectName, string projectJson, IEnumerable<string> chipJsons, IEnumerable<(string fileName, string text)> programs = null)
		{
			if (Loader.ProjectExists(projectName)) return false;

			ProjectDescription project = Serializer.DeserializeProjectDescription(projectJson);
			project.ProjectName = projectName;
			project.CreationTime = DateTime.Now;

			foreach (string chipJson in chipJsons)
			{
				Saver.SaveChip(Serializer.DeserializeChipDescription(chipJson), projectName);
			}

			if (programs != null)
			{
				string folder = Path.Combine(SavePaths.GetProjectPath(projectName), "Programs");
				foreach ((string fileName, string text) in programs)
				{
					Directory.CreateDirectory(folder);
					File.WriteAllText(Path.Combine(folder, fileName), text);
				}
			}

			// Saved last: a project only shows up in the list once its chips are in place.
			Saver.SaveProjectDescription(project);
			return true;
		}
	}
}
