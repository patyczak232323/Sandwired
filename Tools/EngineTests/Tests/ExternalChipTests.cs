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
	// Chips of other projects are offered in every project and copied over (with what they
	// need) only when used, never proving more than the player asked for.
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

		[Test]
		public void OtherProjectsChipsAreOfferedAndStayExternal()
		{
			string mine = NewProject("mine", ChipWithSubchips("MineChip", 1));
			NewProject("other", ChipWithSubchips("Helper", 1), ChipWithSubchips("Top", 1, "Helper"));

			Project project = Loader.LoadProject(mine);

			Assert.IsTrue(project.chipLibrary.HasChip("Top"));
			Assert.IsTrue(project.chipLibrary.IsExternalChip("Top"));
			Assert.IsFalse(project.chipLibrary.IsLocalChip("Top"));
			Assert.IsTrue(project.chipLibrary.IsExternalChip("Helper"));
			Assert.IsTrue(project.chipLibrary.IsLocalChip("MineChip"));
			Assert.IsFalse(project.chipLibrary.IsExternalChip("MineChip"));
			CollectionAssert.AreEqual(new[] { "MineChip" }, project.chipLibrary.GetAllCustomChipNames());
		}

		[Test]
		public void OwnAndSharedChipsHideChipsOfTheSameNameFromOtherProjects()
		{
			ChipDescription localAdder = ChipWithSubchips("Adder", 2);
			string mine = NewProject("mine", localAdder);
			NewProject("other", ChipWithSubchips("Adder", 5), ChipWithSubchips("Shared", 5));

			ChipDescription shared = ChipWithSubchips("Shared", 3);
			createdGlobalChips.Add(shared.Name);
			Saver.SaveGlobalChip(shared);

			Project project = Loader.LoadProject(mine);

			Assert.IsTrue(project.chipLibrary.IsLocalChip("Adder"));
			Assert.IsFalse(project.chipLibrary.IsExternalChip("Adder"));
			Assert.AreEqual(2, project.chipLibrary.GetChipDescription("Adder").InputPins.Length);
			Assert.IsTrue(project.chipLibrary.IsGlobalChip("Shared"));
			Assert.IsFalse(project.chipLibrary.IsExternalChip("Shared"));
			Assert.AreEqual(3, project.chipLibrary.GetChipDescription("Shared").InputPins.Length);
		}

		[Test]
		public void DamagedChipOfAnotherProjectDoesNotStopLoading()
		{
			string other = NewProject("other", ChipWithSubchips("Good", 1));
			Saver.SaveProjectDescription(new ProjectDescription { ProjectName = other, AllCustomChipNames = new[] { "Good", "Broken" } });
			File.WriteAllText(SavePaths.GetProjectChipPath(other, "Broken"), "{ broken");
			string mine = NewProject("mine", ChipWithSubchips("MineChip", 1));

			Project project = Loader.LoadProject(mine);

			Assert.IsTrue(project.chipLibrary.IsExternalChip("Good"));
			Assert.IsFalse(project.chipLibrary.HasChip("Broken"));
			Assert.IsTrue(project.chipLibrary.IsLocalChip("MineChip"));
		}

		[Test]
		public void ImportCopiesDependenciesFirstAndMakesThemLocal()
		{
			ChipDescription low = ChipWithSubchips("Low", 1);
			ChipDescription mid = ChipWithSubchips("Mid", 1, "Low", ChipTypeHelper.GetName(ChipType.Nand));
			ChipDescription top = ChipWithSubchips("Top", 1, "Mid", "MineChip", "Shared");
			ChipDescription mine = ChipWithSubchips("MineChip", 1);
			ChipDescription shared = ChipWithSubchips("Shared", 1);
			ChipLibrary library = new(new[] { mine }, new[] { shared }, BuiltinChipCreator.CreateAllBuiltinChipDescriptions(), new[] { low, mid, top });

			List<string> saved = new();
			bool imported = ExternalChipImporter.Import(library, "Top", chip => saved.Add(chip.Name));

			Assert.IsTrue(imported);
			CollectionAssert.AreEqual(new[] { "Low", "Mid", "Top" }, saved);
			foreach (string name in saved)
			{
				Assert.IsTrue(library.IsLocalChip(name), name);
				Assert.IsFalse(library.IsExternalChip(name), name);
			}

			CollectionAssert.AreEquivalent(new[] { "MineChip", "Low", "Mid", "Top" }, library.GetAllCustomChipNames());
		}

		[Test]
		public void ChipsOfOtherProjectsAreNotParentsInThisProject()
		{
			ChipDescription mine = ChipWithSubchips("MineChip", 1);
			ChipDescription top = ChipWithSubchips("Top", 1, "MineChip");
			ChipLibrary library = new(new[] { mine }, Array.Empty<ChipDescription>(), BuiltinChipCreator.CreateAllBuiltinChipDescriptions(), new[] { top });

			Assert.IsEmpty(library.GetDirectParentChips("MineChip"));
			CollectionAssert.AreEqual(new[] { "Top" }, library.GetDirectParentChips("MineChip", includeExternal: true).Select(c => c.Name));
		}

		[Test]
		public void ImportingACommonChipSavesNothing()
		{
			ChipLibrary library = new(
				new[] { ChipWithSubchips("MineChip", 1) },
				Array.Empty<ChipDescription>(),
				BuiltinChipCreator.CreateAllBuiltinChipDescriptions(),
				new[] { ChipWithSubchips("Top", 1, "MineChip") });

			List<string> saved = new();
			Assert.IsFalse(ExternalChipImporter.Import(library, "MineChip", chip => saved.Add(chip.Name)));
			Assert.IsFalse(ExternalChipImporter.Import(library, ChipTypeHelper.GetName(ChipType.Nand), chip => saved.Add(chip.Name)));
			Assert.IsEmpty(saved);
			Assert.IsTrue(library.IsExternalChip("Top"));
		}

		[Test]
		public void DependenciesInACycleAreImportedOnce()
		{
			ChipDescription a = ChipWithSubchips("A", 1, "B");
			ChipDescription b = ChipWithSubchips("B", 1, "A");
			ChipLibrary library = new(Array.Empty<ChipDescription>(), Array.Empty<ChipDescription>(), BuiltinChipCreator.CreateAllBuiltinChipDescriptions(), new[] { a, b });

			List<string> saved = new();
			Assert.IsTrue(ExternalChipImporter.Import(library, "A", chip => saved.Add(chip.Name)));

			CollectionAssert.AreEquivalent(new[] { "A", "B" }, saved);
			Assert.IsTrue(library.IsLocalChip("A"));
			Assert.IsTrue(library.IsLocalChip("B"));
		}

		[Test]
		public void AUsedChipAndARenamedOneAreNoLongerExternal()
		{
			ChipDescription helper = ChipWithSubchips("Helper", 1);
			ChipDescription used = ChipWithSubchips("Used", 1);
			ChipDescription renamed = ChipWithSubchips("HelperNew", 1);
			ChipLibrary library = new(Array.Empty<ChipDescription>(), Array.Empty<ChipDescription>(), BuiltinChipCreator.CreateAllBuiltinChipDescriptions(), new[] { helper, used });

			library.NotifyChipSaved(used, false);
			library.NotifyChipRenamed(renamed, "Helper", false);

			Assert.IsTrue(library.IsLocalChip("Used"));
			Assert.IsFalse(library.IsExternalChip("Used"));

			Assert.IsFalse(library.HasChip("Helper"));
			Assert.IsFalse(library.IsExternalChip("Helper"));
			Assert.IsTrue(library.IsLocalChip("HelperNew"));
			Assert.IsFalse(library.IsExternalChip("HelperNew"));
			CollectionAssert.AreEquivalent(new[] { "HelperNew", "Used" }, library.GetAllCustomChipNames());
		}
	}
}
