using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DLS.Description;

namespace DLS.Simulation
{
	// Whether the closed chips of a circuit may answer at once, instead of simulating every gate
	// delay inside them.
	//
	// Answering at once swallows the short pulses that a closed chip gives while its gates
	// settle. That changes nothing as long as nobody can catch them. This class finds out, for
	// each kind of change (the clock rises, the clock falls, a switch is turned), from the wires
	// and the gates of the circuit:
	//
	// - which signals can change at all, meanwhile or for good, starting at what changes now;
	// - for each closed chip with memory that such a signal gets to, whether its latches end up
	//   the same whatever the signal does in between (TimingProof);
	// - that no signal hangs on itself, given what the latches hold (SignalLoops). Then every
	//   signal follows from others that are final, so there is only one state in which the
	//   circuit can come to rest.
	//
	// A signal that switches only once, like a clock behind a few gates, is known to do so, and
	// when. Often the proof needs some facts, such as that a write signal is off. It then holds
	// for all states with the same facts, and checking those is all that the next change takes.
	//
	// If all of that is so, the result is the one that the gates give. If not, or for as long as
	// that is not known, DeterministicSimulator lets the closed chips run gate delay by gate
	// delay. Nothing here knows any chip by name; it works the same for whatever a player builds.
	internal sealed class TimingAnalysis
	{
		public enum Verdict : byte
		{
			// Still being worked out.
			Pending,
			AnyTiming,
			TimingMatters
		}

		// A chip that is evaluated as one: a gate or another built-in one, or a closed chip.
		public struct Unit
		{
			public ChipType Type;
			// Null for a display.
			public CompiledFeedbackProgram Program;
			public int FirstInput;
			public int InputCount;
			public int FirstOutput;
			public int OutputCount;
			// Evaluated as one, else gate by gate.
			public bool Closed;
		}

		// A signal that changes now. Known: between two plain values of a single bit.
		public struct Source
		{
			public int Pin;
			public bool Known;
			public bool After;
		}

		// For the tests: work everything out before going on.
		internal static bool WaitForResults;

		// Circuits whose chips with memory have fewer gates are worked out at once.
		const int GatesAtOnce = 3000;
		const int MaxKinds = 512;

		// The circuit. Pins by number; an output pin of a unit or a source feeds the pins in
		// targets, a pin gets its signal from the pins in sources.
		readonly int[] targetStart;
		readonly int[] targets;
		readonly int[] sourceStart;
		readonly int[] sources;
		readonly Unit[] units;
		readonly int[] unitOfInput;
		readonly int[] unitOfOutput;
		readonly int[] clocks;
		// The fewest gate delays after which anything can get to a pin, and the fewest delta
		// cycles when closed chips answer at once. Those with memory do so only when all else
		// has come to rest.
		readonly byte[] arrival;
		readonly byte[] arrivalAtOnce;
		readonly bool small;

		// How the state of the circuit is read: what a latch of a closed chip holds (by unit and
		// node), and what a pin carries.
		readonly Func<int, int, bool> latchOf;
		readonly Func<int, uint> stateOf;

		// What is known about one kind of change.
		sealed class Knowledge
		{
			public readonly List<Case> Cases = new();
			// For states of the circuit that are proven, the most recent first.
			public readonly List<Condition> Conditions = new();
			public int Failures;
		}

		// All states that share some values, so that the same signals change. Loops: some of those
		// signals hang on themselves unless the latches cut the loop; null if none does.
		sealed class Case
		{
			public Condition Basis;
			public SignalLoops Loops;
		}

		// States for which there is no proof, and conditions for the others.
		const int MaxFailures = 256;
		const int MaxConditions = 256;

		readonly Dictionary<ulong, Knowledge> known = new();
		// What is being worked out, and what to do with it.
		Task running;
		Action finish;

