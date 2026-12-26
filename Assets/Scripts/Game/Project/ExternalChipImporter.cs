using System;
using System.Collections.Generic;
using DLS.Description;

namespace DLS.Game
{
	// Copies chips that belong to other projects (and everything they use) into the current
	// project, dependencies first. Built-in, shared and already local chips are left alone.
	public static class ExternalChipImporter
	{
		public static bool Import(ChipLibrary library, string chipName, Action<ChipDescription> saveChip)
		{
			HashSet<string> visiting = new(ChipDescription.NameComparer);
			return ImportRecursive(library, chipName, saveChip, visiting);
		}

		static bool ImportRecursive(ChipLibrary library, string chipName, Action<ChipDescription> saveChip, HashSet<string> visiting)
		{
			if (!library.IsExternalChip(chipName)) return false;
			if (!visiting.Add(chipName)) return false; // guards against a (broken) dependency cycle
			if (!library.TryGetChipDescription(chipName, out ChipDescription chip))
			{
				visiting.Remove(chipName);
				return false;
			}

			foreach (SubChipDescription subChip in chip.SubChips ?? Array.Empty<SubChipDescription>())
			{
				string dependencyName = subChip.Name;
				if (library.IsBuiltinChip(dependencyName) || library.IsGlobalChip(dependencyName)) continue;
				ImportRecursive(library, dependencyName, saveChip, visiting);
			}

			saveChip(chip);
			library.NotifyChipSaved(chip, false);
			return true;
		}
	}
}
