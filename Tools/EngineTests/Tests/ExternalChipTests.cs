using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using NUnit.Framework;
using static DLS.Tests.ChipBuilder;

namespace DLS.Tests
{
	// Projects keep their chips to themselves. A chip of another project is copied into this
	// project (with what it needs) only when the player picks it in the other project's list.
	public class ExternalChipTests
	{
		readonly List<string> createdProjects = new();
		readonly List<string> createdGlobalChips = new();

		[TearDown]
		public void TearDown()
		{
			foreach (string name in createdProjects)
			{
				string path = SavePaths.GetProjectPath(name);
				if (Directory.Exists(path)) Directory.Delete(path, true);
			}
			foreach (string name in createdGlobalChips)
			{
				foreach (string path in new[] { SavePaths.GetGlobalChipPath(name), SavePaths.GetGlobalChipPath(name) + ".bak" })
				{
					if (File.Exists(path)) File.Delete(path);
				}
			}
		}

		static ChipDescription ChipWithSubchips(string name, int inputPins, params string[] subchips)
		{
			ChipBuilder builder = new(name);
			for (int i = 0; i < inputPins; i++) builder.Input("I" + i);
			foreach (string subchip in subchips) builder.Chip(subchip);
			ChipDescription chip = builder.Build();
			chip.DLSVersion = "2.1.6";
			return chip;
		}

		string NewProject(string label, params ChipDescription[] chips)
		{
			string name = "Sandwired ext " + label + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
			createdProjects.Add(name);
			Saver.SaveProjectDescription(new ProjectDescription { ProjectName = name, AllCustomChipNames = chips.Select(c => c.Name).ToArray() });
			foreach (ChipDescription chip in chips) Saver.SaveChip(chip, name);
			return name;
		}

		static ChipLibrary EmptyLibrary(params ChipDescription[] localChips) =>
			new(localChips, Array.Empty<ChipDescription>(), BuiltinChipCreator.CreateAllBuiltinChipDescriptions());

		static ChipDescription[] BuiltinChips => BuiltinChipCreator.CreateAllBuiltinChipDescriptions();

		[Test]
		public void OtherProjectsChipsAreNotShownInThisProject()
		{
			string mine = NewProject("mine", ChipWithSubchips("MineChip", 1));
			NewProject("other", ChipWithSubchips("Helper", 1), ChipWithSubchips("Top", 1, "Helper"));

			Project project = Loader.LoadProject(mine);

			Assert.IsTrue(project.chipLibrary.HasChip("MineChip"));
			Assert.IsFalse(project.chipLibrary.HasChip("Top"));
			Assert.IsFalse(project.chipLibrary.HasChip("Helper"));
			CollectionAssert.AreEqual(new[] { "MineChip" }, project.chipLibrary.GetAllCustomChipNames());
		}

		[Test]
		public void ImportingAChipCopiesItAndItsDependenciesOnly()
		{
			string mine = NewProject("mine", ChipWithSubchips("MineChip", 1));
			string other = NewProject("other",
				ChipWithSubchips("Helper", 1),
				ChipWithSubchips("Top", 1, "Helper"),
				ChipWithSubchips("Unrelated", 1));
			Project project = Loader.LoadProject(mine);

			List<string> saved = new();
			bool imported = ExternalChipImporter.Import(
				project.chipLibrary,
				name => Loader.LoadProjectChipDescription(other, name),
				"Top",
				chip => { saved.Add(chip.Name); Saver.SaveChip(chip, mine); });

			Assert.IsTrue(imported);
			CollectionAssert.AreEqual(new[] { "Helper", "Top" }, saved);
			Assert.IsTrue(project.chipLibrary.IsLocalChip("Helper"));
			Assert.IsTrue(project.chipLibrary.IsLocalChip("Top"));
			Assert.IsFalse(project.chipLibrary.HasChip("Unrelated"));
			CollectionAssert.AreEquivalent(new[] { "MineChip", "Helper", "Top" }, project.chipLibrary.GetAllCustomChipNames());

			ProjectDescription description = Loader.LoadProjectDescription(mine);
			description.AllCustomChipNames = project.chipLibrary.GetAllCustomChipNames();
			Saver.SaveProjectDescription(description);
			Project reloaded = Loader.LoadProject(mine);
			Assert.IsTrue(reloaded.chipLibrary.IsLocalChip("Helper"));
			Assert.IsTrue(reloaded.chipLibrary.IsLocalChip("Top"));
			Assert.IsFalse(reloaded.chipLibrary.HasChip("Unrelated"));
		}

