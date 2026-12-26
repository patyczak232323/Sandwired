using System;
using System.Collections.Generic;
using DLS.Description;

namespace DLS.Game
{
	// Copies chips that belong to another project (and everything they use) into the current
	// project, dependencies first. Built-in, shared and already owned chips are left alone.
	public static class ExternalChipImporter
	{
		public static bool Import(ChipLibrary library, Func<string, ChipDescription> loadChip, string chipName, Action<ChipDescription> saveChip)
		{
			HashSet<string> visiting = new(ChipDescription.NameComparer);
			return ImportRecursive(library, chipName, loadChip, saveChip, visiting);
		}

		static bool ImportRecursive(ChipLibrary library, string chipName, Func<string, ChipDescription> loadChip, Action<ChipDescription> saveChip, HashSet<string> visiting)
		{
			if (library.HasChip(chipName)) return false;
			if (!visiting.Add(chipName)) return false; // guards against a (broken) dependency cycle

			ChipDescription chip;
			try
			{
				chip = loadChip(chipName);
			}
			catch (Exception)
			{
				visiting.Remove(chipName);
				return false;
			}

			if (chip == null)
			{
				visiting.Remove(chipName);
				return false;
			}

			foreach (SubChipDescription subChip in chip.SubChips ?? Array.Empty<SubChipDescription>())
			{
				string dependencyName = subChip.Name;
				if (library.HasChip(dependencyName)) continue;
				ImportRecursive(library, dependencyName, loadChip, saveChip, visiting);
			}

			visiting.Remove(chipName);
			saveChip(chip);
			library.NotifyChipSaved(chip, false);
			return true;
		}
	}
}
