using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using DLS.Simulation;
using NUnit.Framework;
using UnityEngine;
using static DLS.Tests.ChipBuilder;

namespace DLS.Tests
{
	// Projects with a chip inside itself open again, and changes that were not saved when the
	// game ended can be found.
	public class ProjectRepairTests
	{
		string projectName;

		[SetUp]
		public void SetUp() => projectName = "SandwiredRepairTest_" + Guid.NewGuid().ToString("N").Substring(0, 12);

		[TearDown]
		public void TearDown()
		{
			foreach (string name in new[] { projectName, projectName + " 2" })
			{
				RecoveryFile.Delete(name);
				if (Directory.Exists(SavePaths.GetProjectPath(name))) Directory.Delete(SavePaths.GetProjectPath(name), true);
			}
		}

		// NOT: input to NAND to output, and the given parts.
		static ChipBuilder Inverter(string name, out PinAddress input, out PinAddress output)
		{
			ChipBuilder b = new(name);
			input = b.Input("A");
			output = b.Output("Y");
			b.Wire(NandOutput(b.Nand(input, input)), output);
			return b;
		}

		static ChipDescription Holding(string name, params string[] parts)
		{
			ChipBuilder b = Inverter(name, out _, out _);
			foreach (string part in parts) b.Chip(part);
			return b.Build();
		}

		[Test]
		public void ChipInsideItselfIsTakenOut()
		{
			ChipBuilder b = Inverter("X", out PinAddress input, out PinAddress output);
			int self = b.Chip("x"); // names do not depend on case
			b.Wire(input, Pin(self, 1));
			b.Wire(Pin(self, 2), output);
			ChipDescription chip = b.Build();
			chip.Displays = new[] { new DisplayDescription(self, Vector2.zero, 1) };
			Assert.Throws<InvalidDataException>(() => Simulator.BuildSimChip(chip, TestLibrary.Create(chip)));

			List<ProjectRepair.Removed> removed = ProjectRepair.RemoveCycles(new[] { chip });

			Assert.AreEqual(1, removed.Count);
			Assert.AreEqual(("X", "X"), (removed[0].Name, removed[0].From));
			Assert.AreEqual(1, chip.SubChips.Length);
			Assert.AreEqual(3, chip.Wires.Length, "the wires of the NAND stay");
			Assert.IsEmpty(chip.Displays);
			Assert.DoesNotThrow(() => Simulator.BuildSimChip(chip, TestLibrary.Create(chip)));
		}

		[Test]
		public void InALongerCircleThePartWithTheFewestWiresGoes()
		{
			ChipBuilder a = Inverter("A", out PinAddress input, out PinAddress output);
			int inside = a.Chip("B");
			a.Wire(input, Pin(inside, 1));
			a.Wire(Pin(inside, 2), output);
			ChipDescription chipA = a.Build();
			ChipDescription chipB = Holding("B", "C");
			chipB.Wires = chipB.Wires.Append(new WireDescription { SourcePinAddress = Pin(chipB.SubChips[1].ID, 1), TargetPinAddress = Pin(1, 0), ConnectedWireIndex = -1, Points = Array.Empty<Vector2>() }).ToArray();
			ChipDescription chipC = Holding("C", "A", "A");

			List<ProjectRepair.Removed> removed = ProjectRepair.RemoveCycles(new[] { chipA, chipB, chipC });

			Assert.AreEqual(1, removed.Count);
			Assert.AreEqual(("A", "C"), (removed[0].Name, removed[0].From));
			Assert.AreEqual(1, chipC.SubChips.Length);
			Assert.AreEqual(2, chipB.SubChips.Length);
			Assert.AreEqual(2, chipA.SubChips.Length);
			ChipLibrary library = TestLibrary.Create(chipA, chipB, chipC);
			foreach (ChipDescription chip in new[] { chipA, chipB, chipC }) Assert.DoesNotThrow(() => Simulator.BuildSimChip(chip, library));
		}

		[Test]
		public void SoundProjectsAreLeftAlone()
		{
			ChipDescription low = Holding("LOW");
			ChipDescription middle = Holding("MIDDLE", "LOW", "LOW", "A CHIP THAT IS GONE");
			ChipDescription top = Holding("TOP", "MIDDLE", "LOW");
			string before = string.Concat(new[] { top, middle, low }.Select(Serializer.SerializeChipDescription));

			Assert.IsEmpty(ProjectRepair.RemoveCycles(new[] { top, middle, low }));
			Assert.AreEqual(before, string.Concat(new[] { top, middle, low }.Select(Serializer.SerializeChipDescription)));
		}

