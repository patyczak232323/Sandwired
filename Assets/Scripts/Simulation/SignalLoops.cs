using System;
using System.Collections.Generic;

namespace DLS.Simulation
{
	// The value of a latch in the end, or that of a pin that does not change (Unit -1, Node
	// is pin * PinBits + bit).
	internal struct Fact
	{
		public int Unit;
		public int Node;
		public bool Value;
		// The latch's value as a formula in the state before.
		public int Formula;
		public int Weight;

		// Junker's QuickXplain: the fewest facts with which something holds, on top of the
		// known ones. news: the known ones are more than they were at the last try.
		public static List<Fact> Fewest(List<Fact> known, bool news, List<Fact> facts, Predicate<List<Fact>> holds)
		{
			if (facts.Count == 0 || (news && holds(known))) return new List<Fact>();
			if (facts.Count == 1) return news || !holds(known) ? new List<Fact>(facts) : new List<Fact>();
			List<Fact> first = facts.GetRange(0, facts.Count / 2), second = facts.GetRange(first.Count, facts.Count - first.Count);
			List<Fact> with = new(known);
			with.AddRange(first);
			List<Fact> ofSecond = Fewest(with, true, second, holds);
			with = new List<Fact>(known);
			with.AddRange(ofSecond);
			List<Fact> ofFirst = Fewest(with, ofSecond.Count > 0, first, holds);
			ofFirst.AddRange(ofSecond);
			return ofFirst;
		}
	}

	// Everything that decides what the latches will hold, at the moment before the change.
	internal sealed class Snapshot
	{
		public uint[] Pins;
		// By unit and latch; null for a unit without memory.
		public bool[][] Latches;
	}

	// Facts, as decisions that lead from what the latches and pins hold now to a value.
	internal sealed class Condition
	{
		// Each fact: where its decisions start, and what they have to give.
		public (int start, int value)[] Facts;
		// [unit or -1 for a pin, latch node or pin * PinBits + bit, next if 0, next if 1];
		// a next below 0 is the result, ~0 or ~1.
		public int[] Decisions;

		public Condition And(Condition other)
		{
			int moved = Decisions.Length;
			(int, int)[] facts = new (int, int)[Facts.Length + other.Facts.Length];
			Facts.CopyTo(facts, 0);
			for (int i = 0; i < other.Facts.Length; i++)
			{
				(int start, int value) = other.Facts[i];
				facts[Facts.Length + i] = (start < 0 ? start : start + moved, value);
			}
			int[] decisions = new int[moved + other.Decisions.Length];
			Decisions.CopyTo(decisions, 0);
			for (int i = 0; i < other.Decisions.Length; i++)
			{
				int next = other.Decisions[i];
				decisions[moved + i] = i % 4 >= 2 && next >= 0 ? next + moved : next;
			}
			return new Condition { Facts = facts, Decisions = decisions };
		}
	}

	// Whether the final value of any changing signal hangs on itself, see TimingAnalysis.
	//
	// By the wires it often looks like that. In a processor the opcode comes from the memory, its
	// address from the registers, and which register that is from the opcode. But no opcode is
	// read while the address hangs on it: in the step that reads one, the address is the program
	// counter, whatever comes back. What cuts the loop is what a few latches hold.
	//
	// So a loop is looked at with the values that the latches have in the end. Those are known
	// in advance, as TimingProof has shown that they do not hang on anything still moving. A
	// NAND with a 0 at one input gives 1 whatever is at the other one, and such a signal cuts
	// the loop. The fewest latches that cut all loops are then a condition that is quickly
	// checked the next time.
	internal sealed class SignalLoops
	{
		const int PinBits = BitCircuit.PinBits;
		const byte Open = BitCircuit.Open;

		readonly TimingAnalysis circuit;
		readonly TimingAnalysis.Findings findings;
		readonly BitCircuit[] bits;
		readonly TimingProof.Details[] details;
		readonly List<int> reached = new();

