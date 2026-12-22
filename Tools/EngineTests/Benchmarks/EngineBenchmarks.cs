using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using DLS.Tests;
using Newtonsoft.Json;
using NUnit.Framework;

namespace DLS.Benchmarks
{
	// Engine throughput on fixed workloads, through each execution path.
	//
	// Wall-clock speed depends on the machine, so it is only reported. Regressions are
	// caught with work counters (gate evaluations and signal propagations per step), which
	// do not depend on the machine: if an accelerator stops engaging or the scheduler
	// starts doing redundant work, they jump. Limits live in benchmark-baseline.json.
	[TestFixture, Category("Benchmark"), NonParallelizable]
	public class EngineBenchmarks
	{
		static string HarnessDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
		static string BaselinePath => Path.Combine(HarnessDirectory, "benchmark-baseline.json");
		static string ResultsPath => Path.Combine(HarnessDirectory, "benchmark-results.json");

		// Allowed growth of a work counter over its baseline before the benchmark fails.
		const double WorkTolerance = 1.25;

		static readonly List<Measurement> results = new();

		sealed class Measurement
		{
			public string Name;
			public int Steps;
			public double StepsPerSecond;
			public double GateEvaluationsPerStep;
			public double SignalPropagationsPerStep;
		}

		sealed class Baseline
		{
			[JsonProperty("_comment")] public string Comment;
			public Dictionary<string, double> MaxGateEvaluationsPerStep = new();
			public Dictionary<string, double> MaxSignalPropagationsPerStep = new();
		}

		ChipLibrary library;

		[SetUp]
		public void SetUp() => library = TestLibrary.Create();

		[TearDown]
		public void TearDown() => SandwiredEngine.Reset();

		[OneTimeTearDown]
		public void WriteReport()
		{
			if (results.Count == 0) return;

			File.WriteAllText(ResultsPath, JsonConvert.SerializeObject(results, Formatting.Indented));

			StringBuilder md = new();
			md.AppendLine("### Engine benchmarks");
			md.AppendLine();
			md.AppendLine("| Workload | Steps/s | Gate evals/step | Propagations/step |");
			md.AppendLine("| --- | ---: | ---: | ---: |");
			foreach (Measurement m in results)
			{
				md.AppendLine($"| {m.Name} | {m.StepsPerSecond.ToString("N0", CultureInfo.InvariantCulture)} | {m.GateEvaluationsPerStep:F1} | {m.SignalPropagationsPerStep:F1} |");
			}

			TestContext.Progress.WriteLine(md.ToString());
			string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
			if (!string.IsNullOrEmpty(summary)) File.AppendAllText(summary, md + Environment.NewLine);
		}

		[Test]
		public void Cpu4CounterProgram()
		{
			Load("DffBit");
			Load("Reg4");
			ChipDescription cpu = Load("Cpu4");

			// LDI 0; loop: INC; OUT; JMP loop. OUT_PORT counts up forever.
			uint[] rom = new uint[256];
			rom[0] = 0x0010;
			rom[1] = 0x00B0;
			rom[2] = 0x00E0;
			rom[3] = 0x0071;
			string romName = ChipTypeHelper.GetName(ChipType.Rom_256x16);
			cpu.SubChips[Array.FindIndex(cpu.SubChips, s => ChipDescription.NameMatch(s.Name, romName))].InternalData = rom;

			foreach (EnginePath path in new[] { EnginePath.Reference, EnginePath.FeedbackJit })
			{
				TestCircuit c = new(cpu, library, EnginePaths.Force(path));
				c.Set("RESET", 1);
				c.Tick();
				c.Set("RESET", 0);
				for (int i = 0; i < 30; i++) c.Tick();

				const int cycles = 600;
				Measure($"CPU4 counter ({path})", c, () =>
				{
					for (int i = 0; i < cycles; i++) c.Tick();
				});

				// Each loop iteration is three instructions, so the counter must keep advancing.
				uint before = c.Get("OUT_PORT");
				for (int i = 0; i < 3; i++) c.Tick();
				Assert.AreEqual((before + 1) & 15, c.Get("OUT_PORT"), $"CPU4 stopped counting on the {path} path");
				SandwiredEngine.Reset();
			}
		}

