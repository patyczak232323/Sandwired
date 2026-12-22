using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// Where no code can be generated, a chip without memory is worked out from the tables of its
	// parts and from what it gave lately (PartsProgram, RecentResults). Neither may show: here
	// every such chip of the examples gets the same inputs with and without them.
	public class PartsProgramTests
	{
		[SetUp]
		public void SetUp() => UseInterpreter(true);

		[TearDown]
		public void TearDown()
		{
			UseInterpreter(EngineSetup.InterpreterForced);
			SandwiredEngine.Reset();
		}

		static void UseInterpreter(bool interpret)
		{
			CombinationalJitCompiler.ForceInterpreter = interpret;
			CombinationalJitCompiler.NotifyDescriptionsChanged();
		}

		[TestCase("Clock", 0)]
		[TestCase("Computer", 1)]
		[TestCase("Z80", 5)]
		public void ChipsOfTheExamplesMatchTheirGates(string project, int leastFromParts)
		{
			(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject(project);
			Random random = new(11);
			int fromParts = 0;
			foreach (ChipDescription description in chips)
			{
				SimChip chip = SandwiredEngine.BuildChip(description, library);
				if (chip.CompiledExecutor == null) continue;
				CompiledCombinationalProgram gates = CombinationalJitCompiler.TryCompileStandalone(chip, description.Name);
				WaitForTables(chip);
				chip.CompiledExecutor.PrepareParts(chip);
				if (chip.CompiledExecutor.UsesParts) fromParts++;

				uint[] scratch = new uint[gates.ScratchCount], expected = new uint[gates.OutputCount];
				uint[][] cases = Enumerable.Range(0, 300).Select(_ => RandomInputs(description, random)).ToArray();
				for (int step = 0; step < 12000; step++)
				{
					// New inputs, one new input, or inputs seen before.
					uint[] inputs = step % 3 == 0 ? RandomInputs(description, random) : (uint[])cases[random.Next(cases.Length)].Clone();
					if (step % 3 == 1) inputs[random.Next(inputs.Length)] = RandomInputs(description, random)[0] & 1;
					for (int i = 0; i < inputs.Length; i++) chip.InputPins[i].State = scratch[i] = inputs[i];
					gates.Run(scratch, expected);
					uint[] actual = chip.CompiledExecutor.Evaluate(chip);
					for (int i = 0; i < expected.Length; i++)
					{
						if (expected[i] != actual[i]) Assert.Fail($"{description.Name}, step {step}, output {i}: {actual[i]:X8} instead of {expected[i]:X8}");
					}
				}
			}

			TestContext.WriteLine($"{fromParts} chips from their parts");
			Assert.GreaterOrEqual(fromParts, leastFromParts);
		}

		static uint[] RandomInputs(ChipDescription description, Random random) => description.InputPins.Select(pin =>
		{
			uint all = (1u << (int)pin.BitCount) - 1;
			// Now and then nothing drives an input, or only some of its bits.
			uint disconnected = random.Next(40) == 0 ? all : random.Next(80) == 0 ? (uint)random.Next((int)all + 1) : 0;
			return ((uint)random.Next((int)all + 1) & ~disconnected) | (disconnected << 16);
		}).ToArray();

		static void WaitForTables(SimChip chip)
		{
			foreach (SimChip sub in chip.SubChips)
			{
				if (sub.MemoCache != null) EnginePaths.WaitUntilBuilt(sub.MemoCache);
				else WaitForTables(sub);
			}
		}
	}
}
