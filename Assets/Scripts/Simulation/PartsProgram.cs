using System.Collections.Generic;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// A large chip without memory, worked out from the tables of its parts.
	//
	// A chip with many inputs has no table of its own, so an interpreter would go through every
	// one of its gates each time. Most of them lie in smaller chips that do have a table, so
	// this looks those up, one after the other, and runs only the gates in between. The tables
	// hold what the gates give, so the result is the same, bit for bit.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class PartsProgram
	{
		// Either gates to run or a table to look up.
		internal readonly struct Step
		{
			public readonly GateProgram Gates;
			public readonly uint[] Table;
			// Per input: [slot, mask, shift, whether a disconnected input has an entry (as 0)]
			public readonly int[] Inputs;
			public readonly int[] OutputSlots;

			public Step(GateProgram gates, uint[] table, int[] inputs, int[] outputSlots)
			{
				Gates = gates;
				Table = table;
				Inputs = inputs;
				OutputSlots = outputSlots;
			}
		}

		// A gate counts as one: what a table and a change between the two cost.
		const int TableCost = 3;
		const int GatesCost = 2;

		readonly Step[] steps;
		readonly int[] outputSlots;
		readonly uint[] startValues;

		public int TableCount { get; }
		public int Cost { get; }

		PartsProgram(Builder builder, int[] outputSlots, uint[] startValues)
		{
			steps = builder.Steps.ToArray();
			this.outputSlots = outputSlots;
			this.startValues = startValues;
			TableCount = builder.TableCount;
			Cost = builder.Cost;
		}

		// The slots of one chip. Those from the inputs of the chip on are up to Run, except for
		// constants.
		public uint[] CreateSlots() => (uint[])startValues.Clone();

		// Works out outputs from the inputs in the first slots. False if a part has a
		// disconnected input for which there is no entry: then only the gates can tell.
		public bool Run(uint[] slots, uint[] outputs)
		{
			foreach (Step step in steps)
			{
				if (step.Gates != null)
				{
					step.Gates.Run(slots, slots);
					continue;
				}

				int[] inputs = step.Inputs;
				uint key = 0;
				for (int i = 0; i < inputs.Length; i += 4)
				{
					uint state = slots[inputs[i]];
					uint mask = (uint)inputs[i + 1];
					uint bits = state & mask;
					uint disconnected = (state >> 16) & mask;
					if (disconnected != 0 && (inputs[i + 3] == 0 || (disconnected & bits) != 0)) return false;
					key |= bits << inputs[i + 2];
				}

				int[] to = step.OutputSlots;
				uint[] table = step.Table;
				int first = (int)key * to.Length;
				for (int i = 0; i < to.Length; i++) slots[to[i]] = table[first + i];
			}

			for (int i = 0; i < outputSlots.Length; i++) outputs[i] = slots[outputSlots[i]];
			return true;
		}

		public sealed class Builder
		{
			internal readonly List<Step> Steps = new();
			internal int TableCount { get; private set; }
			internal int Cost { get; private set; }

			public void AddGates(GateProgram gates)
			{
				Steps.Add(new Step(gates, null, null, null));
				Cost += GatesCost + gates.OperationCount;
			}

			public void AddTable(uint[] table, int[] inputs, int[] outputSlots)
			{
				Steps.Add(new Step(null, table, inputs, outputSlots));
				TableCount++;
				Cost += TableCost;
			}

			public PartsProgram Build(int[] outputSlots, uint[] startValues) => new(this, outputSlots, startValues);
		}
	}
}
