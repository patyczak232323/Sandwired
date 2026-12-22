# How the Sandwired simulator works

This page is for people who want the details. For an overview, see the [README](../README.md).

Everything lives in `Assets/Scripts/Simulation`; the editor talks to it only through `SandwiredEngine`.

## The netlist

When a project opens, or the circuit changes, the chip tree is flattened once into plain arrays (`DeterministicSimulator.EnsureTopology`):

- every pin gets an index, and the wires become two **compressed sparse row** tables: for each source pin the range of target pins it drives, and for each target pin the range of pins driving it. Propagation then walks contiguous `int[]` ranges instead of one managed array per pin;
- the pins of a plain **NAND** gate (most of any circuit) are looked up once, so evaluating one is `1 ^ (a.State & b.State & 1)` with no per-gate type switch;
- custom-chip boundary pins that have a single driver are **pass-through** pins. They are resolved immediately when their driver changes, recursively up to depth 64, instead of taking a trip through the queue. Wires have no delay, so the result and the delta cycle it lands in are the same either way.

A pin state is one `uint`: up to 16 bit values in the low half and a tri-state flag per bit in the high half.

## One simulation step

`RunSimulationStep` does, in order:

1. copy the input pins the user set into the netlist;
2. update the **frame sources**: clocks (high or low from `frame / stepsPerClockTransition`) and KEY chips;
3. **settle** the combinational logic;
4. advance the **sequential** parts: PULSE timers and the displays (on a clock edge the 64×64 screen writes a pixel into its back buffer, and copies that to the picture shown when REFRESH is high);
5. settle again;
6. update buzzers, record waveforms and replay data.

## Settling: delta cycles

Settling is event driven and runs in **delta cycles**. Changed pins queue the pins they drive (a ring buffer, each pin at most once); resolving a target marks the chip that owns it dirty. Each delta cycle then evaluates every dirty chip against the current pin states and **stages** the results, and only after the whole batch are the staged outputs **committed** and their fan-out queued for the next cycle. All gates in a cycle therefore switch at the same time, so the result never depends on the order gates happen to be visited in. That is the main difference from the original Digital Logic Sim.

A circuit that does not settle is stopped after `max(256, chips + 64)` delta cycles, or when one chip is evaluated more than 256 times in one settle, and the diagnostics name the chips involved.

A pin driven by several sources (a bus with tri-state buffers) is resolved bit by bit: a tri-stated driver never wins, and on a real conflict between two active drivers one bit value is picked at random and the contention is reported.

## Power-on

A circuit that has just been built has no history, so a latch made of two NANDs has no defined state. On power-on (only for a new root circuit, never on an edit) every chip is marked dirty and evaluated one at a time in a **random order**, each result committed immediately, until nothing changes or a budget of `max(4096, 512 × chips)` evaluations runs out. That models the tiny delay differences that decide which side of a real latch wins. No clock edge, RAM write or pulse is created during power-on.

## Accelerators

Three accelerators replace whole custom chips once they are proven equivalent, and a fourth speeds up the last of them (next section). Each one is chosen per chip, falls back to the gate-level engine when it does not apply, and is checked against it by the tests.

- **FULL LUT** (`CombinationalChipCache`). A pure combinational chip (no state, no feedback, one driver per net) with at most 24 input bits gets a lookup table of all its outputs, built on a background thread (in parallel chunks of 4096 entries for big tables). Evaluating the chip is then one array read. Tables are saved per project in `Cache/FullLUT/*.dlscache`, keyed by a SHA-256 fingerprint of the chip's logic including every nested chip, so a table is reused across sessions and thrown away as soon as anything inside changes.
- **Combinational JIT** (`CombinationalJitCompiler`). Chips that pass the same analysis are also flattened into a list of primitive operations over slots of a `uint[]`, sorted topologically and emitted as IL with `DynamicMethod` (256 operations per method), which the runtime compiles to machine code. One evaluation is one straight-line function call. It runs the chip whenever no table is ready: while one is being built, and for good when the chip has too many inputs or the table would be too big.
- **Feedback JIT** (`FeedbackJitCompiler`). Chips with loops (latches, registers, counters, up to 1024 primitives) are flattened the same way, but run as **sweeps**: each sweep reads the previous state array and writes the next one, exactly like a delta cycle evaluates every gate at once, and sweeps repeat until nothing changes. They run on the `GateProgram` interpreter below on every platform, desktop included, because it **settles** them by evaluating only what changes: generated code that evaluated every gate in every sweep was about half as fast on Snake and Core8. If the inputs did not change since the last converged state, the chip is not evaluated at all. A program that does not converge within `max(256, primitives + 64)` sweeps is switched off for that chip and the gate-level engine takes over.

## Closed chips with memory: the state shortcut

