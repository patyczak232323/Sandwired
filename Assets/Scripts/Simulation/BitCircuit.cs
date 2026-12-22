using System;
using System.Collections.Generic;

namespace DLS.Simulation
{
	// The gates of a chip as nodes of a single bit, for reasoning about what the chip
	// does (StateShortcut) and whether it matters when its inputs change (TimingProof).
	internal sealed class BitCircuit
	{
		public const int PinBits = 16;

		public enum Kind : byte
		{
			Input,
			Zero,
			One,
			Nand,
			And,
			Or,
			Copy
		}

		readonly GateProgram program;
		readonly int slotCount;
		readonly int inputCount;
		readonly int[] outputSlots;

		// The nodes, by slot * PinBits + bit.
		public readonly Dictionary<int, int> NodeOfBit = new();
		readonly List<Kind> kindList = new();
		readonly List<int> firstList = new();
		readonly List<int> secondList = new();
		readonly List<int> bitList = new();
		public Kind[] Kinds { get; private set; }
		// What each node reads (-1 for inputs and constants; the same twice for one operand).
		public int[] First { get; private set; }
		public int[] Second { get; private set; }
		public int[] BitOfNode { get; private set; }
		public int[] ReaderStart { get; private set; }
		public int[] Readers { get; private set; }

		// The latches: enough gates that without them the rest has no loops.
		public int[] Latches { get; private set; }
		// All other nodes that are not inputs or constants, each after the ones it reads.
		public int[] Order { get; private set; }
		// Whether a node has any effect on a latch, and those of Order that do.
		public bool[] ReachesLatch { get; private set; }
		public int[] OrderToLatches { get; private set; }
		// Splitters, mergers and buses.
		public int[] WiringOperations { get; private set; }

		// The outputs: a node per bit, the node that connects a tri-state output (-1 for none),
		// or the input that is passed on unchanged (-1 for none).
		public int[][] OutputNodes { get; private set; }
		public int[] OutputEnable { get; private set; }
		public int[] OutputInput { get; private set; }
		// Inputs with a way to an output that passes no gate. A disconnected one would show
		// there, which nodes leave out.
		public bool[] MustBeConnected { get; private set; }
		// The flags of disconnected pins that an output always carries, see FlagsOf.
		public uint[] OutputFlags { get; private set; }

		// Which bits of each input the gates read.
		public uint[] UsedBits { get; private set; }

		// Null when the chip has something that cannot be expressed in single bits.
		public static BitCircuit TryCreate(GateProgram program, int slotCount, int inputCount, int[] outputSlots)
		{
			for (int i = 0; i < program.OperationCount; i++)
			{
				if (program.KindOf(i) == (int)GateProgram.Op.Rom) return null;
			}

			BitCircuit circuit = new(program, slotCount, inputCount, outputSlots);
			return circuit.Build() ? circuit : null;
		}

		BitCircuit(GateProgram program, int slotCount, int inputCount, int[] outputSlots)
		{
			this.program = program;
			this.slotCount = slotCount;
			this.inputCount = inputCount;
			this.outputSlots = outputSlots;
		}

