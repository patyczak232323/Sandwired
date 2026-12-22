using System;
using System.Collections.Generic;
using System.Text;

namespace DLS.Simulation
{
	// Whether it matters when the inputs of a chip with memory change.
	//
	// Between two closed chips a signal takes as long as the engine likes, unless it simulates
	// every gate: a glitch may not be there, and a value may arrive earlier or later than through
	// the gates. For a register that makes no difference, as it looks at its data only while the
	// clock rises. For a latch that catches short pulses it is everything.
	//
	// This class tells the two apart by simulating the chip's own gates with a third value:
	// unknown, for a signal that may be 0 or 1 or switch back and forth. An input that
	// switches only once, like the clock, does so at the start. Every other input that may
	// change becomes unknown as soon as anything could get to it at all, and only much later
	// has its final value. If all latches come out known in the end, they do so whatever the inputs did in
	// between and however long it took.
	//
	// What the latches held before, the inputs before and after: all of those are variables, and
	// the values are formulas in them (Bdd), so one run proves it for every state of the chip.
	// Too big a formula is replaced by unknown, which is never wrong. So a proof may fail for a
	// chip for which there is one, but what is proven holds.
	internal sealed class TimingProof
	{
		public enum Change : byte
		{
			// Keeps its value, whatever that is.
			Steady,
			// Goes from one value to another (or stays), at once and only once.
			Once,
			// May do anything from Arrival on.
			Moving
		}

		public struct Input
		{
			public Change Kind;
			// Of an input that changes once: 0, 1 or Any.
			public byte Before;
			public byte After;
			public int Arrival;
		}

		public sealed class Result
		{
			// Whether the latches are the same in the end, whatever the timing.
			public bool Holds;
			// The outputs that may change at all, meanwhile or for good. An input that is passed
			// on over nothing but wires does not count.
			public bool[] Moves;
			// The same of the latches, in the order of BitCircuit.Latches.
			public bool[] LatchMoves;
		}

		// What the chip looks like once everything is settled that does not hang on a moving
		// input.
		public sealed class Details
		{
			// Variables: input * PinBits + bit after the change, inputCount more for before it,
			// then the latches before it.
			public Bdd Formulas;
			// By node, of those with an effect on a latch: whether it hangs on a moving input,
			// and if not, when it is 1.
			public bool[] Open;
			public int[] High;
		}

		public const byte Any = 2;

		// A proof for an arrival holds for every later one, so late ones share a proof.
		public const int LatestArrival = 8;
		public const int MaxInputs = 64;

		const int PinBits = BitCircuit.PinBits;
		const int NodeFormulas = 1000;
		const int MaxFormulas = 1_500_000;
		const int MaxEvaluations = 1 << 22;

		readonly BitCircuit circuit;
		readonly int inputCount;
		readonly int outputCount;
		readonly Dictionary<string, Result> known = new();

		// Working memory of Work. low: when the node may be 0, high: when it may be 1.
		Bdd formulas;
		int[] low;
		int[] high;
		bool[] moved;
		bool[] marked;
		readonly List<int> dirty = new();
		readonly List<(int node, int low, int high)> staged = new();
		int evaluations;
		Details details;

		public TimingProof(BitCircuit circuit, int inputCount, int outputCount)
		{
			this.circuit = circuit;
			this.inputCount = inputCount;
			this.outputCount = outputCount;
		}

		static string KeyOf(Input[] inputs)
		{
			StringBuilder key = new();
			foreach (Input input in inputs)
			{
				key.Append(input.Kind switch
				{
					Change.Steady => 's',
					Change.Once => (char)('0' + input.Before * 3 + input.After),
					_ => (char)('a' + Math.Min(input.Arrival, LatestArrival))
				});
			}
			return key.ToString();
		}

		public bool TryGetKnown(Input[] inputs, out Result result)
		{
			lock (known) return known.TryGetValue(KeyOf(inputs), out result);
		}

