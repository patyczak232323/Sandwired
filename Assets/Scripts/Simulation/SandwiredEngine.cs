using System;
using DLS.Description;
using DLS.Game;

namespace DLS.Simulation
{
	/// <summary>
	/// Single public integration point for the Sandwired simulation runtime.
	///
	/// Editor/game code should depend on this type instead of calling the
	/// deterministic solver or the legacy low-level simulator directly.
	/// Runtime implementation details remain free to change behind this API.
	/// </summary>
	public static class SandwiredEngine
	{
		public readonly struct DiagnosticsSnapshot
		{
			public readonly int SimulationFrame;
			public readonly int DeltaCycles;
			public readonly int GateEvaluations;
			public readonly int SignalPropagations;
			public readonly int TargetResolutions;
			public readonly int CacheHits;
			public readonly int CacheMisses;
			public readonly int JitHits;
			public readonly int FeedbackJitHits;
			public readonly int FeedbackJitSweeps;
			public readonly int FeedbackJitFallbacks;
			public readonly bool SettleConverged;
			public readonly string NonConvergenceDetails;

			internal DiagnosticsSnapshot(
				int simulationFrame,
				int deltaCycles,
				int gateEvaluations,
				int signalPropagations,
				int targetResolutions,
				int cacheHits,
				int cacheMisses,
				int jitHits,
				int feedbackJitHits,
				int feedbackJitSweeps,
				int feedbackJitFallbacks,
				bool settleConverged,
				string nonConvergenceDetails)
			{
				SimulationFrame = simulationFrame;
				DeltaCycles = deltaCycles;
				GateEvaluations = gateEvaluations;
				SignalPropagations = signalPropagations;
				TargetResolutions = targetResolutions;
				CacheHits = cacheHits;
				CacheMisses = cacheMisses;
				JitHits = jitHits;
				FeedbackJitHits = feedbackJitHits;
				FeedbackJitSweeps = feedbackJitSweeps;
				FeedbackJitFallbacks = feedbackJitFallbacks;
				SettleConverged = settleConverged;
				NonConvergenceDetails = nonConvergenceDetails ?? string.Empty;
			}
		}

		public static int SimulationFrame => Simulator.simulationFrame;

		public static int StepsPerClockTransition
		{
			get => Simulator.stepsPerClockTransition;
			set => Simulator.stepsPerClockTransition = value;
		}

		public static DiagnosticsSnapshot Diagnostics =>
			new(
				Simulator.simulationFrame,
				DeterministicSimulator.LastDeltaCycles,
				DeterministicSimulator.LastGateEvaluations,
				DeterministicSimulator.LastSignalPropagations,
				DeterministicSimulator.LastTargetResolutions,
				DeterministicSimulator.LastCacheHits,
				DeterministicSimulator.LastCacheMisses,
				DeterministicSimulator.LastJitHits,
				DeterministicSimulator.LastFeedbackJitHits,
				DeterministicSimulator.LastFeedbackJitSweeps,
				DeterministicSimulator.LastFeedbackJitFallbacks,
				DeterministicSimulator.LastSettleConverged,
				DeterministicSimulator.LastNonConvergenceDetails);

		public static void RunStep(SimChip root, DevPinInstance[] inputPins, SimAudio audioState)
		{
			if (GpuSimulator.TryRunSteps(root, inputPins, audioState, 1)) return;
			DeterministicSimulator.RunSimulationStep(root, inputPins, audioState);
		}

		// Runs up to maxSteps steps and returns how many. On the GPU many steps in one go are
		// much faster than one by one; they all see the same inputs and keys. Otherwise one step.
		public static int RunSteps(SimChip root, DevPinInstance[] inputPins, SimAudio audioState, int maxSteps)
		{
			bool measure = GpuSimulator.Mode == GpuMode.Auto && GpuSimulator.SelectedDevice.Length > 0 && !EngineChooser.Decided;
			long start = measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

			bool together = maxSteps > 1 && GpuSimulator.IsRunning(root) && !GpuSimulator.PinsAreWatched;
			int steps = together ? maxSteps : 1;
			if (!GpuSimulator.IsRunning(root) || !GpuSimulator.TryRunSteps(root, inputPins, audioState, steps))
			{
				RunStep(root, inputPins, audioState);
				steps = 1;
			}

			if (measure)
			{
				double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
				EngineChooser.Measured(GpuSimulator.IsRunning(root), steps, ms);
			}

			return steps;
		}