		public TimingAnalysis(int[] targetStart, int[] targets, int[] sourceStart, int[] sources, Unit[] units, int[] unitOfInput, List<int> sourcePins, List<int> clocks, Func<int, int, bool> latchOf, Func<int, uint> stateOf)
		{
			this.latchOf = latchOf;
			this.stateOf = stateOf;
			this.targetStart = targetStart;
			this.targets = targets;
			this.sourceStart = sourceStart;
			this.sources = sources;
			this.units = units;
			this.unitOfInput = unitOfInput;
			this.clocks = clocks.ToArray();

			unitOfOutput = new int[targetStart.Length - 1];
			Array.Fill(unitOfOutput, -1);
			int gates = 0;
			HashSet<CompiledFeedbackProgram> programs = new();
			for (int u = 0; u < units.Length; u++)
			{
				for (int o = 0; o < units[u].OutputCount; o++) unitOfOutput[units[u].FirstOutput + o] = u;
				if (units[u].Program is { HasLoops: true } program && programs.Add(program)) gates += program.PrimitiveNodeCount;
			}
			small = gates < GatesAtOnce;
			arrival = FindArrivals(sourcePins, false);
			arrivalAtOnce = FindArrivals(sourcePins, true);
		}

		// What is known about a change of these sources (and of what these displays show), while
		// the clock is as given.
		public Verdict Judge(List<Source> changes, List<int> displays, bool clockHigh)
		{
			if (changes.Count == 0 && displays.Count == 0) return Verdict.AnyTiming;

			ulong key = clockHigh ? 1UL : 0UL;
			foreach (Source change in changes) key = Mix(key, (ulong)change.Pin * 4 + (change.Known ? change.After ? 3UL : 2UL : 0UL));
			foreach (int unit in displays) key = Mix(key, ~(ulong)unit);
			if (running is { IsCompleted: true })
			{
				finish();
				running = null;
			}

			if (!known.TryGetValue(key, out Knowledge knowledge))
			{
				if (known.Count >= MaxKinds) return Verdict.TimingMatters;
				known.Add(key, knowledge = new Knowledge());
			}

			List<Condition> conditions = knowledge.Conditions;
			for (int i = 0; i < conditions.Count; i++)
			{
				if (!IsMet(conditions[i], latchOf, stateOf)) continue;
				if (i > 0) (conditions[i - 1], conditions[i]) = (conditions[i], conditions[i - 1]);
				return Verdict.AnyTiming;
			}

			if (knowledge.Failures >= MaxFailures || conditions.Count >= MaxConditions) return Verdict.TimingMatters;
			if (running != null) return Verdict.Pending;
			Snapshot now = TakeSnapshot();
			List<Source> changesNow = new(changes);
			List<int> displaysNow = new(displays);
			Condition condition = null;
			bool done = Start(() => condition = Explain(knowledge, changesNow, displaysNow, clockHigh, now), () =>
			{
				if (condition != null) conditions.Add(condition);
				else knowledge.Failures++;
			});
			return !done ? Verdict.Pending : condition != null ? Verdict.AnyTiming : Verdict.TimingMatters;
		}

		// Whether it is done already.
		bool Start(Action work, Action whenDone)
		{
			void Try()
			{
				try
				{
					work();
				}
				catch (Exception)
				{
					// The gates do it, as ever.
				}
			}

#if UNITY_WEBGL && !UNITY_EDITOR
			bool wait = true;
#else
			bool wait = small || WaitForResults;
#endif
			if (wait)
			{
				Try();
				whenDone();
				return true;
			}

			finish = whenDone;
			running = Task.Run(Try);
			return false;
		}

		static bool IsMet(Condition condition, Func<int, int, bool> latchOf, Func<int, uint> stateOf)
		{
			int[] decisions = condition.Decisions;
			foreach ((int start, int value) in condition.Facts)
			{
				int at = start;
				while (at >= 0)
				{
					int unit = decisions[at], node = decisions[at + 1];
					bool high = unit >= 0 ? latchOf(unit, node) : ((stateOf(node / BitCircuit.PinBits) >> node % BitCircuit.PinBits) & 1) != 0;
					at = decisions[at + (high ? 3 : 2)];
				}
				if (~at != value) return false;
			}
			return true;
		}

		Snapshot TakeSnapshot()
		{
			Snapshot now = new() { Pins = new uint[targetStart.Length - 1], Latches = new bool[units.Length][] };
			for (int pin = 0; pin < now.Pins.Length; pin++) now.Pins[pin] = stateOf(pin);
			for (int u = 0; u < units.Length; u++)
			{
				if (units[u].Program is not { HasLoops: true, Bits: not null } program) continue;
				int[] latches = program.Bits.Latches;
				now.Latches[u] = new bool[latches.Length];
				for (int i = 0; i < latches.Length; i++) now.Latches[u][i] = latchOf(u, latches[i]);
			}
			return now;
		}

