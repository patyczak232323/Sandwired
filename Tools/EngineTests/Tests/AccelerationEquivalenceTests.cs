using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;
using UnityEngine;

namespace DLS.Tests
{
	// The LUT and JIT accelerators replace a custom chip's expanded gates with a table or
	// native code. They must be invisible: every path has to produce exactly the outputs
	// of the plain deterministic simulator, step by step.
	//
	// Alu4: Y = OP1 ? (OP0 ? A - B : A + B) : (OP0 ? A xor B : A and B), EQ = (A == B), LT = (A < B).
	// Alu4Variant has the same name and pins but different logic, so its LUT fingerprint differs.
	// The root chip is never collapsed, so a chip under test sits one level down in a harness.
	// Mix3 has 14 input bits: 16384 LUT entries, enough for the build to be split across
	// threads on a machine with four or more cores.
	public class AccelerationEquivalenceTests
	{
		static readonly string[] AluInputs = { "A", "B", "OP0", "OP1" };
		static readonly string[] AluOutputs = { "Y", "EQ", "LT" };
		static readonly string[] Reg4Inputs = { "D", "WE", "CLK", "RESET" };
		static readonly string[] Reg4Outputs = { "Q" };
		const int Reg4ResetSteps = 4;

		ChipLibrary library;
		string tempDirectory;

		[SetUp]
		public void SetUp() => library = TestLibrary.Create();

		[TearDown]
		public void TearDown()
		{
			SandwiredEngine.Reset();
			if (tempDirectory != null && Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true);
			tempDirectory = null;
		}

		[Test]
		public void NativeJitMatchesReferenceOnEveryAluInput()
		{
			ChipDescription harness = BuildAluHarness();
			uint[][] stimulus = AluStimulus();

			Trace reference = Run(harness, EnginePath.Reference, AluInputs, AluOutputs, stimulus);
			Trace jit = Run(harness, EnginePath.NativeJit, AluInputs, AluOutputs, stimulus);

			Assert.AreEqual(0, reference.JitHits + reference.CacheHits + reference.FeedbackJitHits, "reference run used an accelerator");
			Assert.Greater(jit.JitHits, 0, "native JIT never evaluated the ALU");
			Assert.AreEqual(0, jit.CacheHits, "LUT was used on the JIT path");
			AssertSameOutputs(reference, jit, AluInputs, AluOutputs, stimulus);
		}

		[Test]
		public void FullLutMatchesReferenceOnEveryAluInput()
		{
			ChipDescription harness = BuildAluHarness();
			uint[][] stimulus = AluStimulus();

			Trace reference = Run(harness, EnginePath.Reference, AluInputs, AluOutputs, stimulus);
			Trace lut = Run(harness, EnginePath.FullLut, AluInputs, AluOutputs, stimulus);

			Assert.Greater(lut.CacheHits, 0, "FULL LUT never evaluated the ALU");
			Assert.AreEqual(0, lut.CacheMisses, "binary inputs fell outside the LUT");
			Assert.AreEqual(0, lut.JitHits, "native JIT was used on the LUT path");
			AssertSameOutputs(reference, lut, AluInputs, AluOutputs, stimulus);
		}

		[Test]
		public void LargeFullLutBuiltOnSeveralThreadsMatchesReference()
		{
			Load("Mix3");
			ChipDescription harness = Load("Mix3Harness");
			string[] inputs = { "A", "B", "C", "OP0", "OP1" };

			System.Random random = new(4321);
			uint[][] stimulus = new uint[3000][];
			for (int i = 0; i < stimulus.Length; i++)
			{
				stimulus[i] = new[] { (uint)random.Next(16), (uint)random.Next(16), (uint)random.Next(16), (uint)random.Next(2), (uint)random.Next(2) };
			}

			Trace reference = Run(harness, EnginePath.Reference, inputs, AluOutputs, stimulus);
			Trace lut = Run(harness, EnginePath.FullLut, inputs, AluOutputs, stimulus);

			Assert.Greater(lut.CacheHits, 0, "FULL LUT never evaluated the chip");
			Assert.AreEqual(0, lut.CacheMisses, "binary inputs fell outside the LUT");
			AssertSameOutputs(reference, lut, inputs, AluOutputs, stimulus);
		}