		bool Build()
		{
			int[] operationOf = new int[slotCount];
			Array.Fill(operationOf, -1);
			for (int i = 0; i < program.OperationCount; i++) operationOf[program.DestinationOf(i)] = i;

			Queue<int> open = new();
			int zero = AddNode(Kind.Zero, -1);
			int one = AddNode(Kind.One, -1);

			int BitOf(int operand, int bit)
			{
				if (bit < 0 || bit >= PinBits) return zero;
				if (operand < 0) return ((program.ConstantOf(operand) >> bit) & 1) != 0 ? one : zero;
				if (operand >= inputCount && operationOf[operand] < 0) return zero;
				int key = operand * PinBits + bit;
				if (NodeOfBit.TryGetValue(key, out int node)) return node;
				node = AddNode(Kind.Input, key);
				NodeOfBit.Add(key, node);
				// Not an input: its kind follows below.
				if (operand >= inputCount) open.Enqueue(node);
				return node;
			}

			List<int> wiring = new();
			for (int i = 0; i < program.OperationCount; i++)
			{
				if (program.KindOf(i) == (int)GateProgram.Op.Nand) BitOf(program.DestinationOf(i), 0);
				else wiring.Add(i);
			}
			WiringOperations = wiring.ToArray();

			MustBeConnected = new bool[inputCount];
			OutputFlags = new uint[outputSlots.Length];
			OutputNodes = new int[outputSlots.Length][];
			OutputEnable = new int[outputSlots.Length];
			OutputInput = new int[outputSlots.Length];
			for (int i = 0; i < outputSlots.Length; i++)
			{
				OutputEnable[i] = OutputInput[i] = -1;
				int slot = outputSlots[i];
				if (slot < 0) continue;
				if (slot < inputCount)
				{
					OutputInput[i] = slot;
					continue;
				}

				int operation = operationOf[slot];
				if (operation < 0) return false;
				if (program.KindOf(operation) == (int)GateProgram.Op.TriState)
				{
					program.OperandsOf(operation, out int data, out int enable, out _);
					slot = data;
					OutputEnable[i] = BitOf(enable, 0);
				}
				int flags = FlagsOf(slot, operationOf, 0);
				if (flags < 0) return false;
				OutputFlags[i] = (uint)flags << PinBits;
				slot = outputSlots[i];

				OutputNodes[i] = new int[PinBits];
				for (int bit = 0; bit < PinBits; bit++) OutputNodes[i][bit] = BitOf(slot, bit);
			}

			while (open.Count > 0)
			{
				int node = open.Dequeue();
				int operation = operationOf[bitList[node] / PinBits];
				int bit = bitList[node] % PinBits;
				program.OperandsOf(operation, out int a, out int b, out int argument);
				Kind kind = Kind.Copy;
				int x = zero, y = -1;
				switch ((GateProgram.Op)program.KindOf(operation))
				{
					case GateProgram.Op.Nand:
						if (bit > 0) break;
						kind = Kind.Nand;
						x = BitOf(a, 0);
						y = BitOf(b, 0);
						break;
					case GateProgram.Op.TriState:
						kind = Kind.And;
						x = BitOf(a, bit);
						y = BitOf(b, 0);
						break;
					case GateProgram.Op.ShiftMask:
						if (bit == 0) x = BitOf(a, argument);
						break;
					case GateProgram.Op.Nibble:
						if (bit < 4) x = BitOf(a, argument + bit);
						break;
					case GateProgram.Op.Merge4To8:
						kind = Kind.Or;
						x = BitOf(b, bit);
						y = BitOf(a, bit - 4);
						break;
					case GateProgram.Op.MergeBits:
						program.IsMerge(operation, out List<int> bits);
						if (bit < bits.Count) x = BitOf(bits[bit], 0);
						break;
					case GateProgram.Op.Copy:
						x = BitOf(a, bit);
						break;
				}

				kindList[node] = kind;
				firstList[node] = x;
				secondList[node] = y < 0 ? x : y;
			}

			Kinds = kindList.ToArray();
			First = firstList.ToArray();
			Second = secondList.ToArray();
			BitOfNode = bitList.ToArray();
			BuildReaders();

			UsedBits = new uint[inputCount];
			for (int node = 0; node < Kinds.Length; node++)
			{
				if (Kinds[node] == Kind.Input) UsedBits[BitOfNode[node] / PinBits] |= 1u << (BitOfNode[node] % PinBits);
			}

			return FindLatches();
		}

		int AddNode(Kind kind, int bit)
		{
			kindList.Add(kind);
			firstList.Add(-1);
			secondList.Add(-1);
			bitList.Add(bit);
			return kindList.Count - 1;
		}