		static ulong Mix(ulong hash, ulong value)
		{
			hash = (hash ^ value) * 0x9E3779B97F4A7C15UL;
			return hash ^ (hash >> 29);
		}

		// What changes only once does so before LastSwitch.
		const int LastSwitch = TimingProof.LatestArrival;

		byte[] FindArrivals(List<int> sourcePins, bool atOnce)
		{
			const int latest = TimingProof.LatestArrival + LastSwitch;
			byte[] arrivals = new byte[targetStart.Length - 1];
			Array.Fill(arrivals, (byte)latest);
			List<int>[] reached = new List<int>[latest + 1];
			for (int i = 0; i <= latest; i++) reached[i] = new List<int>();

			void Reach(int pin, int time)
			{
				if (time >= arrivals[pin]) return;
				arrivals[pin] = (byte)time;
				reached[time].Add(pin);
			}

			foreach (int pin in sourcePins) Reach(pin, 0);
			for (int time = 0; time < latest; time++)
			{
				// The list grows while wires are followed.
				for (int i = 0; i < reached[time].Count; i++)
				{
					int pin = reached[time][i];
					if (arrivals[pin] != time) continue;
					for (int t = targetStart[pin]; t < targetStart[pin + 1]; t++) Reach(targets[t], time);
					if (unitOfInput[pin] < 0) continue;
					Unit unit = units[unitOfInput[pin]];
					if (atOnce && unit.Closed && unit.Program.HasLoops) continue;
					for (int o = 0; o < unit.OutputCount; o++)
					{
						int delay = DelayOf(unit, pin - unit.FirstInput, o);
						if (atOnce && unit.Closed) delay = Math.Min(delay, 1);
						if (delay >= 0) Reach(unit.FirstOutput + o, Math.Min(time + delay, latest));
					}
				}
			}

			return arrivals;
		}

		// The fewest gate delays from an input to an output, -1 if there is no way.
		internal static int DelayOf(Unit unit, int input, int output)
		{
			if (unit.Program != null) return unit.Program.DelayOf(input, output);
			// What a display shows on its outputs is what lies at its address. The other inputs
			// only matter at a clock edge.
			return unit.Type switch
			{
				ChipType.DisplayRGB or ChipType.DisplayDot => input == 0 ? 1 : -1,
				_ => input < 2 ? 1 : -1
			};
		}

		// How the signals behave during a change, for SignalLoops.
		public sealed class Findings
		{
			public Signal[] Signals;
			// Of a signal that is an Edge.
			public Switch[] Switches;
			// By pin * PinBits + bit: 0 or 1 for one that keeps that value, else BitCircuit.Open
			// or Steady.
			public byte[] Values;
			// By unit with memory: what its inputs do.
			public TimingProof.Input[][] Inputs;
		}

		public int[] TargetStart => targetStart;
		public int[] Targets => targets;
		public int[] SourceStart => sourceStart;
		public int[] Sources => sources;
		public Unit[] Units => units;
		public int[] UnitOfInput => unitOfInput;
		public int[] UnitOfOutput => unitOfOutput;

		public enum Signal : byte
		{
			Steady,
			// Does not change, and its value is known.
			Constant,
			// Changes at a known time and only once: a clock, or what gates make of it.
			Edge,
			// May do anything.
			Moving
		}

		public struct Switch : IEquatable<Switch>
		{
			// 0, 1 or TimingProof.Any.
			public byte Before;
			public byte After;
			// In gate delays, and in delta cycles when closed chips answer at once.
			public int Time;
			public int TimeAtOnce;

			public bool Equals(Switch other) => Before == other.Before && After == other.After && Time == other.Time && TimeAtOnce == other.TimeAtOnce;
		}

		// ---- One state of the circuit ----

