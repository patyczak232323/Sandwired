using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// A signal that passes gates on ways of different length can switch twice: a pulse as short
	// as a gate delay or two. Real circuits are built on that (edge detectors, pulse shapers),
	// and real mistakes are made of it. So a closed chip must let the same pulses out as its
	// gates would, no matter how it is evaluated.
	public class PulseTests
	{
		[SetUp]
		public void SetUp()
		{
			FeedbackJitCompiler.NotifyDescriptionsChanged();
			TimingAnalysis.WaitForResults = true;
		}

		[TearDown]
		public void TearDown()
		{
			TimingAnalysis.WaitForResults = false;
			SandwiredEngine.Reset();
		}

		static PinAddress Out(int nand) => ChipBuilder.NandOutput(nand);
		static PinAddress Pin(int chip, ChipDescription d, string name) => new(chip, d.InputPins.Concat(d.OutputPins).First(p => p.Name == name).ID);

		static void Latch(ChipBuilder b, PinAddress setLow, PinAddress resetLow, out PinAddress q)
		{
			string nand = ChipTypeHelper.GetName(ChipType.Nand);
			int x = b.Chip(nand), z = b.Chip(nand);
			b.Wire(setLow, new PinAddress(x, ChipBuilder.NandInA));
			b.Wire(Out(z), new PinAddress(x, ChipBuilder.NandInB));
			b.Wire(resetLow, new PinAddress(z, ChipBuilder.NandInA));
			b.Wire(Out(x), new PinAddress(z, ChipBuilder.NandInB));
			q = Out(x);
		}

		// Y goes low for as many gate delays as there are inverters when A rises.
		static ChipDescription PulseShaper(int inverters, bool memory)
		{
			ChipBuilder b = new("PULSE");
			PinAddress a = b.Input("A"), last = a, r = b.Input("R"), y = b.Output("Y");
			for (int i = 0; i < inverters; i++) last = Out(b.Nand(last, last));
			b.Wire(Out(b.Nand(a, last)), y);
			// Has nothing to do with it, but makes it a chip with memory.
			if (memory) Latch(b, r, last, out _);
			return b.Build();
		}

		[Test, Combinatorial]
		public void LatchCatchesThePulseOfAClosedChip([Values(1, 2, 3, 5, 7)] int inverters, [Values] bool memory, [Values] bool latchClosed)
		{
			ChipDescription pulse = PulseShaper(inverters, memory);
			ChipBuilder l = new("LATCH");
			Latch(l, l.Input("S"), l.Input("R"), out PinAddress stored);
			l.Wire(stored, l.Output("Q"));
			ChipDescription latch = l.Build();

			ChipBuilder b = new("ROOT");
			PinAddress a = b.Input("A"), r = b.Input("R"), q = b.Output("Q");
			int p = b.Chip(pulse.Name);
			b.Wire(a, Pin(p, pulse, "A"));
			b.Wire(r, Pin(p, pulse, "R"));
			if (latchClosed)
			{
				int closed = b.Chip(latch.Name);
				b.Wire(Pin(p, pulse, "Y"), Pin(closed, latch, "S"));
				b.Wire(r, Pin(closed, latch, "R"));
				b.Wire(Pin(closed, latch, "Q"), q);
			}
			else
			{
				Latch(b, Pin(p, pulse, "Y"), r, out stored);
				b.Wire(stored, q);
			}

			uint Run(bool gates)
			{
				TestCircuit t = new(b.Build(), TestLibrary.Create(pulse, latch), gates ? EnginePaths.Force(EnginePath.Reference) : WaitForTables);
				t.Set("A", inverters % 2 == 0 ? 1u : 0u);
				t.Set("R", 0);
				t.Step(3);
				t.Set("R", 1);
				t.Step(3);
				t.Set("A", inverters % 2 == 0 ? 0u : 1u);
				t.Step(3);
				return t.Get("Q");
			}

			uint expected = Run(true);
			if (inverters is 3 or 5 or 7) Assert.AreEqual(1, expected, "the latch should catch it");
			Assert.AreEqual(expected, Run(false));
		}

		static void WaitForTables(SimChip root)
		{
			foreach (SimChip chip in root.SubChips)
			{
				if (chip.MemoCache != null) EnginePaths.WaitUntilBuilt(chip.MemoCache);
			}
		}

		// A few closed chips of gates wired at random, with loops inside them and between them,
		// and loose gates in between. After every change all pins are what the gates give.
		[TestCase(0)]
		[TestCase(1)]
		[TestCase(2)]
		[TestCase(3)]
		public void RandomClosedChipsMatchTheirGates(int part)
		{
			int compared = 0, steps = 0, atOnce = 0, closed = 0;
			for (int seed = part * 400; seed < (part + 1) * 400; seed++)
			{
				Random random = new(seed);
				List<ChipDescription> parts = new();
				ChipDescription root = RandomCircuit(random, "ROOT", seed % 3 == 0, seed % 2 == 0, random.Next(3) == 0 ? 2 : 1, parts);
				if (Compare(root, parts, seed, ref steps, ref atOnce, ref closed)) compared++;
			}

			TestContext.WriteLine($"{compared} circuits, {steps} changes, {atOnce} of them with closed chips at once, {closed} closed chips");
			Assert.Greater(compared, 150);
			Assert.Greater(atOnce, 0);
		}

		static bool Compare(ChipDescription root, List<ChipDescription> parts, int seed, ref int steps, ref int atOnce, ref int closed)
		{
			const int Steps = 60;
			List<uint[]> expected = new();
			for (int run = 0; run < 2; run++)
			{
				bool gates = run == 0;
				BackendDeterminismTests.SeedPowerOn();
				TestCircuit t = new(root, TestLibrary.Create(parts.ToArray()), gates ? EnginePaths.Force(EnginePath.Reference) : seed % 5 == 0 ? WaitForTables : EnginePaths.Force(EnginePath.FeedbackJit));
				Random random = new(seed + 1);
				// Mostly a clock.
				bool clocked = random.Next(2) == 0;
				for (int step = 0; step < Steps; step++)
				{
					int changes = random.Next(3) == 0 ? random.Next(1, root.InputPins.Length + 1) : 1;
					if (clocked && random.Next(4) > 0) t.Set(root.InputPins[0].Name, (uint)step & 1);
					else
					{
						for (int i = 0; i < changes; i++) t.Set(root.InputPins[random.Next(root.InputPins.Length)].Name, (uint)random.Next(2));
					}
					// The player looks into a chip, and into one in it, and leaves again.
					int view = random.Next(12);
					if (seed % 4 != 0 && view < 2) SandwiredEngine.SetInspectionChip(view == 0 ? null : AnyInside(t.Root, random));
					t.Step();
					// Gates that never come to rest end up anywhere.
					if (gates && (!t.Diagnostics.SettleConverged || t.Diagnostics.DeltaCycles > 200)) break;
					if (!gates && step >= expected.Count) break;

					if (!gates)
					{
						steps++;
						if (!DeterministicSimulator.ClosedChipsStep && DeterministicSimulator.ClosedChipCount > 0) atOnce++;
						if (step == 5) closed += DeterministicSimulator.ClosedChipCount;
						SandwiredEngine.MaterializeStateForSnapshot(t.Root);
					}
					uint[] state = AllOutputs(t.Root).Select(p => p.State).ToArray();
					if (gates) expected.Add(state);
					else
					{
						bool[] kept = AllOutputsKept(t.Root).ToArray();
						for (int i = 0; i < state.Length; i++)
						{
							if (kept[i] && state[i] != expected[step][i]) Assert.Fail($"seed {seed}, step {step}: output {i} of {state.Length} is {state[i]:X}, stepping {DeterministicSimulator.ClosedChipsStep}");
						}
					}
				}
				if (gates && expected.Count < 5) return false;
			}

			return true;
		}

		static SimChip AnyInside(SimChip chip, Random random)
		{
			SimChip[] inside = chip.SubChips.Where(c => c.ChipType == ChipType.Custom).ToArray();
			return inside.Length == 0 || random.Next(4) == 0 ? chip : AnyInside(inside[random.Next(inside.Length)], random);
		}

		// Those of all gates, and of the circuit.
		static IEnumerable<SimPin> AllOutputs(SimChip root) => Gates(root, true).SelectMany(g => g.gate.OutputPins).Concat(root.OutputPins);
		static IEnumerable<bool> AllOutputsKept(SimChip root) => Gates(root, true).SelectMany(g => g.gate.OutputPins.Select(_ => g.kept)).Concat(root.OutputPins.Select(_ => true));

		// kept: whether its pins are kept up to date. Inside a closed chip without memory they
		// are not; they follow from the inputs as soon as the player looks.
		static IEnumerable<(SimChip gate, bool kept)> Gates(SimChip chip, bool kept)
		{
			if (chip.ChipType != ChipType.Custom) return new[] { (chip, kept) };
			return chip.SubChips.OrderBy(c => c.ID).SelectMany(c => Gates(c, kept && (!DeterministicSimulator.IsClosed(chip) || chip.FeedbackExecutor is { RuntimeActive: true })));
		}

		static ChipDescription RandomCircuit(Random random, string name, bool loops, bool looseGates, int depth, List<ChipDescription> all)
		{
			ChipDescription[] parts = Enumerable.Range(0, random.Next(2, 5)).Select(i => depth > 1 && random.Next(2) == 0
				? RandomCircuit(random, name + "_" + i, false, looseGates, depth - 1, all)
				: RandomPart(random, name + "_PART" + i)).ToArray();
			all.AddRange(parts);
			ChipBuilder b = new(name);
			List<PinAddress> sources = new();
			int inputs = random.Next(2, 6);
			for (int i = 0; i < inputs; i++) sources.Add(b.Input("I" + i));
			// The clock, or one that is let through at times.
			PinAddress Clock()
			{
				if (random.Next(2) == 0) return sources[0];
				PinAddress gated = Out(b.Nand(sources[0], sources[random.Next(sources.Count)]));
				return random.Next(3) == 0 ? gated : Out(b.Nand(gated, gated));
			}

			int[] chips = parts.Select(p => b.Chip(p.Name)).ToArray();
			List<(int chip, int input)> later = new();
			for (int i = 0; i < parts.Length; i++)
			{
				foreach (PinDescription pin in parts[i].InputPins)
				{
					PinAddress target = new(chips[i], pin.ID);
					// From a chip further on: a loop on the outside.
					if (loops && random.Next(6) == 0)
					{
						int other = random.Next(parts.Length);
						b.Wire(new PinAddress(chips[other], parts[other].OutputPins[random.Next(parts[other].OutputPins.Length)].ID), target);
					}
					else if (pin.Name == "I0" && looseGates && random.Next(2) == 0) b.Wire(Clock(), target);
					else if (random.Next(20) > 0) b.Wire(sources[random.Next(sources.Count)], target);
				}
				foreach (PinDescription pin in parts[i].OutputPins) sources.Add(new PinAddress(chips[i], pin.ID));
				if (!looseGates) continue;
				for (int gate = random.Next(4); gate > 0; gate--) sources.Add(Out(b.Nand(sources[random.Next(sources.Count)], sources[random.Next(sources.Count)])));
				if (random.Next(3) == 0)
				{
					Latch(b, sources[random.Next(sources.Count)], sources[random.Next(sources.Count)], out PinAddress q);
					sources.Add(q);
				}
			}

			b.Wire(sources[sources.Count - 1], b.Output("Q"));
			return b.Build();
		}

		// Latches, flip-flops and gates in a mix that mostly comes to rest.
		static ChipDescription RandomPart(Random random, string name)
		{
			ChipBuilder b = new(name);
			List<PinAddress> sources = new();
			int inputs = random.Next(1, 5);
			for (int i = 0; i < inputs; i++) sources.Add(b.Input("I" + i));
			PinAddress Any() => sources[random.Next(sources.Count)];
			PinAddress Gate(PinAddress x, PinAddress y) => Out(b.Nand(x, y));

			bool memory = random.Next(3) > 0;
			for (int left = random.Next(2, 9); left > 0; left--)
			{
				switch (random.Next(memory ? 6 : 3))
				{
					case 0:
					case 1:
						sources.Add(Gate(Any(), Any()));
						break;
					case 2:
						PinAddress last = Any();
						PinAddress first = last;
						for (int i = random.Next(1, 5); i > 0; i--) last = Gate(last, last);
						sources.Add(Gate(first, last));
						break;
					case 3:
						Latch(b, Any(), Any(), out PinAddress q);
						sources.Add(q);
						break;
					case 4:
					{
						PinAddress d = Any(), enable = Any();
						PinAddress set = Gate(d, enable);
						Latch(b, set, Gate(set, enable), out q);
						sources.Add(q);
						break;
					}
					default:
					{
						PinAddress d = Any(), clock = sources[random.Next(inputs)], low;
						if (random.Next(2) == 0) clock = sources[0];
						low = Gate(clock, clock);
						PinAddress set = Gate(d, low);
						Latch(b, set, Gate(set, low), out PinAddress master);
						set = Gate(master, clock);
						Latch(b, set, Gate(set, clock), out q);
						sources.Add(q);
						break;
					}
				}
			}

			int outputs = random.Next(1, 4);
			for (int i = 0; i < outputs; i++) b.Wire(random.Next(12) == 0 ? Any() : sources[sources.Count - 1 - random.Next(Math.Min(3, sources.Count - inputs))], b.Output("Q" + i));
			return b.Build();
		}

		static PinAddress FlipFlop(ChipBuilder b, PinAddress d, PinAddress clock)
		{
			PinAddress Gate(PinAddress x, PinAddress y) => Out(b.Nand(x, y));
			PinAddress low = Gate(clock, clock), set = Gate(d, low);
			Latch(b, set, Gate(set, low), out PinAddress master);
			set = Gate(master, clock);
			Latch(b, set, Gate(set, clock), out PinAddress q);
			return q;
		}

		// Two closed registers that swap what they hold, on a clock that open gates let through.
		// While the clock is faster than the data, there is no need to look at every gate. If it
		// comes later, the second register takes what the first has just got.
		[TestCase(1, 0, false, true)]
		[TestCase(1, 0, true, true)]
		[TestCase(2, 0, false, false)]
		[TestCase(2, 2, false, true)]
		[TestCase(2, 2, true, true)]
		[TestCase(4, 4, true, true)]
		[TestCase(9, 0, true, false)]
		public void ClockThroughGates(int gates, int dataGates, bool openLatch, bool atOnce)
		{
			ChipBuilder r = new("REGISTER");
			PinAddress[] data = { r.Input("D0"), r.Input("D1"), r.Input("D2") };
			PinAddress registerClock = r.Input("CLK");
			for (int i = 0; i < 3; i++) r.Wire(FlipFlop(r, data[i], registerClock), r.Output("Q" + i));
			ChipDescription register = r.Build();
			ChipBuilder f = new("FLIP-FLOP");
			PinAddress single = f.Input("D0");
			f.Wire(FlipFlop(f, single, f.Input("CLK")), f.Output("Q0"));
			ChipDescription flipFlop = f.Build();

			ChipBuilder b = new("ROOT");
			PinAddress clock = b.Input("CLK"), enable = b.Input("ENABLE"), input = b.Input("IN");
			PinAddress gated = Out(b.Nand(clock, enable));
			for (int i = 1; i < gates; i++) gated = Out(b.Nand(gated, gated));
			int first = b.Chip(register.Name), second = b.Chip(register.Name), third = b.Chip(flipFlop.Name);
			// Closed as well, so that it answers sooner than its gates would.
			ChipBuilder w = new("WAY");
			PinAddress last = w.Input("IN");
			for (int i = 0; i < dataGates; i++) last = Out(w.Nand(last, last));
			w.Wire(last, w.Output("OUT"));
			ChipDescription way = w.Build();
			PinAddress Data(PinAddress from)
			{
				if (dataGates == 0) return from;
				int chip = b.Chip(way.Name);
				b.Wire(from, Pin(chip, way, "IN"));
				return Pin(chip, way, "OUT");
			}
			b.Wire(clock, Pin(first, register, "CLK"));
			b.Wire(gated, Pin(second, register, "CLK"));
			b.Wire(gated, Pin(third, flipFlop, "CLK"));
			b.Wire(Data(Pin(second, register, "Q0")), Pin(first, register, "D0"));
			b.Wire(Data(Pin(second, register, "Q1")), Pin(first, register, "D1"));
			b.Wire(input, Pin(first, register, "D2"));
			b.Wire(Data(Pin(first, register, "Q0")), Pin(second, register, "D0"));
			b.Wire(Data(Pin(first, register, "Q2")), Pin(second, register, "D1"));
			b.Wire(Data(Pin(first, register, "Q1")), Pin(second, register, "D2"));
			b.Wire(Data(Pin(second, register, "Q2")), Pin(third, flipFlop, "D0"));
			for (int i = 0; i < 3; i++)
			{
				b.Wire(Pin(first, register, "Q" + i), b.Output("A" + i));
				b.Wire(Pin(second, register, "Q" + i), b.Output("B" + i));
			}
			b.Wire(Pin(third, flipFlop, "Q0"), b.Output("C"));

			List<uint> expected = new();
			int stepped = 0;
			for (int run = 0; run < 2; run++)
			{
				BackendDeterminismTests.SeedPowerOn();
				TestCircuit t = new(b.Build(), TestLibrary.Create(register, flipFlop, way), run == 0 ? EnginePaths.Force(EnginePath.Reference) : WaitForTables);
				Random random = new(5);
				for (int step = 0; step < 400; step++)
				{
					// In order, as in a clocked machine: the clock falls, the inputs change, it rises.
					if (step % 4 == 0) t.Set("CLK", 0);
					if (step % 4 == 1) t.Set("ENABLE", (uint)random.Next(2));
					if (step % 4 == 2) t.Set("IN", (uint)random.Next(2));
					if (step % 4 == 3) t.Set("CLK", 1);
					if (step == 20 && openLatch) SandwiredEngine.SetInspectionChip(t.Root.SubChips.Single(c => c.Description?.Name == flipFlop.Name));
					t.Step();
					uint state = t.Root.OutputPins.Aggregate(0u, (all, pin) => all * 2 + pin.State);
					if (run == 0) expected.Add(state);
					else Assert.AreEqual(expected[step], state, $"step {step}");
					if (run == 1 && step > 30 && DeterministicSimulator.ClosedChipsStep) stepped++;
				}
			}

			Assert.Greater(expected.Distinct().Count(), 10);
			Assert.AreEqual((openLatch ? 2 : 3) + (dataGates > 0 ? 6 : 0), DeterministicSimulator.ClosedChipCount);
			if (atOnce) Assert.AreEqual(0, stepped);
			else Assert.Greater(stepped, 0);
		}

		// The clocked chips of the examples are built so that short pulses never matter. That
		// has to be seen, or they would be simulated the slow way. Also while the player looks
		// into one of their chips.
		[TestCase("Clock", "DIGITAL CLOCK", "")]
		[TestCase("Computer", "COMPUTER", "")]
		[TestCase("Z80", "COMPUTER", "")]
		[TestCase("Z80", "COMPUTER", "Z80")]
		[TestCase("Z80", "COMPUTER", "Z80, REGISTERS")]
		[TestCase("Z80", "COMPUTER", "Z80, ALU")]
		[TestCase("Z80", "COMPUTER", "SEQUENCER, D FLIP-FLOP")]
		[TestCase("Z80", "COMPUTER", "SEQUENCER, D LATCH")]
		[TestCase("Z80", "COMPUTER", "RAM 256, D LATCH")]
		public void ExamplesRunAtOnce(string project, string chip, string view)
		{
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject(project);
			foreach (bool onlyMemoryClosed in new[] { true, false })
			{
				if (onlyMemoryClosed && view.Length > 0) continue;
				SandwiredEngine.Reset();
				TestCircuit circuit = new(chips.Single(c => c.Name == chip), library, onlyMemoryClosed ? EnginePaths.Force(EnginePath.FeedbackJit) : null);
				SandwiredEngine.StepsPerClockTransition = 1;
				SimChip at = circuit.Root;
				foreach (string name in view.Split(", ", StringSplitOptions.RemoveEmptyEntries)) at = FindInside(at, name);
				int stepped = 0;
				for (int step = 0; step < 2000; step++)
				{
					if (step == 50 && at != circuit.Root) SandwiredEngine.SetInspectionChip(at);
					circuit.Step();
					if (step >= 100 && DeterministicSimulator.ClosedChipsStep) stepped++;
				}
				TestContext.WriteLine($"{DeterministicSimulator.ClosedChipCount} closed chips, {stepped} of 1900 steps gate by gate");
				Assert.Greater(DeterministicSimulator.ClosedChipCount, 2);
				Assert.Less(stepped, 100);
			}
		}

		static SimChip FindInside(SimChip chip, string name)
		{
			foreach (SimChip inside in chip.SubChips)
			{
				SimChip found = inside.Description?.Name == name ? inside : FindInside(inside, name);
				if (found != null) return found;
			}
			return null;
		}
	}
}
