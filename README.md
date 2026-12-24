<p align="center"><img src="Docs/logo.png" width="128" alt="Sandwired logo"></p>

<h1 align="center">Sandwired</h1>

<p align="center">
<b>Start from a single NAND gate and build anything: logic, memory, a CPU, a whole computer.</b><br>
A free, open-source digital logic simulator for Windows, Linux, Android and the browser.<br>
<sub>From sand to silicon, one gate at a time.</sub>
</p>

<p align="center">
<a href="https://github.com/patyczak232323/Sandwired/releases/latest"><img src="https://img.shields.io/github/v/release/patyczak232323/Sandwired?label=release&color=f5c518" alt="Latest release"></a>
<a href="https://github.com/patyczak232323/Sandwired/releases"><img src="https://img.shields.io/github/downloads/patyczak232323/Sandwired/total?color=3b82f6" alt="Downloads"></a>
<a href="https://github.com/patyczak232323/Sandwired/actions/workflows/engine-tests.yml"><img src="https://img.shields.io/github/actions/workflow/status/patyczak232323/Sandwired/engine-tests.yml?branch=main&label=engine%20tests" alt="Engine tests"></a>
<a href="LICENSE"><img src="https://img.shields.io/github/license/patyczak232323/Sandwired?color=22c55e" alt="MIT license"></a>
<a href="https://github.com/patyczak232323/Sandwired/stargazers"><img src="https://img.shields.io/github/stars/patyczak232323/Sandwired?style=flat&color=f59e0b" alt="Stars"></a>
</p>

<p align="center">
<a href="https://patyczak232323.github.io/Sandwired/play/"><b>▶ Play in the browser</b></a> ·
<a href="https://github.com/patyczak232323/Sandwired/releases/latest"><b>Download</b></a> ·
<a href="https://patyczak232323.github.io/Sandwired/">Website</a> ·
<a href="README.pl.md">Po polsku</a>
</p>

<p align="center"><img src="Docs/images/computer-snake.png" alt="Sandwired with the Computer example open: an 8-bit computer made of NAND gates playing Snake on a 64×64 colour screen" width="900"></p>

Sandwired lets you start with a single NAND gate, wire gates into your own chips, pack those chips into bigger chips, and keep going until you have registers, RAM and a working CPU. The example projects are real computers built that way, and you can open any part of them and look inside, all the way down to the gates.

**Everything is simulated from NAND gates up.** There are no hidden behavioural models: a CPU in Sandwired is the same circuit you would wire by hand. The engine is just fast enough that it doesn't feel like it.

## Why Sandwired

- 🔩 **Real hardware, all the way down.** Every chip, from an adder to a whole processor, is made of NAND gates and the chips you built from them. Speed-ups never swap a chip for a shortcut that behaves differently; they are checked against the gate-level engine in the tests.
- ⚡ **Fast on big circuits.** An event-driven, deterministic simulator with JIT-compiled and lookup-table-cached chips runs 8-bit CPUs at thousands of clock ticks per second. [How it works](Docs/how-it-works.md).
- 🎮 **Or on the graphics card (experimental).** Through Vulkan, on NVIDIA, AMD or Intel, nothing to install: Settings > Simulation. It still simulates every gate; AUTO measures which is faster for your circuit.
- 🎯 **Same result every time.** All gates in a step switch together, so a circuit never depends on the order gates happen to be visited in. Latches, counters and CPUs behave predictably.
- 🔌 **Talk to real programs.** A PORT chip exchanges bytes with programs on your computer over TCP, and a ROM can load its program from a file and reload it when the file changes.
- ☁️ **Share what you build.** A gallery of other people's projects with pictures and descriptions, links that open a project in the browser, and your projects saved in the cloud on every device you use. All optional, no e-mail needed. [How it works](Docs/cloud.md).
- 🕹️ **Screen, keys and sound.** A 64×64 colour screen, keyboard inputs and a buzzer: enough to write games for hardware you built.
- 🐞 **Debugging tools.** Truth tables, breakpoints on pins, waveforms, replay and diagnostics for circuits that won't settle.
- 📤 **Export** to Verilog, SVG and PNG.
- 🇵🇱 **In English and Polish.**
- 📱 **Runs everywhere.** Windows, Linux, Android (with a touch UI and on-screen keys) and any modern browser.

## Get it

