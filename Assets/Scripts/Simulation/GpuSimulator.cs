using System;
using System.Collections.Generic;
using DLS.Description;
using DLS.Game;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// When the graphics card simulates.
	public enum GpuMode
	{
		EveryGate = 1, // always
		Auto = 2 // only circuits that it is faster for
	}

	// Experimental: runs the simulation on a graphics card (Settings > Simulation), through
	// Vulkan so that NVIDIA, AMD and Intel cards all work.
	//
	// DeterministicSimulator still powers a circuit on and settles it after every edit. Once it
	// has run a step, the whole circuit is flattened to gates (GpuNetlist) and the graphics
	// card simulates it from there. While it does, the card holds the state of every signal;
	// SynchronizePins copies it back to the SimPins when something wants to look at them, and
	// Release hands the circuit back to DeterministicSimulator. Anything the card cannot do,
	// and any error, ends in Release, so the simulation always goes on.
	//
	// Everything but Devices, SelectedDevice and Status is used from the simulation thread only.
	[Il2CppEagerStaticClassConstruction]
	public static class GpuSimulator
	{
		static volatile string selectedDevice = string.Empty;
		static volatile string status = string.Empty;
		static volatile GpuMode mode = GpuMode.EveryGate;

		static SimChip root;
		static GpuNetlist netlist;
		static GpuSweepEngine engine;
		static string engineDevice;
		// Stays set until the selection or the circuit changes, so a failure is not retried on every step.
		static string failedDevice;
		static SimChip failedRoot;

		static bool evaluateAll;
		static bool pinsAreCurrent;

		static uint[] values; // the last copy of the signals
		static uint[] newValues;
		static uint[] sequentialMemory;
		static uint[] changes;
		static int changeCount;
		static uint[] sourceValues;
		static uint[] pulseWidths;
		static uint[][] romContents;
		static DevPinInstance[] boundInputs;
		static DevPinInstance[] boundInputsCopy;
		static int[] inputSlots;
		static uint[] inputValues;

		// The GPUs that can simulate, fastest first. The first call loads the graphics drivers
		// and can take a moment.
		public static string[] Devices
		{
			get
			{
				VulkanCompute.Device[] devices = VulkanCompute.Devices;
				string[] names = new string[devices.Length];
				for (int i = 0; i < names.Length; i++) names[i] = devices[i].Name;
				return names;
			}
		}

		// Why Devices is empty, in a few words.
		public static string NoDeviceReason => VulkanCompute.Problem;

		// The name of the device to simulate on; empty for the processor.
		public static string SelectedDevice
		{
			get => selectedDevice;
			set => selectedDevice = value ?? string.Empty;
		}

		public static GpuMode Mode
		{
			get => mode;
			set => mode = value;
		}

		// For people: what is simulating now, or why the chosen device is not.
		public static string Status => status.Length > 0 ? status : "CPU";

		public static bool IsRunningOnGpu => engine != null;

		public static int GateCount => netlist?.OpCount ?? 0;

		internal static bool IsRunning(SimChip chip) => engine != null && chip != null && ReferenceEquals(chip, root);

		// Something looks at pins after every single step.
		internal static bool PinsAreWatched => SimulationWaveformRecorder.HasProbes || SimulationBreakpoints.Count > 0 || SimulationBenchmark.Active || SimulationProfiler.Enabled;

		internal static int LastDeltaCycles { get; private set; }
		internal static int LastGateEvaluations { get; private set; }
		internal static bool LastSettleConverged { get; private set; } = true;

		// Runs steps, which all see the same inputs and keys, if the graphics card is chosen and
		// can simulate this circuit.
		internal static bool TryRunSteps(SimChip chip, DevPinInstance[] inputPins, SimAudio audio, int steps)
		{
			string device = selectedDevice;
			if (device.Length > 0 && mode == GpuMode.Auto && chip != null && !EngineChooser.UseGpu(chip)) device = string.Empty;
			if (engine != null && (device != engineDevice || !ReferenceEquals(chip, root) || SimulationReplayRecorder.Enabled)) Release();

			if (device.Length == 0)
			{
				if (status.Length > 0) status = string.Empty;
				if (selectedDevice.Length == 0) failedDevice = null;
				return false;
			}

			// Recordings start from and compare with the pins on every step.
			if (chip == null || SimulationReplayRecorder.Enabled) return false;
			if (engine == null && !TryTakeOver(chip, device, inputPins, audio)) return false;

			try
			{
				RunSteps(inputPins ?? Array.Empty<DevPinInstance>(), audio, steps);
				return true;
			}
			catch (Exception e)
			{
				Fail(chip, device, e.Message);
				return false;
			}
		}

		static void Fail(SimChip chip, string device, string reason)
		{
			Release();
			failedDevice = device;
			failedRoot = chip;
			status = "CPU (GPU: " + reason + ")";
		}

		static bool TryTakeOver(SimChip chip, string device, DevPinInstance[] inputPins, SimAudio audio)
		{
			if (failedDevice == device && ReferenceEquals(failedRoot, chip)) return false;

			VulkanCompute.Device found = Array.Find(VulkanCompute.Devices, d => d.Name == device);
			if (found == null)
			{
				Fail(chip, device, "device not found");
				return false;
			}

			DeterministicSimulator.EnsureInitialized(chip, inputPins, audio);
			if (!DeterministicSimulator.TryHandOver(chip)) return false;

			try
			{
				Start(chip, found);
				status = found.Name;
				return true;
			}
			catch (Exception e)
			{
				Fail(chip, device, e.Message);
				return false;
			}
		}

		static void Start(SimChip chip, VulkanCompute.Device device)
		{
			netlist = new GpuNetlist(chip);
			if (netlist.OpCount == 0) throw new NotSupportedException("the circuit has no gates");

			values = netlist.InitialValues.ToArray();
			newValues = new uint[values.Length];
			sequentialMemory = new uint[Math.Max(1, netlist.SequentialMemoryLength)];
			int maxChanges = Math.Max(1, netlist.Sources.Count + netlist.RootInputs.Count);
			changes = new uint[maxChanges * 2];
			sourceValues = new uint[netlist.Sources.Count];
			for (int i = 0; i < sourceValues.Length; i++) sourceValues[i] = values[netlist.Sources[i].slot];
			pulseWidths = new uint[netlist.SequentialChips.Count];
			for (int i = 0; i < pulseWidths.Length; i++) pulseWidths[i] = PulseWidth(i);
			romContents = new uint[netlist.Roms.Count][];
			for (int i = 0; i < romContents.Length; i++) romContents[i] = (uint[])netlist.Roms[i].chip.InternalState.Clone();

			engine = new GpuSweepEngine(netlist, device, maxChanges);
			engineDevice = device.Name;
			root = chip;

			boundInputs = null;
			evaluateAll = true;
			pinsAreCurrent = true;
		}

		static uint PulseWidth(int sequentialChip)
		{
			SimChip chip = netlist.SequentialChips[sequentialChip].chip;
			return chip.ChipType == ChipType.Pulse ? chip.InternalState[0] : 0;
		}

		static void RunSteps(DevPinInstance[] inputPins, SimAudio audio, int steps)
		{
			DeterministicSimulator.BeginExternalStep(audio);

			changeCount = 0;
			ApplyInputs(inputPins);
			UpdateKeys();
			UploadEditedMemory();
			engine.Run(changes, changeCount, evaluateAll, Simulator.simulationFrame + 1, steps, Simulator.stepsPerClockTransition);
			uint[] result = engine.Result;
			Simulator.simulationFrame += steps;

			evaluateAll = false;
			pinsAreCurrent = false;
			LastSettleConverged = result[0] != 0;
			LastDeltaCycles = (int)result[1] / steps;
			LastGateEvaluations = (int)result[2] / steps; // signals that changed

			if (audio != null)
			{
				for (int i = 0; i < netlist.Buzzers.Count; i++)
				{
					int at = GpuSweepEngine.ResultWords + i * 2;
					audio.RegisterNote((int)(result[at] & 0xFF), PinState.GetBitStates(result[at + 1]));
				}
			}

			if (PinsAreWatched) SynchronizePins();
			DeterministicSimulator.EndExternalStep(LastDeltaCycles, LastGateEvaluations, LastSettleConverged);
		}

		static void AddChange(int slot, uint value)
		{
			changes[changeCount * 2] = (uint)slot;
			changes[changeCount * 2 + 1] = value;
			changeCount++;
		}

		static void ApplyInputs(DevPinInstance[] inputPins)
		{
			bool bound = ReferenceEquals(boundInputs, inputPins);
			for (int i = 0; bound && i < inputPins.Length; i++) bound = ReferenceEquals(boundInputsCopy[i], inputPins[i]);

			if (!bound)
			{
				// What the card holds for the inputs is only known after reading it back.
				SynchronizePins();
				boundInputs = inputPins;
				boundInputsCopy = (DevPinInstance[])inputPins.Clone();
				inputSlots = new int[inputPins.Length];
				inputValues = new uint[inputPins.Length];
				HashSet<int> used = new();
				for (int i = 0; i < inputPins.Length; i++)
				{
					inputSlots[i] = -1;
					if (inputPins[i]?.Pin == null) continue;
					foreach (SimPin pin in root.InputPins)
					{
						if (pin.ID != inputPins[i].Pin.Address.PinOwnerID) continue;
						int slot = netlist.RootInputs[pin];
						if (!used.Add(slot)) break;
						inputSlots[i] = slot;
						inputValues[i] = values[slot];
						break;
					}
				}
			}

			for (int i = 0; i < inputPins.Length; i++)
			{
				if (inputPins[i]?.Pin == null) continue;
				uint value = inputPins[i].Pin.PlayerInputState;
				inputPins[i].Pin.State = value;
				if (inputSlots[i] < 0 || inputValues[i] == value) continue;
				inputValues[i] = value;
				AddChange(inputSlots[i], value);
			}
		}

		static void UpdateKeys()
		{
			for (int i = 0; i < sourceValues.Length; i++)
			{
				(SimChip chip, int slot) = netlist.Sources[i];
				if (chip.ChipType == ChipType.Clock) continue; // the graphics card runs the clocks
				bool high = SimKeyboardHelper.KeyIsHeld((char)chip.InternalState[0]);
				uint value = high ? PinState.LogicHigh : PinState.LogicLow;
				if (sourceValues[i] == value) continue;
				sourceValues[i] = value;
				AddChange(slot, value);
			}
		}

		// ROM contents and pulse widths can be edited while the circuit runs.
		static void UploadEditedMemory()
		{
			for (int i = 0; i < pulseWidths.Length; i++)
			{
				uint width = PulseWidth(i);
				if (width == pulseWidths[i]) continue;
				pulseWidths[i] = width;
				engine.WriteMemory(new[] { width }, netlist.SequentialChips[i].offset);
			}

			for (int i = 0; i < romContents.Length; i++)
			{
				uint[] contents = netlist.Roms[i].chip.InternalState;
				if (contents.AsSpan().SequenceEqual(romContents[i])) continue;
				romContents[i] = (uint[])contents.Clone();
				engine.WriteMemory(romContents[i], netlist.Roms[i].offset);
				evaluateAll = true;
			}
		}

		// Copies the state on the graphics card to the circuit's pins and displays.
		internal static void SynchronizePins()
		{
			if (engine == null || pinsAreCurrent) return;

			engine.ReadValues(newValues);
			int[] pinStart = netlist.PinStart;
			SimPin[] pins = netlist.Pins;
			for (int slot = 0; slot < newValues.Length; slot++)
			{
				uint value = newValues[slot];
				if (value == values[slot]) continue;
				for (int i = pinStart[slot]; i < pinStart[slot + 1]; i++) pins[i].State = value;
			}

			(values, newValues) = (newValues, values);

			// The editor colours a wire by the pin that drives it.
			foreach ((SimPin pin, SimPin[] drivers) in netlist.Joined)
			{
				foreach (SimPin driver in drivers)
				{
					if (PinState.GetTristateFlags(driver.State) != 0) continue;
					pin.latestSourceID = driver.ID;
					pin.latestSourceParentChipID = driver.parentChip.ID;
					break;
				}
			}

			if (netlist.SequentialMemoryLength > 0)
			{
				engine.ReadMemory(sequentialMemory, netlist.SequentialMemoryLength);
				foreach ((SimChip chip, int offset) in netlist.SequentialChips)
				{
					// A pulse's first word is its width, which belongs to the editor.
					int skip = chip.ChipType == ChipType.Pulse ? 1 : 0;
					Array.Copy(sequentialMemory, offset + skip, chip.InternalState, skip, chip.InternalState.Length - skip);
				}
			}

			pinsAreCurrent = true;
		}

		// Hands the circuit back to DeterministicSimulator.
		internal static void Release()
		{
			if (engine != null)
			{
				try
				{
					SynchronizePins();
				}
				catch (Exception)
				{
					// The device is gone: the circuit goes on from the last state that was read.
				}

				engine.Dispose();
				DeterministicSimulator.InvalidateTopology();
			}

			engine = null;
			engineDevice = null;
			status = string.Empty;
			netlist = null;
			root = null;
			boundInputs = null;
			LastSettleConverged = true;
		}

		// Called when a circuit is edited or replaced: what failed before may work now.
		internal static void ForgetFailure()
		{
			failedDevice = null;
			failedRoot = null;
		}
	}
}