		// Why the timing does not matter, as a condition that holds for as many other states as
		// possible. Null if it may matter.
		Condition Explain(Knowledge knowledge, List<Source> changes, List<int> displays, bool clockHigh, Snapshot now)
		{
			bool IsMetThen(Condition condition) => IsMet(condition, (unit, node) => now.Latches[unit][Array.IndexOf(units[unit].Program.Bits.Latches, node)], pin => now.Pins[pin]);

			Case found = knowledge.Cases.Find(one => IsMetThen(one.Basis));
			if (found == null)
			{
				Findings findings = FindChanges(changes, displays, clockHigh, new List<Fact>());
				List<Fact> basis = new();
				if (findings == null)
				{
					// Not for every state. Which values make sure that a chip is left alone?
					List<Fact> facts = AllFacts(now);
					findings = FindChanges(changes, displays, clockHigh, facts);
					if (findings == null) return null;
					facts.RemoveAll(fact => !IsSteady(fact, findings));
					basis = Fact.Fewest(basis, false, facts, some => FindChanges(changes, displays, clockHigh, some) != null);
					findings = FindChanges(changes, displays, clockHigh, basis);
				}
				SignalLoops loops = new(this, findings);
				found = new Case { Basis = ToCondition(basis), Loops = loops.AreCut(new List<Fact>()) ? null : loops };
				knowledge.Cases.Add(found);
			}

			if (found.Loops == null) return found.Basis;
			List<Fact> more = found.Loops.Explain(now);
			return more == null ? null : found.Basis.And(found.Loops.Translate(more));
		}

		static Condition ToCondition(List<Fact> facts)
		{
			(int, int)[] places = new (int, int)[facts.Count];
			List<int> code = new();
			for (int i = 0; i < facts.Count; i++)
			{
				places[i] = (code.Count, facts[i].Value ? 1 : 0);
				code.AddRange(new[] { facts[i].Unit, facts[i].Node, ~0, ~1 });
			}
			return new Condition { Facts = places, Decisions = code.ToArray() };
		}

		// What all others follow from: the signals that do not come out of plain gates, and the
		// latches.
		List<Fact> AllFacts(Snapshot now)
		{
			const int pinBits = BitCircuit.PinBits;
			List<Fact> facts = new();
			uint[] read = new uint[targetStart.Length - 1];
			for (int pin = 0; pin < read.Length; pin++)
			{
				int unit = unitOfInput[pin];
				if (unit < 0 || units[unit].Program?.Bits == null) continue;
				uint bits = units[unit].Program.Bits.UsedBits[pin - units[unit].FirstInput];
				int origin = pin;
				// Not for ever: wires may go round in a circle.
				for (int i = 0; i < read.Length && sourceStart[origin + 1] - sourceStart[origin] == 1; i++) origin = sources[sourceStart[origin]];
				int driver = unitOfOutput[origin];
				if (driver >= 0 && units[driver].Program is { HasLoops: false, Bits: not null } && sourceStart[origin + 1] == sourceStart[origin]) continue;
				read[origin] |= bits;
			}
			for (int pin = 0; pin < read.Length; pin++)
			{
				for (int bit = 0; bit < pinBits; bit++)
				{
					if (((read[pin] >> bit) & 1) != 0) facts.Add(new Fact { Unit = -1, Node = pin * pinBits + bit, Value = ((now.Pins[pin] >> bit) & 1) != 0 });
				}
			}

			for (int u = 0; u < units.Length; u++)
			{
				if (now.Latches[u] == null) continue;
				int[] latches = units[u].Program.Bits.Latches;
				for (int i = 0; i < latches.Length; i++) facts.Add(new Fact { Unit = u, Node = latches[i], Value = now.Latches[u][i], Weight = units[u].Program.Bits.Kinds.Length });
			}
			facts.Sort((x, y) => x.Weight != y.Weight ? x.Weight.CompareTo(y.Weight) : x.Unit != y.Unit ? x.Unit.CompareTo(y.Unit) : x.Node.CompareTo(y.Node));
			return facts;
		}

		bool IsSteady(Fact fact, Findings findings)
		{
			if (fact.Unit < 0) return findings.Values[fact.Node] != BitCircuit.Open;
			// Only of a chip that anything happens to.
			if (findings.Inputs[fact.Unit] == null) return false;
			bool[] moves = units[fact.Unit].Program.Timing.Prove(findings.Inputs[fact.Unit]).LatchMoves;
			return !moves[Array.IndexOf(units[fact.Unit].Program.Bits.Latches, fact.Node)];
		}

		// ---- What changes ----

		// Working memory of FindChanges.
		byte[][] nodes;