Most of the gates in a RAM only carry signals to the few latches that matter. While nobody looks inside such a chip, `StateShortcut` updates those latches directly. It has no model of a RAM, a register or a counter: it **works out what the chip does from the chip's own gates**.

- The gates are run sweep by sweep, with the same delays as in the feedback JIT, but on **formulas** instead of on zeros and ones. The inputs that steer the chip (clock, address, write) have their real values; the data inputs and the contents of the latches are variables. When the gates come to rest, every latch and every output is a formula in those variables, such as "this latch takes data bit 3".
- The formulas are reduced ordered binary decision diagrams, so equal functions are the same number and nothing is approximated. The result holds for every value of the variables, with all glitches and races of the gates included.
- Such a **transition** depends on the steering inputs before and after a change. It is worked out when it first happens and kept, so the second time the chip does a handful of word moves instead of switching hundreds of gates. Which inputs steer and which are data is found by trying: an input is data if treating it as a variable does not make the transitions bigger.
- A RAM would need a transition for every pair of addresses. So a change of the address alone is tried once with the address as a variable too. Mostly that proves that no latch changes, whatever the addresses, and then all that is needed is what the chip shows at the new address.
- A change that does not work out (the gates do not come to rest, or the formulas get too big) is left to the gates, and so is a chip with a ROM in it. Working out transitions may take at most a tenth of the time.
- Every other gate follows from the latches and the inputs. When a chip is opened, probed or saved in a replay, all its gates get exactly the values they would have had, and an opened chip runs on its gates.

On the example projects this made the Computer about 6 times and the Clock about 2 times faster. **Skip gates in closed chips** in the simulation diagnostics turns it off, to compare.

It is checked by running the same chip both ways, side by side, and comparing the outputs and every gate inside after each change: every chip with memory of the example projects, and hundreds of circuits of randomly wired NANDs, with races and oscillations nobody would build. The whole Computer is also compared step by step, while its RAM is opened and closed.

## Closed chips and short pulses

A gate takes one delta cycle, so a chip made of gates can give a short pulse while it settles: `(A or B) and (not A or C)` is 0 before and after `A` rises, and 1 for a moment in between. A latch outside the chip catches such a pulse. A closed chip that answers at once, with a table, compiled code or a transition, has no pulses, so it may do that **only where nobody could tell the difference**. `TimingAnalysis` finds out from the wires and the gates, never from the name of a chip:

- from what changes now (the clock rises, a switch is turned) it follows which signals can change at all;
- for each chip with memory that such a signal gets to, `TimingProof` runs the chip's own gates with a third value, *unknown*, for inputs that may do anything on the way to their final value, and with formulas for everything else. If all latches come out known, they do so whatever the inputs did in between. A register passes, as it looks at its data only while the clock rises; a latch that catches pulses does not;
- `SignalLoops` checks bit by bit that no signal hangs on itself, given what the latches hold.

If all of that holds, the circuit can come to rest in one way only, and the closed chips answer at once. Those with memory give their results only when everything else has come to rest, because the clock of a register gets there before the data of the next one changes. Often the proof needs some facts, such as "the write signal is off". It is then kept together with the fewest facts that it needs, and checking those is all that the next change of that kind takes. Big circuits are worked out in the background.

If there is no proof, or not yet, all closed chips run **gate delay by gate delay** along with everything around them, for that change. The result is always that of the gates; a circuit in which the timing really matters, such as a clock that goes through a gate and gets to a register after its data, is slower.

The tests build thousands of random circuits with closed chips in them, some nested, with gated clocks and with chips that are opened and closed while they run, and compare every signal outside after each change with the same circuit simulated gate by gate.

## Android and the browser: the gate program interpreter

The combinational JIT needs to generate code while the app runs. Android and WebGL builds are compiled ahead of time with **IL2CPP**, which cannot do that, so those platforms run the same compiled operation lists on an interpreter, `GateProgram`, which also runs every feedback chip:

- the operations are encoded as one `int[]` stream with constants in a separate table. Consecutive NANDs of two slots (most of a program) form a **run** that a tight loop executes without a `switch`: `write[d] = ((read[a] & read[b]) ^ 1) & 1`. Every other operation (tri-state buffer, bus split and merge, 4+4→8 merge, copy) is a line-by-line translation of the IL the JIT emits;
- for feedback chips the interpreter does not run full sweeps. It **settles**: the first sweep after the chip is synchronised evaluates every operation, after that each sweep evaluates only the operations that read a slot that changed in the sweep before, and all results of a sweep are committed together. An operation whose inputs did not change would only recompute the value it already holds, so after every sweep the state is identical to what full sweeps give, including the number of sweeps reported and the state left behind when a chip does not converge;
- IL2CPP builds pick the interpreter for combinational chips up front (`ENABLE_IL2CPP`), and every other platform falls back to it if creating a `DynamicMethod` fails;
- the hottest loops (the interpreter and the delta-cycle core) are marked with `Il2CppSetOption` to drop IL2CPP's null and array-bounds checks. Every index used there comes from tables the engine built for exactly those arrays.