		[Test]
		public void FeedbackJitMatchesReferenceOnRegisterSequence()
		{
			Load("DffBit");
			Load("Reg4");
			ChipDescription harness = Load("Reg4Harness");
			uint[][] stimulus = Reg4Stimulus(400);

			Trace reference = Run(harness, EnginePath.Reference, Reg4Inputs, Reg4Outputs, stimulus);
			Trace feedback = Run(harness, EnginePath.FeedbackJit, Reg4Inputs, Reg4Outputs, stimulus);

			Assert.AreEqual(0, reference.JitHits + reference.CacheHits + reference.FeedbackJitHits, "reference run used an accelerator");
			Assert.Greater(feedback.FeedbackJitHits, 0, "feedback JIT never evaluated the register");
			Assert.AreEqual(0, feedback.FeedbackJitFallbacks, "feedback JIT fell back to the gate simulator");
			Assert.IsTrue(reference.AllConverged && feedback.AllConverged, "a step did not settle");
			// Power-on deliberately resolves latch races at random, so the register only has a
			// defined value once the initial reset has been clocked in.
			AssertSameOutputs(reference, feedback, Reg4Inputs, Reg4Outputs, stimulus, Reg4ResetSteps);
		}

		[Test]
		public void FingerprintFollowsNestedChipLogic()
		{
			ChipDescription alu = Load("Alu4");
			ChipDescription harness = Load("AluHarness");
			byte[] original = CombinationalChipCacheManager.GetLogicFingerprint(harness, library);

			Load("Alu4Variant");
			CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();
			byte[] changed = CombinationalChipCacheManager.GetLogicFingerprint(harness, library);

			library.NotifyChipSaved(alu, false);
			CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();
			byte[] restored = CombinationalChipCacheManager.GetLogicFingerprint(harness, library);

			Assert.IsFalse(CombinationalChipCacheManager.FingerprintsEqual(original, changed), "parent fingerprint ignored a nested logic change");
			Assert.IsTrue(CombinationalChipCacheManager.FingerprintsEqual(original, restored), "fingerprint is not a pure function of the logic");
		}

		[Test]
		public void PersistentLutIsReusedAndMatchesReference()
		{
			ChipDescription alu = Load("Alu4");
			ChipDescription harness = Load("AluHarness");
			string path = TempCachePath();

			CombinationalChipMemoCache built = BuildPersistentCache(alu, path);
			Assert.IsFalse(built.LoadedFromDisk, "first build cannot come from disk");
			Assert.IsTrue(File.Exists(path), "LUT was not written to disk: " + built.PersistenceMessage);

			CombinationalChipMemoCache loaded = BuildPersistentCache(alu, path);
			Assert.IsTrue(loaded.LoadedFromDisk, "valid LUT file was not reused: " + loaded.PersistenceMessage);

			AssertCacheMatchesReference(harness, loaded);
		}

		[Test]
		public void CorruptLutFileIsRebuilt()
		{
			ChipDescription alu = Load("Alu4");
			ChipDescription harness = Load("AluHarness");
			string path = TempCachePath();
			BuildPersistentCache(alu, path);

			// Drop the last value so the header no longer matches the data length.
			using (FileStream stream = new(path, FileMode.Open, FileAccess.Write))
			{
				stream.SetLength(stream.Length - sizeof(uint));
			}

			CombinationalChipMemoCache rebuilt = BuildPersistentCache(alu, path);
			Assert.IsFalse(rebuilt.LoadedFromDisk, "truncated LUT file was loaded");
			AssertCacheMatchesReference(harness, rebuilt);

			CombinationalChipMemoCache reloaded = BuildPersistentCache(alu, path);
			Assert.IsTrue(reloaded.LoadedFromDisk, "rebuilt LUT was not saved back: " + reloaded.PersistenceMessage);
		}