		// The flags of disconnected pins that a signal always carries, such as those of the bits
		// of a bus that nothing drives; nodes leave them out. -1 if they come and go. The inputs
		// that this marks are taken as connected.
		int FlagsOf(int slot, int[] operationOf, int depth)
		{
			if (slot < 0) return (int)(program.ConstantOf(slot) >> PinBits);
			if (slot < inputCount)
			{
				MustBeConnected[slot] = true;
				return 0;
			}
			int operation = operationOf[slot];
			if (operation < 0) return 0;
			if (depth > 32) return -1;

			program.OperandsOf(operation, out int a, out int b, out int argument);
			GateProgram.Op kind = (GateProgram.Op)program.KindOf(operation);
			switch (kind)
			{
				case GateProgram.Op.Nand: return 0;
				case GateProgram.Op.MergeBits:
				{
					program.IsMerge(operation, out List<int> bits);
					int merged = 0;
					for (int bit = 0; bit < bits.Count; bit++)
					{
						int one = FlagsOf(bits[bit], operationOf, depth + 1);
						if (one < 0) return -1;
						merged |= (one & 1) << bit;
					}
					return merged;
				}
				case GateProgram.Op.ShiftMask or GateProgram.Op.Nibble or GateProgram.Op.Copy or GateProgram.Op.Merge4To8:
				{
					int flags = FlagsOf(a, operationOf, depth + 1);
					if (flags < 0 || kind == GateProgram.Op.Copy) return flags;
					if (kind != GateProgram.Op.Merge4To8) return (flags >> argument) & (kind == GateProgram.Op.Nibble ? 0xF : 1);
					int low = FlagsOf(b, operationOf, depth + 1);
					return low < 0 ? -1 : (low & 0xF) | ((flags & 0xF) << 4);
				}
				default: return -1;
			}
		}

		void BuildReaders()
		{
			ReaderStart = new int[Kinds.Length + 1];
			for (int node = 0; node < Kinds.Length; node++)
			{
				if (First[node] < 0) continue;
				ReaderStart[First[node] + 1]++;
				if (Second[node] != First[node]) ReaderStart[Second[node] + 1]++;
			}
			for (int i = 0; i < Kinds.Length; i++) ReaderStart[i + 1] += ReaderStart[i];

			Readers = new int[ReaderStart[Kinds.Length]];
			int[] fill = (int[])ReaderStart.Clone();
			for (int node = 0; node < Kinds.Length; node++)
			{
				if (First[node] < 0) continue;
				Readers[fill[First[node]]++] = node;
				if (Second[node] != First[node]) Readers[fill[Second[node]]++] = node;
			}
		}