		[Test]
		public void WiresThatBranchOffARemovedWireStay()
		{
			ChipBuilder b = new("X");
			PinAddress input = b.Input("A");
			PinAddress output = b.Output("Y");
			int self = b.Chip("X");
			b.Wire(input, Pin(self, 1)); // 0: goes
			b.Wire(input, output); // 1: branches off 0
			b.Wire(input, output); // 2: branches off 1
			ChipDescription chip = b.Build();
			chip.Wires[1].ConnectionType = WireConnectionType.ToWireSource;
			chip.Wires[1].ConnectedWireIndex = 0;
			chip.Wires[1].ConnectedWireSegmentIndex = 0;
			chip.Wires[2].ConnectionType = WireConnectionType.ToWireSource;
			chip.Wires[2].ConnectedWireIndex = 1;
			chip.Wires[2].ConnectedWireSegmentIndex = 0;

			ProjectRepair.RemoveCycles(new[] { chip });

			Assert.AreEqual(2, chip.Wires.Length);
			Assert.AreEqual((WireConnectionType.ToPins, -1), (chip.Wires[0].ConnectionType, chip.Wires[0].ConnectedWireIndex));
			Assert.AreEqual((WireConnectionType.ToWireSource, 0), (chip.Wires[1].ConnectionType, chip.Wires[1].ConnectedWireIndex));
		}

		[Test]
		public void TheFileIsRepairedAndTheOldOneKept()
		{
			ChipDescription chip = Holding("X", "X");
			Saver.SaveChip(chip, projectName);
			Saver.SaveProjectDescription(new ProjectDescription { ProjectName = projectName, AllCustomChipNames = new[] { "X" } });
			string before = File.ReadAllText(SavePaths.GetProjectChipPath(projectName, "X"));

			Project project = Loader.LoadProject(projectName);

			Assert.AreEqual(1, project.repairs.Count);
			Assert.AreEqual(1, project.chipLibrary.GetChipDescription("X").SubChips.Length);

			Assert.AreEqual(1, Loader.LoadProjectChipDescription(projectName, "X").SubChips.Length);
			Assert.AreEqual(before, File.ReadAllText(Path.Combine(SavePaths.GetDeletedChipsPath(projectName), "X.json")));
			Assert.IsEmpty(Loader.LoadProject(projectName).repairs);
		}

		// ---- Unsaved changes ----

		[Test]
		public void UnsavedChangesAreKeptAsTheyWere()
		{
			ChipDescription chip = Holding("X", "OTHER");
			chip.SubChips[1].Label = "2026-12-22T10:00:00"; // a label that looks like a date stays text
			DateTime time = new(2026, 12, 22, 14, 5, 0);
			RecoveryFile.Write(projectName, chip, "X", time);
			RecoveryFile.Write(projectName, chip, "X", time); // over an older one

			RecoveryFile read = RecoveryFile.Read(projectName);

			Assert.AreEqual(("X", time), (read.SavedName, read.Time));
			Assert.AreEqual(Serializer.SerializeChipDescription(chip), Serializer.SerializeChipDescription(read.Chip));

			chip.Name = string.Empty; // never saved
			RecoveryFile.Write(projectName, chip, null, time);
			Assert.IsNull(RecoveryFile.Read(projectName).SavedName);

			RecoveryFile.Delete(projectName);
			Assert.IsFalse(RecoveryFile.Exists(projectName));
			Assert.IsNull(RecoveryFile.Read(projectName));
		}

		[Test]
		public void UnsavedChangesFollowTheProject()
		{
			Saver.SaveProjectDescription(new ProjectDescription { ProjectName = projectName, AllCustomChipNames = Array.Empty<string>() });
			RecoveryFile.Write(projectName, Holding("X"), "X", DateTime.Now);

			int changes = WebStorage.Changes;
			RecoveryFile.Write(projectName, Holding("X"), "X", DateTime.Now);
			Assert.AreEqual(changes, WebStorage.Changes, "the cloud has nothing to send");

			Saver.RenameProject(projectName, projectName + " 2");
			Assert.IsFalse(RecoveryFile.Exists(projectName));
			Assert.IsTrue(RecoveryFile.Exists(projectName + " 2"));

			Saver.DeleteProject(projectName + " 2", false);
			Assert.IsFalse(RecoveryFile.Exists(projectName + " 2"));
		}

		[Test]
		public void DamagedCopyIsIgnored()
		{
			RecoveryFile.Write(projectName, Holding("X"), "X", DateTime.Now);
			File.WriteAllText(Path.Combine(SavePaths.AllData, "Recovery", projectName + ".json"), "{\"Chip\":");
			Assert.IsNull(RecoveryFile.Read(projectName));
		}
	}
}
