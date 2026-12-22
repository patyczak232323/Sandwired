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
		// Both states of the steering inputs and the changed data inputs make up a key.
		const int MaxSteeringBits = 26;
		const int MaxDataFlags = 64 - 2 * MaxSteeringBits;
		// Limits for working out one transition, and for all that are kept.
		const int MaxNewFormulas = 60000;
		const int MaxEvaluations = 1 << 19;
		const int MaxTransitionSize = 6000;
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
		// [word, bits that stay, number of moves, number of formulas, moves..., formulas...]
		// A move [source word, rotation, flip, mask] takes bits as they lie; a formula
		// [bit, node] is decided from node on: Nodes[node..] = [word, bit, if 0, if 1], where
		// ~0 and ~1 are results. Words from OutputWords on are the outputs.
		sealed class Transition
		{
			public static readonly Transition LeftToGates = new();
			public int[] Code = Array.Empty<int>();
			public int[] Nodes = Array.Empty<int>();
			public int Cost;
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
					if (MayBeDisconnected(data, operationOf, 0)) return false;
					outputEnable[i] = BitOf(enable, 0);
				}
				else if (MayBeDisconnected(slot, operationOf, 0)) return false;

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

		// Whether a signal can carry the flags of a disconnected pin, which nodes leave out.
		bool MayBeDisconnected(int slot, int[] operationOf, int depth)
		{
			if (slot < 0) return (program.ConstantOf(slot) >> PinBits) != 0;
			if (slot < inputCount || depth > 32) return true;
			int operation = operationOf[slot];
			if (operation < 0) return false;
			GateProgram.Op kind = (GateProgram.Op)program.KindOf(operation);
			if (kind == GateProgram.Op.Nand) return false;
			if (kind == GateProgram.Op.TriState) return true;
			if (program.IsMerge(operation, out List<int> bits))
			{
				foreach (int bit in bits)
				{
					if (MayBeDisconnected(bit, operationOf, depth + 1)) return true;
				}
				return false;
			}

			program.OperandsOf(operation, out int a, out int b, out _);
			return MayBeDisconnected(a, operationOf, depth + 1) ||
			       (kind == GateProgram.Op.Merge4To8 && MayBeDisconnected(b, operationOf, depth + 1));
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
			long limit = allSteering + allSteering / 2 + 2 * Samples;
			foreach (int input in candidates)
			{
				if (!steers[input]) continue;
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

			List<int> code = new(), nodes = new();
			Dictionary<int, int> placed = new();
			int cost = 0;

			int Place(int formula)
			{
				if (formula < 2) return ~formula;
				if (placed.TryGetValue(formula, out int at)) return at;
				at = nodes.Count;
				if (at > MaxTransitionSize) return 0;
				placed.Add(formula, at);
				nodes.Add(variableWord[formulas.VariableOf(formula)]);
				nodes.Add(variableBit[formulas.VariableOf(formula)]);
				nodes.Add(0);
				nodes.Add(0);
				int low = Place(formulas.Low(formula)), high = Place(formulas.High(formula));
				nodes[at + 2] = low;
				nodes[at + 3] = high;
				return at;
			}

			foreach (KeyValuePair<int, List<(int bit, int formula)>> change in changes)
			{
				uint all = 0;
				Dictionary<(int source, int rotation, uint flip), uint> moves = new();
				List<int> decided = new();
				foreach ((int bit, int formula) in change.Value)
				{
					all |= 1u << bit;
					(int, int, uint) move;
					if (formula < 2) move = (0, 0, formula == 1 ? uint.MaxValue : 0u);
					else if (formulas.Low(formula) < 2 && formulas.High(formula) < 2)
					{
						int variable = formulas.VariableOf(formula);
						move = (variableWord[variable], (bit - variableBit[variable]) & 31, formulas.Low(formula) == 1 ? uint.MaxValue : 0u);
					}
					else
					{
						decided.Add(bit);
						decided.Add(Place(formula));
						continue;
					}
					moves.TryGetValue(move, out uint mask);
					moves[move] = mask | (1u << bit);
				}

				code.Add(change.Key);
				code.Add(unchecked((int)~all));
				code.Add(moves.Count);
				code.Add(decided.Count / 2);
				foreach (KeyValuePair<(int source, int rotation, uint flip), uint> move in moves)
				{
					code.Add(move.Key.source);
					code.Add(move.Key.rotation);
					code.Add(unchecked((int)move.Key.flip));
					code.Add(unchecked((int)move.Value));
				}
				code.AddRange(decided);
				cost += 1 + moves.Count;
			}

			if (code.Count + nodes.Count > MaxTransitionSize) return null;
			return new Transition { Code = code.ToArray(), Nodes = nodes.ToArray(), Cost = cost + nodes.Count / 4 };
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
		Transition WorkOut(ulong key, State state, ulong changedData)
		{
			if (!HasTime()) return null;
			working.Start();
			int[] rest = RestingState(state.Steering, InputsOf(state, true));
			Transition transition = rest == null ? null : Work(rest, InputsOf(state, false), i => usedBits[i] != 0 && ((changedData >> dataFlag[i]) & 1) != 0);
			working.Stop();
			return Keep(transitions, key, transition);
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
				read = Keep(reads, steering, WorkOutRead(steering, state));
			}
			return ReferenceEquals(read, Transition.LeftToGates) ? null : read;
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

		Transition Keep(Dictionary<ulong, Transition> all, ulong key, Transition transition)
		{
			transition ??= Transition.LeftToGates;
			if (keptInts > MaxKeptInts)
			{
				transitions.Clear();
				reads.Clear();
				keptInts = 0;
			}
			keptInts += transition.Code.Length + transition.Nodes.Length + 32;
			all.Add(key, transition);
			return transition;
		}

		// ---- Running ----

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
				state.Outputs[i] = outputEnable[i] >= 0 && outputs[i] == DisconnectedState ? 1u << PinBits : outputs[i];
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
			for (int i = 0; i < inputCount; i++)
			{
				uint now = pins[i].State;
				uint before = words[1 + i];
				words[1 + inputCount + i] = before;
				words[1 + i] = now;
				if (steers[i]) steering |= Gather(now, usedBits[i]) << steeringShift[i];
				else if (((now ^ before) & usedBits[i]) != 0) changedData |= 1UL << dataFlag[i];
			}

			if (steering != state.Steering || changedData != 0)
			{
				Transition transition = null;
				ulong steeringChange = steering ^ state.Steering;
				if (steeringChange != 0 && (steeringChange & ~addressBits) == 0)
				{
					transition = ReadOnly(steering, state, changedData != 0);
					// It is in the data before the change, which no longer matters.
					if (transition != null) Array.Copy(words, 1, words, 1 + inputCount, inputCount);
				}
				if (transition == null)
				{
					ulong key = steering | (state.Steering << MaxSteeringBits) | (changedData << (2 * MaxSteeringBits));
					if (!transitions.TryGetValue(key, out transition)) transition = WorkOut(key, state, changedData);
				}
				if (transition == null || ReferenceEquals(transition, Transition.LeftToGates))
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
					outputs[i] = (value >> PinBits) != 0 ? DisconnectedState : value;
				}
			}
			return true;
		}

		static void Apply(Transition transition, State state)
		{
			int[] code = transition.Code;
			int[] nodes = transition.Nodes;
			uint[] words = state.Words;
			uint[] staged = state.Staged;
			// Everything is read before anything is written.
			for (int at = 0, n = 0; at < code.Length; n++)
			{
				int word = code[at];
				uint value = (word >= OutputWords ? state.Outputs[word - OutputWords] : words[word]) & unchecked((uint)code[at + 1]);
				int moves = code[at + 2], decided = code[at + 3];
				at += 4;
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
				staged[n] = value;
			}

			for (int at = 0, n = 0; at < code.Length; n++)
			{
				int word = code[at];
				if (word >= OutputWords) state.Outputs[word - OutputWords] = staged[n];
				else words[word] = staged[n];
				at += 4 + code[at + 2] * 4 + code[at + 3] * 2;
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