		// Picks NANDs until the rest has no loops: one of every two that feed each other (a
		// latch), then what the remaining loops need. More than necessary does no harm.
		bool FindLatches()
		{
			int count = Kinds.Length;
			bool[] cut = new bool[count];

			int ReaderCount(int node) => ReaderStart[node + 1] - ReaderStart[node];
			for (int node = 0; node < count; node++)
			{
				if (Kinds[node] != Kind.Nand) continue;
				for (int side = 0; side < 2 && !cut[node]; side++)
				{
					int other = side == 0 ? First[node] : Second[node];
					if (Kinds[other] != Kind.Nand || cut[other]) continue;
					if (First[other] != node && Second[other] != node) continue;
					cut[ReaderCount(other) > ReaderCount(node) ? other : node] = true;
				}
			}

			// In each part of the rest that has loops, cut the busiest NAND and look again.
			int[] region = new int[count];
			List<int> all = new();
			for (int node = 0; node < count; node++)
			{
				if (First[node] >= 0 && !cut[node]) all.Add(node);
			}
			Stack<List<int>> open = new();
			open.Push(all);
			int regionNumber = 0;
			long work = 0;
			while (open.Count > 0)
			{
				List<int> nodes = open.Pop();
				regionNumber++;
				foreach (int node in nodes) region[node] = regionNumber;
				work += nodes.Count;
				if (work > 5_000_000) return false;

				foreach (List<int> loop in LoopsIn(nodes, region, regionNumber))
				{
					HashSet<int> inside = new(loop);
					int best = -1;
					long bestWeight = -1;
					foreach (int node in loop)
					{
						if (Kinds[node] != Kind.Nand) continue;
						long inputs = (inside.Contains(First[node]) ? 1 : 0) + (Second[node] != First[node] && inside.Contains(Second[node]) ? 1 : 0);
						long outputs = 0;
						for (int i = ReaderStart[node]; i < ReaderStart[node + 1]; i++)
						{
							if (inside.Contains(Readers[i])) outputs++;
						}
						if (inputs * outputs <= bestWeight) continue;
						bestWeight = inputs * outputs;
						best = node;
					}

					if (best < 0) return false;
					cut[best] = true;
					loop.Remove(best);
					if (loop.Count > 0) open.Push(loop);
				}
			}

			List<int> latchList = new();
			for (int node = 0; node < count; node++)
			{
				if (cut[node]) latchList.Add(node);
			}
			Latches = latchList.ToArray();

			int[] waiting = new int[count];
			Queue<int> ready = new();
			for (int node = 0; node < count; node++)
			{
				if (First[node] < 0 || cut[node]) ready.Enqueue(node);
				else waiting[node] = First[node] == Second[node] ? 1 : 2;
			}
			List<int> sorted = new();
			while (ready.Count > 0)
			{
				int node = ready.Dequeue();
				if (First[node] >= 0 && !cut[node]) sorted.Add(node);
				for (int i = ReaderStart[node]; i < ReaderStart[node + 1]; i++)
				{
					int reader = Readers[i];
					if (!cut[reader] && --waiting[reader] == 0) ready.Enqueue(reader);
				}
			}
			Order = sorted.ToArray();

			ReachesLatch = new bool[count];
			Stack<int> behind = new(Latches);
			while (behind.Count > 0)
			{
				int node = behind.Pop();
				if (ReachesLatch[node]) continue;
				ReachesLatch[node] = true;
				if (First[node] < 0) continue;
				behind.Push(First[node]);
				behind.Push(Second[node]);
			}
			OrderToLatches = Array.FindAll(Order, node => ReachesLatch[node]);
			return Array.TrueForAll(waiting, w => w == 0);
		}

		// The strongly connected parts with a loop among the given nodes, which are those of a
		// region (Tarjan's algorithm, without recursion).
		List<List<int>> LoopsIn(List<int> nodes, int[] region, int number)
		{
			List<List<int>> loops = new();
			Dictionary<int, int> index = new(nodes.Count);
			Dictionary<int, int> low = new(nodes.Count);
			HashSet<int> onStack = new();
			Stack<int> stack = new();
			Stack<(int node, int next)> path = new();

			void Enter(int node)
			{
				int number = index.Count;
				index[node] = number;
				low[node] = number;
				stack.Push(node);
				onStack.Add(node);
				path.Push((node, ReaderStart[node]));
			}

			foreach (int root in nodes)
			{
				if (index.ContainsKey(root)) continue;
				Enter(root);
				while (path.Count > 0)
				{
					(int node, int next) = path.Pop();
					if (next < ReaderStart[node + 1])
					{
						path.Push((node, next + 1));
						int reader = Readers[next];
						if (region[reader] != number) continue;
						if (!index.ContainsKey(reader)) Enter(reader);
						else if (onStack.Contains(reader)) low[node] = Math.Min(low[node], index[reader]);
						continue;
					}

					if (path.Count > 0) low[path.Peek().node] = Math.Min(low[path.Peek().node], low[node]);
					if (low[node] != index[node]) continue;
					List<int> part = new();
					int member;
					do
					{
						member = stack.Pop();
						onStack.Remove(member);
						part.Add(member);
					} while (member != node);
					if (part.Count > 1 || First[node] == node || Second[node] == node) loops.Add(part);
				}
			}

			return loops;
		}

		// ---- With some values known ----

		// Neither 0 nor 1: one that may change, and one that keeps its value.
		public const byte Open = 2;
		public const byte Steady = 3;

