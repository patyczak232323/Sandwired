using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DLS.Description;
using DLS.Game;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// Accelerator for gate-feedback custom chips.
	//
	// Unlike CombinationalJitCompiler this compiler deliberately accepts cycles. The chip
	// becomes one GateProgram whose sweeps read only the previous delta-cycle state and
	// write the next one, preserving the deterministic solver's simultaneous-update
	// semantics. The executor settles it by evaluating only the operations whose inputs
	// changed (GateProgram.Settle, and LaneProgram for similar gates), on every platform: generated code that ran full sweeps
	// was about half as fast on the example projects, because a sweep evaluated every gate
	// although few change. The normal deterministic engine still performs power-on
	// settling; only after that fixed point is reached is the executor synchronized and
	// allowed to replace the expanded gate hierarchy.
	public static class FeedbackJitCompiler
	{
		const uint DisconnectedState = 0xFFFF0000u;
		const int MinPrimitiveNodeCount = 2;

		// A chip that is one program costs nothing but the gates that change, and its memory
		// cells share words (LaneProgram), so a whole RAM should be one. Larger chips are not
		// compiled as a whole because preparing them takes long; their subchips still are.
		internal const int MaxPrimitiveNodeCount = 1 << 16;

		// In long arithmetic, such as an ALU, a carry ripples through all the gates and
		// switches most of them many times over until it settles. Such a subchip runs much
		// faster as a program of its own, which evaluates each gate once, so a chip that
		// contains one is not compiled as a whole.
		const int MaxCombinationalDepth = 30;

		sealed class ProgramHolder
		{
			public readonly CompiledFeedbackProgram Program;
			public ProgramHolder(CompiledFeedbackProgram program) => Program = program;
		}

		static readonly object programCacheLock = new();
		static ConditionalWeakTable<ChipDescription, ProgramHolder> programs = new();
		// Those of chips without memory, for PrepareStepping.
		static ConditionalWeakTable<ChipDescription, ProgramHolder> plainPrograms = new();

		public static string LastFailureReason { get; private set; } = string.Empty;

		internal static void NotifyDescriptionsChanged()
		{
			lock (programCacheLock)
			{
				programs = new ConditionalWeakTable<ChipDescription, ProgramHolder>();
				plainPrograms = new ConditionalWeakTable<ChipDescription, ProgramHolder>();
			}
		}

		internal static void Attach(SimChip simChip, ChipDescription description, ChipLibrary library)
		{
			if (simChip == null) return;
			simChip.FeedbackExecutor = null;

			if (simChip.CompiledExecutor != null ||
			    description == null ||
			    library == null ||
			    description.ChipType != ChipType.Custom ||
			    (description.Displays?.Length ?? 0) > 0)
			{
				return;
			}

			CompiledFeedbackProgram program = GetOrCompileProgram(simChip, description);
			if (program == null) return;

			CompiledFeedbackExecutor executor = program.CreateExecutor(simChip);
			if (executor != null) simChip.FeedbackExecutor = executor;
		}

		// Gets a closed chip ready to run gate delay by gate delay, whether it has memory or not.
		// False if it cannot, so its gates have to be simulated in the open.
		internal static bool PrepareStepping(SimChip chip)
		{
			if (chip.StepExecutor != null && (chip.FeedbackExecutor == null || chip.StepExecutor == chip.FeedbackExecutor)) return true;
			if (chip.FeedbackExecutor != null)
			{
				chip.StepExecutor = chip.FeedbackExecutor;
				return true;
			}

			chip.StepExecutor = PlainProgramOf(chip)?.CreateExecutor(chip);
			return chip.StepExecutor != null;
		}

		// The gates of a chip, whether it has memory or not. Null if it has something in it that a
		// closed chip cannot contain.
		internal static CompiledFeedbackProgram PlainProgramOf(SimChip chip)
		{
			ProgramHolder holder;
			lock (programCacheLock) plainPrograms.TryGetValue(chip.Description, out holder);
			if (holder == null)
			{
				CompiledFeedbackProgram program = null;
				try
				{
					program = CompileProgram(chip, false);
				}
				catch (Exception e)
				{
					LastFailureReason = e.GetType().Name + ": " + e.Message;
				}

				lock (programCacheLock)
				{
					if (!plainPrograms.TryGetValue(chip.Description, out holder)) plainPrograms.Add(chip.Description, holder = new ProgramHolder(program));
				}
			}

			return holder.Program;
		}

		// Compiles a private program for one chip, outside the program cache. Null when the chip
		// is not supported. Used by the tests.
		internal static CompiledFeedbackProgram TryCompileStandalone(SimChip root, string chipName)
		{
			try
			{
				return CompileProgram(root, true);
			}
			catch (Exception)
			{
				return null;
			}
		}

		static CompiledFeedbackProgram GetOrCompileProgram(SimChip representative, ChipDescription description)
		{
			lock (programCacheLock)
			{
				if (programs.TryGetValue(description, out ProgramHolder holder))
				{
					return holder.Program;
				}
			}

			CompiledFeedbackProgram program;
			try
			{
				program = CompileProgram(representative, true);
			}
			catch (Exception e)
			{
				LastFailureReason = e.GetType().Name + ": " + e.Message;
				return null;
			}

			if (program == null) return null;

			lock (programCacheLock)
			{
				if (programs.TryGetValue(description, out ProgramHolder existing)) return existing.Program;
				programs.Add(description, new ProgramHolder(program));
			}

			return program;
		}

		// onlyMemory: null for a chip without loops, and for one that runs faster in parts.
		static CompiledFeedbackProgram CompileProgram(SimChip root, bool onlyMemory)
		{
			if (root == null || root.ChipType != ChipType.Custom) return null;

			if (onlyMemory && HasDeepCombinationalPart(root)) return null;

			Stopwatch timer = Stopwatch.StartNew();

			List<SimPin> localPins = new();
			HashSet<SimPin> localPinSet = new();
			List<SimChip> primitiveChips = new();
			CollectLocalGraph(root, localPins, localPinSet, primitiveChips);

			// Reject side-effecting/clocked/source primitives before removing sink-only
			// terminators. A buzzer, key, clock, RAM or display must never disappear merely
			// because it has no output pin used by the compiled dataflow.
			for (int i = 0; i < primitiveChips.Count; i++)
			{
				if (!IsSupportedPrimitive(primitiveChips[i].ChipType)) return null;
			}

			primitiveChips.RemoveAll(c => c.OutputPins.Length == 0);
			if (onlyMemory && primitiveChips.Count < MinPrimitiveNodeCount) return null;
			if (primitiveChips.Count > MaxPrimitiveNodeCount) return null;

			Dictionary<SimPin, SimPin> incomingSource = BuildIncomingSourceMap(localPins, localPinSet);
			Dictionary<SimPin, int> rootInputSlots = new();
			for (int i = 0; i < root.InputPins.Length; i++) rootInputSlots[root.InputPins[i]] = i;

			Dictionary<SimPin, SignalRef> primitiveOutputSignals = new();
			List<SimPin> orderedPrimitiveOutputs = new();
			int nextScratchSlot = root.InputPins.Length;

			for (int nodeIndex = 0; nodeIndex < primitiveChips.Count; nodeIndex++)
			{
				SimChip chip = primitiveChips[nodeIndex];
				for (int outputIndex = 0; outputIndex < chip.OutputPins.Length; outputIndex++)
				{
					SimPin output = chip.OutputPins[outputIndex];
					primitiveOutputSignals.Add(output, SignalRef.FromSlot(nextScratchSlot++, nodeIndex));
					orderedPrimitiveOutputs.Add(output);
				}
			}

			SignalResolver resolver = new(root, incomingSource, rootInputSlots, primitiveOutputSignals);
			CompiledNode[] nodes = new CompiledNode[primitiveChips.Count];
			List<int>[] outgoing = new List<int>[primitiveChips.Count];
			int[] indegree = new int[primitiveChips.Count];

			for (int nodeIndex = 0; nodeIndex < primitiveChips.Count; nodeIndex++)
			{
				SimChip chip = primitiveChips[nodeIndex];
				SignalRef[] inputs = new SignalRef[chip.InputPins.Length];

				for (int inputIndex = 0; inputIndex < chip.InputPins.Length; inputIndex++)
				{
					SignalRef signal = resolver.Resolve(chip.InputPins[inputIndex]);
					inputs[inputIndex] = signal;

					int producer = signal.ProducerNode;
					if (producer >= 0)
					{
						(outgoing[producer] ??= new List<int>()).Add(nodeIndex);
						indegree[nodeIndex]++;
					}
				}

				SignalRef[] outputs = new SignalRef[chip.OutputPins.Length];
				for (int outputIndex = 0; outputIndex < chip.OutputPins.Length; outputIndex++)
				{
					outputs[outputIndex] = primitiveOutputSignals[chip.OutputPins[outputIndex]];
				}

				nodes[nodeIndex] = new CompiledNode(chip.ChipType, inputs, outputs, chip.InternalState);
			}

			// This accelerator is intentionally reserved for graphs that really contain a
			// cycle. Acyclic custom chips are handled more efficiently by the existing JIT.
			bool hasLoops = ContainsCycle(indegree, outgoing);
			if (onlyMemory && !hasLoops) return null;

			SignalRef[] rootOutputs = new SignalRef[root.OutputPins.Length];
			for (int i = 0; i < root.OutputPins.Length; i++) rootOutputs[i] = resolver.Resolve(root.OutputPins[i]);

			GateProgram.Builder builder = new();
			for (int i = 0; i < nodes.Length; i++) AddNode(builder, nodes[i]);
			GateProgram program = builder.Build();

			int[] outputSlots = new int[rootOutputs.Length];
			uint[] outputConstants = new uint[rootOutputs.Length];
			for (int i = 0; i < rootOutputs.Length; i++)
			{
				outputSlots[i] = rootOutputs[i].IsConstant ? -1 : rootOutputs[i].Slot;
				outputConstants[i] = rootOutputs[i].IsConstant ? rootOutputs[i].Constant : 0;
			}

			timer.Stop();
			return new CompiledFeedbackProgram(
				program,
				nextScratchSlot,
				root.InputPins.Length,
				root.OutputPins.Length,
				primitiveChips.Count,
				outputSlots,
				outputConstants,
				orderedPrimitiveOutputs.Count,
				hasLoops,
				timer.Elapsed.TotalMilliseconds);
		}

		static readonly Dictionary<ChipType, CompiledFeedbackProgram> primitivePrograms = new();

		// A built-in chip as a program of its own, to look at with the same means as a closed
		// chip. Null if it is not one that a closed chip can contain.
		internal static CompiledFeedbackProgram ProgramOfPrimitive(SimChip chip)
		{
			if (!IsSupportedPrimitive(chip.ChipType)) return null;
			lock (programCacheLock)
			{
				if (primitivePrograms.TryGetValue(chip.ChipType, out CompiledFeedbackProgram known)) return known;

				int inputCount = chip.InputPins.Length;
				SignalRef[] inputs = new SignalRef[inputCount];
				for (int i = 0; i < inputCount; i++) inputs[i] = SignalRef.FromSlot(i, -1);
				SignalRef[] outputs = new SignalRef[chip.OutputPins.Length];
				int[] outputSlots = new int[outputs.Length];
				for (int i = 0; i < outputs.Length; i++) outputs[i] = SignalRef.FromSlot(outputSlots[i] = inputCount + i, 0);

				GateProgram.Builder builder = new();
				// What a ROM holds makes no difference.
				AddNode(builder, new CompiledNode(chip.ChipType, inputs, outputs, chip.ChipType == ChipType.Rom_256x16 ? new uint[256] : null));
				CompiledFeedbackProgram program = new(builder.Build(), inputCount + outputs.Length, inputCount, outputs.Length, 1, outputSlots, new uint[outputs.Length], outputs.Length, false, 0);
				primitivePrograms.Add(chip.ChipType, program);
				return program;
			}
		}

		static bool HasDeepCombinationalPart(SimChip chip)
		{
			foreach (SimChip sub in chip.SubChips)
			{
				if (sub.CompiledExecutor != null)
				{
					if (sub.CompiledExecutor.Depth > MaxCombinationalDepth) return true;
				}
				else if (HasDeepCombinationalPart(sub)) return true;
			}

			return false;
		}

		// The same in every copy of a chip: Simulator.StepChipReorder moves them about in the
		// copies that it runs.
		internal static SimChip[] SubChipsInOrder(SimChip chip)
		{
			SimChip[] subChips = chip.SubChips;
			bool sorted = true;
			for (int i = 1; i < subChips.Length && sorted; i++) sorted = subChips[i - 1].ID <= subChips[i].ID;
			return sorted ? subChips : subChips.OrderBy(subChip => subChip.ID).ToArray();
		}

		static void CollectLocalGraph(
			SimChip chip,
			List<SimPin> pins,
			HashSet<SimPin> pinSet,
			List<SimChip> primitiveChips)
		{
			for (int i = 0; i < chip.InputPins.Length; i++)
			{
				pins.Add(chip.InputPins[i]);
				pinSet.Add(chip.InputPins[i]);
			}
			for (int i = 0; i < chip.OutputPins.Length; i++)
			{
				pins.Add(chip.OutputPins[i]);
				pinSet.Add(chip.OutputPins[i]);
			}

			if (chip.ChipType == ChipType.Custom)
			{
				foreach (SimChip subChip in SubChipsInOrder(chip)) CollectLocalGraph(subChip, pins, pinSet, primitiveChips);
			}
			else
			{
				primitiveChips.Add(chip);
			}
		}

		static Dictionary<SimPin, SimPin> BuildIncomingSourceMap(List<SimPin> pins, HashSet<SimPin> localPins)
		{
			Dictionary<SimPin, SimPin> incoming = new();

			for (int i = 0; i < pins.Count; i++)
			{
				SimPin source = pins[i];
				for (int j = 0; j < source.ConnectedTargetPins.Length; j++)
				{
					SimPin target = source.ConnectedTargetPins[j];
					if (!localPins.Contains(target)) continue;

					if (incoming.TryGetValue(target, out SimPin previous))
					{
						if (!ReferenceEquals(previous, source))
						{
							throw new InvalidOperationException("multiple drivers reached feedback JIT compiler");
						}
					}
					else
					{
						incoming.Add(target, source);
					}
				}
			}

			return incoming;
		}

		static bool ContainsCycle(int[] indegreeSource, List<int>[] outgoing)
		{
			int[] indegree = (int[])indegreeSource.Clone();
			Queue<int> ready = new();
			for (int i = 0; i < indegree.Length; i++)
			{
				if (indegree[i] == 0) ready.Enqueue(i);
			}

			int visited = 0;
			while (ready.Count > 0)
			{
				int node = ready.Dequeue();
				visited++;
				List<int> targets = outgoing[node];
				if (targets == null) continue;

				for (int i = 0; i < targets.Count; i++)
				{
					int target = targets[i];
					if (--indegree[target] == 0) ready.Enqueue(target);
				}
			}

			return visited != indegree.Length;
		}

		static bool IsSupportedPrimitive(ChipType type)
		{
			return type is
				ChipType.Nand or
				ChipType.TriStateBuffer or
				ChipType.Split_4To1Bit or
				ChipType.Split_8To1Bit or
				ChipType.Split_8To4Bit or
				ChipType.Merge_1To4Bit or
				ChipType.Merge_1To8Bit or
				ChipType.Merge_4To8Bit or
				ChipType.Rom_256x16 or
				ChipType.Bus_1Bit or
				ChipType.Bus_4Bit or
				ChipType.Bus_8Bit or
				ChipType.BusTerminus_1Bit or
				ChipType.BusTerminus_4Bit or
				ChipType.BusTerminus_8Bit;
		}

		// A primitive chip as GateProgram operations.
		static void AddNode(GateProgram.Builder program, CompiledNode node)
		{
			switch (node.Type)
			{
				case ChipType.Nand:
					program.Nand(node.Outputs[0].Slot, Operand(node.Inputs[0]), Operand(node.Inputs[1]));
					break;

				case ChipType.TriStateBuffer:
					program.TriState(node.Outputs[0].Slot, Operand(node.Inputs[0]), Operand(node.Inputs[1]));
					break;

				case ChipType.Split_4To1Bit:
					AddSplitBits(program, node, new[] { 3, 2, 1, 0 });
					break;

				case ChipType.Split_8To1Bit:
					AddSplitBits(program, node, new[] { 7, 6, 5, 4, 3, 2, 1, 0 });
					break;

				case ChipType.Merge_1To4Bit:
					AddMergeSingleBits(program, node, new[] { 3, 2, 1, 0 });
					break;

				case ChipType.Merge_1To8Bit:
					AddMergeSingleBits(program, node, new[] { 7, 6, 5, 4, 3, 2, 1, 0 });
					break;

				case ChipType.Merge_4To8Bit:
					program.Merge4To8(node.Outputs[0].Slot, Operand(node.Inputs[0]), Operand(node.Inputs[1]));
					break;

				case ChipType.Split_8To4Bit:
					program.Nibble(node.Outputs[0].Slot, Operand(node.Inputs[0]), 4);
					program.Nibble(node.Outputs[1].Slot, Operand(node.Inputs[0]), 0);
					break;

				case ChipType.Bus_1Bit:
				case ChipType.Bus_4Bit:
				case ChipType.Bus_8Bit:
					program.Copy(node.Outputs[0].Slot, Operand(node.Inputs[0]));
					break;

				case ChipType.Rom_256x16:
					// A copy: only the ROMs of the chip being edited can change, and that chip
					// is never one program.
					program.Rom(node.Outputs[0].Slot, node.Outputs[1].Slot, Operand(node.Inputs[0]), (uint[])node.Contents.Clone());
					break;

				case ChipType.BusTerminus_1Bit:
				case ChipType.BusTerminus_4Bit:
				case ChipType.BusTerminus_8Bit:
					break;

				default:
					throw new NotSupportedException("Unsupported primitive: " + node.Type);
			}
		}

		static void AddSplitBits(GateProgram.Builder program, CompiledNode node, int[] shifts)
		{
			for (int i = 0; i < shifts.Length; i++) program.ShiftMask(node.Outputs[i].Slot, Operand(node.Inputs[0]), shifts[i]);
		}

		static void AddMergeSingleBits(GateProgram.Builder program, CompiledNode node, int[] inputIndices)
		{
			GateProgram.Operand[] inputs = new GateProgram.Operand[inputIndices.Length];
			for (int bit = 0; bit < inputIndices.Length; bit++) inputs[bit] = Operand(node.Inputs[inputIndices[bit]]);
			program.MergeBits(node.Outputs[0].Slot, inputs);
		}

		static GateProgram.Operand Operand(SignalRef signal) =>
			signal.IsConstant ? GateProgram.Operand.FromConstant(signal.Constant) : GateProgram.Operand.FromSlot(signal.Slot);

		readonly struct SignalRef
		{
			public readonly bool IsConstant;
			public readonly uint Constant;
			public readonly int Slot;
			public readonly int ProducerNode;

			SignalRef(bool isConstant, uint constant, int slot, int producerNode)
			{
				IsConstant = isConstant;
				Constant = constant;
				Slot = slot;
				ProducerNode = producerNode;
			}

			public static SignalRef ConstantValue(uint value) => new(true, value, -1, -1);
			public static SignalRef FromSlot(int slot, int producerNode = -1) => new(false, 0, slot, producerNode);
		}

		readonly struct CompiledNode
		{
			public readonly ChipType Type;
			public readonly SignalRef[] Inputs;
			public readonly SignalRef[] Outputs;
			// Of a ROM.
			public readonly uint[] Contents;

			public CompiledNode(ChipType type, SignalRef[] inputs, SignalRef[] outputs, uint[] contents)
			{
				Contents = contents;
				Type = type;
				Inputs = inputs;
				Outputs = outputs;
			}
		}

		sealed class SignalResolver
		{
			readonly SimChip root;
			readonly Dictionary<SimPin, SimPin> incomingSource;
			readonly Dictionary<SimPin, int> rootInputSlots;
			readonly Dictionary<SimPin, SignalRef> primitiveOutputs;
			readonly Dictionary<SimPin, SignalRef> memo = new();
			readonly HashSet<SimPin> active = new();

			public SignalResolver(
				SimChip root,
				Dictionary<SimPin, SimPin> incomingSource,
				Dictionary<SimPin, int> rootInputSlots,
				Dictionary<SimPin, SignalRef> primitiveOutputs)
			{
				this.root = root;
				this.incomingSource = incomingSource;
				this.rootInputSlots = rootInputSlots;
				this.primitiveOutputs = primitiveOutputs;
			}

			public SignalRef Resolve(SimPin pin)
			{
				if (pin == null) return SignalRef.ConstantValue(DisconnectedState);
				if (memo.TryGetValue(pin, out SignalRef existing)) return existing;
				if (!active.Add(pin)) throw new InvalidOperationException("boundary signal cycle reached feedback JIT compiler");

				try
				{
					SignalRef result;
					if (ReferenceEquals(pin.parentChip, root) && pin.isInput && rootInputSlots.TryGetValue(pin, out int inputSlot))
					{
						result = SignalRef.FromSlot(inputSlot);
					}
					else if (incomingSource.TryGetValue(pin, out SimPin source))
					{
						result = Resolve(source);
					}
					else if (primitiveOutputs.TryGetValue(pin, out SignalRef primitive))
					{
						result = primitive;
					}
					else
					{
						result = SignalRef.ConstantValue(DisconnectedState);
					}

					memo[pin] = result;
					return result;
				}
				finally
				{
					active.Remove(pin);
				}
			}
		}
	}

	internal sealed class CompiledFeedbackProgram
	{
		readonly int[] outputSlots;
		readonly uint[] outputConstants;

		public readonly int ScratchCount;
		public readonly int InputCount;
		public readonly int OutputCount;
		public readonly int PrimitiveNodeCount;
		public readonly int PrimitiveOutputCount;
		// Whether the chip has memory.
		public readonly bool HasLoops;
		public readonly double CompileMilliseconds;

		public readonly GateProgram Program;
		// Runs Program with similar gates side by side once it has settled; null when the chip
		// has too few of them.
		public readonly LaneProgram Lanes;
		// Does what the gates would do, without them. Null until PrepareShortcut is done, and
		// after that when the chip is not suited for it.
		public StateShortcut Shortcut => shortcut;
		volatile StateShortcut shortcut;
		volatile bool shortcutPrepared;
		bool shortcutRequested;

		readonly object analysisLock = new();
		bool analysed;
		BitCircuit bits;
		TimingProof timing;
		int[,] delays;
		ulong[][] bitsBehind;

		// The chip as single-bit nodes; null if it cannot be expressed like that.
		public BitCircuit Bits
		{
			get
			{
				lock (analysisLock)
				{
					if (analysed) return bits;
					analysed = true;
					try
					{
						bits = BitCircuit.TryCreate(Program, ScratchCount, InputCount, outputSlots);
						if (bits != null && HasLoops) timing = new TimingProof(bits, InputCount, OutputCount);
					}
					catch (Exception)
					{
						// The gates do it, as ever.
					}
					return bits;
				}
			}
		}

		// Tells whether it matters when the inputs change. Null if that cannot be found out.
		public TimingProof Timing => Bits == null ? null : timing;

		// The fewest gate delays from an input to an output; -1 if there is no way that passes a
		// gate.
		public int DelayOf(int input, int output)
		{
			lock (analysisLock)
			{
				delays ??= FindDelays();
				return delays[input, output];
			}
		}

		int[,] FindDelays()
		{
			List<int>[] readers = new List<int>[ScratchCount];
			for (int i = 0; i < Program.OperationCount; i++)
			{
				foreach (int operand in Program.OperandsOfOperation(i))
				{
					if (operand >= 0) (readers[operand] ??= new List<int>()).Add(Program.DestinationOf(i));
				}
			}

			int[,] found = new int[InputCount, OutputCount];
			int[] distance = new int[ScratchCount];
			Queue<int> open = new();
			for (int input = 0; input < InputCount; input++)
			{
				Array.Fill(distance, -1);
				distance[input] = 0;
				open.Enqueue(input);
				while (open.Count > 0)
				{
					int slot = open.Dequeue();
					if (readers[slot] == null) continue;
					foreach (int reader in readers[slot])
					{
						if (distance[reader] >= 0) continue;
						distance[reader] = distance[slot] + 1;
						open.Enqueue(reader);
					}
				}

				for (int output = 0; output < OutputCount; output++)
				{
					int slot = outputSlots[output];
					found[input, output] = slot < InputCount ? -1 : distance[slot];
				}
			}

			return found;
		}

		// The bits of the inputs that a bit of an output follows from, as a set of
		// input * PinBits + bit. Null for none.
		public ulong[] BitsBehind(int output, int bit)
		{
			lock (analysisLock)
			{
				if (bitsBehind == null)
				{
					bitsBehind = new ulong[OutputCount * BitCircuit.PinBits][];
					int[] operationOf = new int[ScratchCount];
					Array.Fill(operationOf, -1);
					for (int i = 0; i < Program.OperationCount; i++) operationOf[Program.DestinationOf(i)] = i;
					for (int i = 0; i < bitsBehind.Length; i++) bitsBehind[i] = FindBitsBehind(outputSlots[i / BitCircuit.PinBits], i % BitCircuit.PinBits, operationOf);
				}
				return bitsBehind[output * BitCircuit.PinBits + bit];
			}
		}

		ulong[] FindBitsBehind(int outputSlot, int outputBit, int[] operationOf)
		{
			// Passed on over nothing but wires: those are wires of the circuit around it, too.
			if (outputSlot < InputCount) return null;
			ulong[] found = null;
			HashSet<int> seen = new();
			Stack<int> open = new();
			List<(int slot, int bit)> read = new();
			open.Push(outputSlot * BitCircuit.PinBits + outputBit);
			while (open.Count > 0)
			{
				int next = open.Pop();
				int operation = operationOf[next / BitCircuit.PinBits];
				if (operation < 0) continue;
				read.Clear();
				Program.BitsRead(operation, next % BitCircuit.PinBits, read);
				foreach ((int slot, int bit) in read)
				{
					if (slot < 0 || bit < 0 || bit >= BitCircuit.PinBits) continue;
					int key = slot * BitCircuit.PinBits + bit;
					if (!seen.Add(key)) continue;
					if (slot >= InputCount) open.Push(key);
					else (found ??= new ulong[(InputCount * BitCircuit.PinBits + 63) / 64])[key / 64] |= 1UL << key % 64;
				}
			}
			return found;
		}

		// The input that an output passes on over nothing but wires, or -1.
		public int InputPassedOnBy(int output) => outputSlots[output] < InputCount ? outputSlots[output] : -1;

		public CompiledFeedbackProgram(
			GateProgram program,
			int scratchCount,
			int inputCount,
			int outputCount,
			int primitiveNodeCount,
			int[] outputSlots,
			uint[] outputConstants,
			int primitiveOutputCount,
			bool hasLoops,
			double compileMilliseconds)
		{
			Program = program;
			this.outputSlots = outputSlots;
			this.outputConstants = outputConstants;
			Lanes = LaneProgram.TryCreate(program, scratchCount, Array.FindAll(outputSlots, slot => slot >= 0));
			ScratchCount = scratchCount;
			InputCount = inputCount;
			OutputCount = outputCount;
			PrimitiveNodeCount = primitiveNodeCount;
			PrimitiveOutputCount = primitiveOutputCount;
			HasLoops = hasLoops;
			CompileMilliseconds = compileMilliseconds;
		}

		// Gets Shortcut ready, which takes a fraction of a second for a RAM: on another thread,
		// so the circuit runs on, unless wait is set. Returns whether that is done.
		public bool PrepareShortcut(bool wait)
		{
			if (!shortcutRequested)
			{
				shortcutRequested = true;
				void Prepare()
				{
					try
					{
						if (HasLoops && Bits != null) shortcut = StateShortcut.TryCreate(Bits, Program, InputCount, outputSlots, outputConstants);
					}
					catch (Exception)
					{
						// The gates do it, as ever.
					}
					shortcutPrepared = true;
				}

#if UNITY_WEBGL && !UNITY_EDITOR
				Prepare();
#else
				if (wait) Prepare();
				else Task.Run(Prepare);
#endif
			}

			while (wait && !shortcutPrepared) Thread.Sleep(1);
			return shortcutPrepared;
		}

		public void RunSweep(uint[] current, uint[] next)
		{
			Program.Run(current, next);
		}

		public void WriteOutputs(uint[] current, uint[] outputs)
		{
			for (int i = 0; i < outputSlots.Length; i++)
			{
				int slot = outputSlots[i];
				outputs[i] = slot < 0 ? outputConstants[i] : current[slot];
			}
		}

		// fullSweeps: evaluate every operation in every sweep instead of settling only what
		// changes. Same results, slower; the tests compare Settle against it.
		public CompiledFeedbackExecutor CreateExecutor(SimChip root, bool fullSweeps = false)
		{
			List<SimPin> primitiveOutputs = new(PrimitiveOutputCount);
			CollectPrimitiveOutputs(root, primitiveOutputs);
			if (primitiveOutputs.Count != PrimitiveOutputCount) return null;
			return new CompiledFeedbackExecutor(this, primitiveOutputs.ToArray(), fullSweeps);
		}

		// The pins behind the slots from InputCount on.
		public static void CollectPrimitiveOutputs(SimChip chip, List<SimPin> outputs)
		{
			if (chip.ChipType == ChipType.Custom)
			{
				foreach (SimChip subChip in FeedbackJitCompiler.SubChipsInOrder(chip)) CollectPrimitiveOutputs(subChip, outputs);
				return;
			}

			if (!FeedbackJitCompilerIsSupported(chip.ChipType) || chip.OutputPins.Length == 0) return;
			for (int i = 0; i < chip.OutputPins.Length; i++) outputs.Add(chip.OutputPins[i]);
		}

		// Keep the executor construction independent from compiler-private helpers.
		static bool FeedbackJitCompilerIsSupported(ChipType type)
		{
			return type is
				ChipType.Nand or
				ChipType.TriStateBuffer or
				ChipType.Split_4To1Bit or
				ChipType.Split_8To1Bit or
				ChipType.Split_8To4Bit or
				ChipType.Merge_1To4Bit or
				ChipType.Merge_1To8Bit or
				ChipType.Merge_4To8Bit or
				ChipType.Rom_256x16 or
				ChipType.Bus_1Bit or
				ChipType.Bus_4Bit or
				ChipType.Bus_8Bit or
				ChipType.BusTerminus_1Bit or
				ChipType.BusTerminus_4Bit or
				ChipType.BusTerminus_8Bit;
		}
	}

	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class CompiledFeedbackExecutor
	{
		readonly CompiledFeedbackProgram program;
		readonly SimPin[] primitiveOutputPins;
		uint[] current;
		uint[] next;
		readonly uint[] outputs;
		readonly uint[] lastStableInputs;
		bool hasStableInputSnapshot;
		bool disabled;
		// The bookkeeping of GateProgram.Settle (null for full sweeps), and whether current is a
		// settled state that Settle may start from (else every operation is evaluated once).
		readonly GateProgram.SettleState settleState;
		bool settled;
		// Once settled, the gates that share words live in them (after the slots in current)
		// and their slots are stale until lanes.Unpack. Null: every gate lives in its slot.
		readonly LaneProgram lanes;
		bool packed;
		// What Step has left to do in lanes.
		LaneProgram.Work laneWork;
		// While shortcut is set, the chip's memory is in shortcutState, and current and the
		// words are stale until WriteGates. The gates run first, and again after a change that
		// the shortcut cannot do: longer each time if that happens often.
		const int FirstGateSettles = 32;
		const int MaxGateSettles = 4096;
		StateShortcut.State shortcutState;
		bool shortcut;
		int gateSettles;
		int gateSettlesWanted = FirstGateSettles;
		int shortcutSteps;

		public bool Ready { get; private set; }
		public bool Disabled => disabled;
		public bool RuntimeActive { get; private set; }
		public CompiledFeedbackProgram Program => program;
		public int InputPassedOnBy(int output) => program.InputPassedOnBy(output);
		public int PrimitiveNodeCount => program.PrimitiveNodeCount;
		public double CompileMilliseconds => program.CompileMilliseconds;
		public int LastSweepCount { get; private set; }
		// As of the last Evaluate or Step.
		public uint[] Outputs => outputs;
		internal bool UsesShortcut => shortcut;

		public CompiledFeedbackExecutor(CompiledFeedbackProgram program, SimPin[] primitiveOutputPins, bool fullSweeps = false)
		{
			this.program = program;
			this.primitiveOutputPins = primitiveOutputPins;
			lanes = fullSweeps ? null : program.Lanes;
			current = new uint[lanes?.StateLength ?? program.ScratchCount];
			next = new uint[program.ScratchCount];
			outputs = new uint[program.OutputCount];
			lastStableInputs = new uint[program.InputCount];
			if (!fullSweeps) settleState = new GateProgram.SettleState(program.Program);
		}

		public void SynchronizeFromChipTree()
		{
			if (disabled) return;

			int slot = program.InputCount;
			for (int i = 0; i < primitiveOutputPins.Length && slot < current.Length; i++, slot++)
			{
				uint state = primitiveOutputPins[i].State;
				current[slot] = state;
				next[slot] = state;
			}

			hasStableInputSnapshot = false;
			settled = false;
			packed = false;
			shortcut = false;
			Ready = true;
		}

		// After SynchronizeFromChipTree: what the gates give, on the outputs of the chip.
		public void WriteOutputPins(SimChip chip)
		{
			program.WriteOutputs(current, outputs);
			for (int i = 0; i < outputs.Length && i < chip.OutputPins.Length; i++)
			{
				if (program.InputPassedOnBy(i) < 0) chip.OutputPins[i].State = outputs[i];
			}
		}

		public void SetRuntimeActive(bool active)
		{
			RuntimeActive = active && Ready && !disabled;
		}

		public void MaterializeState()
		{
			if (!Ready) return;
			if (shortcut) program.Shortcut.WriteGates(shortcutState, current);
			else if (packed) lanes.Unpack(current);

			int slot = program.InputCount;
			for (int i = 0; i < primitiveOutputPins.Length && slot < current.Length; i++, slot++)
			{
				primitiveOutputPins[i].State = current[slot];
			}
		}

		public void Disable()
		{
			MaterializeState();
			disabled = true;
			shortcut = false;
			hasStableInputSnapshot = false;
			RuntimeActive = false;
			Ready = false;
		}

		// Lets the shortcut take over the settled chip, if it can.
		internal void TryUseShortcut(bool wait = false)
		{
			gateSettles = 0;
			if (!program.HasLoops)
			{
				gateSettlesWanted = int.MaxValue;
				return;
			}
			if (!program.PrepareShortcut(wait)) return;
			if (program.Shortcut == null)
			{
				gateSettlesWanted = int.MaxValue;
				return;
			}

			if (!program.Shortcut.CanTakeOver(lastStableInputs)) return;
			if (packed) lanes.Unpack(current);
			shortcutState = program.Shortcut.TakeOver(shortcutState, current, lastStableInputs, outputs);
			shortcut = true;
			shortcutSteps = 0;
		}

		// Goes on with the gates, from where the shortcut left them.
		void LeaveShortcut()
		{
			program.Shortcut.WriteGates(shortcutState, current);
			shortcut = false;
			packed = false;
			settled = true;
			gateSettles = 0;
			gateSettlesWanted = shortcutSteps > 64 ? 1 : Math.Min(gateSettlesWanted * 2, MaxGateSettles);
		}

		// Settles gates that keep oscillating, by letting each see the new outputs of the gates
		// before it in the same sweep: see DeterministicSimulator.SettleOneAtATime.
		bool SettleOneAtATime()
		{
			const int maxSweeps = 64;
			for (int sweep = 0; sweep < maxSweeps; sweep++)
			{
				Array.Copy(current, next, program.ScratchCount);
				program.RunSweep(current, current);

				bool changed = false;
				for (int slot = program.InputCount; slot < program.ScratchCount && !changed; slot++)
				{
					changed = current[slot] != next[slot];
				}
				if (!changed) return true;
			}

			return false;
		}

		// ---- Gate delay by gate delay ----
		//
		// Instead of settling at once, the chip can run along with the gates around it, one gate
		// delay at a time: every signal leaves it in the same delta cycle as if it were open.

		// Gets a chip at rest ready for Step, before any of its inputs change.
		public void PrepareStep(SimChip chip)
		{
			if (shortcut) LeaveShortcut();
			// Without memory, the inputs tell what every gate gives.
			else if (!program.HasLoops) Evaluate(chip, out _, out _);
		}

		// One gate delay. more: it has not come to rest, so it wants another one.
		public uint[] Step(SimChip chip, out bool more)
		{
			if (shortcut) LeaveShortcut();
			GateProgram gates = program.Program;
			if (!packed && settled && lanes != null && !settleState.Pending)
			{
				laneWork ??= new LaneProgram.Work(lanes);
				lanes.Pack(current, laneWork);
				packed = true;
			}

			int inputCount = Math.Min(program.InputCount, chip.InputPins.Length);
			if (packed)
			{
				laneWork ??= new LaneProgram.Work(lanes);
				for (int i = 0; i < inputCount; i++)
				{
					uint state = chip.InputPins[i].State;
					if (current[i] != state) lanes.SetSlot(current, laneWork, i, state);
					lastStableInputs[i] = state;
				}

				lanes.Sweep(current, laneWork);
				more = laneWork.Pending;
			}
			else
			{
				if (!settled) gates.MarkAll(settleState);
				settled = true;
				for (int i = 0; i < inputCount; i++)
				{
					uint state = chip.InputPins[i].State;
					if (current[i] != state) gates.MarkReaders(settleState, i);
					current[i] = lastStableInputs[i] = state;
				}

				gates.Settle(current, settleState, 1, out _);
				more = settleState.Pending;
			}

			// Evaluate goes on from here once the chip is at rest.
			hasStableInputSnapshot = inputCount == lastStableInputs.Length;
			program.WriteOutputs(current, outputs);
			return outputs;
		}

		// What a latch of program.Bits holds, while the chip is at rest.
		public bool ReadLatch(int node)
		{
			if (shortcut) return program.Shortcut.Read(shortcutState, node);
			int slot = program.Bits.BitOfNode[node] / BitCircuit.PinBits;
			return packed ? lanes.Read(current, slot) : (current[slot] & 1) != 0;
		}

		// All steps until the chip comes to rest, or gates that keep oscillating one at a time.
		public uint[] FinishSteps(SimChip chip, out bool converged)
		{
			int steps = Math.Clamp(program.PrimitiveNodeCount + 64, 256, 4096);
			bool more = true;
			for (int i = 0; more && i < steps; i++) Step(chip, out more);
			converged = !more;
			if (more)
			{
				AbandonSteps();
				if (packed) lanes.Unpack(current);
				packed = false;
				converged = SettleOneAtATime();
				settled = converged;
				program.WriteOutputs(current, outputs);
			}
			return outputs;
		}

		// Forgets what is left to do.
		public void AbandonSteps()
		{
			laneWork?.Clear();
			GateProgram.ClearMarks(settleState);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public bool Evaluate(SimChip chip, out uint[] result, out int sweepCount)
		{
			result = outputs;
			sweepCount = 0;
			LastSweepCount = 0;
			if (!Ready || disabled) return false;

			int inputCount = Math.Min(program.InputCount, chip.InputPins.Length);

			if (hasStableInputSnapshot && inputCount == lastStableInputs.Length)
			{
				bool unchanged = true;
				for (int i = 0; i < inputCount; i++)
				{
					if (chip.InputPins[i].State == lastStableInputs[i]) continue;
					unchanged = false;
					break;
				}

				// Feedback-JIT programs reject clocks, keys, pulse generators, RAM,
				// displays and every other spontaneous/stateful primitive. Therefore a
				// previously converged region cannot change while all boundary inputs
				// remain identical.
				if (unchanged) return true;

				if (shortcut)
				{
					if (StateShortcut.Enabled && program.Shortcut.TryStep(shortcutState, chip.InputPins, outputs))
					{
						for (int i = 0; i < inputCount; i++) lastStableInputs[i] = chip.InputPins[i].State;
						shortcutSteps++;
						LastSweepCount = sweepCount = 1;
						return true;
					}

					LeaveShortcut();
				}
			}

			// As many as a signal needs to pass through every gate of a small chip. In a large one
			// they lie side by side, and an oscillation should not run on for seconds.
			int maxSweeps = Math.Clamp(program.PrimitiveNodeCount + 64, 256, 4096);
			bool converged = false;

			if (packed)
			{
				// Same result as below, with similar gates side by side; see LaneProgram.
				for (int i = 0; i < inputCount; i++)
				{
					uint state = chip.InputPins[i].State;
					if (current[i] != state) lanes.SetSlot(current, lanes.SharedWork, i, state);
				}

				sweepCount = lanes.Settle(current, lanes.SharedWork, maxSweeps, out converged);
				if (!converged)
				{
					lanes.Unpack(current);
					packed = false;
					settled = false;
				}
			}
			else if (settleState != null)
			{
				// Same result as the full sweeps below; see GateProgram.Settle.
				GateProgram gates = program.Program;
				if (!settled) gates.MarkAll(settleState);
				for (int i = 0; i < inputCount; i++)
				{
					uint state = chip.InputPins[i].State;
					if (current[i] != state) gates.MarkReaders(settleState, i);
					current[i] = state;
				}

				// Settle works in current alone; next is only used by the full-sweep loop.
				sweepCount = gates.Settle(current, settleState, maxSweeps, out converged);
				settled = converged;
				if (!converged) GateProgram.ClearMarks(settleState);
				if (converged && lanes != null)
				{
					lanes.Pack(current, lanes.SharedWork);
					packed = true;
				}
			}
			else
			{
				for (int i = 0; i < inputCount; i++)
				{
					uint state = chip.InputPins[i].State;
					current[i] = state;
					next[i] = state;
				}
			}

			for (int sweep = 0; settleState == null && sweep < maxSweeps; sweep++)
			{
				for (int i = 0; i < inputCount; i++) next[i] = current[i];
				program.RunSweep(current, next);

				bool changed = false;
				for (int slot = program.InputCount; slot < program.ScratchCount; slot++)
				{
					if (current[slot] != next[slot])
					{
						changed = true;
						break;
					}
				}

				sweepCount = sweep + 1;
				if (!changed)
				{
					converged = true;
					break;
				}

				uint[] swap = current;
				current = next;
				next = swap;
			}

			if (!converged)
			{
				converged = SettleOneAtATime();
				settled = converged && settleState != null;
			}

			LastSweepCount = sweepCount;
			program.WriteOutputs(current, outputs);

			if (converged && inputCount == lastStableInputs.Length)
			{
				for (int i = 0; i < inputCount; i++) lastStableInputs[i] = chip.InputPins[i].State;
				hasStableInputSnapshot = true;
				if (settled && ++gateSettles >= gateSettlesWanted && StateShortcut.Enabled) TryUseShortcut();
			}
			else
			{
				hasStableInputSnapshot = false;
			}

			return converged;
		}
	}
}