The Windows and Linux players are compiled with IL2CPP too, so they also run the interpreter; generated machine code for combinational chips is left to the Unity editor and the .NET engine tests. For feedback chips settling beat it anyway: on the example projects Snake ran about 1.6× and Core8 about 1.9× faster with settling than with generated full sweeps, and CPU8 the same. The players are faster on IL2CPP than on Mono overall: the Windows player measured in CI (Settings > Speed test, processor) ran Basics 1.18×, Clock 1.29× and Computer 1.61× faster than the same player on Mono, and the Linux player about 2× faster in the game.

How the interpreter is checked:

- every combinational chip of the example projects, plus a chip that uses every primitive the compilers support, is compiled both ways and both programs get the same random signals (tri-state flags and constants included), compared slot by slot;
- the settling executor and a full-sweep executor of the same program run side by side on random input sequences, compared after every step: outputs, convergence, sweep count and the state of every gate, including a ring oscillator that never settles;
- feedback chips are compared against the gate-level engine (the accelerator equivalence and CPU tests);
- the whole test suite runs a second time with every program interpreted (`SANDWIRED_FORCE_INTERPRETER=1`);
- the tests themselves were checked by deliberately breaking each operation of the interpreter and each step of the settling logic, one at a time: every break makes them fail, except one change that turned out to give identical results anyway (treating a state that did not converge as settled: the operations still marked from its last sweep are exactly the ones a full sweep would change).

## Threads

On the desktop and Android the simulation runs on its own thread and paces itself to the target steps per second: it sleeps when the remaining wait is 0.25 ms or more and only yields for shorter gaps. In the browser there are no threads, so the simulation runs inside each frame for up to 10 ms.

The speed is set in Preferences as one **clock speed in Hz**, or **MAX** for no limit. Projects keep storing it the way Digital Logic Sim does, as steps per second plus steps per clock tick (the clock changes level every that many steps), and the Hz value is converted with the project's steps per clock tick. Every step settles the whole circuit, so steps between clock edges do no work and only the clock speed decides how fast a circuit runs. Steps per clock tick is no longer shown; it stays as saved because PULSE chips count their length in steps. MAX is stored as the largest step rate, so older versions open such a project as "as fast as possible" as well.

There is one clock speed for all projects, kept in the app settings (2 Hz to start with). In Preferences, **Clock speed for** says whether the project follows it (**All Projects**) or has a speed of its own (**This Project**). The examples have their own: the Computer runs at 4000 steps a second, the Clock at 2 (it ticks once a second) and Basics at 4. A project saved by an older version keeps its own speed when it differs from the shared one, so updating never changes how fast a project runs. The project file still stores the step rate it runs at, so older versions open it at the same speed.

The main thread reads the keyboard once a frame and publishes the held keys as an **immutable snapshot**. The simulation thread asks about every KEY chip on every step and only reads that reference, so the two threads never wait on a lock for it.

## Measured speed

The engine tests in `Tools/EngineTests` include benchmarks of the bundled projects. Measured with .NET 8 on an x86-64 Linux machine (release build, median of 7 runs). A phone is slower in absolute terms, but the ratios between the paths carry over:

| Project | IL2CPP before (LUT only) | IL2CPP now (interpreter) | Desktop (JIT) |
| --- | ---: | ---: | ---: |
| Snake | 24,200 steps/s | 49,200 steps/s (2.0×) | 40,200 steps/s |
| CPU8 | 710 steps/s | 6,570 steps/s (9.3×) | 11,100 steps/s |
| Core8 | 61,300 steps/s | 174,500 steps/s (2.8×) | 138,200 steps/s |

## Tests

`Tools/EngineTests` builds the engine and the save system with plain .NET (stand-ins for the few Unity types are in `Stubs/`) and runs 187 NUnit tests in about half a minute, without starting Unity:

```bash
dotnet test Tools/EngineTests --filter "Category!=Benchmark"                                # tests
SANDWIRED_FORCE_INTERPRETER=1 dotnet test Tools/EngineTests --filter "Category!=Benchmark"    # same, on the IL2CPP path
dotnet test Tools/EngineTests --filter "Category=Benchmark"                                 # benchmarks
```

The tests live outside `Assets/`, so Unity never imports them and the app builds are unaffected. The chips the tests load are in `Tools/EngineTests/Fixtures`; the example projects are made by `Tools/ExampleBuilder`. The benchmarks fail when the work per step (gate evaluations, propagations) grows more than 25% over `benchmark-baseline.json`, which catches an accelerator that silently stops engaging. CI (`engine-tests.yml`) runs all three on GitHub-hosted runners, so the self-hosted machine stays free for the Unity builds.

