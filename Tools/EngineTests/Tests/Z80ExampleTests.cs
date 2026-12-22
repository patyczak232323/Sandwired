using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	// The Z80 example: a processor built from NAND gates that runs Z80 machine code, and a
	// computer around it (ROM, 256 bytes of RAM, a 64 x 64 colour screen, keys).
	//
	// The processor runs short programs in machine code here, with the test as its memory; the
	// computer runs the program it comes with, and its picture is compared with what that
	// program should draw.
	public class Z80ExampleTests
	{
		[TearDown]
		public void TearDown()
		{
			StateShortcut.Enabled = true;
			SimKeyboardHelper.ClearReplayInputState();
			SandwiredEngine.Reset();
		}

		// ---- The processor on its own ----

		sealed class Board
		{
			public readonly TestCircuit Cpu;
			public readonly byte[] Memory = new byte[65536];
			public readonly List<(int port, int value)> Written = new();
			public int PortValue;
			public int Vector = 0xFF; // what the device that interrupts puts on the data bus
			public int Ticks;

			public Board(params (int address, string code)[] program)
			{
				(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject("Z80");
				Cpu = new TestCircuit(chips.Single(c => c.Name == "Z80"), library);
				foreach ((int address, string code) in program)
				{
					byte[] bytes = Convert.FromHexString(code.Replace(" ", ""));
					bytes.CopyTo(Memory, address);
				}

				Reset();
			}

			public void Reset()
			{
				Cpu.Set("RESET", 1);
				for (int i = 0; i < 3; i++) Cpu.Tick();
				Cpu.Set("CLK", 0);
				Cpu.Set("RESET", 0);
				Cpu.Step();
			}

			public int Address => (int)(Cpu.Get("ADDRESS HI") << 8 | Cpu.Get("ADDRESS LO"));
			public bool Halted => Cpu.Get("HALT") == 1;

			// One tick: the board answers, and stores what is written as the clock rises.
			public void Tick()
			{
				Cpu.Set("CLK", 0);
				Cpu.Step();
				bool memory = Cpu.Get("MREQ") == 1, port = Cpu.Get("IORQ") == 1;
				Assert.IsFalse(memory && port, "memory and a port at the same time");
				uint data = memory ? Memory[Address] : port ? (uint)(Cpu.Get("M1") == 1 ? Vector : PortValue) : 0;
				Cpu.Set("DATA", data);
				Cpu.Step();
				if (Cpu.Get("WR") == 1)
				{
					if (memory) Memory[Address] = (byte)Cpu.Get("DATA OUT");
					if (port) Written.Add((Address & 255, (int)Cpu.Get("DATA OUT")));
				}

				Cpu.Set("CLK", 1);
				Cpu.Step();
				Ticks++;
			}

			public void Run(int ticks)
			{
				for (int i = 0; i < ticks; i++) Tick();
			}

			public void RunUntilHalt(int limit = 5000)
			{
				for (int i = 0; i < limit; i++)
				{
					Tick();
					if (Halted) return;
				}

				Assert.Fail($"no HALT after {limit} ticks, at {Address:X4}");
			}

			public int Word(int address) => Memory[address] | Memory[address + 1] << 8;
		}

		[Test]
		public void AddsAndLoops()
		{
			// 1 + 2 + ... + 100 in 16 bits
			Board b = new((0, @"31 00 90    21 00 00    11 01 00    06 64
				19          13          10 FC       22 00 80    76".Replace("\n", "").Replace("\t", "")));
			b.RunUntilHalt();
			Assert.AreEqual(5050, b.Word(0x8000));
		}

		[Test]
		public void CallsPushesAndBlockMoves()
		{
			Board b = new(
				(0x0000, "31 00 90  21 40 00  11 00 80  01 05 00  ED B0  CD 20 00  32 10 80  ED 73 12 80  76"),
				(0x0020, "D5 DD E1  DD 7E FF  DD 86 FE  C9"), // IX = DE; A = (IX-1) + (IX-2)
				(0x0040, "11 22 33 44 55"));
			b.RunUntilHalt();
			CollectionAssert.AreEqual(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 }, b.Memory.Skip(0x8000).Take(5));
			Assert.AreEqual(0x99, b.Memory[0x8010]);
			Assert.AreEqual(0x9000, b.Word(0x8012), "the stack is as before");
		}

		[Test]
		public void Ports()
		{
			Board b = new((0, "DB 07  3C  D3 09  0E 21  ED 79  76")) { PortValue = 0x41 };
			b.RunUntilHalt();
			CollectionAssert.AreEqual(new[] { (0x09, 0x42), (0x21, 0x42) }, b.Written);
		}

		// HALT waits for an interrupt; the mode 1 routine is at 0038.
		[Test]
		public void InterruptMode1WakesTheProcessor()
		{
			Board b = new(
				(0x0000, "31 00 90  ED 56  AF  FB  76  32 01 80  F3 76"),
				(0x0038, "3C 32 00 80 ED 4D"));
			b.RunUntilHalt();
			b.Run(5);
			Assert.IsTrue(b.Halted, "waits until something happens");
			Assert.AreEqual(0, b.Memory[0x8000]);

			b.Cpu.Set("INT", 1);
			for (int i = 0; i < 20 && b.Halted; i++) b.Tick();
			b.Run(4);
			b.Cpu.Set("INT", 0);
			b.RunUntilHalt();
			Assert.AreEqual(1, b.Memory[0x8000], "the routine ran once");
			Assert.AreEqual(1, b.Memory[0x8001], "and the program went on after HALT");

			b.Cpu.Set("INT", 1);
			b.Run(20);
			Assert.AreEqual(1, b.Memory[0x8000], "after DI (RETI does not switch them on) nothing interrupts");
			Assert.IsTrue(b.Halted);
		}

		// Mode 2 reads the address of the routine from a table: I and the byte of the device.
		[Test]
		public void InterruptMode2UsesTheTable()
		{
			Board b = new(
				(0x0000, "31 00 90  3E 12  ED 47  ED 5E  FB  18 FE"),
				(0x1234, "00 03"),
				(0x0300, "3E 77 32 00 80 76")) { Vector = 0x34 };
			b.Run(30);
			b.Cpu.Set("INT", 1);
			b.RunUntilHalt(60);
			Assert.AreEqual(0x77, b.Memory[0x8000]);
			Assert.AreEqual(0x000A, b.Word(0x8FFE), "the address to go back to");
		}

		// The instruction after EI still runs before an interrupt, so that EI, RET is safe.
		[Test]
		public void EiTakesEffectOneInstructionLater()
		{
			Board b = new(
				(0x0000, "31 00 90  ED 56  AF  FB  3C  3C  3C  76"),
				(0x0038, "32 00 80  76"));
			b.Cpu.Set("INT", 1);
			b.RunUntilHalt(100);
			Assert.AreEqual(1, b.Memory[0x8000]);
		}

		// NMI comes through even after DI, once for each time the pin goes up, and RETN brings
		// back whether interrupts were on.
		[Test]
		public void NmiCannotBeSwitchedOff()
		{
			Board b = new(
				(0x0000, "31 00 90  F3  18 FE"),
				(0x0066, "E5 21 00 80 34 E1 ED 45"));
			b.Run(20);
			b.Cpu.Set("NMI", 1);
			b.Run(60);
			Assert.AreEqual(1, b.Memory[0x8000], "once, although the pin stays up");
			b.Cpu.Set("NMI", 0);
			b.Run(5);
			b.Cpu.Set("NMI", 1);
			b.Run(60);
			Assert.AreEqual(2, b.Memory[0x8000]);
			Assert.AreEqual(0x0004, b.Word(0x8FFE), "back in the loop each time");
		}

		[Test]
		public void ResetStartsAgainAtZero()
		{
			Board b = new((0, "3E 05 32 00 80 FB 76"));
			b.RunUntilHalt();
			b.Memory[0x8000] = 0;
			b.Reset();
			Assert.IsFalse(b.Halted);
			Assert.AreEqual(0, b.Address);
			b.RunUntilHalt();
			Assert.AreEqual(5, b.Memory[0x8000]);
		}

		// ---- The whole computer ----

		sealed class Computer
		{
			public readonly TestCircuit Circuit;
			public readonly SimChip Screen;

			// With the program it comes with, or another one of its Programs folder
			public Computer(string program = null)
			{
				(ChipLibrary library, List<ChipDescription> chips) = SavedChips.LoadProject("Z80");
				if (program != null)
				{
					uint[] words = ProgramFile.Read(program, File.ReadAllBytes(Path.Combine(SavedChips.ProjectFolder("Z80"), "Programs", program)));
					SubChipDescription[] parts = chips.Single(c => c.Name == "ROM 4K").SubChips;
					for (int i = 0; i < parts.Length; i++)
					{
						if (parts[i].RomFile == null) continue;
						parts[i].InternalData = Enumerable.Range(parts[i].RomFileStart, 256).Select(a => a < words.Length ? words[a] : 0).ToArray();
					}
				}

				Circuit = new TestCircuit(chips.Single(c => c.Name == "COMPUTER"), library);
				SandwiredEngine.StepsPerClockTransition = 1;
				Screen = BundledProjectTests.Find(Circuit.Root, ChipType.DisplayRGB64);
			}

			// rrggbb, as programs write colours
			public int Pixel(int x, int y)
			{
				uint c = Screen.InternalState[DisplayRgb64.FrontOffset + y * 64 + x];
				return (int)(((c & 15) >> 2) << 4 | ((c >> 4 & 15) >> 2) << 2 | (c >> 8 & 15) >> 2);
			}
		}

		static readonly int[] Colours = { 0x01, 0x02, 0x03, 0x07, 0x0B, 0x0F, 0x0E, 0x0D, 0x0C, 0x1C, 0x2C, 0x3C, 0x38, 0x34, 0x30, 0x20 };

		// squares.asm: the colour of a dot is made from X exclusive-or Y.
		[Test]
		public void TheComputerDrawsTheSquares()
		{
			Computer c = new("squares.txt");
			for (int i = 0; i < 1000 && c.Pixel(63, 0) == 0; i++) c.Circuit.Step(1000);
			Assert.AreNotEqual(0, c.Pixel(63, 0), "the last column should appear");
			for (int y = 0; y < 64; y++)
			for (int x = 0; x < 64; x++)
			{
				Assert.AreEqual(Colours[(x ^ y) >> 2 & 15], c.Pixel(x, y), $"dot {x}, {y}");
			}
		}

		// maze.asm: the first picture of the walk. For each column the colour of its wall and half
		// the wall's height, as an emulator of the Z80 draws it: an aqua wall on the left, far away
		// a green one, and the red one of the edge on the right, coming nearer.
		[Test]
		public void TheComputerWalksThroughTheMaze()
		{
			const int sky = 0x01, floor = 0x15, middle = 37;
			Computer c = new();
			for (int i = 0; i < 1000 && c.Pixel(63, middle) is 0 or sky or floor; i++) c.Circuit.Step(1000);

			(int colour, int columns)[] walls = { (0x14, 9), (0x0F, 15), (0x0A, 2), (0x05, 1), (0x08, 3), (0x20, 4), (0x10, 5), (0x20, 25) };
			int[] colours = walls.SelectMany(w => Enumerable.Repeat(w.colour, w.columns)).ToArray();
			CollectionAssert.AreEqual(colours, Enumerable.Range(0, 64).Select(x => c.Pixel(x, middle)));

			int[] heights = Enumerable.Range(0, 64).Select(x => Enumerable.Range(middle, 27).Count(y => c.Pixel(x, y) != sky)).ToArray();
			CollectionAssert.AreEqual(new[]
			{
				27, 27, 27, 27, 27, 27, 26, 25, 24, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 7, 6, 2, 2, 2, 2, 2,
				2, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 27, 27, 27, 27
			}, heights);
		}
	}
}
