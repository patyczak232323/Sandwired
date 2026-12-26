using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DLS.Description;
using DLS.SaveSystem;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static DLS.Tests.ChipBuilder;

namespace DLS.Tests
{
	// Save data safety: atomic saves with a backup, recovery after an interrupted save,
	// names that cannot escape their folder, renames and deletes.
	public class SaveSystemTests
	{
		string projectName;

		[SetUp]
		public void SetUp()
		{
			string id = Guid.NewGuid().ToString("N").Substring(0, 12);
			projectName = "SandwiredSaveTest_" + id;
		}

		[TearDown]
		public void TearDown()
		{
			string projectPath = SavePaths.GetProjectPath(projectName);
			if (Directory.Exists(projectPath)) Directory.Delete(projectPath, true);

		}

		static ChipDescription Chip(string name, int extraInputs = 0)
		{
			ChipBuilder b = new(name);
			PinAddress a = b.Input("A");
			for (int i = 0; i < extraInputs; i++) b.Input("X" + i);
			b.Wire(NandOutput(b.Nand(a, a)), b.Output("Y"));
			ChipDescription d = b.Build();
			d.DLSVersion = "2.1.6";
			return d;
		}

		string ChipPath(string name) => SavePaths.GetProjectChipPath(projectName, name);

		[Test]
		public void CaseOnlyRenameMovesChipTestsToTheNewName()
		{
			ChipTestSuite suite = new() { ChipName = "Inv", InputNames = new[] { "A" }, OutputNames = new[] { "Y" }, Inputs = new[] { new uint[] { 0 } }, Outputs = new[] { new uint[] { 1 } } };
			Saver.SaveChipTests(suite, projectName);
			Saver.SaveChipTests(suite, projectName); // leaves a backup as well

			Saver.RenameChipTests("Inv", "INV", projectName);

			string folder = Path.GetDirectoryName(SavePaths.GetChipTestsPath(projectName, "INV"));
			string[] files = Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
			CollectionAssert.AreEqual(new[] { "INV.json", "INV.json.bak" }, files);
			Assert.AreEqual("INV", Loader.LoadChipTests(projectName, "INV").ChipName);
		}

		[Test]
		public void SavingAgainKeepsThePreviousVersionAsBackup()
		{
			Saver.SaveChip(Chip("Inv"), projectName);
			Assert.IsFalse(File.Exists(ChipPath("Inv") + ".bak"), "first save has nothing to back up");

			Saver.SaveChip(Chip("Inv", extraInputs: 2), projectName);

			Assert.AreEqual(3, Loader.LoadProjectChipDescription(projectName, "Inv").InputPins.Length, "primary holds the new version");
			ChipDescription backup = Serializer.DeserializeChipDescription(File.ReadAllText(ChipPath("Inv") + ".bak"));
			Assert.AreEqual(1, backup.InputPins.Length, "backup holds the previous version");
			Assert.IsFalse(File.Exists(ChipPath("Inv") + ".tmp"), "temporary file left behind");
		}

		[Test]
		public void CorruptPrimaryIsRecoveredFromBackup()
		{
			Saver.SaveChip(Chip("Inv"), projectName);
			Saver.SaveChip(Chip("Inv", extraInputs: 1), projectName);
			File.WriteAllText(ChipPath("Inv"), "{ not json");

			// Serializer logs the parse error before Loader falls back to the backup.
			LogAssert.Expect(LogType.Error, new Regex("."));
			Assert.AreEqual(1, Loader.LoadProjectChipDescription(projectName, "Inv").InputPins.Length, "should load the backup");
		}

		[Test]
		public void InterruptedSaveIsRecoveredFromStagedBackup()
		{
			Saver.SaveChip(Chip("Inv", extraInputs: 1), projectName);

			// Saver copies the old primary to .bak.next and deletes the primary just before
			// moving the new file in. Simulate a crash at exactly that point.
			File.Copy(ChipPath("Inv"), ChipPath("Inv") + ".bak.next");
			File.Delete(ChipPath("Inv"));

			Assert.AreEqual(2, Loader.LoadProjectChipDescription(projectName, "Inv").InputPins.Length);
		}

