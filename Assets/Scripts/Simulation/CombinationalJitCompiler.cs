using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using DLS.Description;
using DLS.Game;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// Native JIT accelerator for pure custom chips.
	//
	// A custom chip is flattened to primitive combinational operations once, emitted as
	// DynamicMethod IL, and then compiled by Mono's JIT to native machine code. Runtime
	// evaluation therefore avoids recursive Custom Chip traversal, gate-type switches,
	// queues and per-wire propagation inside the compiled block.
	//
	// This is intentionally conservative: any state, feedback or ambiguous/multi-driver
	// net falls back to the deterministic simulator. The current Standalone project uses
	// the Mono scripting backend, where Reflection.Emit/DynamicMethod is supported. If a
	// platform does not support dynamic code (for example IL2CPP), compilation simply
	// declines and the normal deterministic engine remains active.
	public static class CombinationalJitCompiler
	{
		const uint DisconnectedState = 0xFFFF0000u;
		const uint SingleBitMask = PinState.SingleBitMask;
		const int NodesPerNativeMethod = 256;
		const int MinPrimitiveNodeCount = 3;

		internal delegate void NativeBlock(uint[] scratch);
		internal delegate void NativeOutputWriter(uint[] scratch, uint[] outputs);

		sealed class ProgramHolder
		{
			public readonly CompiledCombinationalProgram Program;
			public ProgramHolder(CompiledCombinationalProgram program) => Program = program;
		}

		static readonly object programCacheLock = new();
		static ConditionalWeakTable<ChipDescription, ProgramHolder> programs = new();

		// False where the platform cannot generate code at run time and programs are interpreted
		// instead: known up front for IL2CPP builds (Android, WebGL), otherwise found out when
		// creating a DynamicMethod fails.
#if ENABLE_IL2CPP && !UNITY_EDITOR
		public static bool DynamicCodeAvailable { get; private set; } = false;
#else
		public static bool DynamicCodeAvailable { get; private set; } = true;
#endif
		// Run programs through the interpreter even where code can be generated (tests).
		internal static bool ForceInterpreter;
		public static bool Interpreting => ForceInterpreter || !DynamicCodeAvailable;
		public static string LastFailureReason { get; private set; } = string.Empty;

		internal static void NotifyDescriptionsChanged()
		{
			lock (programCacheLock)
			{
				programs = new ConditionalWeakTable<ChipDescription, ProgramHolder>();
			}
		}

		internal static void Attach(SimChip simChip, ChipDescription description, ChipLibrary library)
		{
			if (simChip == null) return;
			simChip.CompiledExecutor = null;

			if (description == null ||
			    library == null ||
			    description.ChipType != ChipType.Custom)
			{
				return;
			}

			// Reuse the exact same safety analysis as the LUT cache. This guarantees that
			// only pure, acyclic, single-driver logic is collapsed into a native block.
			ChipCacheAnalysis analysis = CombinationalChipCacheManager.Analyze(description, library);
			if (!analysis.CanCache) return;

			CompiledCombinationalProgram program = GetOrCompileProgram(simChip, description);
			if (program == null) return;

			simChip.CompiledExecutor = new CompiledChipExecutor(program);
		}

		// Compiles a private program for code that evaluates one chip over many input
		// combinations (FULL LUT builds, truth tables), where it replaces the much slower
		// recursive gate evaluation. The chip must already have passed the LUT cache analysis.
		// Null when the chip or platform is not supported; callers then evaluate the gates.
		internal static CompiledCombinationalProgram TryCompileStandalone(SimChip root, string chipName)
		{
			try
			{
				return CompileProgram(root, chipName);
			}
			catch (Exception)
			{
				return null;
			}
		}

		static CompiledCombinationalProgram GetOrCompileProgram(SimChip representative, ChipDescription description)
		{
			lock (programCacheLock)
			{
				if (programs.TryGetValue(description, out ProgramHolder holder))
				{
					return holder.Program;
				}
			}

			CompiledCombinationalProgram program;
			try
			{
				program = CompileProgram(representative, description.Name);
			}
			catch (Exception e)
			{
				// Never make a project unloadable because the optional accelerator rejected
				// an unusual graph. The deterministic engine is the correctness fallback.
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

		static CompiledCombinationalProgram CompileProgram(SimChip root, string chipName)
		{
			if (root == null || root.ChipType != ChipType.Custom) return null;

			Stopwatch timer = Stopwatch.StartNew();

			List<SimPin> localPins = new();
			HashSet<SimPin> localPinSet = new();
			List<SimChip> primitiveChips = new();
			CollectLocalGraph(root, localPins, localPinSet, primitiveChips);

			// Terminus chips are sinks only; there is nothing to execute for them.
			primitiveChips.RemoveAll(c => c.OutputPins.Length == 0);
			if (primitiveChips.Count < MinPrimitiveNodeCount) return null;

			Dictionary<SimPin, SimPin> incomingSource = BuildIncomingSourceMap(localPins, localPinSet);
			Dictionary<SimPin, int> rootInputSlots = new();
			for (int i = 0; i < root.InputPins.Length; i++) rootInputSlots[root.InputPins[i]] = i;

			Dictionary<SimChip, int> nodeIndexByChip = new();
			for (int i = 0; i < primitiveChips.Count; i++) nodeIndexByChip.Add(primitiveChips[i], i);

			// Every primitive output receives one scratch slot. Root inputs occupy the first
			// slots so Evaluate() can copy live pin states into a compact contiguous array.
			Dictionary<SimPin, SignalRef> primitiveOutputSignals = new();
			int nextScratchSlot = root.InputPins.Length;
			for (int nodeIndex = 0; nodeIndex < primitiveChips.Count; nodeIndex++)
			{
				SimChip chip = primitiveChips[nodeIndex];
				for (int outputIndex = 0; outputIndex < chip.OutputPins.Length; outputIndex++)
				{
					primitiveOutputSignals.Add(
						chip.OutputPins[outputIndex],
						SignalRef.FromSlot(nextScratchSlot++, nodeIndex));
				}
			}

			SignalResolver resolver = new(root, incomingSource, rootInputSlots, primitiveOutputSignals);
			CompiledNode[] nodes = new CompiledNode[primitiveChips.Count];
			List<int>[] outgoing = new List<int>[primitiveChips.Count];
			int[] indegree = new int[primitiveChips.Count];

			for (int nodeIndex = 0; nodeIndex < primitiveChips.Count; nodeIndex++)
			{
				SimChip chip = primitiveChips[nodeIndex];
				if (!IsSupportedPrimitive(chip.ChipType)) return null;

				SignalRef[] inputs = new SignalRef[chip.InputPins.Length];
				for (int inputIndex = 0; inputIndex < chip.InputPins.Length; inputIndex++)
				{
					SignalRef signal = resolver.Resolve(chip.InputPins[inputIndex]);
					inputs[inputIndex] = signal;

					int producer = signal.ProducerNode;
					if (producer >= 0 && producer != nodeIndex)
					{
						(outgoing[producer] ??= new List<int>()).Add(nodeIndex);
						indegree[nodeIndex]++;
					}
					else if (producer == nodeIndex)
					{
						return null;
					}
				}

				SignalRef[] outputs = new SignalRef[chip.OutputPins.Length];
				for (int outputIndex = 0; outputIndex < chip.OutputPins.Length; outputIndex++)
				{
					outputs[outputIndex] = primitiveOutputSignals[chip.OutputPins[outputIndex]];
				}

				nodes[nodeIndex] = new CompiledNode(chip.ChipType, inputs, outputs);
			}

			int[] topologicalOrder = TopologicalSort(indegree, outgoing);
			if (topologicalOrder == null || topologicalOrder.Length != nodes.Length) return null;

			// How many gates the longest path from an input to an output passes through.
			int depth = 0;
			int[] nodeDepth = new int[nodes.Length];
			foreach (int nodeIndex in topologicalOrder)
			{
				foreach (SignalRef input in nodes[nodeIndex].Inputs)
				{
					if (input.ProducerNode >= 0) nodeDepth[nodeIndex] = Math.Max(nodeDepth[nodeIndex], nodeDepth[input.ProducerNode]);
				}
				depth = Math.Max(depth, ++nodeDepth[nodeIndex]);
			}

			SignalRef[] rootOutputs = new SignalRef[root.OutputPins.Length];
			for (int i = 0; i < root.OutputPins.Length; i++) rootOutputs[i] = resolver.Resolve(root.OutputPins[i]);

			List<NativeBlock> blocks = new();
			for (int start = 0; start < topologicalOrder.Length; start += NodesPerNativeMethod)
			{
				int count = Math.Min(NodesPerNativeMethod, topologicalOrder.Length - start);
				NativeBlock block = CreateBlock(nodes, topologicalOrder, start, count, chipName, blocks.Count);
				if (block == null) return null;
				blocks.Add(block);
			}

			NativeOutputWriter outputWriter = CreateOutputWriter(rootOutputs, chipName);
			if (outputWriter == null) return null;

			timer.Stop();
			return new CompiledCombinationalProgram(
				blocks.ToArray(),
				outputWriter,
				nextScratchSlot,
				root.InputPins.Length,
				root.OutputPins.Length,
				primitiveChips.Count,
				depth,
				timer.Elapsed.TotalMilliseconds);
		}

		// The chip from the tables of its parts, see PartsProgram. Null when that is no faster
		// than going through its gates.
		internal static PartsProgram BuildParts(SimChip root, int gateCount)
		{
			List<SimPin> pins = new();
			HashSet<SimPin> pinSet = new();
			List<SimChip> parts = new();
			CollectParts(root, true, pins, pinSet, parts);
			parts.RemoveAll(part => part.OutputPins.Length == 0);
			if (parts.TrueForAll(part => part.ChipType != ChipType.Custom)) return null;

			Dictionary<SimPin, int> inputSlots = new();
			foreach (SimPin pin in root.InputPins) inputSlots.Add(pin, inputSlots.Count);
			int slotCount = inputSlots.Count;
			Dictionary<SimPin, SignalRef> producedSignals = new();
			for (int i = 0; i < parts.Count; i++)
			{
				foreach (SimPin output in parts[i].OutputPins) producedSignals.Add(output, SignalRef.FromSlot(slotCount++, i));
			}

			SignalResolver resolver = new(root, BuildIncomingSourceMap(pins, pinSet), inputSlots, producedSignals);
			SignalRef[][] inputs = new SignalRef[parts.Count][];
			for (int i = 0; i < parts.Count; i++) inputs[i] = Array.ConvertAll(parts[i].InputPins, resolver.Resolve);
			SignalRef[] outputs = Array.ConvertAll(root.OutputPins, resolver.Resolve);

			// Only the parts that an output depends on.
			bool[] needed = new bool[parts.Count];
			Stack<int> open = new();
			void Need(SignalRef signal)
			{
				if (signal.ProducerNode < 0 || needed[signal.ProducerNode]) return;
				needed[signal.ProducerNode] = true;
				open.Push(signal.ProducerNode);
			}
			foreach (SignalRef output in outputs) Need(output);
			while (open.Count > 0)
			{
				foreach (SignalRef input in inputs[open.Pop()]) Need(input);
			}

			List<int>[] readers = new List<int>[parts.Count];
			int[] waiting = new int[parts.Count];
			Queue<int> gatesReady = new(), tablesReady = new();
			void Ready(int part) => (parts[part].ChipType == ChipType.Custom ? tablesReady : gatesReady).Enqueue(part);
			for (int i = 0; i < parts.Count; i++)
			{
				if (!needed[i]) continue;
				foreach (SignalRef input in inputs[i])
				{
					if (input.ProducerNode < 0) continue;
					(readers[input.ProducerNode] ??= new List<int>()).Add(i);
					waiting[i]++;
				}
				if (waiting[i] == 0) Ready(i);
			}

			// Tables read slots only, so a constant gets one.
			List<(int slot, uint value)> constants = new();
			int SlotOf(SignalRef signal)
			{
				if (!signal.IsConstant) return signal.Slot;
				constants.Add((slotCount, signal.Constant));
				return slotCount++;
			}

			// As many gates in one go as possible, then every table that is ready.
			PartsProgram.Builder program = new();
			while (gatesReady.Count + tablesReady.Count > 0)
			{
				if (gatesReady.Count > 0)
				{
					GateProgram.Builder gates = new();
					while (gatesReady.Count > 0)
					{
						int part = gatesReady.Dequeue();
						AddNode(gates, new CompiledNode(parts[part].ChipType, inputs[part], Array.ConvertAll(parts[part].OutputPins, pin => producedSignals[pin])));
						Done(part);
					}
					program.AddGates(gates.Build());
				}

				for (int count = tablesReady.Count; count > 0; count--)
				{
					int part = tablesReady.Dequeue();
					uint[] table = parts[part].MemoCache.TableFor(Array.ConvertAll(inputs[part], SlotOf), out int[] wiring);
					if (table == null) return null;
					program.AddTable(table, wiring, Array.ConvertAll(parts[part].OutputPins, pin => producedSignals[pin].Slot));
					Done(part);
				}
			}

			void Done(int part)
			{
				if (readers[part] == null) return;
				foreach (int reader in readers[part])
				{
					if (--waiting[reader] == 0) Ready(reader);
				}
			}

			if (Array.Exists(waiting, count => count > 0) || program.Cost * 4 > gateCount * 3) return null;
			int[] outputSlots = Array.ConvertAll(outputs, SlotOf);
			uint[] startValues = new uint[slotCount];
			foreach ((int slot, uint value) in constants) startValues[slot] = value;
			return program.Build(outputSlots, startValues);
		}

		// The gates of a chip, except for those in chips that have a table.
		static void CollectParts(SimChip chip, bool isRoot, List<SimPin> pins, HashSet<SimPin> pinSet, List<SimChip> parts)
		{
			pins.AddRange(chip.InputPins);
			pins.AddRange(chip.OutputPins);
			pinSet.UnionWith(chip.InputPins);
			pinSet.UnionWith(chip.OutputPins);
			if (chip.ChipType != ChipType.Custom || (!isRoot && chip.MemoCache != null && chip.MemoCache.Ready))
			{
				parts.Add(chip);
				return;
			}
			foreach (SimChip sub in chip.SubChips) CollectParts(sub, false, pins, pinSet, parts);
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
				for (int i = 0; i < chip.SubChips.Length; i++)
				{
					CollectLocalGraph(chip.SubChips[i], pins, pinSet, primitiveChips);
				}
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
							throw new InvalidOperationException("multiple drivers reached JIT compiler");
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

		static int[] TopologicalSort(int[] indegreeSource, List<int>[] outgoing)
		{
			int[] indegree = (int[])indegreeSource.Clone();
			Queue<int> ready = new();
			for (int i = 0; i < indegree.Length; i++)
			{
				if (indegree[i] == 0) ready.Enqueue(i);
			}

			int[] result = new int[indegree.Length];
			int write = 0;
			while (ready.Count > 0)
			{
				int node = ready.Dequeue();
				result[write++] = node;
				List<int> targets = outgoing[node];
				if (targets == null) continue;

				for (int i = 0; i < targets.Count; i++)
				{
					int target = targets[i];
					if (--indegree[target] == 0) ready.Enqueue(target);
				}
			}

			return write == result.Length ? result : null;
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
				ChipType.Bus_1Bit or
				ChipType.Bus_4Bit or
				ChipType.Bus_8Bit or
				ChipType.BusTerminus_1Bit or
				ChipType.BusTerminus_4Bit or
				ChipType.BusTerminus_8Bit;
		}

		// Native code where the platform can generate it, the interpreter everywhere else.
		static NativeBlock CreateBlock(CompiledNode[] nodes, int[] order, int start, int count, string chipName, int blockIndex)
		{
			if (!Interpreting)
			{
				try
				{
					return EmitNativeBlock(nodes, order, start, count, chipName, blockIndex);
				}
				catch (Exception e) when (IsCodeGenerationUnavailable(e))
				{
					DynamicCodeAvailable = false;
				}
			}

			// One array is both read and written, in topological order, like the IL.
			GateProgram.Builder builder = new();
			for (int i = 0; i < count; i++) AddNode(builder, nodes[order[start + i]]);
			GateProgram program = builder.Build();
			return scratch => program.Run(scratch, scratch);
		}

		static NativeOutputWriter CreateOutputWriter(SignalRef[] outputs, string chipName)
		{
			if (!Interpreting)
			{
				try
				{
					return EmitOutputWriter(outputs, chipName);
				}
				catch (Exception e) when (IsCodeGenerationUnavailable(e))
				{
					DynamicCodeAvailable = false;
				}
			}

			int[] slots = new int[outputs.Length];
			uint[] constants = new uint[outputs.Length];
			for (int i = 0; i < outputs.Length; i++)
			{
				slots[i] = outputs[i].IsConstant ? -1 : outputs[i].Slot;
				constants[i] = outputs[i].Constant;
			}

			return (scratch, results) =>
			{
				for (int i = 0; i < slots.Length; i++) results[i] = slots[i] >= 0 ? scratch[slots[i]] : constants[i];
			};
		}

		// The interpreted form of EmitNode: the same operations, see GateProgram.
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

		// True for the errors a platform without run-time code generation (IL2CPP) gives when
		// asked to create a DynamicMethod.
		static bool IsCodeGenerationUnavailable(Exception e) =>
			e is NotSupportedException or MissingMethodException or TypeLoadException or MemberAccessException;

		static NativeBlock EmitNativeBlock(
			CompiledNode[] nodes,
			int[] order,
			int start,
			int count,
			string chipName,
			int blockIndex)
		{
			string safeName = string.IsNullOrWhiteSpace(chipName) ? "Unnamed" : chipName.Replace(' ', '_');
			DynamicMethod method = new(
				$"DLS_JIT_{safeName}_{blockIndex}",
				typeof(void),
				new[] { typeof(uint[]) },
				typeof(CombinationalJitCompiler).Module,
				true);

			ILGenerator il = method.GetILGenerator();
			for (int i = 0; i < count; i++) EmitNode(il, nodes[order[start + i]]);
			il.Emit(OpCodes.Ret);

			return (NativeBlock)method.CreateDelegate(typeof(NativeBlock));
		}

		static NativeOutputWriter EmitOutputWriter(SignalRef[] outputs, string chipName)
		{
			string safeName = string.IsNullOrWhiteSpace(chipName) ? "Unnamed" : chipName.Replace(' ', '_');
			DynamicMethod method = new(
				$"DLS_JIT_{safeName}_Outputs",
				typeof(void),
				new[] { typeof(uint[]), typeof(uint[]) },
				typeof(CombinationalJitCompiler).Module,
				true);

			ILGenerator il = method.GetILGenerator();
			for (int i = 0; i < outputs.Length; i++)
			{
				il.Emit(OpCodes.Ldarg_1);
				EmitInt(il, i);
				EmitLoadSignal(il, outputs[i]);
				il.Emit(OpCodes.Stelem_I4);
			}
			il.Emit(OpCodes.Ret);

			return (NativeOutputWriter)method.CreateDelegate(typeof(NativeOutputWriter));
		}

		static void EmitNode(ILGenerator il, CompiledNode node)
		{
			switch (node.Type)
			{
				case ChipType.Nand:
					EmitStorePrefix(il, node.Outputs[0].Slot);
					EmitLoadSignal(il, node.Inputs[0]);
					EmitLoadSignal(il, node.Inputs[1]);
					il.Emit(OpCodes.And);
					EmitInt(il, 1);
					il.Emit(OpCodes.Xor);
					EmitInt(il, 1);
					il.Emit(OpCodes.And);
					il.Emit(OpCodes.Stelem_I4);
					break;

				case ChipType.TriStateBuffer:
				{
					Label disconnected = il.DefineLabel();
					Label done = il.DefineLabel();

					EmitStorePrefix(il, node.Outputs[0].Slot);
					EmitLoadSignal(il, node.Inputs[1]);
					EmitInt(il, 1);
					il.Emit(OpCodes.And);
					il.Emit(OpCodes.Brfalse, disconnected);
					EmitLoadSignal(il, node.Inputs[0]);
					il.Emit(OpCodes.Br, done);
					il.MarkLabel(disconnected);
					EmitUInt(il, DisconnectedState);
					il.MarkLabel(done);
					il.Emit(OpCodes.Stelem_I4);
					break;
				}

				case ChipType.Split_4To1Bit:
					EmitSplitBits(il, node, new[] { 3, 2, 1, 0 });
					break;

				case ChipType.Split_8To1Bit:
					EmitSplitBits(il, node, new[] { 7, 6, 5, 4, 3, 2, 1, 0 });
					break;

				case ChipType.Merge_1To4Bit:
					EmitMergeSingleBits(il, node, new[] { 3, 2, 1, 0 });
					break;

				case ChipType.Merge_1To8Bit:
					EmitMergeSingleBits(il, node, new[] { 7, 6, 5, 4, 3, 2, 1, 0 });
					break;

				case ChipType.Merge_4To8Bit:
					EmitMerge4To8(il, node);
					break;

				case ChipType.Split_8To4Bit:
					EmitSplit8To4(il, node);
					break;

				case ChipType.Bus_1Bit:
				case ChipType.Bus_4Bit:
				case ChipType.Bus_8Bit:
					EmitStorePrefix(il, node.Outputs[0].Slot);
					EmitLoadSignal(il, node.Inputs[0]);
					il.Emit(OpCodes.Stelem_I4);
					break;

				case ChipType.BusTerminus_1Bit:
				case ChipType.BusTerminus_4Bit:
				case ChipType.BusTerminus_8Bit:
					// Sink-only built-in. No generated operation is required.
					break;

				default:
					throw new NotSupportedException("Unsupported JIT primitive: " + node.Type);
			}
		}

		static void EmitSplitBits(ILGenerator il, CompiledNode node, int[] shifts)
		{
			for (int i = 0; i < shifts.Length; i++)
			{
				EmitStorePrefix(il, node.Outputs[i].Slot);
				EmitLoadSignal(il, node.Inputs[0]);
				if (shifts[i] != 0)
				{
					EmitInt(il, shifts[i]);
					il.Emit(OpCodes.Shr_Un);
				}
				EmitUInt(il, SingleBitMask);
				il.Emit(OpCodes.And);
				il.Emit(OpCodes.Stelem_I4);
			}
		}

		static void EmitMergeSingleBits(ILGenerator il, CompiledNode node, int[] inputIndices)
		{
			EmitStorePrefix(il, node.Outputs[0].Slot);
			for (int bit = 0; bit < inputIndices.Length; bit++)
			{
				EmitLoadSignal(il, node.Inputs[inputIndices[bit]]);
				EmitUInt(il, SingleBitMask);
				il.Emit(OpCodes.And);
				if (bit != 0)
				{
					EmitInt(il, bit);
					il.Emit(OpCodes.Shl);
				}
				if (bit != 0) il.Emit(OpCodes.Or);
			}
			il.Emit(OpCodes.Stelem_I4);
		}

		static void EmitMerge4To8(ILGenerator il, CompiledNode node)
		{
			// Exact equivalent of PinState.Set8BitFrom4BitSources(ref state, input[1], input[0]).
			EmitStorePrefix(il, node.Outputs[0].Slot);

			// bit states
			EmitLoadSignal(il, node.Inputs[1]);
			EmitInt(il, 0xFFFF);
			il.Emit(OpCodes.And);
			EmitLoadSignal(il, node.Inputs[0]);
			EmitInt(il, 0xFFFF);
			il.Emit(OpCodes.And);
			EmitInt(il, 4);
			il.Emit(OpCodes.Shl);
			il.Emit(OpCodes.Or);
			EmitInt(il, 0xFFFF);
			il.Emit(OpCodes.And);

			// tristate flags, moved back to high 16 bits
			EmitLoadSignal(il, node.Inputs[1]);
			EmitInt(il, 16);
			il.Emit(OpCodes.Shr_Un);
			EmitInt(il, 0xF);
			il.Emit(OpCodes.And);
			EmitLoadSignal(il, node.Inputs[0]);
			EmitInt(il, 16);
			il.Emit(OpCodes.Shr_Un);
			EmitInt(il, 0xF);
			il.Emit(OpCodes.And);
			EmitInt(il, 4);
			il.Emit(OpCodes.Shl);
			il.Emit(OpCodes.Or);
			EmitInt(il, 16);
			il.Emit(OpCodes.Shl);
			il.Emit(OpCodes.Or);
			il.Emit(OpCodes.Stelem_I4);
		}

		static void EmitSplit8To4(ILGenerator il, CompiledNode node)
		{
			// output[0] = upper nibble, output[1] = lower nibble (matches the existing engine).
			EmitSplitNibble(il, node.Outputs[0].Slot, node.Inputs[0], 4);
			EmitSplitNibble(il, node.Outputs[1].Slot, node.Inputs[0], 0);
		}

		static void EmitSplitNibble(ILGenerator il, int outputSlot, SignalRef input, int shift)
		{
			EmitStorePrefix(il, outputSlot);

			EmitLoadSignal(il, input);
			if (shift != 0)
			{
				EmitInt(il, shift);
				il.Emit(OpCodes.Shr_Un);
			}
			EmitInt(il, 0xF);
			il.Emit(OpCodes.And);

			EmitLoadSignal(il, input);
			EmitInt(il, 16 + shift);
			il.Emit(OpCodes.Shr_Un);
			EmitInt(il, 0xF);
			il.Emit(OpCodes.And);
			EmitInt(il, 16);
			il.Emit(OpCodes.Shl);
			il.Emit(OpCodes.Or);
			il.Emit(OpCodes.Stelem_I4);
		}

		static void EmitStorePrefix(ILGenerator il, int slot)
		{
			il.Emit(OpCodes.Ldarg_0);
			EmitInt(il, slot);
		}

		static void EmitLoadSignal(ILGenerator il, SignalRef signal)
		{
			if (signal.IsConstant)
			{
				EmitUInt(il, signal.Constant);
				return;
			}

			il.Emit(OpCodes.Ldarg_0);
			EmitInt(il, signal.Slot);
			il.Emit(OpCodes.Ldelem_U4);
		}

		static void EmitUInt(ILGenerator il, uint value) => EmitInt(il, unchecked((int)value));

		static void EmitInt(ILGenerator il, int value)
		{
			switch (value)
			{
				case -1: il.Emit(OpCodes.Ldc_I4_M1); break;
				case 0: il.Emit(OpCodes.Ldc_I4_0); break;
				case 1: il.Emit(OpCodes.Ldc_I4_1); break;
				case 2: il.Emit(OpCodes.Ldc_I4_2); break;
				case 3: il.Emit(OpCodes.Ldc_I4_3); break;
				case 4: il.Emit(OpCodes.Ldc_I4_4); break;
				case 5: il.Emit(OpCodes.Ldc_I4_5); break;
				case 6: il.Emit(OpCodes.Ldc_I4_6); break;
				case 7: il.Emit(OpCodes.Ldc_I4_7); break;
				case 8: il.Emit(OpCodes.Ldc_I4_8); break;
				default:
					if (value >= sbyte.MinValue && value <= sbyte.MaxValue) il.Emit(OpCodes.Ldc_I4_S, (sbyte)value);
					else il.Emit(OpCodes.Ldc_I4, value);
					break;
			}
		}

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

			public CompiledNode(ChipType type, SignalRef[] inputs, SignalRef[] outputs)
			{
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
				if (!active.Add(pin)) throw new InvalidOperationException("signal cycle reached JIT compiler");

				try
				{
					SignalRef result;

					// The root custom-chip inputs are the JIT function arguments. Do not follow
					// an external parent connection even when this instance is nested.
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
						// SimPin initializes every disconnected input to all-tristated.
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

	internal sealed class CompiledCombinationalProgram
	{
		readonly CombinationalJitCompiler.NativeBlock[] blocks;
		readonly CombinationalJitCompiler.NativeOutputWriter outputWriter;

		public readonly int ScratchCount;
		public readonly int InputCount;
		public readonly int OutputCount;
		public readonly int PrimitiveNodeCount;
		public readonly int Depth;
		public readonly double CompileMilliseconds;
		// Null where running the program takes no longer than looking for a result.
		public readonly RecentResults Recent;

		public CompiledCombinationalProgram(
			CombinationalJitCompiler.NativeBlock[] blocks,
			CombinationalJitCompiler.NativeOutputWriter outputWriter,
			int scratchCount,
			int inputCount,
			int outputCount,
			int primitiveNodeCount,
			int depth,
			double compileMilliseconds)
		{
			this.blocks = blocks;
			this.outputWriter = outputWriter;
			ScratchCount = scratchCount;
			InputCount = inputCount;
			OutputCount = outputCount;
			PrimitiveNodeCount = primitiveNodeCount;
			Depth = depth;
			CompileMilliseconds = compileMilliseconds;
			if (CombinationalJitCompiler.Interpreting && primitiveNodeCount >= MinNodesForRecent) Recent = new RecentResults(inputCount, outputCount);
		}

		const int MinNodesForRecent = 32;

		// This chip from the tables its parts have by now, or null. The same for all copies.
		PartsProgram parts;
		int partsGeneration = -1;

		public PartsProgram PartsFor(SimChip chip)
		{
			// Generated code is as fast without.
			if (!CombinationalJitCompiler.Interpreting) return null;
			int generation = CombinationalChipCacheManager.ReadyGeneration;
			if (generation == partsGeneration) return parts;
			partsGeneration = generation;
			parts = CombinationalJitCompiler.BuildParts(chip, PrimitiveNodeCount);
			return parts;
		}

		public void Run(uint[] scratch, uint[] outputs)
		{
			for (int i = 0; i < blocks.Length; i++) blocks[i](scratch);
			outputWriter(scratch, outputs);
		}
	}

	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class CompiledChipExecutor
	{
		readonly CompiledCombinationalProgram program;
		readonly uint[] scratch;
		readonly uint[] outputs;
		PartsProgram parts;
		uint[] partsSlots;

		public bool UsesParts => parts != null;
		public int PrimitiveNodeCount => program.PrimitiveNodeCount;
		public int Depth => program.Depth;
		public double CompileMilliseconds => program.CompileMilliseconds;

		public CompiledChipExecutor(CompiledCombinationalProgram program)
		{
			this.program = program;
			scratch = new uint[program.ScratchCount];
			outputs = new uint[program.OutputCount];
		}

		// Goes over to the tables of the chip's parts, if there are any and that is faster.
		public void PrepareParts(SimChip chip)
		{
			PartsProgram latest = program.PartsFor(chip);
			if (ReferenceEquals(latest, parts)) return;
			parts = latest;
			partsSlots = latest?.CreateSlots();
		}

		public uint[] Evaluate(SimChip chip)
		{
			int count = Math.Min(program.InputCount, chip.InputPins.Length);
			for (int i = 0; i < count; i++) scratch[i] = chip.InputPins[i].State;

			RecentResults recent = program.Recent;
			if (recent == null || !recent.Worthwhile())
			{
				Run(count);
				return outputs;
			}

			if (!recent.TryGet(scratch, outputs, out int entry))
			{
				Run(count);
				recent.Add(entry, scratch, outputs);
			}
			return outputs;
		}

		void Run(int count)
		{
			if (parts != null)
			{
				Array.Copy(scratch, partsSlots, count);
				if (parts.Run(partsSlots, outputs)) return;
			}
			program.Run(scratch, outputs);
		}
	}
}