		// By pin * PinBits + bit: 0, 1 or Open.
		readonly byte[] pinValues;
		readonly byte[][] nodeValues;
		readonly ulong[][][] behind;

		public SignalLoops(TimingAnalysis circuit, TimingAnalysis.Findings findings)
		{
			this.circuit = circuit;
			this.findings = findings;
			int count = circuit.Units.Length;
			bits = new BitCircuit[count];
			details = new TimingProof.Details[count];
			nodeValues = new byte[count][];
			behind = new ulong[count][][];
			pinValues = new byte[findings.Signals.Length * PinBits];
			for (int u = 0; u < count; u++)
			{
				TimingAnalysis.Unit unit = circuit.Units[u];
				bool moves = false;
				for (int o = 0; o < unit.OutputCount; o++) moves |= findings.Signals[unit.FirstOutput + o] > TimingAnalysis.Signal.Constant;
				if (!moves) continue;
				reached.Add(u);
				behind[u] = new ulong[unit.OutputCount * PinBits][];
				bits[u] = unit.Program?.Bits;
				if (bits[u] == null) continue;
				nodeValues[u] = new byte[bits[u].Kinds.Length];
				if (findings.Inputs[u] != null) details[u] = unit.Program.Timing.Explain(findings.Inputs[u]);
			}
		}


		// The fewest facts among those of this moment that cut all loops. Null if all of
		// them together do not.
		public List<Fact> Explain(Snapshot now)
		{
			List<Fact> facts = AllFacts(now);
			if (!AreCut(facts)) return null;
			// Those of small chips first: a few control lines cut a loop, not what a RAM holds.
			facts.Sort((x, y) => x.Weight != y.Weight ? x.Weight.CompareTo(y.Weight) : x.Unit != y.Unit ? x.Unit.CompareTo(y.Unit) : x.Node.CompareTo(y.Node));
			return Fact.Fewest(new List<Fact>(), false, facts, AreCut);
		}

		List<Fact> AllFacts(Snapshot now)
		{
			List<Fact> facts = new();
			foreach (int u in reached)
			{
				TimingAnalysis.Unit unit = circuit.Units[u];
				if (bits[u] == null) continue;
				for (int i = 0; i < unit.InputCount; i++)
				{
					int pin = unit.FirstInput + i;
					if (findings.Signals[pin] != TimingAnalysis.Signal.Steady) continue;
					for (int bit = 0; bit < PinBits; bit++)
					{
						if (((bits[u].UsedBits[i] >> bit) & 1) != 0 && findings.Values[pin * PinBits + bit] == BitCircuit.Steady) facts.Add(new Fact { Unit = -1, Node = pin * PinBits + bit, Value = ((now.Pins[pin] >> bit) & 1) != 0 });
					}
				}

				if (details[u] == null) continue;
				int[] latches = bits[u].Latches;
				for (int i = 0; i < latches.Length; i++)
				{
					if (details[u].Open[latches[i]]) continue;
					int formula = details[u].High[latches[i]];
					if (ValueOf(formula, u, now) is bool value) facts.Add(new Fact { Unit = u, Node = latches[i], Formula = formula, Value = value, Weight = bits[u].Kinds.Length });
				}
			}
			return facts;
		}

		// Null if it hangs on an input that is still to change.
		bool? ValueOf(int formula, int u, Snapshot now)
		{
			Bdd formulas = details[u].Formulas;
			while (formula > 1)
			{
				if (!TryPlace(formulas.VariableOf(formula), u, out int unit, out int node, out int latch)) return null;
				bool value = unit < 0 ? ((now.Pins[node / PinBits] >> node % PinBits) & 1) != 0 : now.Latches[u][latch];
				formula = value ? formulas.High(formula) : formulas.Low(formula);
			}
			return formula == 1;
		}