		[Test]
		public void MissingSaveWithoutBackupIsReported()
		{
			Assert.Throws<FileNotFoundException>(() => Loader.LoadProjectChipDescription(projectName, "Nope"));
		}

		[TestCase("..")]
		[TestCase("../Escape")]
		[TestCase("..\\Escape")]
		[TestCase("a/b")]
		[TestCase("")]
		[TestCase("   ")]
		public void NamesThatLeaveTheirFolderAreRejected(string name)
		{
			Assert.Throws<InvalidDataException>(() => SavePaths.GetProjectChipPath(projectName, name + "x/.."));
			Assert.Throws<InvalidDataException>(() => SavePaths.CombineContained(SavePaths.ProjectsPath, name));
		}

		[Test]
		public void OrdinaryNamesStayInsideTheirFolder()
		{
			string path = Path.GetFullPath(SavePaths.GetProjectChipPath(projectName, "My Chip.v2"));
			StringAssert.StartsWith(Path.GetFullPath(SavePaths.GetChipsPath(projectName)), path);
		}

		[Test]
		public void RenameMovesTheFileAndRemovesTheOldOne()
		{
			Saver.SaveChip(Chip("Old"), projectName);
			ChipDescription renamed = Chip("New");
			Saver.RenameChip("Old", renamed, projectName);

			Assert.IsFalse(File.Exists(ChipPath("Old")));
			Assert.AreEqual("New", Loader.LoadProjectChipDescription(projectName, "New").Name);
		}

		[Test]
		public void CaseOnlyRenameKeepsTheChip()
		{
			Saver.SaveChip(Chip("adder"), projectName);
			Saver.RenameChip("adder", Chip("Adder"), projectName);

			string[] files = Directory.GetFiles(SavePaths.GetChipsPath(projectName), "*.json").Select(Path.GetFileName).ToArray();
			CollectionAssert.AreEqual(new[] { "Adder.json" }, files);
			Assert.AreEqual("Adder", Loader.LoadProjectChipDescription(projectName, "Adder").Name);
		}

		[Test]
		public void DeleteMovesTheChipToDeletedChipsAndDropsItsBackup()
		{
			Saver.SaveChip(Chip("Gone"), projectName);
			Saver.SaveChip(Chip("Gone"), projectName);
			Assert.IsTrue(File.Exists(ChipPath("Gone") + ".bak"));

			Saver.DeleteChip("Gone", projectName);

			Assert.IsFalse(File.Exists(ChipPath("Gone")));
			Assert.IsFalse(File.Exists(ChipPath("Gone") + ".bak"), "a stale backup would resurrect the chip");
			Assert.IsTrue(File.Exists(Path.Combine(SavePaths.GetDeletedChipsPath(projectName), "Gone.json")));
		}
		// The renames (Rewired, then JANGS): data of an earlier version is found and copied over.
		static string TempRoot()
		{
			string root = Path.Combine(Path.GetTempPath(), "SandwiredMigrationTest_" + Guid.NewGuid().ToString("N").Substring(0, 12));
			Directory.CreateDirectory(root);
			return root;
		}

		static void WriteSave(string folder, string settings)
		{
			Directory.CreateDirectory(Path.Combine(folder, "Projects", "Mine"));
			File.WriteAllText(Path.Combine(folder, "Projects", "Mine", SavePaths.ProjectFileName), "{}");
			File.WriteAllText(Path.Combine(folder, "AppSettings.json"), settings);
		}

		[Test]
		public void DesktopFindsRewiredDataUnderTheOriginalAppName()
		{
			string root = TempRoot();
			try
			{
				string persistent = Path.Combine(root, "Sandwired", "Sandwired");
				Directory.CreateDirectory(persistent);
				string original = Path.Combine(root, "SebastianLague", "Digital-Logic-Sim");
				WriteSave(original, "original");
				WriteSave(Path.Combine(original, "Rewired"), "rewired");

				string source = SavePaths.LegacyDataFolders(persistent, RuntimePlatform.LinuxPlayer).First(SavePaths.HasSaveData);
				Assert.AreEqual(Path.Combine(original, "Rewired"), source);

				string target = Path.Combine(persistent, "Sandwired");
				SavePaths.CopySaveData(source, target);
				Assert.AreEqual("rewired", File.ReadAllText(Path.Combine(target, "AppSettings.json")));
				Assert.IsTrue(File.Exists(Path.Combine(target, "Projects", "Mine", SavePaths.ProjectFileName)));
				Assert.IsTrue(File.Exists(Path.Combine(original, "Rewired", "AppSettings.json")), "the old data stays where it was");
				Assert.IsFalse(Directory.Exists(target + "_migrating"));
			}
			finally
			{
				Directory.Delete(root, true);
			}
		}