		// May be called by several threads.
		public Result Prove(Input[] inputs)
		{
			lock (known)
			{
				string key = KeyOf(inputs);
				if (known.TryGetValue(key, out Result result)) return result;
				result = new Result { Moves = new bool[outputCount] };
				result.Holds = inputs.Length <= MaxInputs && Work(inputs, result);
				formulas = null;
				low = high = null;
				known.Add(key, result);
				return result;
			}
		}

		// Of a change that holds.
		public Details Explain(Input[] inputs)
		{
			lock (known)
			{
				details = new Details();
				Work(inputs, new Result { Moves = new bool[outputCount] });
				Details found = details;
				details = null;
				formulas = null;
				low = high = null;
				return found;
			}
		}

		void KeepDetails()
		{
			if (details == null) return;
			details.Formulas = formulas;
			details.Open = new bool[circuit.Kinds.Length];
			for (int node = 0; node < details.Open.Length; node++) details.Open[node] = circuit.ReachesLatch[node] && IsOpen(node);
			details.High = (int[])high.Clone();
		}

		bool Work(Input[] inputs, Result result)
		{
			int count = circuit.Kinds.Length;
			formulas = new Bdd();
			marked = new bool[count];
			moved = new bool[count];
			dirty.Clear();
			evaluations = 0;

			// Variables: the inputs after and before, then the latches.
			int After(int input, int bit) => formulas.Variable(input * PinBits + bit);
			int Before(int input, int bit) => formulas.Variable((inputCount + input) * PinBits + bit);

			formulas.Allow(MaxFormulas);
			int[] rest = circuit.Rest(formulas,
				(input, bit) => inputs[input].Kind != Change.Once || (bit == 0 && inputs[input].Before == Any) ? Before(input, bit) : bit == 0 ? inputs[input].Before : 0,
				circuit.Latches, 2 * inputCount * PinBits, circuit.OrderToLatches);
			if (rest == null) return false;
			high = rest;
			low = new int[count];
			for (int node = 0; node < count; node++) low[node] = formulas.Not(rest[node]);
			if (formulas.Failed) return false;

			void SetInput(int input, Func<int, int> value)
			{
				for (int bit = 0; bit < PinBits; bit++)
				{
					if (((circuit.UsedBits[input] >> bit) & 1) == 0) continue;
					int high = value(bit);
					Set(circuit.NodeOfBit[input * PinBits + bit], high < 0 ? 1 : formulas.Not(high), high < 0 ? 1 : high);
				}
			}

			// The chip as it happens: first the changes that happen once, then the unknown ones come in.
			int last = 0;
			bool anyMoving = false;
			for (int i = 0; i < inputCount; i++)
			{
				if (inputs[i].Kind == Change.Once) SetInput(i, bit => bit > 0 ? 0 : inputs[i].After == Any ? After(i, 0) : inputs[i].After);
				if (inputs[i].Kind != Change.Moving) continue;
				anyMoving = true;
				last = Math.Max(last, Math.Min(inputs[i].Arrival, LatestArrival));
			}
			for (int time = 0; time <= last; time++)
			{
				if (time > 0) Sweep(false);
				for (int i = 0; i < inputCount; i++)
				{
					if (inputs[i].Kind == Change.Moving && Math.Min(inputs[i].Arrival, LatestArrival) == time) SetInput(i, _ => -1);
				}
			}
			int[] lowThen = (int[])low.Clone(), highThen = (int[])high.Clone();
			if (!Settle(false)) return false;
			FindMoves(result);

			if (anyMoving)
			{
				// The final values may come at any time from then on, even before the chip has
				// done its part: everything that was possible since then, at once.
				low = lowThen;
				high = highThen;
				MarkAll();
				if (!Settle(true)) return false;
				// Whatever does not hang on a moving input gets its final value.
				MarkAll();
				if (!Settle(false)) return false;
				KeepDetails();

				for (int i = 0; i < inputCount; i++)
				{
					formulas.Allow(NodeFormulas);
					if (inputs[i].Kind == Change.Moving) SetInput(i, bit => After(i, bit));
				}
				if (!Settle(false)) return false;
			}

			else KeepDetails();

			// All other gates follow from the latches and the inputs.
			return Array.TrueForAll(circuit.Latches, latch => !IsOpen(latch));
		}

