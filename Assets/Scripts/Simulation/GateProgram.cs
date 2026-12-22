using System;
using System.Collections.Generic;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// The flattened gate programs of CombinationalJitCompiler and FeedbackJitCompiler, run by a
	// small interpreter instead of as generated machine code.
	//
	// Both compilers turn a custom chip into a list of primitive operations over slots of a
	// uint array. The combinational compiler emits that list as IL with DynamicMethod where it
	// can; IL2CPP (Android, WebGL) and other ahead-of-time platforms cannot create code at run
	// time, so there it builds a GateProgram from the same list instead. Every operation below
	// is a line-by-line copy of what the emitted IL computes, so both forms give bit-identical
	// results; the engine tests run every combinational program through both and compare them.
	// Feedback programs always run here, settled by Settle, which evaluates only what changes.
	//
	// A program reads its inputs from one array and writes its results to another. The
	// combinational compiler passes the same array twice and orders the operations
	// topologically; the feedback compiler reads the previous sweep and writes the next one.
	// Slots and code offsets come from the builder, which sized the arrays for them.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class GateProgram
	{
		const uint DisconnectedState = 0xFFFF0000u;
		const uint SingleBitMask = PinState.SingleBitMask;

		internal enum Op : byte
		{
			// write = 1 & ~(a & b)
			Nand,
			// write = (b & 1) != 0 ? a : disconnected
			TriState,
			// write = (a >> Arg) & SingleBitMask (one bit of a bus, with its tri-state flag)
			ShiftMask,
			// write = nibble of a starting at bit Arg, with its four tri-state flags
			Nibble,
			// write = two 4-bit buses (a = high, b = low) as one 8-bit bus
			Merge4To8,
			// write = OR of (input k & SingleBitMask) << k over Count inputs from Start
			MergeBits,
			// write = a
			Copy,
			// write = a byte of a ROM at the address in a: the ROM's number is Arg / 2, and an
			// odd Arg takes the low byte of the word
			Rom
		}

		// The operations as one stream of ints, in program order. Most operations are NANDs of
		// two slots, so consecutive ones are grouped into a run that a tight loop executes:
		//   NandRun:  [NandRun, n, a0, b0, d0, a1, b1, d1, ...]
		//   others:   [op, destination, operandA, operandB, argument, count]
		// An operand >= 0 is a slot of the read array; ~operand indexes the constants.
		const int NandRun = 255;
		readonly int[] code;
		readonly uint[] constants;
		readonly uint[][] roms;
		readonly int operationCount;

		// For Settle: where each operation's fields start in code, whether it belongs to a NAND
		// run (fields a, b, destination) or not (the full header), and, per slot, the
		// operations that read it (compressed rows: readers[readerStart[s]..readerStart[s+1])).
		readonly int[] operationStart;
		readonly bool[] operationInRun;
		// One record of SettleStride ints per operation, so Settle finds everything about an
		// operation side by side: [operandA, operandB, destination, firstReader, endReader].
		// operandA is -1 for operations that are not a NAND of two slots (see Evaluate).
		// Operations are named by the offset of their record, also in readers.
		const int SettleStride = 5;
		readonly int[] settleTable;
		readonly int[] readerStart;
		readonly int[] readers;

		GateProgram(Builder builder)
		{
			List<int> stream = new();
			List<uint> constantTable = new();

			int Encode(int slot, uint constant)
			{
				if (slot >= 0) return slot;
				constantTable.Add(constant);
				return ~(constantTable.Count - 1);
			}

			int count = builder.Ops.Count;
			for (int i = 0; i < count;)
			{
				if (IsSlotNand(builder, i))
				{
					int header = stream.Count;
					stream.Add(NandRun);
					stream.Add(0);
					int run = 0;
					for (; i < count && IsSlotNand(builder, i); i++, run++)
					{
						stream.Add(builder.SlotA[i]);
						stream.Add(builder.SlotB[i]);
						stream.Add(builder.Destination[i]);
					}

					stream[header + 1] = run;
					continue;
				}

				stream.Add((int)builder.Ops[i]);
				stream.Add(builder.Destination[i]);
				stream.Add(Encode(builder.SlotA[i], builder.ConstantA[i]));
				stream.Add(Encode(builder.SlotB[i], builder.ConstantB[i]));
				if (builder.Ops[i] == Op.MergeBits)
				{
					// The merge inputs follow as operands of their own.
					int start = builder.Argument[i];
					stream.Add(stream.Count + 2);
					stream.Add(builder.Count[i]);
					for (int k = 0; k < builder.Count[i]; k++)
					{
						stream.Add(Encode(builder.MergeSlots[start + k], builder.MergeConstants[start + k]));
					}
				}
				else
				{
					stream.Add(builder.Argument[i]);
					stream.Add(builder.Count[i]);
				}

				i++;
			}

			code = stream.ToArray();
			constants = constantTable.ToArray();
			roms = builder.Roms.ToArray();
			operationCount = count;

			// Index the stream by operation and list the readers of every slot.
			operationStart = new int[count];
			operationInRun = new bool[count];
			List<(int slot, int operation)> reads = new();
			int highestSlot = -1;
			for (int pc = 0, operation = 0; pc < code.Length;)
			{
				if (code[pc] == NandRun)
				{
					int end = pc + 2 + code[pc + 1] * 3;
					for (int k = pc + 2; k < end; k += 3, operation++)
					{
						operationStart[operation] = k;
						operationInRun[operation] = true;
						reads.Add((code[k], operation));
						reads.Add((code[k + 1], operation));
						highestSlot = Math.Max(highestSlot, Math.Max(code[k + 2], Math.Max(code[k], code[k + 1])));
					}

					pc = end;
					continue;
				}

				operationStart[operation] = pc;
				highestSlot = Math.Max(highestSlot, code[pc + 1]);
				foreach (int operand in OperandsOf(pc))
				{
					if (operand < 0) continue;
					reads.Add((operand, operation));
					highestSlot = Math.Max(highestSlot, operand);
				}

				pc = (Op)code[pc] == Op.MergeBits ? code[pc + 4] + code[pc + 5] : pc + 6;
				operation++;
			}

			readerStart = new int[highestSlot + 2];
			foreach ((int slot, _) in reads) readerStart[slot + 1]++;
			for (int i = 1; i < readerStart.Length; i++) readerStart[i] += readerStart[i - 1];
			readers = new int[reads.Count];
			int[] fill = (int[])readerStart.Clone();
			// An operation that reads a slot twice (a NAND used as NOT) is listed twice; marking
			// ignores the second.
			foreach ((int slot, int operation) in reads) readers[fill[slot]++] = operation * SettleStride;

			settleTable = new int[count * SettleStride];
			for (int operation = 0; operation < count; operation++)
			{
				int pc = operationStart[operation];
				bool nand = operationInRun[operation];
				int destination = nand ? code[pc + 2] : code[pc + 1];
				int record = operation * SettleStride;
				settleTable[record] = nand ? code[pc] : -1;
				settleTable[record + 1] = nand ? code[pc + 1] : -1;
				settleTable[record + 2] = destination;
				settleTable[record + 3] = readerStart[destination];
				settleTable[record + 4] = readerStart[destination + 1];
			}
		}

		// The operands a general (not run) operation at pc reads; constants are negative.
		IEnumerable<int> OperandsOf(int pc)
		{
			Op op = (Op)code[pc];
			yield return code[pc + 2];
			if (op is Op.Nand or Op.TriState or Op.Merge4To8) yield return code[pc + 3];
			if (op == Op.MergeBits)
			{
				for (int k = 0; k < code[pc + 5]; k++) yield return code[code[pc + 4] + k];
			}
		}

		static bool IsSlotNand(Builder builder, int i) =>
			builder.Ops[i] == Op.Nand && builder.SlotA[i] >= 0 && builder.SlotB[i] >= 0;

		public int OperationCount => operationCount;

		// The operations one by one, for LaneProgram.
		internal bool IsSlotNand(int operation) => operationInRun[operation];
		internal int KindOf(int operation) => operationInRun[operation] ? (int)Op.Nand : code[operationStart[operation]];
		internal int DestinationOf(int operation) => settleTable[operation * SettleStride + 2];

		internal void NandOperands(int operation, out int a, out int b)
		{
			a = settleTable[operation * SettleStride];
			b = settleTable[operation * SettleStride + 1];
		}

		// Whether an operation takes one bit of a slot, and which.
		internal bool IsBitOfSlot(int operation, out int slot, out int bit)
		{
			int pc = operationStart[operation];
			slot = bit = 0;
			if (operationInRun[operation] || (Op)code[pc] != Op.ShiftMask || code[pc + 2] < 0) return false;
			slot = code[pc + 2];
			bit = code[pc + 4];
			return true;
		}

		// Whether an operation merges bits into a bus, and which (see OperandsOfOperation),
		// the lowest first.
		internal bool IsMerge(int operation, out List<int> bits)
		{
			bits = null;
			if (KindOf(operation) != (int)Op.MergeBits) return false;
			// The first operand of a merge is unused.
			bits = new List<int>(OperandsOf(operationStart[operation]));
			bits.RemoveAt(0);
			return true;
		}

		internal IEnumerable<int> OperandsOfOperation(int operation)
		{
			if (!operationInRun[operation]) return OperandsOf(operationStart[operation]);
			NandOperands(operation, out int a, out int b);
			return new[] { a, b };
		}

		// What an operation reads (slots, or constants if negative) and its argument, for
		// StateShortcut. An operation of one operand leaves b unused; see IsMerge for merges.
		internal void OperandsOf(int operation, out int a, out int b, out int argument)
		{
			int pc = operationStart[operation];
			bool inRun = operationInRun[operation];
			a = inRun ? code[pc] : code[pc + 2];
			b = inRun ? code[pc + 1] : code[pc + 3];
			argument = inRun ? 0 : code[pc + 4];
		}

		internal uint ConstantOf(int operand) => constants[~operand];

		// The bits that a bit of an operation's result follows from. A constant has a negative
		// slot, and bits that no pin has can come up.
		internal void BitsRead(int operation, int bit, List<(int slot, int bit)> read)
		{
			OperandsOf(operation, out int a, out int b, out int argument);
			switch ((Op)KindOf(operation))
			{
				case Op.Nand when bit == 0:
					read.Add((a, 0));
					read.Add((b, 0));
					break;
				case Op.TriState:
					read.Add((a, bit));
					read.Add((b, 0));
					break;
				case Op.ShiftMask when bit == 0:
				case Op.Nibble when bit < 4:
					read.Add((a, argument + bit));
					break;
				case Op.Merge4To8:
					read.Add((b, bit));
					read.Add((a, bit - 4));
					break;
				case Op.MergeBits:
					IsMerge(operation, out List<int> bits);
					if (bit < bits.Count) read.Add((bits[bit], 0));
					break;
				case Op.Copy:
					read.Add((a, bit));
					break;
				case Op.Rom:
					for (int i = 0; i < 8; i++) read.Add((a, i));
					break;
			}
		}

		public void Run(uint[] read, uint[] write)
		{
			int[] code = this.code;
			uint[] constants = this.constants;
			int pc = 0;
			while (pc < code.Length)
			{
				int op = code[pc];
				if (op == NandRun)
				{
					int end = pc + 2 + code[pc + 1] * 3;
					for (int k = pc + 2; k < end; k += 3)
					{
						write[code[k + 2]] = ((read[code[k]] & read[code[k + 1]]) ^ 1u) & 1u;
					}

					pc = end;
					continue;
				}

				int destination = code[pc + 1];
				int a = code[pc + 2];
				uint valueA = a >= 0 ? read[a] : constants[~a];

				switch ((Op)op)
				{
					case Op.Nand:
					{
						int b = code[pc + 3];
						uint valueB = b >= 0 ? read[b] : constants[~b];
						write[destination] = ((valueA & valueB) ^ 1u) & 1u;
						break;
					}

					case Op.TriState:
					{
						int b = code[pc + 3];
						uint valueB = b >= 0 ? read[b] : constants[~b];
						write[destination] = (valueB & 1u) != 0 ? valueA : DisconnectedState;
						break;
					}

					case Op.ShiftMask:
						write[destination] = (valueA >> code[pc + 4]) & SingleBitMask;
						break;

					case Op.Nibble:
					{
						int shift = code[pc + 4];
						write[destination] = ((valueA >> shift) & 0xFu) | (((valueA >> (16 + shift)) & 0xFu) << 16);
						break;
					}

					case Op.Merge4To8:
					{
						// valueA is the high nibble source (input 0), valueB the low one (input 1).
						int b = code[pc + 3];
						uint valueB = b >= 0 ? read[b] : constants[~b];
						uint bits = ((valueB & 0xFFFFu) | ((valueA & 0xFFFFu) << 4)) & 0xFFFFu;
						uint flags = ((valueB >> 16) & 0xFu) | (((valueA >> 16) & 0xFu) << 4);
						write[destination] = bits | (flags << 16);
						break;
					}

					case Op.MergeBits:
					{
						int first = code[pc + 4];
						int inputs = code[pc + 5];
						uint result = 0;
						for (int bit = 0; bit < inputs; bit++)
						{
							int operand = code[first + bit];
							uint value = operand >= 0 ? read[operand] : constants[~operand];
							result |= (value & SingleBitMask) << bit;
						}

						write[destination] = result;
						pc = first + inputs;
						continue;
					}

					case Op.Copy:
						write[destination] = valueA;
						break;

					case Op.Rom:
						write[destination] = ReadRom(code[pc + 4], valueA);
						break;
				}

				pc += 6;
			}
		}

		uint ReadRom(int argument, uint address)
		{
			uint data = roms[argument >> 1][address & 0xFF];
			return ((argument & 1) != 0 ? data : data >> 8) & 0xFF;
		}

		// What an operation that is not in a NAND run writes, computed from state, exactly as
		// Run computes it.
		internal uint Evaluate(int operation, uint[] state)
		{
			int pc = operationStart[operation];
			int a = code[pc + 2];
			uint valueA = a >= 0 ? state[a] : constants[~a];

			switch ((Op)code[pc])
			{
				case Op.Nand:
				{
					int b = code[pc + 3];
					uint valueB = b >= 0 ? state[b] : constants[~b];
					return ((valueA & valueB) ^ 1u) & 1u;
				}

				case Op.TriState:
				{
					int b = code[pc + 3];
					uint valueB = b >= 0 ? state[b] : constants[~b];
					return (valueB & 1u) != 0 ? valueA : DisconnectedState;
				}

				case Op.ShiftMask:
					return (valueA >> code[pc + 4]) & SingleBitMask;

				case Op.Nibble:
				{
					int shift = code[pc + 4];
					return ((valueA >> shift) & 0xFu) | (((valueA >> (16 + shift)) & 0xFu) << 16);
				}

				case Op.Merge4To8:
				{
					int b = code[pc + 3];
					uint valueB = b >= 0 ? state[b] : constants[~b];
					uint bits = ((valueB & 0xFFFFu) | ((valueA & 0xFFFFu) << 4)) & 0xFFFFu;
					uint flags = ((valueB >> 16) & 0xFu) | (((valueA >> 16) & 0xFu) << 4);
					return bits | (flags << 16);
				}

				case Op.MergeBits:
				{
					int first = code[pc + 4];
					int inputs = code[pc + 5];
					uint result = 0;
					for (int bit = 0; bit < inputs; bit++)
					{
						int operand = code[first + bit];
						uint value = operand >= 0 ? state[operand] : constants[~operand];
						result |= (value & SingleBitMask) << bit;
					}

					return result;
				}

				case Op.Rom:
					return ReadRom(code[pc + 4], valueA);

				default:
					return valueA;
			}
		}

		// Per-executor bookkeeping for Settle (a program is shared by every chip that uses it).
		internal sealed class SettleState
		{
			internal readonly bool[] Dirty;
			internal int[] DirtyList;
			internal int DirtyCount;
			internal int[] Batch;
			internal readonly int[] StagedRecord;
			internal readonly uint[] StagedValue;

			// Whether the next sweep has anything to do.
			public bool Pending => DirtyCount > 0;

			public SettleState(GateProgram program)
			{
				// Indexed by record, like the lists hold them.
				Dirty = new bool[program.operationCount * SettleStride];
				DirtyList = new int[program.operationCount];
				Batch = new int[program.operationCount];
				StagedRecord = new int[program.operationCount];
				StagedValue = new uint[program.operationCount];
			}
		}

		// Forgets the marked operations, after a Settle that did not converge.
		public static void ClearMarks(SettleState work)
		{
			Array.Clear(work.Dirty, 0, work.Dirty.Length);
			work.DirtyCount = 0;
		}

		// Marks every operation that reads slot for the next Settle.
		public void MarkReaders(SettleState work, int slot)
		{
			if (slot + 1 >= readerStart.Length) return;
			for (int i = readerStart[slot]; i < readerStart[slot + 1]; i++) MarkDirty(work, readers[i]);
		}

		public void MarkAll(SettleState work)
		{
			for (int i = 0; i < operationCount; i++) MarkDirty(work, i * SettleStride);
		}

		static void MarkDirty(SettleState work, int record)
		{
			if (work.Dirty[record]) return;
			work.Dirty[record] = true;
			work.DirtyList[work.DirtyCount++] = record;
		}

		// The same fixed-point iteration as running full sweeps (each reads the state of the
		// previous sweep and all results are applied together), but each sweep evaluates only
		// the operations whose inputs changed in the sweep before. An operation whose inputs
		// did not change would compute the value it already holds, so after every sweep the
		// state is exactly what full sweeps give, provided the operations not marked already
		// hold their values: true after a full sweep (MarkAll) and after a converged Settle.
		// Returns the number of sweeps a full-sweep loop would report (the last one finds no
		// change), or maxSweeps without convergence, leaving the state of that last sweep.
		public int Settle(uint[] state, SettleState work, int maxSweeps, out bool converged)
		{
			// This is where a big circuit spends most of its time, so everything the loops
			// touch is a local variable and no call is made per gate.
			int[] table = settleTable;
			int[] readers = this.readers;
			bool[] dirty = work.Dirty;
			int[] stagedRecord = work.StagedRecord;
			uint[] stagedValue = work.StagedValue;
			int[] batch = work.DirtyList;
			int[] nextBatch = work.Batch;
			int batchCount = work.DirtyCount;
			converged = false;
			int sweeps = maxSweeps;

			for (int sweep = 0; sweep < maxSweeps; sweep++)
			{
				int staged = 0;
				for (int i = 0; i < batchCount; i++)
				{
					int record = batch[i];
					dirty[record] = false;
					int a = table[record];
					uint value = a >= 0
						? ~(state[a] & state[table[record + 1]]) & 1u
						: Evaluate(record / SettleStride, state);
					if (value == state[table[record + 2]]) continue;
					stagedRecord[staged] = record;
					stagedValue[staged] = value;
					staged++;
				}

				batchCount = 0;
				if (staged == 0)
				{
					converged = true;
					sweeps = sweep + 1;
					break;
				}

				for (int i = 0; i < staged; i++)
				{
					int record = stagedRecord[i];
					state[table[record + 2]] = stagedValue[i];
					int end = table[record + 4];
					for (int r = table[record + 3]; r < end; r++)
					{
						int reader = readers[r];
						if (dirty[reader]) continue;
						dirty[reader] = true;
						nextBatch[batchCount++] = reader;
					}
				}

				(batch, nextBatch) = (nextBatch, batch);
			}

			work.DirtyList = batch;
			work.Batch = nextBatch;
			work.DirtyCount = batchCount;
			return sweeps;
		}

		// A signal read by an operation: a slot of the read array, or a constant.
		internal readonly struct Operand
		{
			public readonly int Slot;
			public readonly uint Constant;

			Operand(int slot, uint constant)
			{
				Slot = slot;
				Constant = constant;
			}

			public static Operand FromSlot(int slot) => new(slot, 0);
			public static Operand FromConstant(uint value) => new(-1, value);
		}

		internal sealed class Builder
		{
			internal readonly List<Op> Ops = new();
			internal readonly List<int> Destination = new();
			internal readonly List<int> SlotA = new();
			internal readonly List<uint> ConstantA = new();
			internal readonly List<int> SlotB = new();
			internal readonly List<uint> ConstantB = new();
			internal readonly List<int> Argument = new();
			internal readonly List<int> Count = new();
			internal readonly List<int> MergeSlots = new();
			internal readonly List<uint> MergeConstants = new();
			internal readonly List<uint[]> Roms = new();

			void Add(Op op, int destination, Operand a, Operand b, int argument = 0, int count = 0)
			{
				Ops.Add(op);
				Destination.Add(destination);
				SlotA.Add(a.Slot);
				ConstantA.Add(a.Constant);
				SlotB.Add(b.Slot);
				ConstantB.Add(b.Constant);
				Argument.Add(argument);
				Count.Add(count);
			}

			static readonly Operand None = Operand.FromConstant(0);

			public void Nand(int destination, Operand a, Operand b) => Add(Op.Nand, destination, a, b);
			public void TriState(int destination, Operand data, Operand enable) => Add(Op.TriState, destination, data, enable);
			public void ShiftMask(int destination, Operand a, int shift) => Add(Op.ShiftMask, destination, a, None, shift);
			public void Nibble(int destination, Operand a, int shift) => Add(Op.Nibble, destination, a, None, shift);
			public void Merge4To8(int destination, Operand high, Operand low) => Add(Op.Merge4To8, destination, high, low);
			public void Copy(int destination, Operand a) => Add(Op.Copy, destination, a, None);

			// contents: the 256 words of the ROM, which may not change.
			public void Rom(int highDestination, int lowDestination, Operand address, uint[] contents)
			{
				Roms.Add(contents);
				Add(Op.Rom, highDestination, address, None, (Roms.Count - 1) * 2);
				Add(Op.Rom, lowDestination, address, None, (Roms.Count - 1) * 2 + 1);
			}

			// inputs[k] goes to bit k of the result.
			public void MergeBits(int destination, Operand[] inputs)
			{
				int start = MergeSlots.Count;
				foreach (Operand input in inputs)
				{
					MergeSlots.Add(input.Slot);
					MergeConstants.Add(input.Constant);
				}

				Add(Op.MergeBits, destination, None, None, start, inputs.Length);
			}

			public GateProgram Build() => new(this);
		}
	}
}