		// What a variable of TimingProof stands for. False for the value that an input will have.
		bool TryPlace(int variable, int u, out int unit, out int node, out int latch)
		{
			int inputs = circuit.Units[u].InputCount;
			latch = variable - 2 * inputs * PinBits;
			if (latch >= 0)
			{
				unit = u;
				node = bits[u].Latches[latch];
				return true;
			}
			unit = -1;
			node = (circuit.Units[u].FirstInput - inputs) * PinBits + variable;
			return variable >= inputs * PinBits;
		}

		public Condition Translate(List<Fact> facts)
		{
			List<int> code = new();
			(int, int)[] places = new (int, int)[facts.Count];
			for (int i = 0; i < facts.Count; i++)
			{
				Fact fact = facts[i];
				if (fact.Unit < 0)
				{
					places[i] = (code.Count, fact.Value ? 1 : 0);
					code.AddRange(new[] { -1, fact.Node, ~0, ~1 });
					continue;
				}

				Bdd formulas = details[fact.Unit].Formulas;
				Dictionary<int, int> placed = new();
				int Place(int formula)
				{
					if (formula < 2) return ~formula;
					if (placed.TryGetValue(formula, out int at)) return at;
					int low = Place(formulas.Low(formula)), high = Place(formulas.High(formula));
					if (!TryPlace(formulas.VariableOf(formula), fact.Unit, out int unit, out int node, out _)) return ~0;
					placed.Add(formula, at = code.Count);
					code.AddRange(new[] { unit, node, low, high });
					return at;
				}
				places[i] = (Place(fact.Formula), fact.Value ? 1 : 0);
			}
			return new Condition { Facts = places, Decisions = code.ToArray() };
		}

		// ---- With given facts ----

		// Whether no signal hangs on itself.
		public bool AreCut(List<Fact> facts)
		{
			SetValues(facts);
			foreach (int u in reached) Array.Clear(behind[u], 0, behind[u].Length);
			return !HasLoop();
		}

		void SetValues(List<Fact> facts)
		{
			for (int i = 0; i < pinValues.Length; i++) pinValues[i] = findings.Values[i] < Open ? findings.Values[i] : Open;
			foreach (int u in reached)
			{
				if (nodeValues[u] != null) Array.Fill(nodeValues[u], Open);
			}
			for (int pin = 0; pin < findings.Signals.Length; pin++)
			{
				if (findings.Signals[pin] == TimingAnalysis.Signal.Edge && findings.Switches[pin].After < Open) pinValues[pin * PinBits] = findings.Switches[pin].After;
			}
			foreach (Fact fact in facts)
			{
				if (fact.Unit < 0) pinValues[fact.Node] = fact.Value ? (byte)1 : (byte)0;
				else if (nodeValues[fact.Unit] != null) nodeValues[fact.Unit][fact.Node] = fact.Value ? (byte)1 : (byte)0;
			}

			// Values only get known, never open again, so this comes to an end.
			Queue<int> open = new();
			HashSet<int> queued = new();
			foreach (int u in reached)
			{
				if (bits[u] != null && queued.Add(u)) open.Enqueue(u);
			}
			while (open.Count > 0)
			{
				int u = open.Dequeue();
				queued.Remove(u);
				bits[u].Evaluate(nodeValues[u], pinValues, circuit.Units[u].FirstInput * PinBits);
				TimingAnalysis.Unit unit = circuit.Units[u];
				for (int o = 0; o < unit.OutputCount; o++)
				{
					int pin = unit.FirstOutput + o;
					if (findings.Signals[pin] <= TimingAnalysis.Signal.Constant || bits[u].OutputNodes[o] == null) continue;
					int enable = bits[u].OutputEnable[o];
					if (enable >= 0 && nodeValues[u][enable] == Open) continue;
					bool any = false;
					for (int bit = 0; bit < PinBits; bit++)
					{
						byte value = nodeValues[u][bits[u].OutputNodes[o][bit]];
						if (value == Open || pinValues[pin * PinBits + bit] == value) continue;
						pinValues[pin * PinBits + bit] = value;
						any = true;
					}
					if (any) Follow(pin, open, queued);
				}
			}
		}