		// Whether a node may be both, for some values of the variables.
		bool IsOpen(int node)
		{
			formulas.Allow(NodeFormulas);
			int both = formulas.Nand(low[node], high[node]);
			return formulas.Failed || both != 1;
		}

		void Mark(int node)
		{
			if (marked[node]) return;
			marked[node] = true;
			dirty.Add(node);
		}

		void MarkAll()
		{
			foreach (int node in circuit.OrderToLatches) Mark(node);
			foreach (int node in circuit.Latches) Mark(node);
		}

		void Set(int node, int newLow, int newHigh)
		{
			if (low[node] == newLow && high[node] == newHigh) return;
			low[node] = newLow;
			high[node] = newHigh;
			moved[node] = true;
			for (int i = circuit.ReaderStart[node]; i < circuit.ReaderStart[node + 1]; i++)
			{
				int reader = circuit.Readers[i];
				if (circuit.ReachesLatch[reader]) Mark(reader);
			}
		}

		// One gate delay. join: what was possible before stays possible.
		void Sweep(bool join)
		{
			staged.Clear();
			foreach (int node in dirty)
			{
				marked[node] = false;
				formulas.Allow(NodeFormulas);
				(int nodeLow, int nodeHigh) = Evaluate(node);
				if (join)
				{
					nodeLow = formulas.Or(nodeLow, low[node]);
					nodeHigh = formulas.Or(nodeHigh, high[node]);
				}
				if (formulas.Failed) nodeLow = nodeHigh = 1;
				if (nodeLow != low[node] || nodeHigh != high[node]) staged.Add((node, nodeLow, nodeHigh));
			}
			evaluations += dirty.Count;
			dirty.Clear();
			foreach ((int node, int nodeLow, int nodeHigh) in staged) Set(node, nodeLow, nodeHigh);
		}

		// False if it does not come to rest, or takes too long.
		bool Settle(bool join)
		{
			const int maxSweeps = 1000;
			for (int sweep = 0; dirty.Count > 0; sweep++)
			{
				if (sweep == maxSweeps || formulas.Count > MaxFormulas || evaluations > MaxEvaluations) return false;
				Sweep(join);
			}
			return true;
		}

		(int low, int high) Evaluate(int node)
		{
			int a = circuit.First[node], b = circuit.Second[node];
			switch (circuit.Kinds[node])
			{
				case BitCircuit.Kind.Nand: return (formulas.And(high[a], high[b]), formulas.Or(low[a], low[b]));
				case BitCircuit.Kind.And: return (formulas.Or(low[a], low[b]), formulas.And(high[a], high[b]));
				case BitCircuit.Kind.Or: return (formulas.And(low[a], low[b]), formulas.Or(high[a], high[b]));
				default: return (low[a], high[a]);
			}
		}

		void FindMoves(Result result)
		{
			result.LatchMoves = Array.ConvertAll(circuit.Latches, latch => moved[latch]);
			foreach (int node in circuit.Order)
			{
				if (!circuit.ReachesLatch[node]) moved[node] = moved[circuit.First[node]] || moved[circuit.Second[node]];
			}
			// Inputs that only outputs read were set as well, so their nodes are marked too.
			for (int o = 0; o < outputCount; o++)
			{
				if (circuit.OutputNodes[o] == null) continue;
				result.Moves[o] = Array.Exists(circuit.OutputNodes[o], node => moved[node]) || (circuit.OutputEnable[o] >= 0 && moved[circuit.OutputEnable[o]]);
			}
		}
	}
}