		// Which signals change, meanwhile or for good, given some values at the start. Null where
		// a chip with memory may hang on the timing of one.
		//
		// A signal that does not change keeps a gate at rest whatever its other input does, if it
		// is a 0. So a bus or a register that is not selected passes nothing on, once it is known
		// what selects it.
		Findings FindChanges(List<Source> changes, List<int> displays, bool clockHigh, List<Fact> facts)
		{
			const int pinBits = BitCircuit.PinBits;
			const byte open = BitCircuit.Open, steady = BitCircuit.Steady;
			int pinCount = targetStart.Length - 1;
			Signal[] signals = new Signal[pinCount];
			Switch[] switches = new Switch[pinCount];
			byte[] values = new byte[pinCount * pinBits];
			Array.Fill(values, steady);
			TimingProof.Input[][] inputsOf = new TimingProof.Input[units.Length][];
			bool[] queued = new bool[units.Length];
			Stack<int> logic = new(), memory = new();
			Stack<int> wires = new();
			nodes ??= new byte[units.Length][];
			Dictionary<int, List<Fact>> latchFacts = new();

			byte[] Evaluate(int u, bool[] latchMoves)
			{
				BitCircuit bits = units[u].Program.Bits;
				byte[] nodeValues = nodes[u] ??= new byte[bits.Kinds.Length];
				for (int i = 0; i < bits.Latches.Length; i++) nodeValues[bits.Latches[i]] = latchMoves != null && latchMoves[i] ? open : steady;
				if (latchFacts.TryGetValue(u, out List<Fact> those))
				{
					foreach (Fact fact in those)
					{
						if (nodeValues[fact.Node] == steady) nodeValues[fact.Node] = fact.Value ? (byte)1 : (byte)0;
					}
				}
				bits.Evaluate(nodeValues, values, units[u].FirstInput * pinBits);
				return nodeValues;
			}

			// ---- What follows from the facts while nothing changes ----

			void Know(int start, int bit, byte value)
			{
				if (values[start * pinBits + bit] == value) return;
				values[start * pinBits + bit] = value;
				wires.Push(start);
				while (wires.Count > 0)
				{
					int pin = wires.Pop();
					int unit = unitOfInput[pin];
					if (unit >= 0 && !queued[unit] && units[unit].Program?.Bits != null)
					{
						queued[unit] = true;
						logic.Push(unit);
					}
					for (int t = targetStart[pin]; t < targetStart[pin + 1]; t++)
					{
						int target = targets[t] * pinBits + bit;
						if (values[target] == value || sourceStart[targets[t] + 1] - sourceStart[targets[t]] != 1) continue;
						values[target] = value;
						wires.Push(targets[t]);
					}
				}
			}

			foreach (Fact fact in facts)
			{
				if (fact.Unit < 0)
				{
					Know(fact.Node / pinBits, fact.Node % pinBits, fact.Value ? (byte)1 : (byte)0);
					continue;
				}
				if (!latchFacts.TryGetValue(fact.Unit, out List<Fact> those)) latchFacts.Add(fact.Unit, those = new List<Fact>());
				those.Add(fact);
				if (queued[fact.Unit]) continue;
				queued[fact.Unit] = true;
				logic.Push(fact.Unit);
			}
			while (logic.Count > 0)
			{
				int u = logic.Pop();
				queued[u] = false;
				byte[] nodeValues = Evaluate(u, null);
				BitCircuit bits = units[u].Program.Bits;
				for (int o = 0; o < units[u].OutputCount; o++)
				{
					if (bits.OutputNodes[o] == null) continue;
					for (int bit = 0; bit < pinBits; bit++)
					{
						byte value = nodeValues[bits.OutputNodes[o][bit]];
						if (value < open) Know(units[u].FirstOutput + o, bit, value);
					}
				}
			}

			// ---- What changes ----

			const uint allBits = (1 << pinBits) - 1;

			// moving: the bits that change.
			void Change(int start, Signal signal, uint moving, Switch how = default)
			{
				if (!Arrive(start, signal, moving, how)) return;
				wires.Push(start);
				while (wires.Count > 0)
				{
					int pin = wires.Pop();
					int unit = unitOfInput[pin];
					if (unit >= 0 && !queued[unit] && signals[pin] > Signal.Constant)
					{
						queued[unit] = true;
						(units[unit].Program is { HasLoops: true } ? memory : logic).Push(unit);
					}

					uint bits = 0;
					for (int bit = 0; bit < pinBits; bit++)
					{
						if (values[pin * pinBits + bit] == open) bits |= 1u << bit;
					}
					for (int t = targetStart[pin]; t < targetStart[pin + 1]; t++)
					{
						int target = targets[t];
						bool alone = sourceStart[target + 1] - sourceStart[target] == 1;
						Signal arriving = alone ? signals[pin] : signals[pin] > Signal.Constant ? Signal.Moving : Signal.Steady;
						if (Arrive(target, arriving, bits, switches[pin])) wires.Push(target);
					}
				}
			}

			bool Arrive(int pin, Signal signal, uint moving, Switch how)
			{
				// Found out more about it: not that simple.
				if (signal == Signal.Edge && signals[pin] == Signal.Edge && !switches[pin].Equals(how)) signal = Signal.Moving;
				bool isNew = signals[pin] < signal;
				if (isNew)
				{
					if (signal is Signal.Constant or Signal.Edge)
					{
						switches[pin] = how;
						for (int bit = 0; bit < pinBits; bit++) values[pin * pinBits + bit] = 0;
						if (signal == Signal.Constant) values[pin * pinBits] = how.After;
					}
					signals[pin] = signal;
				}
				if (signal <= Signal.Constant) return isNew;
				for (int bit = 0; bit < pinBits; bit++)
				{
					if (((moving >> bit) & 1) == 0 || values[pin * pinBits + bit] == open) continue;
					values[pin * pinBits + bit] = open;
					isNew = true;
				}
				return isNew;
			}

			foreach (Source source in changes)
			{
				if (source.Known) Change(source.Pin, Signal.Edge, 1, new Switch { Before = source.After ? (byte)0 : (byte)1, After = source.After ? (byte)1 : (byte)0 });
				else Change(source.Pin, Signal.Moving, allBits);
			}
			foreach (int clock in clocks) Change(clock, Signal.Constant, 0, new Switch { After = clockHigh ? (byte)1 : (byte)0 });
			foreach (int display in displays)
			{
				for (int o = 0; o < units[display].OutputCount; o++) Change(units[display].FirstOutput + o, Signal.Moving, allBits);
			}

			while (logic.Count > 0 || memory.Count > 0)
			{
				// Chips with memory take longer, so first find out all that changes for them.
				int index = logic.Count > 0 ? logic.Pop() : memory.Pop();
				queued[index] = false;
				Unit unit = units[index];
				BitCircuit gates = unit.Program?.Bits;
				TimingProof.Result proof = null;
				if (unit.Program is { HasLoops: true })
				{
					if (unit.Program.Timing == null) return null;
					inputsOf[index] = InputsOf(unit, signals, switches);
					proof = unit.Program.Timing.Prove(inputsOf[index]);
					if (!proof.Holds) return null;
				}
				else if (gates == null)
				{
					for (int i = 0; i < unit.InputCount; i++)
					{
						if (signals[unit.FirstInput + i] <= Signal.Constant) continue;
						for (int o = 0; o < unit.OutputCount; o++)
						{
							if (DelayOf(unit, i, o) >= 0) Change(unit.FirstOutput + o, Signal.Moving, allBits);
						}
					}
					continue;
				}
				else if (FirstSwitch(unit, signals, switches, out Switch first))
				{
					Respond(unit, first, signals, switches, values, (pin, signal, moving, how) => Change(pin, signal, moving, how));
					continue;
				}

				byte[] nodeValues = Evaluate(index, proof?.LatchMoves);
				for (int o = 0; o < unit.OutputCount; o++)
				{
					if (gates.OutputNodes[o] == null || (proof != null && !proof.Moves[o])) continue;
					uint moving = 0;
					if (gates.OutputEnable[o] >= 0 && nodeValues[gates.OutputEnable[o]] == open) moving = allBits;
					for (int bit = 0; bit < pinBits; bit++)
					{
						if (nodeValues[gates.OutputNodes[o][bit]] == open) moving |= 1u << bit;
					}
					if (moving != 0) Change(unit.FirstOutput + o, Signal.Moving, moving);
				}
			}

			return new Findings { Signals = signals, Switches = switches, Values = values, Inputs = inputsOf };
		}