		[Test]
		public void DesktopFindsJangsDataUnderItsOwnCompanyAndProductName()
		{
			string root = TempRoot();
			try
			{
				string persistent = Path.Combine(root, "Sandwired", "Sandwired");
				Directory.CreateDirectory(persistent);
				WriteSave(Path.Combine(root, "SebastianLague", "Digital-Logic-Sim", "Rewired"), "rewired");
				string jangs = Path.Combine(root, "JANGS", "JANGS", "JANGS");
				WriteSave(jangs, "jangs");

				Assert.AreEqual(jangs, SavePaths.LegacyDataFolders(persistent, RuntimePlatform.WindowsPlayer).First(SavePaths.HasSaveData));
				Assert.AreEqual(jangs, SavePaths.LegacyDataFolders(persistent, RuntimePlatform.LinuxPlayer).First(SavePaths.HasSaveData));
			}
			finally
			{
				Directory.Delete(root, true);
			}
		}

		[Test]
		public void BrowserFindsJangsDataOfAnotherPageOfTheSite()
		{
			string root = TempRoot();
			try
			{
				string persistent = Path.Combine(root, "newpage");
				Directory.CreateDirectory(persistent);
				WriteSave(Path.Combine(root, "oldpage", "JANGS"), "jangs");

				Assert.AreEqual(Path.Combine(root, "oldpage", "JANGS"), SavePaths.LegacyDataFolders(persistent, RuntimePlatform.WebGLPlayer).First(SavePaths.HasSaveData));
			}
			finally
			{
				Directory.Delete(root, true);
			}
		}

		[Test]
		public void DesktopFallsBackToTheOriginalAppFolder()
		{
			string root = TempRoot();
			try
			{
				string persistent = Path.Combine(root, "Sandwired", "Sandwired");
				Directory.CreateDirectory(persistent);
				File.WriteAllText(Path.Combine(persistent, "Player.log"), "not save data");
				string original = Path.Combine(root, "SebastianLague", "Digital-Logic-Sim");
				WriteSave(original, "original");

				Assert.AreEqual(original, SavePaths.LegacyDataFolders(persistent, RuntimePlatform.WindowsPlayer).First(SavePaths.HasSaveData));
			}
			finally
			{
				Directory.Delete(root, true);
			}
		}

		[Test]
		public void BrowserFindsTheNewestRewiredDataOfAnotherPageOfTheSite()
		{
			string root = TempRoot();
			try
			{
				string persistent = Path.Combine(root, "newpage");
				Directory.CreateDirectory(persistent);
				WriteSave(Path.Combine(root, "olderpage", "Rewired"), "older");
				WriteSave(Path.Combine(root, "oldpage", "Rewired"), "old");
				File.SetLastWriteTimeUtc(Path.Combine(root, "olderpage", "Rewired", "AppSettings.json"), DateTime.UtcNow.AddDays(-5));
				Directory.CreateDirectory(Path.Combine(root, "emptypage", "Rewired"));

				string source = SavePaths.LegacyDataFolders(persistent, RuntimePlatform.WebGLPlayer).First(SavePaths.HasSaveData);
				Assert.AreEqual(Path.Combine(root, "oldpage", "Rewired"), source);

				WriteSave(Path.Combine(persistent, "Rewired"), "same page");
				Assert.AreEqual(Path.Combine(persistent, "Rewired"), SavePaths.LegacyDataFolders(persistent, RuntimePlatform.WebGLPlayer).First(SavePaths.HasSaveData));
			}
			finally
			{
				Directory.Delete(root, true);
			}
		}
	}
}
