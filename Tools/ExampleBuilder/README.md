# Example builder

Makes the example projects in `Assets/Resources/BundledProjects` (Basics, Clock, Computer, Z80).

Every chip is written in `parts.py` the way you would draw it: the parts are placed on the
grid by hand, inputs on the left and outputs on the right, in columns in the order the
signals go through them. `rw.py` only does the tedious part: it lays the wires along the
grid with right angles (a signal that goes to several pins branches off its first wire,
as in the editor), keeps them from running over each other, and writes the files the game
reads. A few helpers say how a group of wires should run:

- `rail=x`: one signal runs down a vertical line at x and every pin takes a branch off it
- `hrail=y`: the same along a horizontal line (the clock and reset of the Clock)
- `bundle(...)`: many wires side by side, each turning in its own lane, in an order in
  which they do not cross (8-bit chips: split, eight gates, merge)

```
python3 Tools/ExampleBuilder/build.py              # all projects
python3 Tools/ExampleBuilder/build.py Computer     # one
python3 Tools/ExampleBuilder/build.py --preview DIR   # and a picture of every chip (needs Pillow)
```

The chips only use NAND gates and the built-in parts of the editor (split/merge, keys,
clock, pulse, ROM, displays); RAM, registers and counters are flip-flops made of NANDs.

## The Computer

`c8.py` has the instruction set, the assembler and a model of the CPU (the engine tests in
`Tools/EngineTests/Tests/ComputerExampleTests.cs` run the gate-level CPU against the same
model). `programs/snake.asm` is the game; the build writes it to the project as
`Programs/snake.txt`, one hex word per line with the assembly as a comment.

## The Z80

Too big to place by hand. `z80_control.py` has the control equations of the instructions,
`pla.py` turns them into planes of NANDs and `z80.py` puts the processor together;
`floorplan.py` places the parts in the order of the signals and bundles the wires into named
buses. `z80_computer.py` is the computer around it. `netlist.py` flattens a chip to its gates,
to test it outside the game.

`z80asm.py` is a small assembler for the programs. The ROM holds `Programs/maze.txt`, a walk
through a maze seen from the inside (`programs/maze.asm`; `maze.py` works out its tables and
the route). `Programs/squares.txt` comes with it as a second program: choose it in the ROM
chips to run it.

## K2K

`k2k.py` draws a second, bigger computer: 2 KB of ROM, 2 KB of RAM (every bit a latch of
NAND gates), an 8-bit input and output port and a CPU with a stack. It is not bundled with
the game; build it into your projects folder:

```
python3 Tools/ExampleBuilder/k2k.py ~/.config/unity3d/Sandwired/Sandwired/Sandwired/Projects/K2K Tools/ExampleBuilder/programs/k2k_demo.asm
```

The instruction set and the assembler are at the top of `k2k.py`; `k2k_sim.py` checks the
gate-level CPU against a model of it.
