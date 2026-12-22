using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// IL2CPP cannot generate code while the game runs, so there the combinational JIT runs its
	// gate programs on the interpreter. A whole example run, with the same keys pressed at the
	// same steps, must show the same thing after every step on both paths: the root's outputs
	// and every display (its inputs and memory).
	public class BackendDeterminismTests
	{
		[TearDown]
		public void TearDown()
		{
			SimKeyboardHelper.ClearReplayInputState();
			CombinationalJitCompiler.ForceInterpreter = EngineSetup.InterpreterForced;
			SandwiredEngine.Reset();
		}

		[TestCase("Computer", 6000)]
		[TestCase("Z80", 1000)]
		[TestCase("Clock", 3000)]
		public void InterpreterAndJitGiveTheSameRun(string project, int steps)
		{
			ulong[] jit = Run(project, steps, false);
			ulong[] interpreted = Run(project, steps, true);
			for (int i = 0; i < steps; i++) Assert.AreEqual(jit[i], interpreted[i], $"step {i}");
			Assert.Greater(jit.Distinct().Count(), 1, "the displays should change during the run");
			// and the same path twice gives the same run
			CollectionAssert.AreEqual(interpreted, Run(project, steps, true));
		}

		// Power-on is random on purpose (which side of a latch wins); give every run the same luck.
		internal static void SeedPowerOn()
		{
			var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
			object impl = typeof(System.Random).GetField("_impl", flags).GetValue(Simulator.rng);
			ulong v = 0x9E3779B97F4A7C15UL;
			foreach (string name in new[] { "_s0", "_s1", "_s2", "_s3" })
			{
				var field = impl.GetType().GetField(name, flags);
				field.SetValue(impl, System.Convert.ChangeType(v, field.FieldType));
				v = v * 6364136223846793005UL + 1442695040888963407UL;
			}
		}

		static ulong[] Run(string project, int steps, bool interpret)
		{
			SandwiredEngine.Reset();
			SeedPowerOn();
			CombinationalJitCompiler.ForceInterpreter = interpret;
			string folder = Path.Combine(UnityEngine.Application.dataPath, "Resources", "BundledProjects", project);
			string startChip = Serializer.DeserializeProjectDescription(File.ReadAllText(Path.Combine(folder, "ProjectDescription.json"))).StartupChipName;
			ChipDescription[] chips = Directory.GetFiles(Path.Combine(folder, "Chips"), "*.json").OrderBy(f => f)
				.Select(f => Serializer.DeserializeChipDescription(File.ReadAllText(f))).ToArray();
			TestCircuit c = new(chips.Single(ch => ch.Name == startChip), TestLibrary.Create(chips));
			SandwiredEngine.StepsPerClockTransition = 1;

			// Pins inside accelerated chips are only brought up to date when something looks.
			List<SimPin> pins = new(c.Root.OutputPins);
			List<uint[]> memories = new();
			void Collect(SimChip chip)
			{
				if (chip.IsBuiltin && chip.ChipType.ToString().Contains("Display"))
				{
					pins.AddRange(chip.InputPins);
					memories.Add(chip.InternalState);
				}
				foreach (SimChip sub in chip.SubChips) if (sub != null) Collect(sub);
			}
			Collect(c.Root);

			string keys = "DSSAAWWDDSAW";
			ulong[] hashes = new ulong[steps];
			for (int i = 0; i < steps; i++)
			{
				char key = keys[(i / 250) % keys.Length];
				SimKeyboardHelper.SetReplayInputState(i % 250 < 20 ? new[] { key } : new char[0]);
				c.Step();
				SandwiredEngine.SynchronizePins();
				ulong h = 1469598103934665603UL;
				foreach (SimPin p in pins) h = (h ^ p.State) * 1099511628211UL;
				foreach (uint[] m in memories) foreach (uint value in m) h = (h ^ value) * 1099511628211UL;
				hashes[i] = h;
			}
			return hashes;
		}
	}
}