		[Test]
		public void StaleLutFileIsNotUsedAfterLogicChange()
		{
			ChipDescription original = Load("Alu4");
			string path = TempCachePath();
			BuildPersistentCache(original, path);

			ChipDescription variant = Load("Alu4Variant");
			ChipDescription harness = Load("AluHarness");
			CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();

			CombinationalChipMemoCache rebuilt = BuildPersistentCache(variant, path);
			Assert.IsFalse(rebuilt.LoadedFromDisk, "LUT of the old logic was loaded for the new logic");
			AssertCacheMatchesReference(harness, rebuilt);
		}

		// Chips put together at random from gates, buffers, splits, merges and one another, some of
		// which hand an input straight on. Every input is 0, 1 or disconnected, bit by bit; the
		// table has to give the same outputs as the gates, disconnected ones included.
		[Test]
		public void FullLutMatchesReferenceWithDisconnectedInputs()
		{
			System.Random random = new(2718);
			int hits = 0, misses = 0;
			for (int round = 0; round < 60; round++)
			{
				library = TestLibrary.Create();
				library.NotifyChipSaved(RandomChip("Part", random, null), false);
				library.NotifyChipSaved(RandomChip("Mixed", random, "Part"), false);
				ChipDescription harness = DisconnectingHarness("Mixed");
				CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();

				(uint data, uint enabled)[] stimulus = Enumerable.Range(0, 150).Select(_ => ((uint)random.Next(256), (uint)random.Next(256))).ToArray();
				uint[][] expected = Run(EnginePath.Reference, false);
				uint[][] actual = Run(EnginePath.FullLut, true);
				for (int i = 0; i < stimulus.Length; i++)
				{
					CollectionAssert.AreEqual(expected[i], actual[i], $"chip {round}, step {i}: data {stimulus[i].data:X2}, enabled {stimulus[i].enabled:X2}");
				}

				uint[][] Run(EnginePath path, bool count)
				{
					TestCircuit circuit = new(harness, library, EnginePaths.Force(path));
					return stimulus.Select(x =>
					{
						circuit.Set("DATA", x.data);
						circuit.Set("ENABLED", x.enabled);
						circuit.Step();
						if (count) hits += circuit.Diagnostics.CacheHits;
						if (count) misses += circuit.Diagnostics.CacheMisses;
						return circuit.Root.OutputPins.Select(pin => pin.State).ToArray();
					}).ToArray();
				}
			}

			Assert.Greater(hits, 1000, "chips without a passed on input should use the table");
			Assert.Greater(misses, 100, "chips that pass an input on should not");
		}

		// ---- helpers ----

		// Inputs: 1, 1, 1, 1 and 4 bits; outputs: 1, 1 and 4 bits
		static ChipDescription RandomChip(string name, System.Random random, string part)
		{
			ChipBuilder chip = new(name);
			List<PinAddress> bits = new() { chip.Input("A"), chip.Input("B"), chip.Input("C"), chip.Input("D") };
			List<PinAddress> nibbles = new() { chip.Input("N", PinBitCount.Bit4) };
			PinAddress Bit() => bits[random.Next(bits.Count)];
			PinAddress Nibble() => nibbles[random.Next(nibbles.Count)];

			int parts = random.Next(3, 14);
			for (int i = 0; i < parts; i++)
			{
				switch (random.Next(part == null ? 9 : 10))
				{
					case 0:
					{
						int buffer = chip.Chip(ChipTypeHelper.GetName(ChipType.TriStateBuffer));
						chip.Wire(Bit(), new PinAddress(buffer, 0));
						chip.Wire(Bit(), new PinAddress(buffer, 1));
						bits.Add(new PinAddress(buffer, 2));
						break;
					}
					case 1:
					{
						int split = chip.Chip(ChipTypeHelper.GetName(ChipType.Split_4To1Bit));
						chip.Wire(Nibble(), new PinAddress(split, 0));
						for (int k = 0; k < 4; k++) bits.Add(new PinAddress(split, 1 + k));
						break;
					}
					case 2:
					{
						int merge = chip.Chip(ChipTypeHelper.GetName(ChipType.Merge_1To4Bit));
						for (int k = 0; k < 4; k++) if (random.Next(5) > 0) chip.Wire(Bit(), new PinAddress(merge, k));
						nibbles.Add(new PinAddress(merge, 4));
						break;
					}
					case 9:
					{
						// Pins 1 to 4 and 5 go in, the last three come out.
						int inner = chip.Chip(part);
						for (int k = 1; k <= 4; k++) chip.Wire(Bit(), new PinAddress(inner, k));
						chip.Wire(Nibble(), new PinAddress(inner, 5));
						int first = PartOutputs[part];
						bits.Add(new PinAddress(inner, first));
						bits.Add(new PinAddress(inner, first + 1));
						nibbles.Add(new PinAddress(inner, first + 2));
						break;
					}
					default:
						bits.Add(ChipBuilder.NandOutput(chip.Nand(Bit(), Bit())));
						break;
				}
			}

			PinAddress x = chip.Output("X"), y = chip.Output("Y"), m = chip.Output("M", PinBitCount.Bit4);
			PartOutputs[name] = x.PinOwnerID;
			chip.Wire(Bit(), x);
			chip.Wire(bits[^1], y);
			chip.Wire(nibbles[^1], m);
			return chip.Build();
		}