		// Works out the value of all nodes from the ones of the inputs, from firstPinBit on in
		// pinValues, and those of the latches in values.
		public void Evaluate(byte[] values, byte[] pinValues, int firstPinBit)
		{
			for (int node = 0; node < values.Length; node++)
			{
				switch (Kinds[node])
				{
					case Kind.Zero: values[node] = 0; break;
					case Kind.One: values[node] = 1; break;
					case Kind.Input: values[node] = pinValues[firstPinBit + BitOfNode[node]]; break;
				}
			}
			foreach (int node in Order)
			{
				byte a = values[First[node]], b = values[Second[node]];
				switch (Kinds[node])
				{
					case Kind.Nand: values[node] = a == 0 || b == 0 ? (byte)1 : a == 1 && b == 1 ? (byte)0 : Either(a, b); break;
					case Kind.And: values[node] = a == 0 || b == 0 ? (byte)0 : a == 1 && b == 1 ? (byte)1 : Either(a, b); break;
					case Kind.Or: values[node] = a == 1 || b == 1 ? (byte)1 : a == 0 && b == 0 ? (byte)0 : Either(a, b); break;
					default: values[node] = a; break;
				}
			}
		}

		static byte Either(byte a, byte b) => a == Open || b == Open ? Open : Steady;

		// The bits of the inputs (input * PinBits + bit) that a bit of an output still hangs on.
		// openToLatch: the nodes with an effect on a latch to go on from; null for all.
		public List<int> InputsBehind(int output, int bit, byte[] values, bool[] openToLatch)
		{
			List<int> found = new();
			if (OutputNodes[output] == null) return found;
			HashSet<int> seen = new();
			Stack<int> open = new();
			open.Push(OutputNodes[output][bit]);
			if (OutputEnable[output] >= 0) open.Push(OutputEnable[output]);
			while (open.Count > 0)
			{
				int node = open.Pop();
				if (values[node] != Open || (openToLatch != null && ReachesLatch[node] && !openToLatch[node]) || !seen.Add(node)) continue;
				if (First[node] >= 0)
				{
					open.Push(First[node]);
					open.Push(Second[node]);
				}
				else if (Kinds[node] == Kind.Input) found.Add(BitOfNode[node]);
			}
			return found;
		}

		// What a node gives, as a formula.
		public int Evaluate(int node, int[] values, Bdd formulas)
		{
			int a = values[First[node]];
			switch (Kinds[node])
			{
				case Kind.Nand: return formulas.Nand(a, values[Second[node]]);
				case Kind.And: return formulas.And(a, values[Second[node]]);
				case Kind.Or: return formulas.Or(a, values[Second[node]]);
				default: return a;
			}
		}

		// A formula for every node (the latches, whose own values are the variables from
		// firstVariable on, and the ones in nodes) of the chip at rest, in the latches and the
		// inputs. At rest every gate gives what its inputs say, so putting one into the other is
		// right in any order. Null when that does not come to an end.
		public int[] Rest(Bdd formulas, Func<int, int, int> inputBit, int[] latches, int firstVariable, int[] nodes)
		{
			int[] values = new int[Kinds.Length];
			for (int node = 0; node < Kinds.Length; node++)
			{
				if (Kinds[node] == Kind.One) values[node] = 1;
				if (Kinds[node] == Kind.Input) values[node] = inputBit(BitOfNode[node] / PinBits, BitOfNode[node] % PinBits);
			}
			for (int i = 0; i < latches.Length; i++) values[latches[i]] = formulas.Variable(firstVariable + i);

			const int maxPasses = 12;
			bool changed = true;
			for (int pass = 0; changed && pass < maxPasses && !formulas.Failed; pass++)
			{
				changed = false;
				foreach (int[] part in new[] { nodes, latches })
				{
					foreach (int node in part)
					{
						int value = Evaluate(node, values, formulas);
						if (value == values[node]) continue;
						values[node] = value;
						changed = true;
					}
				}
			}

			return changed || formulas.Failed ? null : values;
		}
	}
}
