using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using UnityEngine;

namespace DLS.SaveSystem
{
	// A chip can't be built when it contains itself, directly or inside one of its parts. The
	// editor does not allow it, but versions before 1.2 could save such a chip, and a project
	// with one could not be opened any more. Here the part that closes the circle is taken out.
	public static class ProjectRepair
	{
		// Name was taken out of the chip From.
		public readonly struct Removed
		{
			public readonly string Name;
			public readonly string From;

			public Removed(string name, string from)
			{
				Name = name;
				From = from;
			}
		}

		// Repairs the chips of a project that is being opened, and their files. The files as they
		// were are kept with the deleted chips. Returns what was removed (nothing, normally).
		public static List<Removed> Repair(string projectName, ChipDescription[] localChips, ChipDescription[] globalChips)
		{
			List<Removed> removed = RemoveCycles(localChips.Concat(globalChips));
			foreach (string name in removed.Select(r => r.From).Distinct(ChipDescription.NameComparer))
			{
				ChipDescription chip = localChips.FirstOrDefault(c => c.NameMatch(name));
				bool global = chip == null;
				chip ??= globalChips.First(c => c.NameMatch(name));

				try
				{
					string path = global ? SavePaths.GetGlobalChipPath(chip.Name) : SavePaths.GetProjectChipPath(projectName, chip.Name);
					string keepIn = global ? SavePaths.DeletedGlobalChipsPath : SavePaths.GetDeletedChipsPath(projectName);
					if (!File.Exists(path)) path += ".bak";
					if (File.Exists(path))
					{
						Directory.CreateDirectory(keepIn);
						File.Copy(path, SaveUtils.EnsureUniqueFileName(Path.Combine(keepIn, chip.Name + ".json")));
					}

					chip.DLSVersion = Main.DLSVersion.ToString(); // the loader has brought it up to date
					Saver.SaveChip(chip, projectName, global);
				}
				catch (Exception e)
				{
					// The project still opens; the next time it is repaired again.
					Debug.LogWarning($"Could not save the repaired chip '{chip.Name}': {e.Message}");
				}
			}

			return removed;
		}

		// Changes the given chips so that none contains itself.
		public static List<Removed> RemoveCycles(IEnumerable<ChipDescription> customChips)
		{
			Dictionary<string, ChipDescription> chips = new(ChipDescription.NameComparer);
			foreach (ChipDescription chip in customChips) chips[chip.Name] = chip;

			List<Removed> removed = new();
			HashSet<string> done = new(ChipDescription.NameComparer);
			foreach (ChipDescription chip in chips.Values.ToArray())
			{
				while (FindCycle(chip, chips, done, new List<ChipDescription>()) is { } cycle)
				{
					// Which part does not belong there can only be guessed: the one with the fewest
					// wires, as it was most likely put there last and by mistake.
					(ChipDescription from, string name) = cycle
						.Select((c, i) => (c, cycle[(i + 1) % cycle.Count].Name))
						.OrderBy(link => WiresTo(link.c, link.Name))
						.First();
					RemovePart(from, name);
					removed.Add(new Removed(chips[name].Name, from.Name));
				}
			}

			return removed;
		}

		// The chips of a circle in order, each holding the next one and the last the first.
		static List<ChipDescription> FindCycle(ChipDescription chip, Dictionary<string, ChipDescription> chips, HashSet<string> done, List<ChipDescription> path)
		{
			if (done.Contains(chip.Name)) return null;
			int start = path.IndexOf(chip);
			if (start >= 0) return path.GetRange(start, path.Count - start);

			path.Add(chip);
			foreach (SubChipDescription part in chip.SubChips)
			{
				if (part.Name == null || !chips.TryGetValue(part.Name, out ChipDescription inside)) continue;
				if (FindCycle(inside, chips, done, path) is { } cycle) return cycle;
			}

			path.RemoveAt(path.Count - 1);
			done.Add(chip.Name);
			return null;
		}

		static HashSet<int> PartIDs(ChipDescription chip, string name) =>
			new(chip.SubChips.Where(s => ChipDescription.NameMatch(s.Name, name)).Select(s => s.ID));

		static bool IsConnectedTo(WireDescription wire, HashSet<int> parts) =>
			parts.Contains(wire.SourcePinAddress.PinOwnerID) || parts.Contains(wire.TargetPinAddress.PinOwnerID);

		static int WiresTo(ChipDescription chip, string name)
		{
			HashSet<int> parts = PartIDs(chip, name);
			return chip.Wires.Count(w => IsConnectedTo(w, parts));
		}

		// Removes every part of that name, with its wires and displays.
		static void RemovePart(ChipDescription chip, string name)
		{
			HashSet<int> parts = PartIDs(chip, name);
			chip.SubChips = chip.SubChips.Where(s => !parts.Contains(s.ID)).ToArray();
			chip.Displays = chip.Displays?.Where(d => !parts.Contains(d.SubChipID)).ToArray();

			// Wires refer to each other by their place in the list.
			int[] newIndices = new int[chip.Wires.Length];
			int kept = 0;
			for (int i = 0; i < chip.Wires.Length; i++) newIndices[i] = IsConnectedTo(chip.Wires[i], parts) ? -1 : kept++;

			WireDescription[] wires = new WireDescription[kept];
			for (int i = 0; i < chip.Wires.Length; i++)
			{
				if (newIndices[i] < 0) continue;
				WireDescription wire = chip.Wires[i];
				if (wire.ConnectionType != WireConnectionType.ToPins)
				{
					bool valid = wire.ConnectedWireIndex >= 0 && wire.ConnectedWireIndex < newIndices.Length;
					wire.ConnectedWireIndex = valid ? newIndices[wire.ConnectedWireIndex] : -1;
					if (wire.ConnectedWireIndex < 0)
					{
						// It branched off a wire that is gone; its own pins are still there.
						wire.ConnectionType = WireConnectionType.ToPins;
						wire.ConnectedWireSegmentIndex = -1;
					}
				}

				wires[newIndices[i]] = wire;
			}

			chip.Wires = wires;
		}
	}
}