		public static void EnsureInitialized(SimChip root, DevPinInstance[] inputPins, SimAudio audioState)
		{
			if (GpuSimulator.IsRunning(root)) return;
			DeterministicSimulator.EnsureInitialized(root, inputPins, audioState);
		}

		// Whether closed chips with memory run without simulating each of their gates
		// (StateShortcut). The results are the same; only the speed differs.
		public static bool SkipHiddenGates
		{
			get => StateShortcut.Enabled;
			set => StateShortcut.Enabled = value;
		}

		public static void NotifyPortNumbersChanged() => DeterministicSimulator.PortNumbersChanged = true;

		public static void SetInspectionChip(SimChip chip) =>
			DeterministicSimulator.SetInspectionChip(chip);

		// Call on the simulation thread before reading pins or displays. Does nothing unless the
		// circuit is being simulated on the GPU.
		public static void SynchronizePins()
		{
			try
			{
				GpuSimulator.SynchronizePins();
			}
			catch (Exception)
			{
				GpuSimulator.Release();
			}
		}

		public static void UpdatePaused() =>
			DeterministicSimulator.UpdateInPausedState();

		public static void UpdateKeyboardInputFromMainThread() =>
			Simulator.UpdateKeyboardInputFromMainThread();

		public static bool RandomBool() => Simulator.RandomBool();

		public static SimChip BuildChip(ChipDescription description, ChipLibrary library)
		{
			SimChip chip = Simulator.BuildSimChip(description, library);
			AfterBuild(chip, description, library);
			return chip;
		}

		public static SimChip BuildChip(
			ChipDescription description,
			ChipLibrary library,
			int subChipId,
			uint[] internalState)
		{
			SimChip chip = Simulator.BuildSimChip(description, library, subChipId, internalState);
			AfterBuild(chip, description, library);
			return chip;
		}

		public static void AddPin(SimChip chip, int pinId, bool isInput) =>
			Simulator.AddPin(chip, pinId, isInput);

		public static void RemovePin(SimChip chip, int pinId) =>
			Simulator.RemovePin(chip, pinId);

		public static void AddSubChip(
			SimChip chip,
			ChipDescription description,
			ChipLibrary library,
			int subChipId,
			uint[] internalState) =>
			Simulator.AddSubChip(chip, description, library, subChipId, internalState);

		public static void RemoveSubChip(SimChip chip, int id) =>
			Simulator.RemoveSubChip(chip, id);

		public static void AddConnection(SimChip chip, PinAddress source, PinAddress target) =>
			Simulator.AddConnection(chip, source, target);

		public static void RemoveConnection(SimChip chip, PinAddress source, PinAddress target) =>
			Simulator.RemoveConnection(chip, source, target);

		public static void ApplyPendingModifications()
		{
			if (!Simulator.HasPendingModifications) return;

			// The edit must not be undone by what the GPU thinks the circuit's state is.
			GpuSimulator.Release();
			GpuSimulator.ForgetFailure();
			if (Simulator.ApplyModifications())
			{
				DeterministicSimulator.InvalidateTopology();
			}
		}

		public static void Reset()
		{
			GpuSimulator.Release();
			GpuSimulator.ForgetFailure();
			EngineChooser.Reset();
			Simulator.Reset();
			DeterministicSimulator.Reset();
		}

		internal static void InvalidateTopology() =>
			DeterministicSimulator.InvalidateTopology();

		internal static void MaterializeStateForSnapshot(SimChip root)
		{
			SynchronizePins();
			DeterministicSimulator.MaterializeStateForSnapshot(root);
		}

		internal static void PrepareForSnapshotRestore(SimChip root)
		{
			GpuSimulator.Release();
			DeterministicSimulator.PrepareForSnapshotRestore(root);
		}

		internal static void RestoreSimulationFrame(int frame) =>
			Simulator.simulationFrame = frame;

		static void AfterBuild(SimChip chip, ChipDescription description, ChipLibrary library)
		{
			DeterministicSimulator.RegisterDiagnosticPaths(chip, description, library);
			DeterministicSimulator.InvalidateTopology();
		}
	}
}