		// The example projects as Sandwired ships them, on the three ways a platform can run them:
		// LUT only (no run-time code: IL2CPP builds before the interpreter existed), the gate
		// program interpreter (IL2CPP builds now: Android, WebGL) and generated code (desktop).
		[TestCase("Basics", 12000)]
		[TestCase("Clock", 12000)]
		[TestCase("Computer", 6000)]
		[TestCase("Z80", 1000)]
		public void BundledProject(string project, int steps)
		{
			string folder = Path.Combine(UnityEngine.Application.dataPath, "Resources", "BundledProjects", project);
			string startChip = Serializer.DeserializeProjectDescription(File.ReadAllText(Path.Combine(folder, "ProjectDescription.json"))).StartupChipName;

			foreach (string mode in new[] { "LUT only", "Interpreted", "Native" })
			{
				bool interpret = mode == "Interpreted";
				CombinationalJitCompiler.ForceInterpreter = interpret;
				CombinationalJitCompiler.NotifyDescriptionsChanged();
				FeedbackJitCompiler.NotifyDescriptionsChanged();
				try
				{
					ChipDescription[] chips = Directory.GetFiles(Path.Combine(folder, "Chips"), "*.json").OrderBy(f => f)
						.Select(f => Serializer.DeserializeChipDescription(File.ReadAllText(f))).ToArray();
					ChipLibrary projectLibrary = TestLibrary.Create(chips);
					ChipDescription root = chips.Single(c => c.Name == startChip);
					TestCircuit c = new(root, projectLibrary, mode == "LUT only" ? EnginePaths.Force(EnginePath.FullLut) : null);
					SandwiredEngine.StepsPerClockTransition = 1;
					bool clockInput = root.InputPins.Any(p => p.Name == "CLK");
					void Run(int count)
					{
						if (clockInput) for (int i = 0; i < count / 2; i++) c.Tick();
						else c.Step(count);
					}

					Run(500);
					Measure($"{project} ({mode})", c, () => Run(steps));
				}
				finally
				{
					CombinationalJitCompiler.ForceInterpreter = EngineSetup.InterpreterForced;
					CombinationalJitCompiler.NotifyDescriptionsChanged();
					FeedbackJitCompiler.NotifyDescriptionsChanged();
					SandwiredEngine.Reset();
				}
			}
		}

		[Test]
		public void AluRandomInputs()
		{
			Load("Alu8");
			ChipDescription harness = Load("Alu8Harness");

			foreach (EnginePath path in new[] { EnginePath.Reference, EnginePath.NativeJit })
			{
				TestCircuit c = new(harness, library, EnginePaths.Force(path));
				Random random = new(42);
				const int steps = 4000;
				Measure($"ALU8 random inputs ({path})", c, () =>
				{
					for (int i = 0; i < steps; i++)
					{
						c.Set("A", (uint)random.Next(256));
						c.Set("B", (uint)random.Next(256));
						c.Set("OP0", (uint)random.Next(2));
						c.Set("OP1", (uint)random.Next(2));
						c.Step();
					}
				});
				SandwiredEngine.Reset();
			}
		}

		void Measure(string name, TestCircuit circuit, Action run)
		{
			long gatesBefore = circuit.TotalGateEvaluations;
			long propagationsBefore = circuit.TotalSignalPropagations;
			int stepsBefore = circuit.TotalSteps;
			Stopwatch timer = Stopwatch.StartNew();
			run();
			timer.Stop();

			int measuredSteps = Math.Max(1, circuit.TotalSteps - stepsBefore);
			long gates = circuit.TotalGateEvaluations - gatesBefore;
			long propagations = circuit.TotalSignalPropagations - propagationsBefore;
			Measurement m = new()
			{
				Name = name,
				Steps = measuredSteps,
				StepsPerSecond = measuredSteps / timer.Elapsed.TotalSeconds,
				GateEvaluationsPerStep = gates / (double)measuredSteps,
				SignalPropagationsPerStep = propagations / (double)measuredSteps
			};
			results.Add(m);
			CheckBaseline(m);
		}

		static void CheckBaseline(Measurement m)
		{
			if (!File.Exists(BaselinePath)) return;
			Baseline baseline = JsonConvert.DeserializeObject<Baseline>(File.ReadAllText(BaselinePath));

			if (baseline.MaxGateEvaluationsPerStep.TryGetValue(m.Name, out double gates))
			{
				Assert.LessOrEqual(m.GateEvaluationsPerStep, gates * WorkTolerance, $"{m.Name}: gate evaluations per step regressed (baseline {gates:F1})");
			}

			if (baseline.MaxSignalPropagationsPerStep.TryGetValue(m.Name, out double propagations))
			{
				Assert.LessOrEqual(m.SignalPropagationsPerStep, propagations * WorkTolerance, $"{m.Name}: signal propagations per step regressed (baseline {propagations:F1})");
			}
		}

		ChipDescription Load(string fileName) => SavedChips.Load(fileName, library);
	}
}
