using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// The example projects that come with Sandwired (Assets/Resources/BundledProjects), as files:
	// complete, opening without unsaved changes, and installing with their programs.
	public class BundledProjectTests
	{
		static readonly string[] Projects = { "Basics", "Clock", "Computer", "Z80" };

		[TearDown]
		public void TearDown() => SandwiredEngine.Reset();

		[Test]
		public void TheExamplesAreTheOnesInstalled()
		{
			CollectionAssert.AreEqual(Projects, BundledProjectInstaller.ProjectNames);
		}

		// Opening an example must not report unsaved changes: the saved chips already look the
		// way the editor describes them after loading (no colour on the chip's own outputs, the
		// colour of every subchip output).
		[Test]
		public void SavedChipsMatchWhatTheEditorDescribes([ValueSource(nameof(Projects))] string projectName)
		{
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject(projectName);
			foreach (ChipDescription chip in chips)
			{
				Assert.AreSame(chip, Saver.WithEditorPinColours(chip, library), chip.Name);
			}
		}

		// The editor orders a chip's pins by where they stand (top to bottom, then left to right)
		// and saves them that way; the files must already be in that order, or the order of the
		// pins would change (and the chip count as changed) the moment it is opened.
		[Test]
		public void PinsAreInTheEditorsOrder([ValueSource(nameof(Projects))] string projectName)
		{
			foreach (ChipDescription chip in SavedChips.LoadProject(projectName).chips)
			{
				foreach (PinDescription[] pins in new[] { chip.InputPins, chip.OutputPins })
				{
					PinDescription[] sorted = pins.OrderByDescending(p => p.Position.y).ThenBy(p => p.Position.x).ToArray();
					CollectionAssert.AreEqual(sorted.Select(p => p.ID), pins.Select(p => p.ID), chip.Name);
				}
			}
		}

		// No collection of an example may take the name of one the editor already has.
		[Test]
		public void CollectionsHaveTheirOwnNames([ValueSource(nameof(Projects))] string projectName)
		{
			ProjectDescription project = Serializer.DeserializeProjectDescription(File.ReadAllText(Path.Combine(SavedChips.ProjectFolder(projectName), "ProjectDescription.json")));
			string[] names = project.ChipCollections.Select(c => c.Name).ToArray();
			CollectionAssert.AllItemsAreUnique(names);
		}

		[Test]
		public void BundledProjectsAreComplete([ValueSource(nameof(Projects))] string projectName)
		{
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject(projectName);
			string[] files = Directory.GetFiles(Path.Combine(SavedChips.ProjectFolder(projectName), "Chips"), "*.json");
			CollectionAssert.AreEquivalent(files.Select(Path.GetFileNameWithoutExtension), chips.Select(c => c.Name));
			foreach (SubChipDescription subChip in chips.SelectMany(c => c.SubChips)) Assert.IsTrue(library.HasChip(subChip.Name), subChip.Name);

			ProjectDescription project = Serializer.DeserializeProjectDescription(File.ReadAllText(Path.Combine(SavedChips.ProjectFolder(projectName), "ProjectDescription.json")));
			Assert.IsTrue(chips.Any(c => c.Name == project.StartupChipName));
			Assert.AreEqual(true, project.Prefs_SimOwnClockSpeed, "each example runs at its own speed");
		}

		// Every wire either starts at a pin or branches off an earlier wire of the same signal,
		// exactly as the editor saves it.
		[Test]
		public void BranchingWiresPointBackToTheirSignal([ValueSource(nameof(Projects))] string projectName)
		{
			foreach (ChipDescription chip in SavedChips.LoadProject(projectName).chips)
			{
				for (int i = 0; i < chip.Wires.Length; i++)
				{
					WireDescription wire = chip.Wires[i];
					if (wire.ConnectionType == WireConnectionType.ToPins) continue;
					Assert.AreEqual(WireConnectionType.ToWireSource, wire.ConnectionType);
					Assert.Less(wire.ConnectedWireIndex, i, chip.Name);
					WireDescription trunk = chip.Wires[wire.ConnectedWireIndex];
					Assert.AreEqual(trunk.SourcePinAddress, wire.SourcePinAddress, chip.Name);
					Assert.Less(wire.ConnectedWireSegmentIndex, trunk.Points.Length - 1, chip.Name);
				}
			}
		}

		[Test]
		public void TheComputerHoldsTheSnakeProgram()
		{
			(ChipLibrary library, _) = SavedChips.LoadProject("Computer");
			string path = Path.Combine(SavedChips.ProjectFolder("Computer"), "Programs", "snake.txt");
			uint[] program = ProgramFile.Read("snake.txt", File.ReadAllBytes(path));

			SubChipDescription rom = library.GetChipDescription("COMPUTER").SubChips.Single(s => s.Name == ChipTypeHelper.GetName(ChipType.Rom_256x16));
			Assert.AreEqual("snake.txt", rom.RomFile);
			CollectionAssert.AreEqual(ProgramFile.Slice(program, 0, 256), rom.InternalData);
		}

		[Test]
		public void KeysAreBound()
		{
			(ChipLibrary library, _) = SavedChips.LoadProject("Computer");
			CollectionAssert.AreEquivalent("WASDR", Keys(library.GetChipDescription("COMPUTER")));
			(library, _) = SavedChips.LoadProject("Clock");
			CollectionAssert.AreEquivalent("HMR", Keys(library.GetChipDescription("DIGITAL CLOCK")));

			static IEnumerable<char> Keys(ChipDescription chip) =>
				chip.SubChips.Where(s => s.Name == ChipTypeHelper.GetName(ChipType.Key)).Select(s => (char)s.InternalData[0]);
		}

		[Test]
		public void InstallerWritesTheProjectOnce()
		{
			(_, List<ChipDescription> chips) = SavedChips.LoadProject("Computer");
			string name = "Computer install test " + Guid.NewGuid().ToString("N");
			try
			{
				string folder = SavedChips.ProjectFolder("Computer");
				string projectJson = File.ReadAllText(Path.Combine(folder, "ProjectDescription.json"));
				string[] chipJsons = chips.Select(Serializer.SerializeChipDescription).ToArray();
				(string, string)[] programs = { ("snake.txt", File.ReadAllText(Path.Combine(folder, "Programs", "snake.txt"))) };

				Assert.IsTrue(BundledProjectInstaller.Install(name, projectJson, chipJsons, programs));
				Assert.IsFalse(BundledProjectInstaller.Install(name, projectJson, chipJsons, programs), "an existing project is left alone");

				ProjectDescription loaded = Loader.LoadProjectDescription(name);
				Assert.AreEqual(name, loaded.ProjectName);
				Assert.AreEqual("COMPUTER", loaded.StartupChipName);
				foreach (ChipDescription chip in chips) Assert.IsTrue(File.Exists(SavePaths.GetProjectChipPath(name, chip.Name)), chip.Name);
				Assert.IsTrue(File.Exists(Path.Combine(SavePaths.GetProjectPath(name), "Programs", "snake.txt")));
			}
			finally
			{
				string path = SavePaths.GetProjectPath(name);
				if (Directory.Exists(path)) Directory.Delete(path, true);
			}
		}

		internal static SimChip Find(SimChip chip, ChipType type) => FindAll(chip, type).FirstOrDefault();

		// The chips of a type inside a chip, in the order the chip lists its parts.
		internal static IEnumerable<SimChip> FindAll(SimChip chip, ChipType type)
		{
			if (chip.ChipType == type) yield return chip;
			foreach (SimChip sub in chip.SubChips)
			{
				if (sub == null) continue;
				foreach (SimChip found in FindAll(sub, type)) yield return found;
			}
		}
	}
}