		[Test]
		public void ExistingLocalAndSharedChipsAreLeftAlone()
		{
			ChipDescription localAdder = ChipWithSubchips("Adder", 2);
			ChipDescription shared = ChipWithSubchips("Shared", 3);
			createdGlobalChips.Add(shared.Name);
			ChipDescription top = ChipWithSubchips("Top", 1, "Adder", "Shared", ChipTypeHelper.GetName(ChipType.Nand));
			Dictionary<string, ChipDescription> source = new(ChipDescription.NameComparer) { ["Top"] = top };

			ChipLibrary library = new(new[] { localAdder }, new[] { shared }, BuiltinChips);
			List<string> saved = new();
			bool imported = ExternalChipImporter.Import(library, name => source[name], "Top", chip => saved.Add(chip.Name));

			Assert.IsTrue(imported);
			CollectionAssert.AreEqual(new[] { "Top" }, saved);
			Assert.AreEqual(2, library.GetChipDescription("Adder").InputPins.Length);
			Assert.AreEqual(3, library.GetChipDescription("Shared").InputPins.Length);
			Assert.IsTrue(library.IsGlobalChip("Shared"));
			Assert.IsFalse(library.IsLocalChip("Adder") == false && library.IsBuiltinChip("Adder"));
		}

		[Test]
		public void MissingOrDamagedDependencyDoesNotStopTheImport()
		{
			ChipDescription top = ChipWithSubchips("Top", 1, "Missing", "Broken");
			ChipLibrary library = EmptyLibrary();
			List<string> saved = new();

			ChipDescription Load(string name)
			{
				if (name == "Top") return top;
				if (name == "Broken") throw new InvalidDataException("broken");
				throw new FileNotFoundException(name);
			}

			bool imported = ExternalChipImporter.Import(library, Load, "Top", chip => saved.Add(chip.Name));

			Assert.IsTrue(imported);
			CollectionAssert.AreEqual(new[] { "Top" }, saved);
			Assert.IsTrue(library.IsLocalChip("Top"));
		}

		[Test]
		public void DamagedOrMissingChipIsNotImported()
		{
			ChipLibrary library = EmptyLibrary();
			List<string> saved = new();

			Assert.IsFalse(ExternalChipImporter.Import(library, _ => throw new FileNotFoundException(), "Missing", chip => saved.Add(chip.Name)));
			Assert.IsFalse(ExternalChipImporter.Import(library, _ => throw new InvalidDataException("broken"), "Broken", chip => saved.Add(chip.Name)));
			Assert.IsEmpty(saved);
			Assert.IsEmpty(library.GetAllCustomChipNames());
		}

		[Test]
		public void DependenciesInACycleAreImportedOnce()
		{
			Dictionary<string, ChipDescription> source = new(ChipDescription.NameComparer)
			{
				["A"] = ChipWithSubchips("A", 1, "B"),
				["B"] = ChipWithSubchips("B", 1, "A")
			};
			ChipLibrary library = EmptyLibrary();
			List<string> saved = new();

			bool imported = ExternalChipImporter.Import(library, name => source[name], "A", chip => saved.Add(chip.Name));

			Assert.IsTrue(imported);
			CollectionAssert.AreEquivalent(new[] { "A", "B" }, saved);
			Assert.IsTrue(library.IsLocalChip("A"));
			Assert.IsTrue(library.IsLocalChip("B"));
		}

		[Test]
		public void ACommonChipIsNotImported()
		{
			ChipDescription mine = ChipWithSubchips("MineChip", 1);
			Dictionary<string, ChipDescription> source = new(ChipDescription.NameComparer)
			{
				["MineChip"] = ChipWithSubchips("MineChip", 5),
				["Top"] = ChipWithSubchips("Top", 1, "MineChip")
			};
			ChipLibrary library = EmptyLibrary(mine);
			List<string> saved = new();

			Assert.IsFalse(ExternalChipImporter.Import(library, name => source[name], "MineChip", chip => saved.Add(chip.Name)));
			Assert.IsFalse(ExternalChipImporter.Import(library, name => source[name], ChipTypeHelper.GetName(ChipType.Nand), chip => saved.Add(chip.Name)));
			Assert.IsEmpty(saved);
			Assert.IsFalse(library.HasChip("Top"));
			Assert.AreEqual(1, library.GetChipDescription("MineChip").InputPins.Length);
		}
	}
}