		// The first of the inputs that change once.
		static bool FirstSwitch(Unit unit, Signal[] signals, Switch[] switches, out Switch first)
		{
			first = default;
			bool any = false;
			for (int pin = unit.FirstInput; pin < unit.FirstInput + unit.InputCount; pin++)
			{
				if (signals[pin] != Signal.Edge || (any && switches[pin].Time >= first.Time)) continue;
				first = switches[pin];
				any = true;
			}
			return any;
		}

		// How long after the given switch a pin may start to change, whether the gates take
		// their time or closed chips answer at once.
		int StartOf(int pin, Switch first, Signal[] signals, Switch[] switches) => signals[pin] == Signal.Edge
			? Math.Min(switches[pin].Time - first.Time, switches[pin].TimeAtOnce - first.TimeAtOnce)
			: Math.Min(arrival[pin] - first.Time, arrivalAtOnce[pin] - first.TimeAtOnce);

		static bool IsWith(Switch first, Switch other) => first.Time == other.Time && first.TimeAtOnce == other.TimeAtOnce;

		// What the inputs of a chip with memory do. Its time starts with the first that changes
		// once; before that, nothing happens to it.
		TimingProof.Input[] InputsOf(Unit unit, Signal[] signals, Switch[] switches)
		{
			bool any = FirstSwitch(unit, signals, switches, out Switch first);
			TimingProof.Input[] inputs = new TimingProof.Input[unit.InputCount];
			bool early = false;
			for (int i = 0; i < inputs.Length; i++)
			{
				int pin = unit.FirstInput + i;
				if (signals[pin] == Signal.Steady) continue;
				if (signals[pin] == Signal.Constant) inputs[i] = new TimingProof.Input { Kind = TimingProof.Change.Once, Before = switches[pin].After, After = switches[pin].After };
				else if (signals[pin] == Signal.Edge && IsWith(first, switches[pin])) inputs[i] = new TimingProof.Input { Kind = TimingProof.Change.Once, Before = switches[pin].Before, After = switches[pin].After };
				else
				{
					int start = StartOf(pin, first, signals, switches);
					early |= start < 0;
					inputs[i] = new TimingProof.Input { Kind = TimingProof.Change.Moving, Arrival = Math.Clamp(start, 0, TimingProof.LatestArrival) };
				}
			}
			if (!early || !any) return inputs;

			for (int i = 0; i < inputs.Length; i++)
			{
				if (signals[unit.FirstInput + i] > Signal.Constant) inputs[i] = new TimingProof.Input { Kind = TimingProof.Change.Moving };
			}
			return inputs;
		}

