using System;
using System.Collections.Generic;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// Settles a feedback GateProgram with similar NAND gates side by side in one word.
	//
	// A register is the same few gates repeated for every bit, and a clock edge changes all of
	// the bits' copies of a gate in the same sweep. Here such gates are the lanes (bits) of one
	// uint: one AND-NOT evaluates them all. Every gate is still simulated, in the same sweep
	// and with the same result as in GateProgram.Settle, only up to 32 at a time. Larger
	// groups are rows of words, evaluated by one record.
	//
	// Nothing here knows about registers. Any NANDs may share a word: a word's two operands are
	// words that hold, lane by lane, what its gates read. An operand is another gate word where
	// the lanes line up, else a wiring word that is kept equal to the slots it stands for
	// whenever one of them changes. Wiring takes no sweep, as in the circuit. So the grouping
	// decides only how fast this is, never what it computes.
	//
	// Splitting a bus into bits and merging bits into a bus are word operations too: the bus
	// already holds its bits side by side (a split word), and so does a gate word.
	//
	// Gate words are only kept for gates whose outputs are plain 0 or 1, which every NAND is
	// once the program has settled: the executor's first Settle runs in GateProgram, then Pack
	// takes over from its state.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class LaneProgram
	{
		// Smaller groups do not pay for their wiring.
		const int MinLanes = 4;
		const int WordLanes = 32;
		const int MaxLanes = 8 * WordLanes;

		readonly GateProgram program;

		// Slots below slotCount are the GateProgram's. The words follow them in the state array:
		// first the gate words, then the split words, then the wiring words.
		readonly int slotCount;
		readonly int gateWordCount;

		// Slot of each lane of each gate and split word (-1 for none), and the lanes something outside words reads:
		// their slots are updated with the word, the others only by Unpack.
		readonly int[][] laneSlots;
		readonly uint[] visibleLanes;

		// The slots that get their value from their twin, for Unpack.
		readonly List<(int slot, int twin)> twins = new();

		// One record per operation (a gate word or a single operation); lists name it by offset.
		// [operandA, operandB, destination, lane mask, number of words]
		// More than one word: the operands and the destination are the first of as many words
		// in a row, and the mask is that of the last one. operandA is negative for an
		// operation that is not a NAND:
		// - SingleOperation: operandB is its index.
		// - Split: a split word of the bus in slot operandB.
		// - Merge, MergeReversed: lanes of the word operandB as a bus; the mask field holds the
		//   first lane and (from bit 8) their number.
		const int SingleOperation = -1;
		const int Split = -2;
		const int Merge = -3;
		const int MergeReversed = -4;
		const int Stride = 5;
		readonly int[] table;

		// The records that read each slot or word.
		readonly int[] readerStart;
		readonly int[] readers;

		// The wiring words each slot feeds, as pairs (word, its lanes or 0 for all).
		readonly int[] linkStart;
		readonly int[] links;

		// Lanes of gate and split words that wiring words take over side by side:
		// [word, first lane, first lane in word, lane mask, number of lanes, 1 if reversed]
		const int BlockStride = 6;
		// Shorter rows of lanes are linked slot by slot.
		const int MinBlock = 3;
		readonly int[] blocks;
		// The range in blocks of each gate and split word.
		readonly int[] blockStart;

		readonly int recordWords;

		// The records to evaluate in the next sweep, and room for their results.
		internal sealed class Work
		{
			internal readonly bool[] Dirty;
			internal int[] DirtyList;
			internal int DirtyCount;
			internal int[] Batch;
			internal readonly int[] StagedRecord;
			internal readonly uint[] StagedValue;

			// Whether the next sweep has anything to do.
			public bool Pending => DirtyCount > 0;

			internal Work(LaneProgram program)
			{
				int records = program.table.Length / Stride;
				Dirty = new bool[program.table.Length];
				DirtyList = new int[records];
				Batch = new int[records];
				StagedRecord = new int[records];
				StagedValue = new uint[program.recordWords];
			}

			internal void Clear()
			{
				Array.Clear(Dirty, 0, Dirty.Length);
				DirtyCount = 0;
			}
		}

		// For the executors that only call Settle: nothing is marked between converged settles.
		public readonly Work SharedWork;

		// Length of the state array Settle works on.
		public int StateLength { get; }
		// Gates that share a word with others.
		public int LaneCount { get; }

		// Null when too few gates of the program are alike. visibleSlots: the slots the caller
		// reads after Settle (all others are up to date only after Unpack).
		public static LaneProgram TryCreate(GateProgram program, int slotCount, IEnumerable<int> visibleSlots)
		{
			bool[] visible = new bool[slotCount];
			foreach (int slot in visibleSlots) visible[slot] = true;
			int[] same = FindTwins(program, slotCount, visible);
			List<int[]> groups = FindGroups(program, slotCount, same);

			int lanes = 0;
			foreach (int[] group in groups) lanes += group.Length;
			for (int slot = 0; slot < slotCount; slot++)
			{
				if (same[slot] != slot) lanes++;
			}
			return lanes * 2 < program.OperationCount ? null : new LaneProgram(program, slotCount, same, groups, visible, lanes);
		}

		// For each slot, the slot that always holds the same value (itself if it has no twin).
		// Operations that read the same slots write the same value in the same sweep; a RAM
		// for example inverts its data input again in every byte. Only one of them has to run.
		// Slots that the caller or something other than a NAND reads stay as they are.
		static int[] FindTwins(GateProgram program, int slotCount, bool[] visible)
		{
			int count = program.OperationCount;
			bool[] keep = (bool[])visible.Clone();
			for (int i = 0; i < count; i++)
			{
				if (program.IsSlotNand(i)) continue;
				foreach (int operand in program.OperandsOfOperation(i))
				{
					if (operand >= 0) keep[operand] = true;
				}
			}

			int[] same = new int[slotCount];
			for (int slot = 0; slot < slotCount; slot++) same[slot] = slot;

			// Each round finds the twins among the readers of the twins of the last one.
			Dictionary<(int a, int b), int> seen = new();
			for (bool found = true; found;)
			{
				found = false;
				seen.Clear();
				for (int i = 0; i < count; i++)
				{
					int slot = program.DestinationOf(i);
					if (same[slot] != slot) continue;

					(int a, int b) key;
					if (program.IsSlotNand(i))
					{
						program.NandOperands(i, out int a, out int b);
						a = same[a];
						b = same[b];
						key = a < b ? (a, b) : (b, a);
					}
					else if (program.IsBitOfSlot(i, out int bus, out int bit)) key = (bus, ~bit);
					else continue;

					if (!seen.TryGetValue(key, out int twin)) seen.Add(key, slot);
					else if (!keep[slot])
					{
						same[slot] = twin;
						found = true;
					}
				}
			}

			// A twin's twin may itself have got one in a later round.
			for (int slot = 0; slot < slotCount; slot++)
			{
				while (same[slot] != same[same[slot]]) same[slot] = same[same[slot]];
			}
			return same;
		}

		// Groups of NANDs that are likely to change together: gates that look the same, with
		// the few gates before and behind them. They are in program order, so the lanes of the
		// groups line up where a circuit repeats a part for every bit.
		static List<int[]> FindGroups(GateProgram program, int slotCount, int[] same)
		{
			int count = program.OperationCount;
			// Looking further would tell the cells of a RAM apart by the address that selects them.
			const int forward = 4;
			const int backward = 3;
			ulong[] look = new ulong[slotCount];
			ulong[] next = new ulong[slotCount];
			for (int slot = 0; slot < slotCount; slot++) look[slot] = next[slot] = 5;
			for (int i = 0; i < count; i++) look[program.DestinationOf(i)] = 1;

			for (int round = 0; round < forward; round++)
			{
				for (int i = 0; i < count; i++)
				{
					ulong hash = (ulong)program.KindOf(i) + 2;
					foreach (int operand in program.OperandsOfOperation(i))
					{
						hash = Mix(hash, operand >= 0 ? look[same[operand]] : 3);
					}
					next[program.DestinationOf(i)] = hash;
				}

				(look, next) = (next, look);
			}

			// The same for the gates behind: ahead sums up the readers of a slot.
			ulong[] ahead = new ulong[slotCount];
			for (int round = 0; round < backward; round++)
			{
				ulong[] before = (ulong[])ahead.Clone();
				Array.Clear(ahead, 0, ahead.Length);
				for (int i = 0; i < count; i++)
				{
					int slot = program.DestinationOf(i);
					if (same[slot] != slot) continue;
					ulong hash = Mix((ulong)program.KindOf(i) + 2, before[slot]);
					foreach (int operand in program.OperandsOfOperation(i))
					{
						if (operand >= 0) ahead[same[operand]] += hash;
					}
				}
			}
			for (int slot = 0; slot < slotCount; slot++) look[slot] = Mix(look[slot], ahead[slot]);

			Dictionary<ulong, List<int>> alike = new();
			List<List<int>> inOrder = new();
			for (int i = 0; i < count; i++)
			{
				if (!program.IsSlotNand(i) || same[program.DestinationOf(i)] != program.DestinationOf(i)) continue;
				ulong key = look[program.DestinationOf(i)];
				if (!alike.TryGetValue(key, out List<int> members))
				{
					alike.Add(key, members = new List<int>());
					inOrder.Add(members);
				}
				members.Add(i);
			}

			List<int[]> groups = new();
			foreach (List<int> members in inOrder)
			{
				for (int start = 0; members.Count - start >= MinLanes; start += MaxLanes)
				{
					groups.Add(members.GetRange(start, Math.Min(MaxLanes, members.Count - start)).ToArray());
				}
			}

			return groups;
		}

		static ulong Mix(ulong hash, ulong value)
		{
			hash = (hash ^ value) * 0x9E3779B97F4A7C15UL;
			return hash ^ (hash >> 29);
		}

		LaneProgram(GateProgram program, int slotCount, int[] same, List<int[]> groups, bool[] visible, int laneCount)
		{
			this.program = program;
			this.slotCount = slotCount;
			LaneCount = laneCount;

			laneSlots = new int[groups.Count][];
			// The operations that get no record of their own.
			bool[] grouped = new bool[program.OperationCount];
			for (int i = 0; i < program.OperationCount; i++)
			{
				int slot = program.DestinationOf(i);
				if (same[slot] == slot) continue;
				grouped[i] = true;
				twins.Add((slot, same[slot]));
			}

			void Operands(int operation, out int a, out int b)
			{
				program.NandOperands(operation, out a, out b);
				a = same[a];
				b = same[b];
			}

			List<int[]> splits = FindSplits(program, slotCount, grouped, out List<int> buses);
			List<int[]> laneSlotList = new();
			Dictionary<string, int> words = new();
			int[] firstWord = new int[groups.Count];
			for (int g = 0; g < groups.Count; g++)
			{
				int[] slots = Array.ConvertAll(groups[g], program.DestinationOf);
				foreach (int operation in groups[g]) grouped[operation] = true;
				firstWord[g] = laneSlotList.Count;
				words.Add(string.Join(",", slots), slotCount + firstWord[g]);
				for (int lane = 0; lane < slots.Length; lane += WordLanes)
				{
					laneSlotList.Add(slots.AsSpan(lane, Math.Min(WordLanes, slots.Length - lane)).ToArray());
				}
			}
			gateWordCount = laneSlotList.Count;
			foreach (int[] slots in splits)
			{
				words.Add(string.Join(",", slots), slotCount + laneSlotList.Count);
				laneSlotList.Add(slots);
			}
			laneSlots = laneSlotList.ToArray();

			int[] wordOfSlot = new int[slotCount];
			int[] laneOfSlot = new int[slotCount];
			Array.Fill(wordOfSlot, -1);
			for (int w = 0; w < laneSlots.Length; w++)
			{
				for (int lane = 0; lane < laneSlots[w].Length; lane++)
				{
					if (laneSlots[w][lane] < 0) continue;
					wordOfSlot[laneSlots[w][lane]] = w;
					laneOfSlot[laneSlots[w][lane]] = lane;
				}
			}

			int wordCount = laneSlots.Length;
			List<(int a, int b, int destination, uint mask, int words)> records = new();
			List<(int source, int record)> reads = new();

			// How many of the slots from the given one on lie side by side in one word, as they
			// do in the list (step 1) or the other way round (step -1), up to a word boundary.
			int RowLength(IReadOnlyList<int> slots, int from, out int step)
			{
				step = 1;
				if (slots[from] < 0) return 0;
				int word = wordOfSlot[slots[from]], lane = laneOfSlot[slots[from]];
				if (word < 0) return 0;

				int best = 1;
				foreach (int direction in new[] { 1, -1 })
				{
					int length = 1;
					while (from + length < slots.Count && (from + length) % WordLanes != 0 && slots[from + length] >= 0 &&
					       wordOfSlot[slots[from + length]] == word &&
					       laneOfSlot[slots[from + length]] == lane + length * direction) length++;
					if (length <= best) continue;
					best = length;
					step = direction;
				}
				return best;
			}

			// The lanes of each wiring word that each slot feeds (0: all of them).
			Dictionary<(int slot, int word), uint> linkLanes = new();
			List<(int source, int[] block)> blockList = new();

			// The first of the words that hold the given slots in their lanes: the gate or split
			// words with exactly these, or wiring words. Every lane of the same slot needs no lane order.
			int WordOf(int[] slots)
			{
				bool one = Array.TrueForAll(slots, s => s == slots[0]);
				int count = (slots.Length + WordLanes - 1) / WordLanes;
				string key = one ? "all " + slots[0] + " " + count : string.Join(",", slots);
				if (words.TryGetValue(key, out int word)) return word;

				word = slotCount + wordCount;
				wordCount += count;
				words.Add(key, word);
				// A slot that all lanes stand for is linked once to each word.
				for (int lane = 0; lane < slots.Length; lane += one ? WordLanes : 1)
				{
					int step = 1;
					int row = one ? 0 : RowLength(slots, lane, out step);
					if (row >= MinBlock)
					{
						int source = wordOfSlot[slots[lane]];
						int firstLane = Math.Min(laneOfSlot[slots[lane]], laneOfSlot[slots[lane + row - 1]]);
						blockList.Add((slotCount + source, new[] { word + lane / WordLanes, firstLane, lane % WordLanes, unchecked((int)LaneMask(row)), row, step < 0 ? 1 : 0 }));
						lane += row - 1;
						continue;
					}

					visible[slots[lane]] = true;
					(int, int) link = (slots[lane], word + lane / WordLanes);
					linkLanes.TryGetValue(link, out uint others);
					linkLanes[link] = one ? 0 : others | (1u << (lane % WordLanes));
				}
				return word;
			}

			for (int g = 0; g < groups.Count; g++)
			{
				int lanes = groups[g].Length;
				int[] slotsA = new int[lanes], slotsB = new int[lanes];
				for (int lane = 0; lane < lanes; lane++) Operands(groups[g][lane], out slotsA[lane], out slotsB[lane]);
				int a = WordOf(slotsA), b = WordOf(slotsB);
				int count = (lanes + WordLanes - 1) / WordLanes;
				for (int w = 0; w < count; w++)
				{
					reads.Add((a + w, records.Count));
					if (a != b) reads.Add((b + w, records.Count));
				}
				records.Add((a, b, slotCount + firstWord[g], LaneMask(lanes - (count - 1) * WordLanes), count));
			}

			for (int i = 0; i < splits.Count; i++)
			{
				uint mask = 0;
				for (int bit = 0; bit < splits[i].Length; bit++)
				{
					if (splits[i][bit] >= 0) mask |= 1u << bit;
				}
				visible[buses[i]] = true;
				reads.Add((buses[i], records.Count));
				records.Add((Split, buses[i], slotCount + gateWordCount + i, mask, 1));
			}

			for (int i = 0; i < program.OperationCount; i++)
			{
				if (grouped[i]) continue;
				if (program.IsMerge(i, out List<int> bits) && bits[0] >= 0 && wordOfSlot[bits[0]] < gateWordCount &&
				    RowLength(bits, 0, out int direction) == bits.Count)
				{
					int word = slotCount + wordOfSlot[bits[0]];
					int firstLane = Math.Min(laneOfSlot[bits[0]], laneOfSlot[bits[bits.Count - 1]]);
					reads.Add((word, records.Count));
					records.Add((direction < 0 ? MergeReversed : Merge, word, program.DestinationOf(i), (uint)(firstLane | (bits.Count << 8)), 1));
					continue;
				}

				int a = SingleOperation, b = i;
				if (program.IsSlotNand(i)) Operands(i, out a, out b);
				HashSet<int> sources = new();
				foreach (int operand in a >= 0 ? new[] { a, b } : program.OperandsOfOperation(i))
				{
					if (operand < 0 || !sources.Add(operand)) continue;
					visible[operand] = true;
					reads.Add((operand, records.Count));
				}

				records.Add((a, b, program.DestinationOf(i), 1u, 1));
			}

			StateLength = slotCount + wordCount;

			readerStart = new int[StateLength + 1];
			foreach ((int source, _) in reads) readerStart[source + 1]++;
			for (int i = 0; i < StateLength; i++) readerStart[i + 1] += readerStart[i];
			readers = new int[reads.Count];
			int[] fill = (int[])readerStart.Clone();
			foreach ((int source, int record) in reads) readers[fill[source]++] = record * Stride;

			linkStart = new int[StateLength + 1];
			foreach ((int slot, int _) in linkLanes.Keys) linkStart[slot + 1] += 2;
			for (int i = 0; i < StateLength; i++) linkStart[i + 1] += linkStart[i];
			links = new int[linkLanes.Count * 2];
			fill = (int[])linkStart.Clone();
			foreach (KeyValuePair<(int slot, int word), uint> link in linkLanes)
			{
				(int slot, int word) = link.Key;
				links[fill[slot]++] = word;
				links[fill[slot]++] = unchecked((int)link.Value);
			}

			visibleLanes = new uint[laneSlots.Length];
			for (int slot = 0; slot < slotCount; slot++)
			{
				if (visible[slot] && wordOfSlot[slot] >= 0) visibleLanes[wordOfSlot[slot]] |= 1u << laneOfSlot[slot];
			}

			// The blocks, in the order of the words they come from.
			blockList.Sort((x, y) => x.source.CompareTo(y.source));
			blocks = new int[blockList.Count * BlockStride];
			blockStart = new int[wordCount + 1];
			for (int i = 0; i < blockList.Count; i++)
			{
				blockList[i].block.CopyTo(blocks, i * BlockStride);
				blockStart[blockList[i].source - slotCount + 1] += BlockStride;
			}
			for (int w = 0; w < wordCount; w++) blockStart[w + 1] += blockStart[w];

			table = new int[records.Count * Stride];
			for (int i = 0; i < records.Count; i++)
			{
				int at = i * Stride;
				table[at] = records[i].a;
				table[at + 1] = records[i].b;
				table[at + 2] = records[i].destination;
				table[at + 3] = unchecked((int)records[i].mask);
				table[at + 4] = records[i].words;
				recordWords += records[i].words;
			}

			SharedWork = new Work(this);
		}

		// The operations that take the bits off the same bus, as the slots of its bits (-1 for
		// none), where there are enough to make a word. They are marked as grouped.
		static List<int[]> FindSplits(GateProgram program, int slotCount, bool[] grouped, out List<int> buses)
		{
			const int maxBits = 16;
			int[] splitOf = new int[slotCount];
			Array.Fill(splitOf, -1);
			List<int[]> all = new();
			List<int> allBuses = new();
			for (int i = 0; i < program.OperationCount; i++)
			{
				if (grouped[i] || !program.IsBitOfSlot(i, out int bus, out int bit) || bit >= maxBits) continue;
				if (splitOf[bus] < 0)
				{
					splitOf[bus] = all.Count;
					all.Add(new int[maxBits]);
					Array.Fill(all[splitOf[bus]], -1);
					allBuses.Add(bus);
				}
				if (all[splitOf[bus]][bit] < 0) all[splitOf[bus]][bit] = i;
			}

			List<int[]> splits = new();
			buses = new List<int>();
			for (int i = 0; i < all.Count; i++)
			{
				int[] operations = all[i];
				if (Array.FindAll(operations, o => o >= 0).Length < MinBlock) continue;
				int[] slots = new int[Array.FindLastIndex(operations, o => o >= 0) + 1];
				for (int bit = 0; bit < slots.Length; bit++)
				{
					slots[bit] = operations[bit] < 0 ? -1 : program.DestinationOf(operations[bit]);
					if (operations[bit] >= 0) grouped[operations[bit]] = true;
				}
				splits.Add(slots);
				buses.Add(allBuses[i]);
			}

			return splits;
		}

		// Fills the words from the slots. The slots must be a settled state.
		public void Pack(uint[] state, Work work)
		{
			for (int g = 0; g < gateWordCount; g++)
			{
				uint word = 0;
				int[] slots = laneSlots[g];
				for (int lane = 0; lane < slots.Length; lane++) word |= (state[slots[lane]] & 1u) << lane;
				state[slotCount + g] = word;
			}

			Array.Clear(state, slotCount + gateWordCount, StateLength - slotCount - gateWordCount);
			for (int record = 0; record < table.Length; record += Stride)
			{
				if (table[record] == Split) state[table[record + 2]] = SplitWord(state[table[record + 1]], unchecked((uint)table[record + 3]));
			}
			for (int w = 0; w < laneSlots.Length; w++) CopyBlocks(state, work, blockStart[w], blockStart[w + 1], state[slotCount + w]);
			for (int slot = 0; slot < slotCount; slot++)
			{
				for (int i = linkStart[slot]; i < linkStart[slot + 1]; i += 2) SetLane(state, links[i], links[i + 1], state[slot]);
			}

			// Nothing has changed, so nothing is marked.
			work.Clear();
		}

		// Where the lane of each slot is, for Read: the word and the lane, or -1 and the slot.
		(int word, int lane)[] places;

		// What the gate in a slot gives, without Unpack.
		public bool Read(uint[] state, int slot)
		{
			if (places == null)
			{
				(int word, int lane)[] found = new (int, int)[slotCount];
				for (int i = 0; i < slotCount; i++) found[i] = (-1, i);
				for (int w = 0; w < laneSlots.Length; w++)
				{
					for (int lane = 0; lane < laneSlots[w].Length; lane++)
					{
						if (laneSlots[w][lane] >= 0) found[laneSlots[w][lane]] = (slotCount + w, lane);
					}
				}
				foreach ((int twinSlot, int twin) in twins) found[twinSlot] = found[twin];
				places = found;
			}

			(int word, int bit) = places[slot];
			return ((word < 0 ? state[bit] : state[word] >> bit) & 1) != 0;
		}

		// Brings every slot up to date with the words.
		public void Unpack(uint[] state)
		{
			for (int w = 0; w < laneSlots.Length; w++)
			{
				uint word = state[slotCount + w];
				uint mask = w < gateWordCount ? 1u : PinState.SingleBitMask;
				int[] slots = laneSlots[w];
				for (int lane = 0; lane < slots.Length; lane++)
				{
					if (slots[lane] >= 0) state[slots[lane]] = (word >> lane) & mask;
				}
			}
			foreach ((int slot, int twin) in twins) state[slot] = state[twin];
		}

		// The bits of a bus as lanes, with their tri-state flags in the high half: NANDs ignore
		// those, but like in GateProgram a sweep that changes only flags is still a change.
		static uint SplitWord(uint bus, uint mask) => bus & (mask | (mask << 16));

		static uint MergeWord(int kind, uint word, int lanes)
		{
			int count = lanes >> 8;
			uint bits = (word >> (lanes & 0xFF)) & LaneMask(count);
			return kind == Merge ? bits : Reverse(bits, count);
		}

		static uint LaneMask(int count) => count == 32 ? uint.MaxValue : (1u << count) - 1;

		// The lowest count bits of value, which has no others, in reverse order.
		static uint Reverse(uint value, int count)
		{
			value = ((value >> 1) & 0x55555555u) | ((value & 0x55555555u) << 1);
			value = ((value >> 2) & 0x33333333u) | ((value & 0x33333333u) << 2);
			value = ((value >> 4) & 0x0F0F0F0Fu) | ((value & 0x0F0F0F0Fu) << 4);
			value = ((value >> 8) & 0x00FF00FFu) | ((value & 0x00FF00FFu) << 8);
			return ((value >> 16) | (value << 16)) >> (32 - count);
		}

		static void SetLane(uint[] state, int word, int lane, uint value)
		{
			bool high = (value & 1u) != 0;
			if (lane == 0) state[word] = high ? uint.MaxValue : 0u;
			else if (high) state[word] |= unchecked((uint)lane);
			else state[word] &= ~unchecked((uint)lane);
		}

		// Sets a slot and marks what reads it, directly or through wiring, for the next sweep.
		public void SetSlot(uint[] state, Work work, int slot, uint value)
		{
			state[slot] = value;
			Mark(work, readers, readerStart[slot], readerStart[slot + 1]);
			Follow(state, work, linkStart[slot], linkStart[slot + 1], value);
		}

		// Sets a gate or split word and marks what reads it, as SetSlot does.
		void SetWord(uint[] state, Work work, int word, uint value)
		{
			uint changed = state[word] ^ value;
			if (changed == 0) return;
			state[word] = value;
			Mark(work, readers, readerStart[word], readerStart[word + 1]);

			int index = word - slotCount;
			int block = blockStart[index], end = blockStart[index + 1];
			if (block != end) CopyBlocks(state, work, block, end, value);

			bool split = index >= gateWordCount;
			if (split) changed |= changed >> 16;
			changed &= visibleLanes[index];
			if (changed == 0) return;
			int[] slots = laneSlots[index];
			uint laneMask = split ? PinState.SingleBitMask : 1u;
			for (int lane = 0; changed != 0; lane++, changed >>= 1)
			{
				if ((changed & 1u) != 0) SetSlot(state, work, slots[lane], (value >> lane) & laneMask);
			}
		}

		void Follow(uint[] state, Work work, int link, int end, uint value)
		{
			for (; link < end; link += 2)
			{
				int word = links[link];
				uint before = state[word];
				SetLane(state, word, links[link + 1], value);
				if (state[word] != before) Mark(work, readers, readerStart[word], readerStart[word + 1]);
			}
		}

		// Brings the wiring words that take lanes of a word up to date, given its value.
		void CopyBlocks(uint[] state, Work work, int block, int end, uint value)
		{
			for (; block < end; block += BlockStride)
			{
				int word = blocks[block];
				int shift = blocks[block + 2];
				uint mask = unchecked((uint)blocks[block + 3]);
				uint lanes = (value >> blocks[block + 1]) & mask;
				if (blocks[block + 5] != 0) lanes = Reverse(lanes, blocks[block + 4]);
				uint before = state[word];
				uint after = (before & ~(mask << shift)) | (lanes << shift);
				if (after == before) continue;
				state[word] = after;
				Mark(work, readers, readerStart[word], readerStart[word + 1]);
			}
		}

		static void Mark(Work work, int[] readers, int reader, int end)
		{
			for (; reader < end; reader++)
			{
				int record = readers[reader];
				if (work.Dirty[record]) continue;
				work.Dirty[record] = true;
				work.DirtyList[work.DirtyCount++] = record;
			}
		}

		// GateProgram.Settle on slots and words. Without convergence nothing stays marked; the
		// caller must Unpack and start again from GateProgram.
		public int Settle(uint[] state, Work work, int maxSweeps, out bool converged)
		{
			for (int sweep = 0; sweep < maxSweeps; sweep++)
			{
				if (Sweep(state, work)) continue;
				converged = true;
				return sweep + 1;
			}

			work.Clear();
			converged = false;
			return maxSweeps;
		}

		// One gate delay: evaluates the marked records and marks the readers of what changed.
		// False if nothing did.
		public bool Sweep(uint[] state, Work work)
		{
			int[] table = this.table;
			bool[] dirty = work.Dirty;
			int[] stagedRecord = work.StagedRecord;
			uint[] stagedValue = work.StagedValue;

			int batchCount = work.DirtyCount;
			int[] batch = work.DirtyList;
			(work.Batch, work.DirtyList) = (batch, work.Batch);
			work.DirtyCount = 0;

			int staged = 0;
			int values = 0;
			for (int i = 0; i < batchCount; i++)
			{
				int record = batch[i];
				dirty[record] = false;
				int a = table[record];
				int b = table[record + 1];
				int destination = table[record + 2];
				uint mask = unchecked((uint)table[record + 3]);
				int last = table[record + 4] - 1;
				if (last > 0)
				{
					uint difference = 0;
					for (int w = 0; w < last; w++)
					{
						uint lanes = ~(state[a + w] & state[b + w]);
						stagedValue[values + w] = lanes;
						difference |= lanes ^ state[destination + w];
					}
					uint lastLanes = ~(state[a + last] & state[b + last]) & mask;
					stagedValue[values + last] = lastLanes;
					difference |= lastLanes ^ state[destination + last];
					if (difference == 0) continue;
					stagedRecord[staged++] = record;
					values += last + 1;
					continue;
				}

				uint value = a >= 0
					? ~(state[a] & state[b]) & mask
					: a == SingleOperation
						? program.Evaluate(b, state)
						: a == Split
							? SplitWord(state[b], mask)
							: MergeWord(a, state[b], unchecked((int)mask));
				if (value == state[destination]) continue;
				stagedRecord[staged++] = record;
				stagedValue[values++] = value;
			}

			values = 0;
			for (int i = 0; i < staged; i++)
			{
				int record = stagedRecord[i];
				int destination = table[record + 2];
				if (destination < slotCount)
				{
					SetSlot(state, work, destination, stagedValue[values++]);
					continue;
				}

				for (int end = destination + table[record + 4]; destination < end; destination++)
				{
					SetWord(state, work, destination, stagedValue[values++]);
				}
			}

			return staged > 0;
		}
	}
}