		// The first output pin of each random chip
		static readonly Dictionary<string, int> PartOutputs = new();

		// DATA reaches the chip through eight buffers, which let the bits of ENABLED through.
		static ChipDescription DisconnectingHarness(string chipName)
		{
			ChipBuilder harness = new("Harness");
			int data = harness.Chip(ChipTypeHelper.GetName(ChipType.Split_8To1Bit)), enabled = harness.Chip(ChipTypeHelper.GetName(ChipType.Split_8To1Bit));
			harness.Wire(harness.Input("DATA", PinBitCount.Bit8), new PinAddress(data, 0));
			harness.Wire(harness.Input("ENABLED", PinBitCount.Bit8), new PinAddress(enabled, 0));
			int chip = harness.Chip(chipName), nibble = harness.Chip(ChipTypeHelper.GetName(ChipType.Merge_1To4Bit));
			for (int i = 0; i < 8; i++)
			{
				int buffer = harness.Chip(ChipTypeHelper.GetName(ChipType.TriStateBuffer));
				harness.Wire(new PinAddress(data, 1 + i), new PinAddress(buffer, 0));
				harness.Wire(new PinAddress(enabled, 1 + i), new PinAddress(buffer, 1));
				harness.Wire(new PinAddress(buffer, 2), i < 4 ? new PinAddress(chip, 1 + i) : new PinAddress(nibble, i - 4));
			}

			harness.Wire(new PinAddress(nibble, 4), new PinAddress(chip, 5));
			int first = PartOutputs[chipName];
			harness.Wire(new PinAddress(chip, first), harness.Output("X"));
			harness.Wire(new PinAddress(chip, first + 1), harness.Output("Y"));
			harness.Wire(new PinAddress(chip, first + 2), harness.Output("M", PinBitCount.Bit4));
			return harness.Build();
		}

		sealed class Trace
		{
			public readonly List<uint[]> Outputs = new();
			public int CacheHits, CacheMisses, JitHits, FeedbackJitHits, FeedbackJitFallbacks;
			public bool AllConverged = true;
		}

		Trace Run(ChipDescription harness, EnginePath path, string[] inputs, string[] outputs, uint[][] stimulus) =>
			Run(harness, EnginePaths.Force(path), inputs, outputs, stimulus);

		Trace Run(ChipDescription harness, Action<SimChip> prepare, string[] inputs, string[] outputs, uint[][] stimulus)
		{
			TestCircuit circuit = new(harness, library, prepare);
			Trace trace = new();

			foreach (uint[] values in stimulus)
			{
				for (int i = 0; i < inputs.Length; i++) circuit.Set(inputs[i], values[i]);
				circuit.Step();

				SandwiredEngine.DiagnosticsSnapshot d = circuit.Diagnostics;
				trace.CacheHits += d.CacheHits;
				trace.CacheMisses += d.CacheMisses;
				trace.JitHits += d.JitHits;
				trace.FeedbackJitHits += d.FeedbackJitHits;
				trace.FeedbackJitFallbacks += d.FeedbackJitFallbacks;
				trace.AllConverged &= d.SettleConverged;
				trace.Outputs.Add(outputs.Select(circuit.Get).ToArray());
			}

			SandwiredEngine.Reset();
			return trace;
		}