		// ---- What gates make of a clock ----

		// How a node of a chip without memory behaves after a switch at time 0.
		struct Response
		{
			// Values before and after: 0, 1 or BitCircuit.Steady for either.
			public byte Before;
			public byte After;
			// When it goes from one to the other; Never if it does not change.
			public int Time;
			// When it may start to change more than that, if ever.
			public int Moves;
		}

		const int Never = int.MaxValue;
		Response[] responses;

		// Finds the outputs that change only once as well, such as that of a gate that lets the
		// clock through when a register is to be written. All others that change are Moving.
		void Respond(Unit unit, Switch first, Signal[] signals, Switch[] switches, byte[] values, ChangeOf change)
		{
			const int pinBits = BitCircuit.PinBits;
			BitCircuit gates = unit.Program.Bits;
			if (responses == null || responses.Length < gates.Kinds.Length) responses = new Response[gates.Kinds.Length];
			for (int node = 0; node < gates.Kinds.Length; node++)
			{
				if (gates.First[node] >= 0) continue;
				byte value = gates.Kinds[node] == BitCircuit.Kind.One ? (byte)1 : (byte)0;
				responses[node] = new Response { Before = value, After = value, Time = Never, Moves = Never };
				if (gates.Kinds[node] != BitCircuit.Kind.Input) continue;

				int place = unit.FirstInput * pinBits + gates.BitOfNode[node], pin = place / pinBits;
				value = values[place];
				if (value != BitCircuit.Open) responses[node] = new Response { Before = value, After = value, Time = Never, Moves = Never };
				else if (signals[pin] == Signal.Edge && IsWith(first, switches[pin]))
				{
					responses[node].Before = switches[pin].Before == TimingProof.Any ? BitCircuit.Steady : switches[pin].Before;
					responses[node].After = switches[pin].After == TimingProof.Any ? BitCircuit.Steady : switches[pin].After;
					responses[node].Time = 0;
				}
				else responses[node] = new Response { Before = BitCircuit.Steady, After = BitCircuit.Steady, Time = Never, Moves = StartOf(pin, first, signals, switches) };
			}
			foreach (int node in gates.Order) responses[node] = Respond(gates.Kinds[node], responses[gates.First[node]], responses[gates.Second[node]], gates.First[node] == gates.Second[node]);

			for (int o = 0; o < unit.OutputCount; o++)
			{
				if (gates.OutputNodes[o] == null) continue;
				uint once = 0, moving = 0;
				bool plain = gates.OutputEnable[o] < 0 && gates.OutputFlags[o] == 0;
				for (int bit = 0; bit < pinBits; bit++)
				{
					Response at = responses[gates.OutputNodes[o][bit]];
					if (at.Moves != Never) moving |= 1u << bit;
					else if (at.Time != Never) once |= 1u << bit;
					else plain &= bit == 0 || at.After == 0;
				}
				if (gates.OutputEnable[o] >= 0 && (responses[gates.OutputEnable[o]].Time != Never || responses[gates.OutputEnable[o]].Moves != Never)) moving = (1 << pinBits) - 1;
				if ((once | moving) == 0) continue;

				Response only = responses[gates.OutputNodes[o][0]];
				if (moving == 0 && once == 1 && plain && first.Time + only.Time <= LastSwitch)
				{
					change(unit.FirstOutput + o, Signal.Edge, 1, new Switch
					{
						Before = only.Before == BitCircuit.Steady ? TimingProof.Any : only.Before,
						After = only.After == BitCircuit.Steady ? TimingProof.Any : only.After,
						Time = first.Time + only.Time,
						TimeAtOnce = first.TimeAtOnce + (unit.Closed ? 1 : only.Time)
					});
				}
				else change(unit.FirstOutput + o, Signal.Moving, once | moving);
			}
		}

