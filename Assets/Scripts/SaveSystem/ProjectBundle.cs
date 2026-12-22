using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DLS.Description;
using DLS.Game;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DLS.SaveSystem
{
	// A whole project as one piece of JSON, for the cloud and for sharing: its description, its
	// chips, the global chips it uses, their recorded tests and the program files of its ROMs.
	//
	// A bundle can come from anyone. Parse accepts only what a project can really be; nothing in
	// it is ever run, and names in it can only lead to files inside the project's own folder.
	public class ProjectBundle
	{
		public const int Format = 1;
		public const int MaxNameLength = 100;

		const int MaxChips = 2000;
		const int MaxNesting = 200;
		// Counted all the way down. The Computer example has about 12 thousand gates.
		const double MaxParts = 50_000_000;
		const int MaxProgramBytes = 512 * 1024;

		public ProjectDescription Project;
		public ChipDescription[] Chips = Array.Empty<ChipDescription>();
		public ChipDescription[] GlobalChips = Array.Empty<ChipDescription>();
		public ChipTestSuite[] Tests = Array.Empty<ChipTestSuite>();
		public (string name, byte[] contents)[] Programs = Array.Empty<(string, byte[])>();

		public IEnumerable<ChipDescription> AllChips => Chips.Concat(GlobalChips);

		// Whether the project opens a port on the player's computer (only for programs on it).
		public bool UsesPort
		{
			get
			{
				string port = ChipTypeHelper.GetName(ChipType.Port);
				return !AllChips.Any(c => c.NameMatch(port)) && AllChips.Any(c => c.SubChips.Any(s => ChipDescription.NameMatch(s.Name, port)));
			}
		}

		// ---- From a saved project ----

		public static ProjectBundle FromProject(string projectName)
		{
			ProjectDescription project = Loader.LoadProjectDescription(projectName);
			ChipDescription[] chips = project.AllCustomChipNames.Select(name => Loader.LoadProjectChipDescription(projectName, name)).ToArray();
			ProjectBundle bundle = new()
			{
				Project = project,
				Chips = chips,
				GlobalChips = UsedGlobalChips(chips)
			};

			bundle.Tests = bundle.AllChips.Select(chip => ReadTests(projectName, chip.Name)).Where(suite => suite != null).ToArray();
			bundle.Programs = ReadPrograms(projectName, bundle.AllChips);
			return bundle;
		}

		static ChipTestSuite ReadTests(string projectName, string chipName)
		{
			try
			{
				return Loader.LoadChipTests(projectName, chipName);
			}
			catch (Exception)
			{
				return null; // damaged tests must not keep the project itself from being saved
			}
		}

		// The global chips these chips use, and those that they use in turn.
		static ChipDescription[] UsedGlobalChips(ChipDescription[] chips)
		{
			HashSet<string> known = new(chips.Select(c => c.Name), ChipDescription.NameComparer);
			if (!chips.Any(c => c.SubChips.Any(s => !known.Contains(s.Name)))) return Array.Empty<ChipDescription>();

			Dictionary<string, ChipDescription> global = new(ChipDescription.NameComparer);
			foreach (ChipDescription chip in Loader.LoadAllGlobalChipDescriptions()) global[chip.Name] = chip;

			List<ChipDescription> used = new();
			Queue<ChipDescription> toLookInto = new(chips);
			while (toLookInto.Count > 0)
			{
				foreach (SubChipDescription part in toLookInto.Dequeue().SubChips)
				{
					if (known.Contains(part.Name) || !global.TryGetValue(part.Name, out ChipDescription chip)) continue;
					known.Add(chip.Name);
					used.Add(chip);
					toLookInto.Enqueue(chip);
				}
			}

			return used.OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
		}

		// Only the files ROMs use: anything else in the folder is the player's own business.
		static (string, byte[])[] ReadPrograms(string projectName, IEnumerable<ChipDescription> chips)
		{
			string folder = ProgramsPath(SavePaths.GetProjectPath(projectName));
			List<(string, byte[])> programs = new();
			foreach (string name in ProgramNames(chips))
			{
				if (!ValidProgramName(name)) continue;
				FileInfo file = new(SavePaths.CombineContained(folder, name));
				if (file.Exists && file.Length <= MaxProgramBytes) programs.Add((name, File.ReadAllBytes(file.FullName)));
			}

			return programs.ToArray();
		}

		static IEnumerable<string> ProgramNames(IEnumerable<ChipDescription> chips) => chips
			.SelectMany(c => c.SubChips)
			.Select(s => s.RomFile)
			.Where(name => !string.IsNullOrEmpty(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name, StringComparer.Ordinal);

		static string ProgramsPath(string projectPath) => Path.Combine(projectPath, "Programs");

		// ---- JSON ----

		public string ToJson()
		{
			StringBuilder json = new();
			json.Append("{\"Format\":").Append(Format);
			json.Append(",\"Project\":").Append(Compact(Serializer.SerializeProjectDescription(Project)));
			Array("Chips", Chips.Select(Serializer.SerializeChipDescription));
			Array("GlobalChips", GlobalChips.Select(Serializer.SerializeChipDescription));
			Array("Tests", Tests.Select(Serializer.SerializeChipTestSuite));
			Array("Programs", Programs.Select(p => new JObject { { "Name", p.name }, { "Data", Convert.ToBase64String(p.contents) } }.ToString(Formatting.None)));
			return json.Append('}').ToString();

			void Array(string name, IEnumerable<string> values)
			{
				json.Append(",\"").Append(name).Append("\":[");
				bool first = true;
				foreach (string value in values)
				{
					if (!first) json.Append(',');
					first = false;
					json.Append(Compact(value));
				}

				json.Append(']');
			}
		}

		static string Compact(string json) => ReadObject(json).ToString(Formatting.None);

		// Dates stay text: a chip label that looks like a date must come out as it was.
		internal static JObject ReadObject(string json)
		{
			using JsonTextReader reader = new(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
			return JObject.Load(reader);
		}

		// Two bundles of the same circuits have the same fingerprint. What changes without the
		// player changing anything (times, versions, whether the simulation is paused) is left out,
		// and so is the name, which is kept track of on its own.
		public string Fingerprint()
		{
			JObject project = ReadObject(Serializer.SerializeProjectDescription(Project));
			foreach (string field in new[] { "ProjectName", "DLSVersion_LastSaved", "DLSVersion_EarliestCompatible", "CreationTime", "LastSaveTime", "Prefs_SimPaused" }) project.Remove(field);
			if (Project.Prefs_SimOwnClockSpeed != true)
			{
				project.Remove("Prefs_SimTargetStepsPerSecond");
				project.Remove("Prefs_SimOwnClockSpeed");
			}

			foreach (JToken collection in project["ChipCollections"] as JArray ?? new JArray()) (collection as JObject)?.Remove("IsToggledOpen");

			using SHA256 sha = SHA256.Create();
			StringBuilder all = new(project.ToString(Formatting.None));
			foreach (ChipDescription chip in Chips.OrderBy(c => c.Name, StringComparer.Ordinal)) all.Append('\n').Append(Serializer.SerializeChipDescription(chip));
			all.Append("\nglobal");
			foreach (ChipDescription chip in GlobalChips.OrderBy(c => c.Name, StringComparer.Ordinal)) all.Append('\n').Append(Serializer.SerializeChipDescription(chip));
			all.Append("\ntests");
			foreach (ChipTestSuite suite in Tests.OrderBy(t => t.ChipName, StringComparer.Ordinal)) all.Append('\n').Append(Serializer.SerializeChipTestSuite(suite));
			foreach ((string name, byte[] contents) in Programs.OrderBy(p => p.name, StringComparer.Ordinal)) all.Append('\n').Append(name).Append(' ').Append(Convert.ToBase64String(contents));

			byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(all.ToString()));
			return string.Concat(hash.Take(16).Select(b => b.ToString("x2")));
		}

		// Finds out before sending a project what Parse would refuse where it arrives. Throws
		// InvalidDataException with a message for the player.
		public ProjectBundle Checked()
		{
			try
			{
				Check();
				return this;
			}
			catch (NewerVersionException)
			{
				throw new InvalidDataException("This project uses a chip that is missing.");
			}
			catch (Exception)
			{
				throw new InvalidDataException("This project is damaged.");
			}
		}

		// Throws InvalidDataException, with a message for the player, if this is not a project that
		// can be opened.
		public static ProjectBundle Parse(string json) => Parse(() => ReadObject(json));
		public static ProjectBundle Parse(JObject json) => Parse(() => json);

		static ProjectBundle Parse(Func<JObject> read)
		{
			try
			{
				JObject json = read() ?? throw new InvalidDataException();
				if (json["Format"]?.Type != JTokenType.Integer) throw new InvalidDataException();
				if ((long)json["Format"] > Format) throw new NewerVersionException();

				ProjectBundle bundle = new()
				{
					Project = Serializer.DeserializeProjectDescription(Text(json["Project"])),
					Chips = Items("Chips").Select(c => Loader.NormalizeChipDescription(Serializer.DeserializeChipDescription(Text(c)), "bundle")).ToArray(),
					GlobalChips = Items("GlobalChips").Select(c => Loader.NormalizeChipDescription(Serializer.DeserializeChipDescription(Text(c)), "bundle")).ToArray(),
					Tests = Items("Tests").Select(t => Serializer.DeserializeChipTestSuite(Text(t))).ToArray(),
					Programs = Items("Programs").Select(p => ((string)p["Name"], Convert.FromBase64String((string)p["Data"]))).ToArray()
				};
				bundle.Project.AllCustomChipNames ??= Array.Empty<string>();
				bundle.Project.StarredList ??= new List<StarredItem>();
				bundle.Project.ChipCollections ??= new List<ChipCollection>();
				bundle.Check();
				return bundle;

				JArray Items(string name)
				{
					JArray items = json[name] as JArray ?? new JArray();
					if (items.Count > MaxChips) throw new InvalidDataException();
					return items;
				}
			}
			catch (NewerVersionException)
			{
				throw new InvalidDataException("This project needs a newer version of Sandwired.");
			}
			catch (Exception)
			{
				throw new InvalidDataException("This project is damaged and can't be opened.");
			}
		}

		class NewerVersionException : Exception
		{
		}

		static string Text(JToken token) => (token as JObject ?? throw new InvalidDataException()).ToString(Formatting.None);

		static void Require(bool condition)
		{
			if (!condition) throw new InvalidDataException();
		}

		void Check()
		{
			Dictionary<string, ChipDescription> chips = new(ChipDescription.NameComparer);
			foreach (ChipDescription chip in AllChips)
			{
				Require(ValidName(chip.Name) && chip.ChipType == ChipType.Custom);
				Require(chips.TryAdd(chip.Name, chip));
			}

			Require(chips.Count <= MaxChips);
			Require(Project.AllCustomChipNames.Length == Chips.Length);
			HashSet<string> listed = new(Project.AllCustomChipNames, ChipDescription.NameComparer);
			Require(listed.Count == Chips.Length && Chips.All(c => listed.Contains(c.Name)));
			Require(Project.ChipCollections.All(c => c?.Name != null && c.Chips != null && c.Chips.All(n => n != null)));
			Require(Project.StarredList.All(s => s.Name != null));

			HashSet<string> builtin = new(BuiltinChipCreator.CreateAllBuiltinChipDescriptions().Select(c => c.Name), ChipDescription.NameComparer);
			foreach (ChipDescription chip in chips.Values)
			{
				foreach (PinDescription pin in chip.InputPins.Concat(chip.OutputPins)) Require(pin.BitCount is PinBitCount.Bit1 or PinBitCount.Bit4 or PinBitCount.Bit8);
				Require(chip.SubChips.Select(s => s.ID).Concat(chip.InputPins.Select(p => p.ID)).Concat(chip.OutputPins.Select(p => p.ID)).GroupBy(id => id).All(g => g.Count() == 1));
				foreach (WireDescription wire in chip.Wires)
				{
					Require(wire.Points != null);
					Require(wire.ConnectionType == WireConnectionType.ToPins || wire.ConnectedWireIndex >= 0 && wire.ConnectedWireIndex < chip.Wires.Length);
				}

				foreach (SubChipDescription part in chip.SubChips)
				{
					Require(!string.IsNullOrEmpty(part.Name));
					Require(part.InternalData == null || part.InternalData.Length <= 256); // a whole ROM
					// A part neither the project nor this version has: one built into a later version.
					if (!chips.ContainsKey(part.Name) && !builtin.Contains(part.Name)) throw new NewerVersionException();
				}
			}

			CheckNesting(chips);

			Require(Tests.All(t => t != null && ValidName(t.ChipName)));
			Require(Programs.All(p => ValidProgramName(p.name) && p.contents.Length <= MaxProgramBytes));
			Require(Programs.Select(p => p.name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Programs.Length);
		}

		// No chip may contain itself, and what a chip expands to must fit in a computer: twenty
		// chips that each hold a hundred of the one before would never finish opening.
		static void CheckNesting(Dictionary<string, ChipDescription> chips)
		{
			Dictionary<string, (double parts, int depth)> known = new(ChipDescription.NameComparer);
			HashSet<string> open = new(ChipDescription.NameComparer);
			foreach (ChipDescription chip in chips.Values) Visit(chip);

			(double parts, int depth) Visit(ChipDescription chip)
			{
				if (known.TryGetValue(chip.Name, out (double, int) done)) return done;
				Require(open.Add(chip.Name) && open.Count <= MaxNesting);

				double parts = 1;
				int depth = 1;
				foreach (SubChipDescription part in chip.SubChips)
				{
					if (!chips.TryGetValue(part.Name, out ChipDescription inside))
					{
						parts++;
						continue;
					}

					(double innerParts, int innerDepth) = Visit(inside);
					parts += innerParts;
					depth = Math.Max(depth, innerDepth + 1);
				}

				Require(parts <= MaxParts && depth <= MaxNesting);
				open.Remove(chip.Name);
				return known[chip.Name] = (parts, depth);
			}
		}

		static bool ValidName(string name) => name != null && name.Length <= MaxNameLength && !name.Any(char.IsControl) && SaveUtils.ValidFileName(name);

		static bool ValidProgramName(string name) =>
			name != null && name.Length <= MaxNameLength && name[0] != '.' && ProgramFile.IsProgramFile(name) &&
			ValidName(Path.GetFileNameWithoutExtension(name).Replace('.', '_'));

		// ---- To a saved project ----

		static string StagingPath => Path.Combine(SavePaths.AllData, "Cloud Staging");

		// Saves the bundle as a new project and returns the name it got: the one asked for, or with
		// a word or a number added if there is a project of that name.
		public string SaveAsNew(string name, string wordIfTaken = null, CloudLink link = null)
		{
			name = FreeName(name, wordIfTaken);
			string staged = Stage(name, link);
			SavePaths.EnsureDirectoryExists(SavePaths.ProjectsPath);
			Directory.Move(staged, SavePaths.GetProjectPath(name));
			WebStorage.MarkDirty();
			return name;
		}

		// Puts the bundle in place of a project. The new folder is made completely before the old
		// one goes, so an interruption never leaves half of each. The caller makes sure the old
		// contents are safe (in the cloud).
		public void Replace(string name, CloudLink link)
		{
			string current = SavePaths.GetProjectPath(name);
			string staged = Stage(name, link);
			// What only this computer has: exports, deleted chips and files in Programs no ROM uses.
			foreach (string folder in new[] { "Exports", "Deleted Chips" })
			{
				string from = Path.Combine(current, folder);
				if (Directory.Exists(from)) SaveUtils.CopyDirectory(from, Path.Combine(staged, folder), true);
			}

			if (Directory.Exists(ProgramsPath(current)))
			{
				Directory.CreateDirectory(ProgramsPath(staged));
				foreach (string file in Directory.GetFiles(ProgramsPath(current)))
				{
					string target = Path.Combine(ProgramsPath(staged), Path.GetFileName(file));
					if (!File.Exists(target)) File.Copy(file, target);
				}
			}

			string old = SaveUtils.EnsureUniqueDirectoryName(Path.Combine(StagingPath, OldPrefix + name));
			Directory.Move(current, old);
			try
			{
				Directory.Move(staged, current);
			}
			catch
			{
				Directory.Move(old, current);
				throw;
			}

			Directory.Delete(old, true);
			WebStorage.MarkDirty();
		}

		const string OldPrefix = "old ";

		// Tidies up after an interrupted Replace: a project taken out of its place goes to the
		// deleted projects, where it can be found; half-made folders are removed.
		public static void CleanStaging()
		{
			if (!Directory.Exists(StagingPath)) return;
			foreach (string folder in Directory.GetDirectories(StagingPath))
			{
				string name = Path.GetFileName(folder);
				if (name.StartsWith(OldPrefix, StringComparison.Ordinal) && !Loader.ProjectExists(name.Substring(OldPrefix.Length)))
				{
					SavePaths.EnsureDirectoryExists(SavePaths.DeletedProjectsPath);
					Directory.Move(folder, SaveUtils.EnsureUniqueDirectoryName(SavePaths.GetDeletedProjectPath(name.Substring(OldPrefix.Length))));
				}
				else Directory.Delete(folder, true);
			}

			WebStorage.MarkDirty();
		}

		string Stage(string name, CloudLink link)
		{
			string folder = Path.Combine(StagingPath, "new " + Guid.NewGuid().ToString("N"));
			string chipsFolder = Path.Combine(folder, "Chips");
			Directory.CreateDirectory(chipsFolder);

			// A global chip this computer already has, exactly the same, stays global. Any other
			// becomes a chip of this project: a project's own chips come before global ones, so no
			// other project notices.
			List<ChipDescription> local = new(Chips);
			foreach (ChipDescription chip in GlobalChips)
			{
				if (!IsSameGlobalChip(chip)) local.Add(chip);
			}

			foreach (ChipDescription chip in local) File.WriteAllText(SavePaths.CombineContained(chipsFolder, chip.Name + ".json"), Serializer.SerializeChipDescription(chip));

			if (Programs.Length > 0) Directory.CreateDirectory(ProgramsPath(folder));
			foreach ((string fileName, byte[] contents) in Programs) File.WriteAllBytes(SavePaths.CombineContained(ProgramsPath(folder), fileName), contents);

			string testsFolder = Path.Combine(folder, "Chip Tests");
			if (Tests.Length > 0) Directory.CreateDirectory(testsFolder);
			foreach (ChipTestSuite suite in Tests) File.WriteAllText(SavePaths.CombineContained(testsFolder, suite.ChipName + ".json"), Serializer.SerializeChipTestSuite(suite));

			ProjectDescription project = Project;
			project.ProjectName = name;
			project.AllCustomChipNames = Project.AllCustomChipNames.Concat(local.Skip(Chips.Length).Select(c => c.Name)).ToArray();
			File.WriteAllText(Path.Combine(folder, SavePaths.ProjectFileName), Serializer.SerializeProjectDescription(project));
			link?.Write(folder);
			return folder;
		}

		static bool IsSameGlobalChip(ChipDescription chip)
		{
			if (!Loader.GlobalChipExists(chip.Name)) return false;
			try
			{
				return Serializer.SerializeChipDescription(Loader.LoadGlobalChipDescription(chip.Name)) == Serializer.SerializeChipDescription(chip);
			}
			catch (Exception)
			{
				return false;
			}
		}

		// ---- Names ----

		public const int MaxProjectNameLength = 20; // as in the main menu

		// The name of a project from elsewhere, made into one the main menu accepts.
		public static string CleanProjectName(string name)
		{
			string cleaned = new((name ?? string.Empty).Where(c => !char.IsControl(c) && !SaveUtils.NameContainsForbiddenChar(c.ToString())).ToArray());
			cleaned = Shorten(cleaned.Trim(), MaxProjectNameLength);
			return SaveUtils.ValidFileName(cleaned) ? cleaned : "Project";
		}

		static string Shorten(string name, int length) => (name.Length <= length ? name : name.Substring(0, length)).TrimEnd();

		// The name itself if no project has it, else with a word, and a number if needed.
		public static string FreeName(string wanted, string word)
		{
			wanted = CleanProjectName(wanted);
			string name = wanted;
			for (int i = word == null ? 2 : 1; Taken(name); i++)
			{
				string added = word == null ? $" ({i})" : i == 1 ? $" ({word})" : $" ({word} {i})";
				name = Shorten(wanted, MaxProjectNameLength - added.Length) + added;
			}

			return name;
		}

		// Also when only the case differs, which is the same folder on Windows.
		static bool Taken(string name)
		{
			if (Directory.Exists(SavePaths.GetProjectPath(name))) return true;
			return Directory.Exists(SavePaths.ProjectsPath) && Directory.EnumerateDirectories(SavePaths.ProjectsPath)
				.Any(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
		}
	}
}