| Platform | Download |
| --- | --- |
| 🌐 Browser | **[Play now](https://patyczak232323.github.io/Sandwired/play/)**, nothing to install |
| 🪟 Windows | [`Sandwired-Windows-x64.zip`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Windows-x64.zip) |
| 🐧 Linux | [`Sandwired-Linux-x86_64.zip`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Linux-x86_64.zip) |
| 🤖 Android | [`Sandwired-Android-arm64.apk`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Android-arm64.apk) (experimental) |

On Linux, make it executable first: `chmod +x Sandwired && ./Sandwired`.

The app checks for new releases on startup and can update itself on Windows, Linux and Android. You can turn that off in Settings.

## Examples to take apart

Four example projects are installed the first time you start Sandwired. They are built the way you would build them by hand: small chips first, then bigger chips made of those, with the parts laid out in the order the signals flow. Every one is NAND gates all the way down.

| Project | What it is |
| --- | --- |
| **Basics** | NOT, AND, OR, XOR and a multiplexer made of NAND gates, half and full adders, a 4-bit adder, latches, a D flip-flop, counters and a 7-segment decoder, with switches and a display to try them. |
| **Clock** | A digital clock, HH:MM:SS on six digits, ticking once a second. H and M set it, R resets it. |
| **Computer** | An 8-bit computer: ALU, registers, flags, a control unit made of gates, 64 bytes of RAM made of flip-flops, a program ROM, a 64×64 colour screen and a score display. It plays Snake; steer with W A S D. Its program is a text file in the project's `Programs` folder. |
| **Z80** | A Z80 processor made of 9441 NAND gates that runs real Z80 machine code, including the prefixed instructions, both register sets, IX and IY, interrupts and HALT. Around it a computer with 4 KB of ROM, 256 bytes of RAM, keys and a 64×64 colour screen, which walks through a maze in 3D (W A S D, F fires). The ROM takes the .hex or .bin file of any Z80 assembler. |

| The Clock example | The start screen |
|---|---|
| <img src="Docs/images/next/editor.png" alt="The editor with the Clock example open" width="440"> | <img src="Docs/images/main-menu.png" alt="The start screen with the Basics, Clock and Computer examples" width="440"> |

## Programs and ports

**A ROM from a file.** Right-click a ROM, choose Edit, press Open folder and put a file there. Then pick it under Program file. When the file changes, the ROM loads it again and the simulation starts over, so you can keep your own assembler running next to Sandwired. First word says where in the file the ROM starts, for programs that fill several ROMs (0, 256, 512...).

- `.hex` or `.txt`: 16-bit words in hexadecimal, separated by spaces or lines. `;`, `#` and `//` start comments, `@100` jumps to word 100 (hexadecimal) and `16*0` is sixteen zeros. Files from Logisim and Verilog's `$readmemh` work.
- `.bin`: two bytes per word, the low byte first.

**The PORT chip** lets a circuit exchange bytes with any program that can open a TCP connection to `127.0.0.1`. Right-click it and choose Edit to set the port number (5050 to start with). Only programs on the same computer can connect.

| Pin | |
|---|---|
| SEND, WRITE | on a rising CLOCK edge with WRITE high, the byte on SEND goes out |
| DATA, READY | the oldest byte that came in; READY is low when there is none |
| READ | on a rising CLOCK edge with READ high, that byte is done with and DATA shows the next |
| CONNECTED | high while a program is connected |

For example, in Python:

```python
import socket
port = socket.create_connection(("127.0.0.1", 5050))
port.sendall(b"hello")
print(port.recv(100))
```

More about PORT, with an echo circuit to try: [Docs/port.md](Docs/port.md).

## Where it comes from

Sandwired started from Sebastian Lague's [Digital Logic Sim](https://github.com/SebLague/Digital-Logic-Sim), the simulator from his *Exploring How Computers Work* videos, and has grown into a project of its own:

| | Digital Logic Sim | Sandwired 1.0 |
|---|---|---|
| C# code in `Assets/Scripts` | about 21,700 lines | about 49,800 lines |
| Simulation engine | about 1,300 lines | about 13,800 lines, written from scratch |
| Engine tests and tools (`Tools/`) | none | about 8,500 lines |

Of Sandwired's 175 script files, 71 are new and only 47 are unchanged from Digital Logic Sim. The engine is new: deterministic, much faster on big circuits, and checked by tests against a gate-by-gate reference. So are the colour screen, the debugging tools, PORT, Verilog export, the Android and browser versions, and the example computers. The editor's look and the project format are still based on Sebastian's work.

Most DLS projects open fine. A circuit that relied on evaluation order or races may behave differently: one predictable answer beats whatever order the original happened to visit gates in. If a circuit clearly behaves wrong, [open an issue](https://github.com/patyczak232323/Sandwired/issues/new/choose) and attach the project.

## Contributing

Bug reports, circuits that break the simulator, example projects and pull requests are all welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for how to build Sandwired, run the engine tests without Unity, and send a change.

- [How the simulator works](Docs/how-it-works.md): netlist, delta cycles, power-on, JIT and lookup tables, benchmarks, tests.
- [Security policy](SECURITY.md)

## Status

Work in progress. The example projects run fine, but big stateful circuits can still hit bugs nobody has found yet. If you find one, please report it.

## Credits and license

Huge thanks to [Sebastian Lague](https://github.com/SebLague) for Digital Logic Sim, where Sandwired started.

MIT, see [LICENSE](LICENSE).

<p align="center"><sub>If you like Sandwired, a ⭐ helps other people find it.</sub></p>