		static void AssertSameOutputs(Trace expected, Trace actual, string[] inputs, string[] outputs, uint[][] stimulus, int firstStep = 0)
		{
			for (int step = firstStep; step < stimulus.Length; step++)
			{
				for (int o = 0; o < outputs.Length; o++)
				{
					if (expected.Outputs[step][o] == actual.Outputs[step][o]) continue;

					string inputText = string.Join(" ", inputs.Select((name, i) => $"{name}={stimulus[step][i]}"));
					Assert.Fail($"step {step} ({inputText}): {outputs[o]} expected {expected.Outputs[step][o]} but was {actual.Outputs[step][o]}");
				}
			}
		}

		void AssertCacheMatchesReference(ChipDescription harness, CombinationalChipMemoCache cache)
		{
			uint[][] stimulus = AluStimulus();
			Trace reference = Run(harness, EnginePath.Reference, AluInputs, AluOutputs, stimulus);

			Action<SimChip> useCache = root =>
			{
				EnginePaths.Force(EnginePath.FullLut)(root);
				Array.Find(root.SubChips, c => c.ChipType == ChipType.Custom).MemoCache = cache;
			};

			Trace cached = Run(harness, useCache, AluInputs, AluOutputs, stimulus);
			Assert.Greater(cached.CacheHits, 0, "the given LUT was never evaluated");
			AssertSameOutputs(reference, cached, AluInputs, AluOutputs, stimulus);
		}

		CombinationalChipMemoCache BuildPersistentCache(ChipDescription description, string path)
		{
			ChipCacheAnalysis analysis = CombinationalChipCacheManager.Analyze(description, library);
			Assert.IsTrue(analysis.CanCache, "chip is not cacheable: " + analysis.Reason);

			byte[] fingerprint = CombinationalChipCacheManager.GetLogicFingerprint(description, library);
			CombinationalChipMemoCache cache = new(description, analysis, fingerprint, path);
			cache.EnsureReadyAsync(CombinationalChipCacheManager.CreateBuildSnapshot(description, library));
			EnginePaths.WaitUntilBuilt(cache);
			return cache;
		}

		string TempCachePath()
		{
			tempDirectory ??= Path.Combine(Path.GetTempPath(), "SandwiredLutTests_" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDirectory);
			return Path.Combine(tempDirectory, "Alu4.dlscache");
		}

		ChipDescription BuildAluHarness()
		{
			Load("Alu4");
			return Load("AluHarness");
		}

		ChipDescription Load(string fileName) => SavedChips.Load(fileName, library);

		// Every input combination in counting order, then the same set in a fixed shuffled
		// order so the accelerators also see large jumps between consecutive inputs.
		static uint[][] AluStimulus()
		{
			List<uint[]> vectors = new();
			for (uint i = 0; i < 1024; i++) vectors.Add(new[] { i & 15, (i >> 4) & 15, (i >> 8) & 1, (i >> 9) & 1 });

			System.Random random = new(1234);
			vectors.AddRange(vectors.ToArray().OrderBy(_ => random.Next()));
			return vectors.ToArray();
		}

		// Two clock cycles with RESET held high, then random data and control with a clock
		// that toggles every step.
		static uint[][] Reg4Stimulus(int steps)
		{
			System.Random random = new(5678);
			uint[][] vectors = new uint[steps][];
			for (int i = 0; i < steps; i++)
			{
				uint reset = i < Reg4ResetSteps || random.Next(10) == 0 ? 1u : 0u;
				vectors[i] = new[] { (uint)random.Next(16), (uint)random.Next(2), (uint)(i & 1), reset };
			}

			return vectors;
		}
	}
}