		delegate void ChangeOf(int pin, Signal signal, uint moving, Switch how = default);

		static Response Respond(BitCircuit.Kind kind, Response a, Response b, bool same)
		{
			// The value of one input that decides on its own, and what it leads to.
			byte decides = kind == BitCircuit.Kind.Or ? (byte)1 : (byte)0;
			byte decided = kind == BitCircuit.Kind.And ? (byte)0 : (byte)1;

			byte ValueOf(byte x, byte y)
			{
				if (kind == BitCircuit.Kind.Copy) return x;
				if (x == decides || y == decides) return decided;
				return x == BitCircuit.Steady || y == BitCircuit.Steady ? BitCircuit.Steady : (byte)(1 - decided);
			}

			Response After(int time) => new() { Before = ValueOf(a.Before, b.Before), After = ValueOf(a.After, b.After), Time = time, Moves = Never };
			Response result;
			if (same || kind == BitCircuit.Kind.Copy)
			{
				if (a.Moves != Never) return new Response { Before = BitCircuit.Steady, After = BitCircuit.Steady, Time = Never, Moves = Math.Min(a.Moves, a.Time) + 1 };
				result = After(a.Time == Never ? Never : a.Time + 1);
			}
			else
			{
				// Whether one input decides from its last change on, before the other gives trouble.
				bool Settles(Response x, int until) => x.Moves == Never && x.After == decides && (x.Time == Never || x.Time <= until);
				bool Waits(Response x, int until) => x.Before == decides && x.Moves == Never && x.Time != Never && x.Time >= until;

				if (Settles(a, Math.Min(b.Moves, b.Time)) || Settles(b, Math.Min(a.Moves, a.Time)))
				{
					Response x = Settles(a, Math.Min(b.Moves, b.Time)) ? a : b;
					if (x.Time == Never) return new Response { Before = decided, After = decided, Time = Never, Moves = Never };
					result = new Response { Before = ValueOf(a.Before, b.Before), After = decided, Time = x.Time + 1, Moves = Never };
				}
				else if (a.Moves != Never || b.Moves != Never)
				{
					return new Response { Before = BitCircuit.Steady, After = BitCircuit.Steady, Time = Never, Moves = Math.Min(Math.Min(a.Moves, a.Time), Math.Min(b.Moves, b.Time)) + 1 };
				}
				else if (a.Time == b.Time) result = After(a.Time == Never ? Never : a.Time + 1);
				else if (a.Time == Never || b.Time == Never) result = After(Math.Min(a.Time, b.Time) + 1);
				// Of two that change one after the other, the later one hides the first.
				else if (Waits(a, b.Time) || Waits(b, a.Time)) result = After(Math.Max(a.Time, b.Time) + 1);
				else return new Response { Before = BitCircuit.Steady, After = BitCircuit.Steady, Time = Never, Moves = Math.Min(a.Time, b.Time) + 1 };
			}

			if (result.Before < BitCircuit.Open && result.Before == result.After) result.Time = Never;
			return result;
		}
	}
}
