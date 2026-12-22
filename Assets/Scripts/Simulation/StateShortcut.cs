using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// What a chip with memory does, worked out from its gates, for while nobody looks inside.
	//
	// GateProgram and LaneProgram simulate every gate that switches. Most of those only carry a
	// signal to where it matters: writing a byte to a RAM switches hundreds of gates, and in the
	// end eight latches hold a new value. This class finds out what a change of the inputs does
	// to the latches and the outputs, once, and from then on does just that.
	//
	// It knows nothing about RAMs, registers or counters, and has no model of any. It runs the
	// chip's own gates, sweep by sweep and with the same delays as GateProgram.Settle, but on
	// formulas instead of on zeros and ones: the inputs that steer the chip (clock, address,
	// write) have the values they have, while the data inputs and what the latches hold are
	// variables. When the gates come to rest, each latch and each output is a formula in those
	// variables, such as "latch 40 takes data bit 0". The formulas are canonical (Bdd), so they
	// hold for every value of the variables, glitches and races included: the result is the one
	// the gates give, bit for bit. A change for which that does not work out (the gates do not
	// come to rest, or the formulas get too big) is left to the gates.
	//
	// Such a transition depends on the steering inputs before and after the change. They are
	// worked out when they first happen and kept, shared by all copies of the chip. For the
	// address of a RAM that would be a transition for every pair of addresses, so a change of
	// the address alone is tried with every address at once, as variables: mostly that shows
	// that no latch changes, whatever the addresses, and then only the outputs of the new one
	// are needed.
	//
	// The memory is the values of the latches alone. Every other gate follows from them and the
	// inputs, so when the chip is opened, WriteGates gives all gates the values they have.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	[Il2CppEagerStaticClassConstruction]
	internal sealed class StateShortcut
	{
		const uint DisconnectedState = 0xFFFF0000u;
		const int PinBits = 16;

		// Off: every chip with memory is simulated gate by gate. Results do not depend on it.
		public static volatile bool Enabled = true;

		// Below this the gates are as fast.
		const int MinNands = 8;
		// Both states of the steering inputs make up a key.
		const int MaxSteeringBits = 32;
		const int MaxDataFlags = 64;
		// Limits for working out one transition, and for all that are kept.
		const int MaxNewFormulas = 60000;
		const int MaxEvaluations = 1 << 19;
		const int MaxTransitionSize = 6000;
		const int MinTreeBits = 3;
		const int MaxTreeNodes = 16;
		const int MaxTreeVariables = 8;
		const int MaxKeptInts = 1 << 22;
		const int MaxProofFormulas = 200000;
		const int MaxFormulas = 1 << 18;
		const int MaxRestingInts = 1 << 21;

		enum Kind : byte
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
		readonly int inputCount;
		readonly int slotCount;

		// The chip as single-bit nodes, by slot * PinBits + bit.
		readonly Dictionary<int, int> nodeOfBit = new();
		readonly List<Kind> kindList = new();
		readonly List<int> firstList = new();
		readonly List<int> secondList = new();
		readonly List<int> bitList = new();
		Kind[] kinds;
		int[] first;
		int[] second;
		int[] bitOfNode;
		int[] readerStart;
		int[] readers;

		// The latches: enough gates that without them the rest has no loops. Each has a bit in
		// the state words.
		int[] latches;
		int[] latchWord;
		int[] latchBit;
		// All other nodes that are not inputs or constants, each after the ones it reads.
		int[] order;
		// Whether a node has any effect on a latch, and those of order that do.
		bool[] reachesLatch;
		int[] orderToLatches;
		// Splitters, mergers and buses, for WriteGates.
		int[] wiringOperations;
		// Words of a State: 0, then the inputs now, then the inputs before, then the latches.
		int wordCount;

		// The outputs: a node per bit, the node that connects a tri-state output (-1 for none),
		// or the input that is passed on unchanged (-1 for none).
		readonly int[] outputSlots;
		readonly uint[] outputConstants;
		int[][] outputNodes;
		int[] outputEnable;
		int[] outputInput;
		// Inputs with a way to an output that passes no gate. A disconnected one would show
		// there, which nodes leave out, so then the gates have to do it.
		bool[] mustBeConnected;
		// The flags of disconnected pins that an output always carries, see FlagsOf.
		uint[] outputFlags;

		// Which bits of each input the gates read, and whether the input steers the chip.
		uint[] usedBits;
		bool[] steers;
		int[] steeringShift;
		int[] dataFlag;
		// Steering inputs that mostly change without any latch changing, such as an address, and
		// their bits in State.Steering. Quiet says, by the other steering bits (and QuietData if
		// data changes too), whether that is always so.
		bool[] addresses;
		ulong addressBits;
		const ulong QuietData = 1UL << 63;
		readonly Dictionary<ulong, bool> quiet = new();
		// The outputs at rest, by the steering bits.
		readonly Dictionary<ulong, Transition> reads = new();

		readonly Bdd formulas = new();
		// Variables: the inputs now and before, then the latches. Steering inputs are variables
		// only in IsQuiet.
		int[] variableWord;
		int[] variableBit;
		int[] variableNow;
		int[] variableBefore;
		int firstLatchVariable;

		readonly Dictionary<ulong, Transition> transitions = new();
		readonly DecisionNodes decisions = new();
		readonly DecisionTrees trees = new();
		// Formulas that are in decisions.
		readonly Dictionary<int, int> placed = new();
		int keptInts;
		readonly Dictionary<ulong, int[]> resting = new();

		// Working out transitions takes time, which must not exceed what they save.
		readonly Stopwatch age = new();
		readonly Stopwatch working = new();

		// Working memory of Work. Nothing stays marked.
		int[] values;
		bool[] marked;
		int[] markedList;
		int[] batch;
		int[] stagedNode;
		int[] stagedValue;

		// What a change of the inputs does. For each word that changes:
		// [word, bits that stay, number of moves, of formulas and of trees, then all of those]
		// A move [source word, rotation, flip, mask] takes bits as they lie; a formula
		// [bit, node] is decided from node on, see DecisionNodes. A tree decides for many bits
		// at once what moves they take: it is a place in trees, with either
		// [word, bit, place if 0, place if 1] or [~number of moves, moves...].
		// Words from OutputWords on are the outputs.
		sealed class Transition
		{
			public int[] Code = Array.Empty<int>();
			public int Cost;
			// The gates do this one.
			public bool LeftToGates;
			// The data inputs that may change along with the steering inputs. It holds just as
			// well if some of them do not: they are then the same before and after.
			public ulong Data;
			// Another one for the same steering inputs.
			public Transition Next;
		}

		const int OutputWords = 1 << 24;

		// The memory of one chip.
		internal sealed class State
		{
			internal uint[] Words;
			internal uint[] Staged;
			// Bit PinBits set: the output is disconnected.
			internal uint[] Outputs;
			internal ulong Steering;
		}

		// Null when the chip uses something that cannot be expressed in single bits, or when its
		// transitions would not be simpler than its gates.
		public static StateShortcut TryCreate(GateProgram program, int slotCount, int inputCount, int[] outputSlots, uint[] outputConstants)
		{
			int nands = 0;
			for (int i = 0; i < program.OperationCount; i++)
			{
				if (program.KindOf(i) == (int)GateProgram.Op.Rom) return null;
				if (program.KindOf(i) == (int)GateProgram.Op.Nand) nands++;
			}
			if (nands < MinNands) return null;

			StateShortcut shortcut = new(program, slotCount, inputCount, outputSlots, outputConstants);
			return shortcut.Build() && shortcut.ChooseSteering() ? shortcut : null;
		}

		StateShortcut(GateProgram program, int slotCount, int inputCount, int[] outputSlots, uint[] outputConstants)
		{
			this.program = program;
			this.slotCount = slotCount;
			this.inputCount = inputCount;
			this.outputSlots = outputSlots;
			this.outputConstants = outputConstants;
		}

		// ---- The chip as single-bit nodes ----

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
				if (nodeOfBit.TryGetValue(key, out int node)) return node;
				node = AddNode(Kind.Input, key);
				nodeOfBit.Add(key, node);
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
			wiringOperations = wiring.ToArray();

			mustBeConnected = new bool[inputCount];
			outputFlags = new uint[outputSlots.Length];
			outputNodes = new int[outputSlots.Length][];
			outputEnable = new int[outputSlots.Length];
			outputInput = new int[outputSlots.Length];
			for (int i = 0; i < outputSlots.Length; i++)
			{
				outputEnable[i] = outputInput[i] = -1;
				int slot = outputSlots[i];
				if (slot < 0) continue;
				if (slot < inputCount)
				{
					outputInput[i] = slot;
					continue;
				}

				int operation = operationOf[slot];
				if (operation < 0) return false;
				if (program.KindOf(operation) == (int)GateProgram.Op.TriState)
				{
					program.OperandsOf(operation, out int data, out int enable, out _);
					slot = data;
					outputEnable[i] = BitOf(enable, 0);
				}
				int flags = FlagsOf(slot, operationOf, 0);
				if (flags < 0) return false;
				outputFlags[i] = (uint)flags << PinBits;
				slot = outputSlots[i];

				outputNodes[i] = new int[PinBits];
				for (int bit = 0; bit < PinBits; bit++) outputNodes[i][bit] = BitOf(slot, bit);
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

			kinds = kindList.ToArray();
			first = firstList.ToArray();
			second = secondList.ToArray();
			bitOfNode = bitList.ToArray();
			BuildReaders();

			usedBits = new uint[inputCount];
			for (int node = 0; node < kinds.Length; node++)
			{
				if (kinds[node] == Kind.Input) usedBits[bitOfNode[node] / PinBits] |= 1u << (bitOfNode[node] % PinBits);
			}

			if (!FindLatches()) return false;
			LayOutState();

			values = new int[kinds.Length];
			marked = new bool[kinds.Length];
			markedList = new int[kinds.Length];
			batch = new int[kinds.Length];
			stagedNode = new int[kinds.Length];
			stagedValue = new int[kinds.Length];
			return true;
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
				mustBeConnected[slot] = true;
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
			readerStart = new int[kinds.Length + 1];
			for (int node = 0; node < kinds.Length; node++)
			{
				if (first[node] < 0) continue;
				readerStart[first[node] + 1]++;
				if (second[node] != first[node]) readerStart[second[node] + 1]++;
			}
			for (int i = 0; i < kinds.Length; i++) readerStart[i + 1] += readerStart[i];

			readers = new int[readerStart[kinds.Length]];
			int[] fill = (int[])readerStart.Clone();
			for (int node = 0; node < kinds.Length; node++)
			{
				if (first[node] < 0) continue;
				readers[fill[first[node]]++] = node;
				if (second[node] != first[node]) readers[fill[second[node]]++] = node;
			}
		}

		// Picks NANDs until the rest has no loops: one of every two that feed each other (a
		// latch), then what the remaining loops need. More than necessary does no harm.
		bool FindLatches()
		{
			int count = kinds.Length;
			bool[] cut = new bool[count];

			int ReaderCount(int node) => readerStart[node + 1] - readerStart[node];
			for (int node = 0; node < count; node++)
			{
				if (kinds[node] != Kind.Nand) continue;
				for (int side = 0; side < 2 && !cut[node]; side++)
				{
					int other = side == 0 ? first[node] : second[node];
					if (kinds[other] != Kind.Nand || cut[other]) continue;
					if (first[other] != node && second[other] != node) continue;
					cut[ReaderCount(other) > ReaderCount(node) ? other : node] = true;
				}
			}

			// In each part of the rest that has loops, cut the busiest NAND and look again.
			int[] region = new int[count];
			List<int> all = new();
			for (int node = 0; node < count; node++)
			{
				if (first[node] >= 0 && !cut[node]) all.Add(node);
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
						if (kinds[node] != Kind.Nand) continue;
						long inputs = (inside.Contains(first[node]) ? 1 : 0) + (second[node] != first[node] && inside.Contains(second[node]) ? 1 : 0);
						long outputs = 0;
						for (int i = readerStart[node]; i < readerStart[node + 1]; i++)
						{
							if (inside.Contains(readers[i])) outputs++;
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
			latches = latchList.ToArray();
			if (latches.Length == 0) return false;

			int[] waiting = new int[count];
			Queue<int> ready = new();
			for (int node = 0; node < count; node++)
			{
				if (first[node] < 0 || cut[node]) ready.Enqueue(node);
				else waiting[node] = first[node] == second[node] ? 1 : 2;
			}
			List<int> sorted = new();
			while (ready.Count > 0)
			{
				int node = ready.Dequeue();
				if (first[node] >= 0 && !cut[node]) sorted.Add(node);
				for (int i = readerStart[node]; i < readerStart[node + 1]; i++)
				{
					int reader = readers[i];
					if (!cut[reader] && --waiting[reader] == 0) ready.Enqueue(reader);
				}
			}
			order = sorted.ToArray();

			reachesLatch = new bool[count];
			Stack<int> behind = new(latches);
			while (behind.Count > 0)
			{
				int node = behind.Pop();
				if (reachesLatch[node]) continue;
				reachesLatch[node] = true;
				if (first[node] < 0) continue;
				behind.Push(first[node]);
				behind.Push(second[node]);
			}
			orderToLatches = Array.FindAll(order, node => reachesLatch[node]);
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
				path.Push((node, readerStart[node]));
			}

			foreach (int root in nodes)
			{
				if (index.ContainsKey(root)) continue;
				Enter(root);
				while (path.Count > 0)
				{
					(int node, int next) = path.Pop();
					if (next < readerStart[node + 1])
					{
						path.Push((node, next + 1));
						int reader = readers[next];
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
					if (part.Count > 1 || first[node] == node || second[node] == node) loops.Add(part);
				}
			}

			return loops;
		}

		// Latches that play the same part lie side by side in the state words, in the order of
		// a bus, so a transition can move a whole byte at once. Only speed depends on it.
		void LayOutState()
		{
			ulong[] look = new ulong[kinds.Length], next = new ulong[kinds.Length];
			for (int node = 0; node < kinds.Length; node++) look[node] = (ulong)kinds[node] + 1;
			foreach (int latch in latches) look[latch] = 77;
			for (int round = 0; round < 4; round++)
			{
				for (int node = 0; node < kinds.Length; node++)
				{
					ulong hash = (ulong)kinds[node] + 1;
					if (first[node] >= 0) hash = Mix(hash, look[first[node]] + look[second[node]]);
					next[node] = hash;
				}
				(look, next) = (next, look);
			}

			Dictionary<ulong, List<int>> parts = new();
			List<List<int>> inOrder = new();
			foreach (int latch in latches)
			{
				if (!parts.TryGetValue(look[latch], out List<int> part))
				{
					parts.Add(look[latch], part = new List<int>());
					inOrder.Add(part);
				}
				part.Add(latch);
			}

			int stateStart = 1 + 2 * inputCount;
			latchWord = new int[latches.Length];
			latchBit = new int[latches.Length];
			int position = 0, number = 0;
			foreach (List<int> part in inOrder)
			{
				if (part.Count >= 8) position = (position + 31) & ~31;
				// The first output of a splitter is the highest bit.
				part.Sort((x, y) => bitOfNode[y].CompareTo(bitOfNode[x]));
				foreach (int latch in part)
				{
					latches[number] = latch;
					latchWord[number] = stateStart + position / 32;
					latchBit[number] = position % 32;
					position++;
					number++;
				}
			}
			wordCount = stateStart + (position + 31) / 32;
		}

		static ulong Mix(ulong hash, ulong value)
		{
			hash = (hash ^ value) * 0x9E3779B97F4A7C15UL;
			return hash ^ (hash >> 29);
		}

		// ---- Which inputs steer the chip ----

		// Fewer for large chips, which take longer.
		int Samples => Math.Clamp(64000 / kinds.Length, 6, 16);

		// Every input is tried as a variable on a few random changes. If the transitions do not
		// get noticeably bigger, it is data: they then hold for all of its values. An address or
		// a clock makes them much bigger, because everything depends on it.
		bool ChooseSteering()
		{
			steers = new bool[inputCount];
			for (int i = 0; i < inputCount; i++) steers[i] = usedBits[i] != 0;
			long useless = Samples * (long)MaxTransitionSize / 2;
			long allSteering = MeasureSteering(useless);
			if (allSteering > useless) return false;

			int[] candidates = new int[inputCount];
			for (int i = 0; i < inputCount; i++) candidates[i] = i;
			Array.Sort(candidates, (x, y) =>
			{
				int wider = BitCount(usedBits[y]).CompareTo(BitCount(usedBits[x]));
				return wider != 0 ? wider : x.CompareTo(y);
			});
			foreach (int input in candidates)
			{
				if (!steers[input]) continue;
				// Every steering bit may double the number of transitions, which is worth more.
				long limit = allSteering + allSteering / 2 + 2 * Samples * BitCount(usedBits[input]);
				steers[input] = false;
				if (MeasureSteering(limit) > limit) steers[input] = true;
			}

			SetVariables();
			int bits = 0;
			for (int i = 0; i < inputCount; i++)
			{
				if (steers[i]) bits += BitCount(usedBits[i]);
			}
			if (bits > MaxSteeringBits) return false;
			ChooseAddresses(candidates);
			// Those of the changes tried here.
			ForgetDecisions();
			return true;
		}

		// Takes every steering input as an address that leaves the latches alone as often as
		// the ones taken so far do.
		void ChooseAddresses(int[] candidates)
		{
			addresses = new bool[inputCount];
			int best = 1;
			foreach (int input in candidates)
			{
				if (!steers[input]) continue;
				addresses[input] = true;
				Random random = new(12212026);
				uint[] inputs = new uint[inputCount];
				int count = 0;
				for (int sample = 0; sample < 8; sample++)
				{
					for (int i = 0; i < inputCount; i++) inputs[i] = (uint)random.Next(1 << PinBits) & usedBits[i];
					if (IsQuiet(inputs, false)) count++;
				}
				if (count < best) addresses[input] = false;
				else best = count;
			}

			for (int i = 0; i < inputCount; i++)
			{
				if (addresses[i]) addressBits |= Gather(usedBits[i], usedBits[i]) << steeringShift[i];
			}
		}

		// Whether no latch changes, whatever the addresses are before and after (and the data,
		// if dataChanges), while the other steering inputs stay as given.
		bool IsQuiet(uint[] inputs, bool dataChanges)
		{
			bool[] variable = new bool[inputCount];
			for (int i = 0; i < inputCount; i++) variable[i] = !steers[i] || addresses[i];
			LimitFormulas();
			formulas.Allow(MaxProofFormulas);
			int[] rest = Rest(inputs, variable, orderToLatches);
			if (rest == null || !Settle(rest, inputs, variable, i => addresses[i] || (dataChanges && !steers[i]), true)) return false;
			return Array.TrueForAll(latches, latch => values[latch] == rest[latch]);
		}

		// The size of the transitions of some random changes, or anything above limit.
		long MeasureSteering(long limit)
		{
			SetVariables();
			Random random = new(20261221);
			uint[] before = new uint[inputCount], now = new uint[inputCount];
			long total = 0;
			for (int sample = 0; sample < Samples && total <= limit; sample++)
			{
				for (int i = 0; i < inputCount; i++) now[i] = before[i] = (uint)random.Next(1 << PinBits) & usedBits[i];
				int changed = random.Next(inputCount);
				now[changed] ^= usedBits[changed] & ((uint)random.Next(1 << PinBits) | 1u);

				int[] rest = RestingState((ulong)sample, before);
				Transition transition = rest == null ? null : Work(rest, now, i => i == changed);
				// Left to the gates: as expensive as it gets.
				total += transition?.Cost ?? MaxTransitionSize;
			}
			return total;
		}

		void SetVariables()
		{
			steeringShift = new int[inputCount];
			dataFlag = new int[inputCount];
			variableNow = new int[inputCount];
			variableBefore = new int[inputCount];
			List<int> words = new(), bits = new();
			int shift = 0, data = 0;
			for (int i = 0; i < inputCount; i++)
			{
				if (!steers[i]) continue;
				steeringShift[i] = shift & 63;
				shift += BitCount(usedBits[i]);
			}
			for (int time = 0; time < 2; time++)
			{
				for (int i = 0; i < inputCount; i++)
				{
					if (usedBits[i] == 0) continue;
					if (time == 0 && !steers[i]) dataFlag[i] = Math.Min(data++, MaxDataFlags - 1);
					(time == 0 ? variableNow : variableBefore)[i] = words.Count;
					for (int bit = 0; bit < PinBits; bit++)
					{
						words.Add(1 + time * inputCount + i);
						bits.Add(bit);
					}
				}
			}

			firstLatchVariable = words.Count;
			words.AddRange(latchWord);
			bits.AddRange(latchBit);
			variableWord = words.ToArray();
			variableBit = bits.ToArray();
			resting.Clear();
			formulas.Clear();
			placed.Clear();
		}

		static int BitCount(uint value)
		{
			int count = 0;
			for (; value != 0; value &= value - 1) count++;
			return count;
		}

		// ---- Working out a transition ----

		int Evaluate(int node, int[] values)
		{
			int a = values[first[node]];
			switch (kinds[node])
			{
				case Kind.Nand: return formulas.Nand(a, values[second[node]]);
				case Kind.And: return formulas.Not(formulas.Nand(a, values[second[node]]));
				case Kind.Or: return formulas.Nand(formulas.Not(a), formulas.Not(values[second[node]]));
				default: return a;
			}
		}

		void LimitFormulas()
		{
			if (formulas.Count <= MaxFormulas && (long)resting.Count * kinds.Length <= MaxRestingInts) return;
			resting.Clear();
			formulas.Clear();
			placed.Clear();
		}

		// Rest with these steering inputs (key names them) and variable data, from memory if
		// possible.
		int[] RestingState(ulong key, uint[] inputs)
		{
			LimitFormulas();
			if (resting.TryGetValue(key, out int[] known)) return known;
			formulas.Allow(MaxNewFormulas);
			int[] rest = Rest(inputs, Array.ConvertAll(steers, steering => !steering), order);
			resting.Add(key, rest);
			return rest;
		}

		// A formula for every node (the latches and the ones in nodes) of the chip at rest, in
		// the latches and those inputs that are variables (the ones before the change). At rest
		// every gate gives what its inputs say, so putting one into the other is right in any
		// order. Null when that does not come to an end.
		int[] Rest(uint[] inputs, bool[] variable, int[] nodes)
		{
			int[] values = new int[kinds.Length];
			for (int node = 0; node < kinds.Length; node++)
			{
				if (kinds[node] == Kind.One) values[node] = 1;
				if (kinds[node] != Kind.Input) continue;
				int input = bitOfNode[node] / PinBits, bit = bitOfNode[node] % PinBits;
				values[node] = variable[input] ? formulas.Variable(variableBefore[input] + bit) : (int)((inputs[input] >> bit) & 1);
			}
			for (int i = 0; i < latches.Length; i++) values[latches[i]] = formulas.Variable(firstLatchVariable + i);

			const int maxPasses = 12;
			bool changed = true;
			for (int pass = 0; changed && pass < maxPasses && !formulas.Failed; pass++)
			{
				changed = false;
				foreach (int[] part in new[] { nodes, latches })
				{
					foreach (int node in part)
					{
						int value = Evaluate(node, values);
						if (value == values[node]) continue;
						values[node] = value;
						changed = true;
					}
				}
			}

			return changed || formulas.Failed ? null : values;
		}

		// What the change from rest to these inputs does. Null when that is left to the gates.
		Transition Work(int[] rest, uint[] now, Predicate<int> dataChanged)
		{
			formulas.Allow(MaxNewFormulas);
			bool[] variable = Array.ConvertAll(steers, steering => !steering);
			return Settle(rest, now, variable, i => steers[i] || dataChanged(i), false) ? Translate(rest, true) : null;
		}

		// GateProgram.Settle on formulas, from rest, leaving them in values. False if they do not
		// come to rest or get too big.
		bool Settle(int[] rest, uint[] now, bool[] variable, Predicate<int> inputChanged, bool onlyLatches)
		{
			Array.Copy(rest, values, rest.Length);
			int markedCount = 0;

			void Mark(int node)
			{
				for (int i = readerStart[node]; i < readerStart[node + 1]; i++)
				{
					int reader = readers[i];
					if (marked[reader] || (onlyLatches && !reachesLatch[reader])) continue;
					marked[reader] = true;
					markedList[markedCount++] = reader;
				}
			}

			for (int input = 0; input < inputCount; input++)
			{
				if (!inputChanged(input)) continue;
				for (int bit = 0; bit < PinBits; bit++)
				{
					if (((usedBits[input] >> bit) & 1) == 0) continue;
					int node = nodeOfBit[input * PinBits + bit];
					int value = variable[input] ? formulas.Variable(variableNow[input] + bit) : (int)((now[input] >> bit) & 1);
					if (value == values[node]) continue;
					values[node] = value;
					Mark(node);
				}
			}

			// The least that CompiledFeedbackExecutor allows the gates.
			const int maxSweeps = 256;
			int evaluations = 0;
			for (int sweep = 0; markedCount > 0; sweep++)
			{
				int count = markedCount;
				(batch, markedList) = (markedList, batch);
				markedCount = 0;
				evaluations += count;
				bool tooMuch = sweep >= maxSweeps || evaluations > MaxEvaluations || formulas.Failed;
				int staged = 0;
				for (int i = 0; i < count; i++)
				{
					int node = batch[i];
					marked[node] = false;
					if (tooMuch) continue;
					int value = Evaluate(node, values);
					if (value == values[node]) continue;
					stagedNode[staged] = node;
					stagedValue[staged++] = value;
				}
				if (tooMuch) return false;

				for (int i = 0; i < staged; i++)
				{
					values[stagedNode[i]] = stagedValue[i];
					Mark(stagedNode[i]);
				}
			}

			return !formulas.Failed;
		}

		// The formulas in values that differ from what is there, as a Transition. Without
		// changesOnly, the outputs whatever is there.
		Transition Translate(int[] rest, bool changesOnly)
		{
			SortedDictionary<int, List<(int bit, int formula)>> changes = new();
			void Change(int word, int bit, int formula)
			{
				if (!changes.TryGetValue(word, out List<(int, int)> list)) changes.Add(word, list = new List<(int, int)>());
				list.Add((bit, formula));
			}

			for (int i = 0; changesOnly && i < latches.Length; i++)
			{
				int value = values[latches[i]];
				if (value == rest[latches[i]] || value == formulas.Variable(firstLatchVariable + i)) continue;
				Change(latchWord[i], latchBit[i], value);
			}
			for (int i = 0; i < outputNodes.Length; i++)
			{
				if (outputNodes[i] == null) continue;
				for (int bit = 0; bit < PinBits; bit++)
				{
					int node = outputNodes[i][bit];
					if (!changesOnly || values[node] != rest[node]) Change(OutputWords + i, bit, values[node]);
				}
				int enable = outputEnable[i];
				if (enable >= 0 && (!changesOnly || values[enable] != rest[enable])) Change(OutputWords + i, PinBits, formulas.Not(values[enable]));
			}
			if (formulas.Failed) return null;

			List<int> code = new();
			HashSet<int> counted = new();
			int cost = 0;
			// In ints; each node counts as four.
			bool TooBig() => code.Count + counted.Count * 4 > MaxTransitionSize;

			void Count(int formula)
			{
				if (formula < 2 || TooBig() || !counted.Add(formula)) return;
				Count(formulas.Low(formula));
				Count(formulas.High(formula));
			}

			foreach (KeyValuePair<int, List<(int bit, int formula)>> change in changes)
			{
				uint all = 0;
				List<(int bit, int formula)> simple = new(), decided = new();
				foreach ((int bit, int formula) in change.Value)
				{
					all |= 1u << bit;
					(IsSimple(formula) ? simple : decided).Add((bit, formula));
					if (!IsSimple(formula)) Count(formula);
				}
				if (TooBig()) return null;

				code.Add(change.Key);
				code.Add(unchecked((int)~all));
				int counts = code.Count;
				code.Add(0);
				code.Add(0);
				code.Add(0);
				code[counts] = AddMoves(code, simple);
				cost += 1 + code[counts];

				List<int> places = new();
				List<(int bit, int formula)> single = new();
				AddTrees(decided, places, single);
				if (formulas.Failed) return null;
				foreach ((int bit, int formula) in single)
				{
					code.Add(bit);
					code.Add(Place(formula));
				}
				code.AddRange(places);
				code[counts + 1] = single.Count;
				code[counts + 2] = places.Count;
			}

			return new Transition { Code = code.ToArray(), Cost = cost + counted.Count };
		}

		// A constant, or one variable as it is or flipped.
		bool IsSimple(int formula) => formula < 2 || (formulas.Low(formula) < 2 && formulas.High(formula) < 2);

		// The number of a formula in decisions.
		int Place(int formula)
		{
			if (formula < 2) return ~formula;
			if (placed.TryGetValue(formula, out int at)) return at;
			int low = Place(formulas.Low(formula)), high = Place(formulas.High(formula));
			int variable = formulas.VariableOf(formula);
			at = decisions.Place(variableWord[variable], variableBit[variable], low, high);
			placed.Add(formula, at);
			return at;
		}

		// Adds moves for simple formulas, as few as possible, and returns how many.
		int AddMoves(List<int> code, List<(int bit, int formula)> simple)
		{
			Dictionary<(int source, int rotation, uint flip), uint> moves = new();
			foreach ((int bit, int formula) in simple)
			{
				(int, int, uint) move = (0, 0, formula == 1 ? uint.MaxValue : 0u);
				if (formula >= 2)
				{
					int variable = formulas.VariableOf(formula);
					move = (variableWord[variable], (bit - variableBit[variable]) & 31, formulas.Low(formula) == 1 ? uint.MaxValue : 0u);
				}
				moves.TryGetValue(move, out uint mask);
				moves[move] = mask | (1u << bit);
			}

			foreach (KeyValuePair<(int source, int rotation, uint flip), uint> move in moves)
			{
				code.Add(move.Key.source);
				code.Add(move.Key.rotation);
				code.Add(unchecked((int)move.Key.flip));
				code.Add(unchecked((int)move.Value));
			}
			return moves.Count;
		}

		// Finds bits that hang on the same variable, such as the eight bits of a register on
		// whether it is written, and adds a tree that decides for all of them at once. The bits
		// for which that is not worth it are left in single.
		void AddTrees(List<(int bit, int formula)> decided, List<int> places, List<(int bit, int formula)> single)
		{
			formulas.Allow(MaxNewFormulas);
			List<(int bit, int formula, HashSet<int> variables)> open = new();
			foreach ((int bit, int formula) in decided)
			{
				HashSet<int> variables = VariablesOf(formula);
				if (variables == null) single.Add((bit, formula));
				else open.Add((bit, formula, variables));
			}

			Dictionary<int, int> uses = new();
			while (open.Count > 0)
			{
				uses.Clear();
				foreach ((_, _, HashSet<int> variables) in open)
				{
					foreach (int variable in variables) uses[variable] = uses.TryGetValue(variable, out int count) ? count + 1 : 1;
				}
				int shared = MostUsed(uses);
				List<(int bit, int formula, HashSet<int> variables)> group = open.FindAll(o => o.variables.Contains(shared));
				open.RemoveAll(o => o.variables.Contains(shared));

				int left = group.Count < MinTreeBits ? 0 : MaxTreeNodes;
				int[] bits = group.ConvertAll(o => o.bit).ToArray();
				int root = Grow(bits, group.ConvertAll(o => o.formula).ToArray(), ref left);
				if (left >= 0) places.Add(root);
				else single.AddRange(group.ConvertAll(o => (o.bit, o.formula)));
			}
		}

		// The place of the tree for these formulas, one for each bit. Wrong once left is below 0.
		int Grow(int[] bits, int[] group, ref int left)
		{
			if (--left < 0) return -1;

			Dictionary<int, int> uses = new();
			foreach (int formula in group)
			{
				if (IsSimple(formula)) continue;
				foreach (int variable in VariablesOf(formula)) uses[variable] = uses.TryGetValue(variable, out int count) ? count + 1 : 1;
			}
			if (uses.Count == 0)
			{
				List<(int bit, int formula)> simple = new();
				for (int i = 0; i < group.Length; i++) simple.Add((bits[i], group[i]));
				List<int> moves = new() { 0 };
				moves[0] = ~AddMoves(moves, simple);
				return trees.Place(moves.ToArray());
			}

			int decider = MostUsed(uses);
			int low = Grow(bits, Array.ConvertAll(group, f => formulas.With(f, decider, false)), ref left);
			int high = left < 0 ? -1 : Grow(bits, Array.ConvertAll(group, f => formulas.With(f, decider, true)), ref left);
			return left < 0 ? -1 : trees.Place(new[] { variableWord[decider], variableBit[decider], low, high });
		}

		static int MostUsed(Dictionary<int, int> uses)
		{
			int best = -1, most = 0;
			foreach (KeyValuePair<int, int> use in uses)
			{
				if (use.Value < most || (use.Value == most && use.Key > best)) continue;
				(best, most) = (use.Key, use.Value);
			}
			return best;
		}

		// The variables a formula depends on. Null if there are too many for a tree.
		HashSet<int> VariablesOf(int formula)
		{
			HashSet<int> variables = new(), seen = new();
			Stack<int> open = new();
			open.Push(formula);
			while (open.Count > 0)
			{
				int f = open.Pop();
				if (f < 2 || !seen.Add(f)) continue;
				variables.Add(formulas.VariableOf(f));
				if (variables.Count > MaxTreeVariables) return null;
				open.Push(formulas.Low(f));
				open.Push(formulas.High(f));
			}
			return variables;
		}

		sealed class SameNumbers : IEqualityComparer<int[]>
		{
			public bool Equals(int[] x, int[] y) => x.AsSpan().SequenceEqual(y);

			public int GetHashCode(int[] numbers)
			{
				ulong hash = 0;
				foreach (int number in numbers) hash = Mix(hash, (ulong)number);
				return (int)hash;
			}
		}

		// Time for working something out: at most a tenth of all, after a start that is hardly
		// noticed.
		internal static int StartMilliseconds = 200;

		bool HasTime()
		{
			if (!age.IsRunning) age.Start();
			return working.ElapsedMilliseconds <= StartMilliseconds + age.ElapsedMilliseconds / 10;
		}

		uint[] InputsOf(State state, bool before)
		{
			uint[] inputs = new uint[inputCount];
			Array.Copy(state.Words, before ? 1 + inputCount : 1, inputs, 0, inputCount);
			return inputs;
		}

		// The transition for a change of the inputs, worked out now. Null if there is no time.
		// known are those for the same steering inputs, with other data inputs: this one gets
		// theirs as well, so that there are soon no new ones for these steering inputs.
		Transition WorkOut(ulong key, State state, ulong changedData, Transition known)
		{
			if (!HasTime()) return null;
			working.Start();
			ulong data = changedData;
			for (Transition other = known; other != null; other = other.Next)
			{
				if (!other.LeftToGates) data |= other.Data;
			}

			int[] rest = RestingState(state.Steering, InputsOf(state, true));
			Transition transition = null;
			while (rest != null)
			{
				transition = Work(rest, InputsOf(state, false), i => usedBits[i] != 0 && ((data >> dataFlag[i]) & 1) != 0);
				if (transition != null || data == changedData) break;
				data = changedData;
			}

			transition ??= new Transition { LeftToGates = true };
			transition.Data = data;
			working.Stop();
			Keep(transitions, key, transition);
			return transition;
		}

		// The transition of a list that does this change of the data inputs.
		static Transition Find(Transition transition, ulong changedData)
		{
			while (transition != null && (transition.LeftToGates ? transition.Data != changedData : (changedData & ~transition.Data) != 0))
			{
				transition = transition.Next;
			}
			return transition;
		}

		// The outputs for a change of the addresses (and data) that leaves the latches alone.
		// Null if it does not always do that, or if there is no time to find out.
		Transition ReadOnly(ulong steering, State state, bool dataChanges)
		{
			ulong key = (steering & ~addressBits) | (dataChanges ? QuietData : 0);
			if (!quiet.TryGetValue(key, out bool isQuiet))
			{
				if (!HasTime()) return null;
				working.Start();
				isQuiet = IsQuiet(InputsOf(state, false), dataChanges);
				working.Stop();
				quiet.Add(key, isQuiet);
			}
			if (!isQuiet) return null;
			if (!reads.TryGetValue(steering, out Transition read))
			{
				if (!HasTime()) return null;
				read = WorkOutRead(steering, state) ?? new Transition { LeftToGates = true };
				Keep(reads, steering, read);
			}
			return read.LeftToGates ? null : read;
		}

		Transition WorkOutRead(ulong steering, State state)
		{
			working.Start();
			Transition read = null;
			int[] rest = RestingState(steering, InputsOf(state, false));
			if (rest != null)
			{
				formulas.Allow(MaxNewFormulas);
				Array.Copy(rest, values, rest.Length);
				read = Translate(rest, false);
			}
			working.Stop();
			return read;
		}

		void Keep(Dictionary<ulong, Transition> all, ulong key, Transition transition)
		{
			if (keptInts + decisions.Size + trees.Size > MaxKeptInts)
			{
				Forget();
				// Its decisions are gone too: it is worked out again when it is needed.
				if (!transition.LeftToGates) return;
			}
			keptInts += transition.Code.Length + 32;
			all.TryGetValue(key, out transition.Next);
			all[key] = transition;
		}

		void ForgetDecisions()
		{
			decisions.Clear();
			placed.Clear();
			trees.Clear();
		}

		void Forget()
		{
			transitions.Clear();
			reads.Clear();
			ForgetDecisions();
			keptInts = 0;
		}

		// ---- Running ----

		public bool CanTakeOver(uint[] inputs)
		{
			for (int i = 0; i < inputCount; i++)
			{
				if (mustBeConnected[i] && (inputs[i] >> PinBits) != 0) return false;
			}
			return true;
		}

		// Takes over a chip at rest: slots as GateProgram leaves them, with these inputs and
		// outputs.
		public State TakeOver(State state, uint[] slots, uint[] inputs, uint[] outputs)
		{
			state ??= new State
			{
				Words = new uint[wordCount],
				Staged = new uint[wordCount + outputSlots.Length],
				Outputs = new uint[outputSlots.Length]
			};
			Array.Clear(state.Words, 0, wordCount);
			for (int i = 0; i < latches.Length; i++)
			{
				state.Words[latchWord[i]] |= (slots[bitOfNode[latches[i]] / PinBits] & 1u) << latchBit[i];
			}
			state.Steering = 0;
			for (int i = 0; i < inputCount; i++)
			{
				state.Words[1 + i] = inputs[i];
				if (steers[i]) state.Steering |= Gather(inputs[i], usedBits[i]) << steeringShift[i];
			}
			for (int i = 0; i < outputs.Length; i++)
			{
				state.Outputs[i] = outputEnable[i] >= 0 && outputs[i] == DisconnectedState ? 1u << PinBits : outputs[i] & ((1u << PinBits) - 1);
			}
			return state;
		}

		// The given bits of value, side by side.
		static ulong Gather(uint value, uint bits)
		{
			if ((bits & (bits + 1)) == 0) return value & bits;
			ulong result = 0;
			for (int to = 0; bits != 0; bits &= bits - 1, to++)
			{
				if ((value & bits & (~bits + 1)) != 0) result |= 1UL << to;
			}
			return result;
		}

		// Applies new inputs. False when this change is left to the gates: nothing has happened.
		public bool TryStep(State state, SimPin[] pins, uint[] outputs)
		{
			uint[] words = state.Words;
			ulong steering = 0, changedData = 0;
			bool possible = true;
			for (int i = 0; i < inputCount; i++)
			{
				uint now = pins[i].State;
				uint before = words[1 + i];
				words[1 + inputCount + i] = before;
				words[1 + i] = now;
				if (mustBeConnected[i] && (now >> PinBits) != 0) possible = false;
				if (steers[i]) steering |= Gather(now, usedBits[i]) << steeringShift[i];
				else if (((now ^ before) & usedBits[i]) != 0) changedData |= 1UL << dataFlag[i];
			}

			if (!possible || steering != state.Steering || changedData != 0)
			{
				Transition transition = null;
				ulong steeringChange = steering ^ state.Steering;
				if (possible && steeringChange != 0 && (steeringChange & ~addressBits) == 0)
				{
					transition = ReadOnly(steering, state, changedData != 0);
					// It is in the data before the change, which no longer matters.
					if (transition != null) Array.Copy(words, 1, words, 1 + inputCount, inputCount);
				}
				if (possible && transition == null)
				{
					// Spread out, as a dictionary takes the two halves of a number together: that
					// would be the same for all changes of the same bits.
					ulong key = unchecked((steering | (state.Steering << MaxSteeringBits)) * 0x9E3779B97F4A7C15UL);
					transitions.TryGetValue(key, out Transition known);
					transition = Find(known, changedData) ?? WorkOut(key, state, changedData, known);
				}
				if (transition == null || transition.LeftToGates)
				{
					Array.Copy(words, 1 + inputCount, words, 1, inputCount);
					return false;
				}

				Apply(transition, state);
				state.Steering = steering;
			}

			for (int i = 0; i < outputs.Length; i++)
			{
				if (outputSlots[i] < 0) outputs[i] = outputConstants[i];
				else if (outputInput[i] >= 0) outputs[i] = words[1 + outputInput[i]];
				else
				{
					uint value = state.Outputs[i];
					outputs[i] = (value >> PinBits) != 0 ? DisconnectedState : value | outputFlags[i];
				}
			}
			return true;
		}

		void Apply(Transition transition, State state)
		{
			int[] code = transition.Code;
			int[] nodes = decisions.Nodes;
			int[] trees = this.trees.Items;
			uint[] words = state.Words;
			uint[] staged = state.Staged;
			// Everything is read before anything is written.
			for (int at = 0, n = 0; at < code.Length; n++)
			{
				int word = code[at];
				uint value = (word >= OutputWords ? state.Outputs[word - OutputWords] : words[word]) & unchecked((uint)code[at + 1]);
				int moves = code[at + 2], decided = code[at + 3], places = code[at + 4];
				at += 5;
				for (; moves > 0; moves--, at += 4)
				{
					uint source = words[code[at]];
					int rotation = code[at + 1];
					source = (source << rotation) | (source >> ((32 - rotation) & 31));
					value |= (source ^ unchecked((uint)code[at + 2])) & unchecked((uint)code[at + 3]);
				}
				for (; decided > 0; decided--, at += 2)
				{
					int node = code[at + 1];
					while (node >= 0) node = nodes[node + 2 + (int)((words[nodes[node]] >> nodes[node + 1]) & 1)];
					value |= (uint)~node << code[at];
				}
				for (; places > 0; places--, at++)
				{
					int place = code[at];
					while (trees[place] >= 0) place = trees[place + 2 + (int)((words[trees[place]] >> trees[place + 1]) & 1)];
					int end = place + 1 + ~trees[place] * 4;
					for (place++; place < end; place += 4)
					{
						uint source = words[trees[place]];
						int rotation = trees[place + 1];
						source = (source << rotation) | (source >> ((32 - rotation) & 31));
						value |= (source ^ unchecked((uint)trees[place + 2])) & unchecked((uint)trees[place + 3]);
					}
				}
				staged[n] = value;
			}

			for (int at = 0, n = 0; at < code.Length; n++)
			{
				int word = code[at];
				if (word >= OutputWords) state.Outputs[word - OutputWords] = staged[n];
				else words[word] = staged[n];
				at += 5 + code[at + 2] * 4 + code[at + 3] * 2 + code[at + 4];
			}
		}

		// Gives every slot the value its gate has, as if the gates had been simulated.
		public void WriteGates(State state, uint[] slots)
		{
			bool[] high = new bool[kinds.Length];
			for (int i = 0; i < inputCount; i++) slots[i] = state.Words[1 + i];
			for (int node = 0; node < kinds.Length; node++)
			{
				if (kinds[node] == Kind.One) high[node] = true;
				else if (kinds[node] == Kind.Input) high[node] = ((slots[bitOfNode[node] / PinBits] >> (bitOfNode[node] % PinBits)) & 1) != 0;
			}
			for (int i = 0; i < latches.Length; i++) high[latches[i]] = ((state.Words[latchWord[i]] >> latchBit[i]) & 1) != 0;
			foreach (int node in order)
			{
				bool a = high[first[node]], b = high[second[node]];
				high[node] = kinds[node] switch
				{
					Kind.Nand => !(a && b),
					Kind.And => a && b,
					Kind.Or => a || b,
					_ => a
				};
			}
			for (int node = 0; node < kinds.Length; node++)
			{
				if (kinds[node] == Kind.Nand) slots[bitOfNode[node] / PinBits] = high[node] ? 1u : 0u;
			}

			// Splitters, mergers and buses follow the gates; one may feed another.
			for (bool changed = true; changed;)
			{
				changed = false;
				foreach (int operation in wiringOperations)
				{
					int slot = program.DestinationOf(operation);
					uint value = program.Evaluate(operation, slots);
					if (slots[slot] == value) continue;
					slots[slot] = value;
					changed = true;
				}
			}
		}

		// The formulas of all kept transitions, each of them once: [word, bit, if 0, if 1] from
		// its number on, where ~0 and ~1 are results.
		sealed class DecisionNodes
		{
			public int[] Nodes = new int[4096];
			public int Size { get; private set; }
			// Nodes with the same hash, from heads on; -1 ends the chain.
			int[] chain = new int[1024];
			int[] heads = new int[1024];

			public DecisionNodes() => Clear();

			// What was placed last stays readable until something new is placed.
			public void Clear()
			{
				Size = 0;
				Array.Fill(heads, -1);
			}

			public int Place(int word, int bit, int low, int high)
			{
				int bucket = Bucket(word, bit, low, high);
				for (int at = heads[bucket]; at >= 0; at = chain[at / 4])
				{
					if (Nodes[at] == word && Nodes[at + 1] == bit && Nodes[at + 2] == low && Nodes[at + 3] == high) return at;
				}

				if (Size == Nodes.Length)
				{
					Grow();
					bucket = Bucket(word, bit, low, high);
				}
				int added = Size;
				Size += 4;
				Nodes[added] = word;
				Nodes[added + 1] = bit;
				Nodes[added + 2] = low;
				Nodes[added + 3] = high;
				chain[added / 4] = heads[bucket];
				heads[bucket] = added;
				return added;
			}

			int Bucket(int word, int bit, int low, int high)
			{
				uint hash = unchecked((uint)(word * 32 + bit) * 0x9E3779B1u ^ (uint)low * 0x85EBCA77u ^ (uint)high * 0xC2B2AE3Du);
				return (int)((hash ^ (hash >> 15)) & (uint)(heads.Length - 1));
			}

			void Grow()
			{
				Array.Resize(ref Nodes, Nodes.Length * 2);
				chain = new int[Nodes.Length / 4];
				heads = new int[Nodes.Length / 4];
				Array.Fill(heads, -1);
				for (int at = 0; at < Size; at += 4)
				{
					int bucket = Bucket(Nodes[at], Nodes[at + 1], Nodes[at + 2], Nodes[at + 3]);
					chain[at / 4] = heads[bucket];
					heads[bucket] = at;
				}
			}
		}

		// The parts of all trees, each of them once.
		sealed class DecisionTrees
		{
			public int[] Items = new int[4096];
			public int Size { get; private set; }
			readonly Dictionary<int[], int> places = new(new SameNumbers());

			// What was placed last stays readable until something new is placed.
			public void Clear()
			{
				Size = 0;
				places.Clear();
			}

			public int Place(int[] part)
			{
				if (places.TryGetValue(part, out int at)) return at;
				at = Size;
				if (at + part.Length > Items.Length) Array.Resize(ref Items, Math.Max(Items.Length * 2, at + part.Length));
				Array.Copy(part, 0, Items, at, part.Length);
				Size += part.Length;
				places.Add(part, at);
				return at;
			}
		}

		// Boolean functions as reduced ordered decision diagrams: equal functions are the same
		// number, and 0 and 1 are the constants.
		[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
		sealed class Bdd
		{
			int[] variable = new int[1024];
			int[] low = new int[1024];
			int[] high = new int[1024];
			// Functions with the same hash, from heads on; 0 ends the chain.
			int[] chain = new int[1024];
			int[] heads = new int[1024];
			// Results of Nand that were needed lately.
			const int CacheBits = 14;
			readonly ulong[] cacheKey = new ulong[1 << CacheBits];
			readonly int[] cacheValue = new int[1 << CacheBits];
			int limit = int.MaxValue;

			public int Count { get; private set; }
			// Set when there were too many functions; what was computed since Allow is wrong.
			public bool Failed { get; private set; }

			public Bdd() => Clear();

			public void Clear()
			{
				Count = 2;
				variable[0] = variable[1] = int.MaxValue;
				Array.Clear(heads, 0, heads.Length);
				Array.Clear(cacheKey, 0, cacheKey.Length);
				Failed = false;
			}

			public void Allow(int more)
			{
				limit = Count + more;
				Failed = false;
			}

			public int VariableOf(int f) => variable[f];
			public int Low(int f) => low[f];
			public int High(int f) => high[f];
			public int Variable(int v) => Make(v, 0, 1);
			public int Not(int f) => Nand(f, f);

			// The function that f is when a variable has this value.
			public int With(int f, int v, bool value)
			{
				if (variable[f] > v) return f;
				if (variable[f] == v) return value ? high[f] : low[f];
				return Make(variable[f], With(low[f], v, value), With(high[f], v, value));
			}

			int Bucket(int v, int l, int h)
			{
				uint hash = unchecked((uint)v * 0x9E3779B1u ^ (uint)l * 0x85EBCA77u ^ (uint)h * 0xC2B2AE3Du);
				return (int)((hash ^ (hash >> 15)) & (uint)(heads.Length - 1));
			}

			int Make(int v, int l, int h)
			{
				if (l == h) return l;
				for (int f = heads[Bucket(v, l, h)]; f != 0; f = chain[f])
				{
					if (variable[f] == v && low[f] == l && high[f] == h) return f;
				}
				if (Count >= limit)
				{
					Failed = true;
					return 0;
				}

				if (Count == variable.Length) Grow();
				int added = Count++;
				variable[added] = v;
				low[added] = l;
				high[added] = h;
				int bucket = Bucket(v, l, h);
				chain[added] = heads[bucket];
				heads[bucket] = added;
				return added;
			}

			void Grow()
			{
				int size = variable.Length * 2;
				Array.Resize(ref variable, size);
				Array.Resize(ref low, size);
				Array.Resize(ref high, size);
				Array.Resize(ref chain, size);
				heads = new int[size];
				for (int f = 2; f < Count; f++)
				{
					int bucket = Bucket(variable[f], low[f], high[f]);
					chain[f] = heads[bucket];
					heads[bucket] = f;
				}
			}

			public int Nand(int a, int b)
			{
				if (a == 0 || b == 0) return 1;
				if (a == 1) a = b;
				else if (b == 1) b = a;
				if (a == 1 || Failed) return 0;
				if (a > b) (a, b) = (b, a);

				ulong key = ((ulong)(uint)a << 32) | (uint)b;
				int entry = (int)(unchecked(key * 0x9E3779B97F4A7C15UL) >> (64 - CacheBits));
				if (cacheKey[entry] == key) return cacheValue[entry];

				int v = Math.Min(variable[a], variable[b]);
				int l = Nand(variable[a] == v ? low[a] : a, variable[b] == v ? low[b] : b);
				int h = Nand(variable[a] == v ? high[a] : a, variable[b] == v ? high[b] : b);
				int result = Make(v, l, h);
				if (Failed) return 0;
				cacheKey[entry] = key;
				cacheValue[entry] = result;
				return result;
			}
		}
	}
}
