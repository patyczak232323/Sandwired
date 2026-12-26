using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using UnityEngine;

namespace DLS.Tests
{
	// Chips the tests load from saved files: the example projects that come with Sandwired
	// (Assets/Resources/BundledProjects) and the chips in Fixtures/Chips. Every call reads
	// new copies, so no test shares an object with another.
	public static class SavedChips
	{
		// Every chip of a bundled example project, parts first, in a fresh library.
		public static (ChipLibrary library, List<ChipDescription> chips) LoadProject(string projectName)
		{
			string folder = ProjectFolder(projectName);
			ProjectDescription project = Serializer.DeserializeProjectDescription(File.ReadAllText(Path.Combine(folder, "ProjectDescription.json")));
			ChipLibrary library = TestLibrary.Create();
			List<ChipDescription> chips = project.AllCustomChipNames.Select(name => Read(Path.Combine(folder, "Chips", name + ".json"))).ToList();
			foreach (ChipDescription chip in chips) library.NotifyChipSaved(chip);
			return (library, chips);
		}

		public static string ProjectFolder(string projectName) =>
			Path.Combine(Application.dataPath, "Resources", BundledProjectInstaller.ResourcesFolder, projectName);

		// A chip from Fixtures/Chips, added to the library. The file name is not always the
		// chip's name: some files are variants of the same chip.
		public static ChipDescription Load(string fileName, ChipLibrary library)
		{
			ChipDescription chip = Read(Path.Combine(TestPaths.Chips, fileName + ".json"));
			library.NotifyChipSaved(chip);
			return chip;
		}

		static ChipDescription Read(string path) => Serializer.DeserializeChipDescription(File.ReadAllText(path));
	}
}
