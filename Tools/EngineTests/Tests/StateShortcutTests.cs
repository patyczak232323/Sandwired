using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// StateShortcut does what a chip with memory does without simulating its gates. Nobody may
	// notice: it has to leave the same outputs, and the same value on every gate inside, as the
	// gates themselves. Here the same chip runs both ways, side by side, and everything is
	// compared after every change of the inputs.
	public class StateShortcutTests
	{
		[SetUp]
		public void SetUp()
		{
			FeedbackJitCompiler.NotifyDescriptionsChanged();
			// So that the speed of the machine does not decide what the shortcut does.
			StateShortcut.StartMilliseconds = int.MaxValue / 2;
		}

		[TearDown]
		public void TearDown()
		{
			StateShortcut.Enabled = true;
			StateShortcut.StartMilliseconds = 200;
			SandwiredEngine.Reset();
		}

		// Every chip with memory of an example project that runs as one program. Changes in
		// the control blocks of the Z80 that never happen in the running computer are left to
		// the gates now and then; its registers and its RAM must take the shortcut.
		[TestCase("Basics")]
		[TestCase("Clock")]
		[TestCase("Computer")]
		[TestCase("Z80", "REGISTER 8", "REGISTERS", "RAM 64", "RAM 256")]
		public void ChipsOfTheExamplesMatchTheirGates(string project, params string[] shortcuts)
		{
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject(project);
			int compared = 0;
			foreach (ChipDescription chip in chips)
			{
				int size = Compare(chip, library, new Random(7), gates => Math.Clamp(6_000_000 / gates, 400, 6000), out int used, out int steps);
				if (size == 0) continue;
				compared++;
				TestContext.WriteLine($"{chip.Name}: {used} of {steps} changes done by the shortcut");
				// RAM 64 and the others must really take the shortcut, not just be right.
				if (shortcuts.Length > 0 ? shortcuts.Contains(chip.Name) : size >= 8) Assert.Greater(used, steps * 9 / 10, chip.Name + ": changes done by the shortcut");
			}

			Assert.Greater(compared, 2);
		}

		[TestCase("Ram4x4", "DffBit", "Reg4")]
		[TestCase("Reg4", "DffBit")]
		public void SavedChipsMatchTheirGates(string name, params string[] parts)
		{
			ChipLibrary library = TestLibrary.Create();
			foreach (string part in parts) SavedChips.Load(part, library);
			ChipDescription chip = SavedChips.Load(name, library);
			Assert.Greater(Compare(chip, library, new Random(8), _ => 6000, out int used, out int steps), 0);
			Assert.Greater(used, steps * 9 / 10, "changes done by the shortcut");
		}

		// NANDs wired at random: latches of every shape, races, glitches and oscillations that no
		// one would build. Whatever the shortcut cannot do it must leave to the gates.
		[Test]
		public void RandomCircuitsMatchTheirGates()
		{
			int compared = 0, total = 0, all = 0;
			for (int seed = 0; seed < 1500; seed++)
			{
				Random random = new(seed);
				ChipDescription chip = RandomCircuit(random, out ChipLibrary library);
				if (Compare(chip, library, random, _ => 120, out int used, out int steps) == 0) continue;
				compared++;
				total += used;
				all += steps;
			}

			TestContext.WriteLine($"{compared} circuits, {total} of {all} changes done by the shortcut");
			Assert.Greater(compared, 700);
			Assert.Greater(total, all / 4);
		}

		static ChipDescription RandomCircuit(Random random, out ChipLibrary library)
		{
			library = TestLibrary.Create();
			ChipBuilder chip = new("Random");
			List<PinAddress> sources = new();
			int inputs = random.Next(2, 6);
			for (int i = 0; i < inputs; i++) sources.Add(chip.Input("I" + i));

			string splitName = ChipTypeHelper.GetName(ChipType.Split_4To1Bit), mergeName = ChipTypeHelper.GetName(ChipType.Merge_1To4Bit);
			string bufferName = ChipTypeHelper.GetName(ChipType.TriStateBuffer);
			ChipDescription split = library.GetChipDescription(splitName), merge = library.GetChipDescription(mergeName), buffer = library.GetChipDescription(bufferName);
			if (random.Next(2) == 0)
			{
				int splitter = chip.Chip(splitName);
				chip.Wire(chip.Input("BUS", PinBitCount.Bit4), new PinAddress(splitter, split.InputPins[0].ID));
				foreach (PinDescription pin in split.OutputPins) sources.Add(new PinAddress(splitter, pin.ID));
			}

			string nand = ChipTypeHelper.GetName(ChipType.Nand);
			int[] gates = Enumerable.Range(0, random.Next(8, 40)).Select(_ => chip.Chip(nand)).ToArray();
			int outside = sources.Count;
			// Mostly wired to gates just before, now and then to one behind: small loops. More
			// of them and hardly any circuit ever comes to rest.
			int loops = random.Next(4, 16);
			PinAddress Source(int gate)
			{
				if (gate == 0 || random.Next(3) == 0) return sources[random.Next(outside)];
				int other = random.Next(loops) == 0 ? gate + random.Next(1, 4) : gate - random.Next(1, 7);
				return ChipBuilder.NandOutput(gates[Math.Clamp(other, 0, gates.Length - 1)]);
			}
			for (int i = 0; i < gates.Length; i++)
			{
				chip.Wire(Source(i), new PinAddress(gates[i], ChipBuilder.NandInA));
				// Some inputs stay unconnected.
				if (random.Next(30) > 0) chip.Wire(Source(i), new PinAddress(gates[i], ChipBuilder.NandInB));
			}

			int merger = chip.Chip(mergeName);
			foreach (PinDescription pin in merge.InputPins) chip.Wire(ChipBuilder.NandOutput(gates[random.Next(gates.Length)]), new PinAddress(merger, pin.ID));
			chip.Wire(new PinAddress(merger, merge.OutputPins[0].ID), chip.Output("Q", PinBitCount.Bit4));
			int connect = chip.Chip(bufferName);
			for (int i = 0; i < 2; i++) chip.Wire(ChipBuilder.NandOutput(gates[random.Next(gates.Length)]), new PinAddress(connect, buffer.InputPins[i].ID));
			chip.Wire(new PinAddress(connect, buffer.OutputPins[0].ID), chip.Output("T"));
			chip.Wire(sources[0], chip.Output("PASS"));
			// Inputs and gates side by side on a bus, some of its bits undriven, with a buffer at
			// times: what is disconnected must show at the output.
			int mixer = chip.Chip(mergeName);
			foreach (PinDescription pin in merge.InputPins)
			{
				if (random.Next(3) == 0) continue;
				chip.Wire(random.Next(2) == 0 ? sources[random.Next(outside)] : ChipBuilder.NandOutput(gates[random.Next(gates.Length)]), new PinAddress(mixer, pin.ID));
			}
			PinAddress mixed = new(mixer, merge.OutputPins[0].ID);
			if (random.Next(2) == 0)
			{
				int again = chip.Chip(splitName);
				chip.Wire(mixed, new PinAddress(again, split.InputPins[0].ID));
				int connectMixed = chip.Chip(bufferName);
				chip.Wire(new PinAddress(again, split.OutputPins[random.Next(4)].ID), new PinAddress(connectMixed, buffer.InputPins[0].ID));
				chip.Wire(ChipBuilder.NandOutput(gates[random.Next(gates.Length)]), new PinAddress(connectMixed, buffer.InputPins[1].ID));
				chip.Wire(new PinAddress(connectMixed, buffer.OutputPins[0].ID), chip.Output("MIXBIT"));
			}
			chip.Wire(mixed, chip.Output("MIX", PinBitCount.Bit4));

			ChipDescription description = chip.Build();
			library.NotifyChipSaved(description, false);
			return description;
		}

		// Runs a chip on its gates and by the shortcut. Returns its size, or 0 if it is not a
		// chip with memory that can run as one program.
		static int Compare(ChipDescription description, ChipLibrary library, Random random, Func<int, int> stepsForSize, out int used, out int steps)
		{
			used = steps = 0;
			SimChip gateRoot = SandwiredEngine.BuildChip(description, library);
			CompiledFeedbackProgram program = FeedbackJitCompiler.TryCompileStandalone(gateRoot, description.Name);
			if (program == null) return 0;
			SimChip shortRoot = SandwiredEngine.BuildChip(description, library);
			CompiledFeedbackExecutor gates = program.CreateExecutor(gateRoot), shortcut = program.CreateExecutor(shortRoot);
			gates.SynchronizeFromChipTree();
			shortcut.SynchronizeFromChipTree();
			List<SimPin> gatePins = PrimitiveOutputs(gateRoot), shortPins = PrimitiveOutputs(shortRoot);

			int count = stepsForSize(program.PrimitiveNodeCount);
			for (int step = 0; step < count; step++)
			{
				// Mostly one input at a time, sometimes several at the same moment.
				int changes = random.Next(4) == 0 ? random.Next(1, gateRoot.InputPins.Length + 1) : 1;
				for (int change = 0; change < changes; change++)
				{
					int i = random.Next(gateRoot.InputPins.Length);
					uint highest = (1u << (int)description.InputPins[i].BitCount) - 1;
					uint value = gateRoot.InputPins[i].State;
					value = highest == 1 || random.Next(3) == 0 ? (value ^ 1u) & highest : (uint)random.Next(0, (int)highest + 1);
					if (random.Next(200) == 0) value = 0xFFFF0000u;
					gateRoot.InputPins[i].State = shortRoot.InputPins[i].State = value;
				}

				StateShortcut.Enabled = false;
				bool gatesConverged = gates.Evaluate(gateRoot, out uint[] expected, out _);
				StateShortcut.Enabled = true;
				bool shortcutBefore = shortcut.UsesShortcut;
				bool shortcutConverged = shortcut.Evaluate(shortRoot, out uint[] actual, out _);
				steps++;
				if (shortcutBefore && shortcut.UsesShortcut) used++;

				string at = $"{description.Name}, step {step} (shortcut {shortcutBefore}, then {shortcut.UsesShortcut})";
				Assert.AreEqual(gatesConverged, shortcutConverged, at + ": convergence");
				CollectionAssert.AreEqual(expected, actual, at + ": outputs");

				// Reads the gates without stopping the shortcut, like a replay snapshot does.
				if (program.PrimitiveNodeCount < 1000 || step % 16 == 0)
				{
					gates.MaterializeState();
					shortcut.MaterializeState();
					for (int i = 0; i < gatePins.Count; i++)
					{
						if (gatePins[i].State != shortPins[i].State) Assert.Fail($"{at}: gate output {i}");
					}
				}

				if (shortcutConverged && !shortcut.UsesShortcut) shortcut.TryUseShortcut(wait: true);
			}

			return program.PrimitiveNodeCount;
		}

		// The whole Computer, playing Snake: every pin the simulator keeps up to date is the
		// same after every step, also while the player looks inside the RAM and leaves again.
		[Test]
		public void ComputerIsTheSameAndCanBeOpened()
		{
			List<uint> gates = RunComputer(false, out bool usedByGates);
			List<uint> shortcut = RunComputer(true, out bool usedByShortcut);
			Assert.IsFalse(usedByGates);
			Assert.IsTrue(usedByShortcut, "the RAM should have taken the shortcut");
			for (int i = 0; i < gates.Count; i++)
			{
				if (gates[i] != shortcut[i]) Assert.Fail($"pin state {i} of {gates.Count} differs");
			}
		}

		static List<uint> RunComputer(bool useShortcut, out bool used)
		{
			StateShortcut.Enabled = useShortcut;
			FeedbackJitCompiler.NotifyDescriptionsChanged();
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject("Computer");
			BackendDeterminismTests.SeedPowerOn();
			// Tables finish at different times and change how many delta cycles a step takes.
			TestCircuit circuit = new(chips.Single(c => c.Name == "COMPUTER"), library, EnginePaths.Force(EnginePath.FeedbackJit));
			SandwiredEngine.StepsPerClockTransition = 1;
			SimChip ram = circuit.Root.SubChips.Single(c => c.Description.Name == "RAM 64");
			used = false;

			List<uint> seen = new();
			for (int part = 0; part < 6; part++)
			{
				for (int step = 0; step < 1500; step++)
				{
					circuit.Step();
					foreach (SimChip chip in circuit.Root.SubChips) seen.AddRange(chip.OutputPins.Select(p => p.State));
				}
				// On a slow machine the other thread may not be done with it yet.
				if (useShortcut && !ram.FeedbackExecutor.UsesShortcut) ram.FeedbackExecutor.TryUseShortcut(wait: true);
				used |= ram.FeedbackExecutor.UsesShortcut;

				// Open the RAM: its own gates run now, and show what they hold.
				SandwiredEngine.SetInspectionChip(ram);
				circuit.Step();
				Assert.IsFalse(ram.FeedbackExecutor.RuntimeActive, "the opened chip must run on its gates");
				for (int step = 0; step < 50; step++)
				{
					circuit.Step();
					seen.AddRange(PinsOneLevelDown(ram));
				}
				SandwiredEngine.SetInspectionChip(null);
			}

			SandwiredEngine.MaterializeStateForSnapshot(circuit.Root);
			seen.AddRange(PrimitiveOutputs(ram).Select(p => p.State));
			return seen;
		}

		static IEnumerable<uint> PinsOneLevelDown(SimChip chip) =>
			chip.SubChips.SelectMany(sub => sub.InputPins.Concat(sub.OutputPins)).Select(p => p.State);

		static List<SimPin> PrimitiveOutputs(SimChip chip) => chip.ChipType != ChipType.Custom
			? chip.OutputPins.ToList()
			: chip.SubChips.SelectMany(PrimitiveOutputs).ToList();
	}
}