		void Follow(int start, Queue<int> open, HashSet<int> queued)
		{
			Stack<int> wires = new();
			wires.Push(start);
			while (wires.Count > 0)
			{
				int pin = wires.Pop();
				int reader = circuit.UnitOfInput[pin];
				if (reader >= 0 && nodeValues[reader] != null && queued.Add(reader)) open.Enqueue(reader);
				for (int t = circuit.TargetStart[pin]; t < circuit.TargetStart[pin + 1]; t++)
				{
					int target = circuit.Targets[t];
					if (circuit.SourceStart[target + 1] - circuit.SourceStart[target] != 1) continue;
					bool any = false;
					for (int bit = 0; bit < PinBits; bit++)
					{
						byte value = pinValues[pin * PinBits + bit];
						if (value == Open || pinValues[target * PinBits + bit] == value) continue;
						pinValues[target * PinBits + bit] = value;
						any = true;
					}
					if (any) wires.Push(target);
				}
			}
		}

		// The bits of the inputs that a bit of an output still hangs on, as a set of input *
		// PinBits + bit. Null for none.
		ulong[] BitsBehind(int u, int output, int bit)
		{
			int at = output * PinBits + bit;
			if (behind[u][at] != null) return behind[u][at].Length == 0 ? null : behind[u][at];
			TimingAnalysis.Unit unit = circuit.Units[u];
			ulong[] found = null;
			void Add(int inputBit) => (found ??= new ulong[(unit.InputCount * PinBits + 63) / 64])[inputBit / 64] |= 1UL << inputBit % 64;

			if (unit.Program == null)
			{
				for (int i = 0; i < unit.InputCount; i++)
				{
					for (int b = 0; b < PinBits && TimingAnalysis.DelayOf(unit, i, output) >= 0; b++) Add(i * PinBits + b);
				}
			}
			else if (bits[u] == null) found = unit.Program.BitsBehind(output, bit);
			else if (bits[u].OutputNodes[output] != null)
			{
				foreach (int read in bits[u].InputsBehind(output, bit, nodeValues[u], details[u]?.Open)) Add(read);
			}

			behind[u][at] = found ?? Array.Empty<ulong>();
			return found;
		}

		// Whether a bit of a pin changes to a value that is not known.
		bool Hangs(int bit) => findings.Values[bit] == Open && pinValues[bit] == Open;

		bool HasLoop()
		{
			byte[] state = new byte[pinValues.Length]; // 1: on the path, 2: done
			Stack<(int bit, int next)> path = new();
			for (int root = 0; root < state.Length; root++)
			{
				if (!Hangs(root) || state[root] != 0) continue;
				state[root] = 1;
				path.Push((root, 0));
				while (path.Count > 0)
				{
					(int now, int next) = path.Pop();
					int pin = now / PinBits, bit = now % PinBits;
					// First what drives the pin, then the inputs of the chip that it belongs to.
					int wires = circuit.SourceStart[pin + 1] - circuit.SourceStart[pin];
					int u = circuit.UnitOfOutput[pin];
					ulong[] all = u < 0 || next < wires ? null : BitsBehind(u, pin - circuit.Units[u].FirstOutput, bit);
					if (next >= wires)
					{
						int inputBit = next - wires;
						while (all != null && inputBit < all.Length * 64 && ((all[inputBit / 64] >> inputBit % 64) & 1) == 0) inputBit++;
						if (all == null || inputBit == all.Length * 64)
						{
							state[now] = 2;
							continue;
						}
						next = wires + inputBit;
					}

					path.Push((now, next + 1));
					int from = next < wires ? circuit.Sources[circuit.SourceStart[pin] + next] * PinBits + bit : circuit.Units[u].FirstInput * PinBits + next - wires;
					if (!Hangs(from) || state[from] == 2) continue;
					if (state[from] == 1) return true;
					state[from] = 1;
					path.Push((from, 0));
				}
			}

			return false;
		}
	}
}
