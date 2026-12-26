using System.Collections.Generic;
using DLS.Description;

namespace DLS.Game
{
	// One-line explanations of the pins of the built-in parts, so that a circuit can be read
	// without guessing what each input or output is for. They are kept in one table (rather
	// than next to every Create... call) so the wording stays consistent, and they are shown
	// in the hover tooltip and in the inspector. Custom chips get their descriptions typed in
	// the pin editor. The text is English and goes through Language.Translate, so the Polish
	// interface picks up the translations from PolishText.Table.
	static class BuiltinPinHelp
	{
		static readonly Dictionary<(ChipType Type, string Pin), string> Help = new()
		{
			// ---- Basic chips ----
			{ (ChipType.Nand, "IN A"), "Gate input (1 bit)." },
			{ (ChipType.Nand, "IN B"), "Gate input (1 bit)." },
			{ (ChipType.Nand, "OUT"), "0 only when both inputs are 1 (NAND)." },

			{ (ChipType.TriStateBuffer, "IN"), "Signal passed on to OUT." },
			{ (ChipType.TriStateBuffer, "ENABLE"), "1 conducts, 0 cuts the line off (high impedance)." },
			{ (ChipType.TriStateBuffer, "OUT"), "Tri-state output: drives the line only while ENABLE is 1." },

			{ (ChipType.Clock, "CLK"), "The project clock: flips every N steps, the rate is set in Preferences." },
			{ (ChipType.Pulse, "IN"), "A rising edge starts the pulse." },
			{ (ChipType.Pulse, "PULSE"), "1 for N steps after the edge (the length is set on the chip)." },

			// ---- Memory ----
			{ (ChipType.Rom_256x16, "ADDRESS"), "Word address 0-255." },
			{ (ChipType.Rom_256x16, "OUT A"), "Low byte of the word (bits 0-7)." },
			{ (ChipType.Rom_256x16, "OUT B"), "High byte of the word (bits 8-15)." },

			// ---- Keyboard / audio ----
			{ (ChipType.Key, "OUT"), "1 while the key is held down." },
			{ (ChipType.Buzzer, "PITCH"), "Tone 0-255 (a higher number gives a higher pitch)." },
			{ (ChipType.Buzzer, "VOLUME"), "Loudness 0-15." },

			// ---- 7-segment display ----
			{ (ChipType.SevenSegmentDisplay, "A"), "Segment a (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "B"), "Segment b (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "C"), "Segment c (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "D"), "Segment d (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "E"), "Segment e (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "F"), "Segment f (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "G"), "Segment g (lit when 1)." },
			{ (ChipType.SevenSegmentDisplay, "COL"), "1 switches the colour of the segments." },

			// ---- 16 x 16 colour display ----
			{ (ChipType.DisplayRGB, "ADDRESS"), "Pixel number: 16*y + x (y counted from the bottom, x from the left)." },
			{ (ChipType.DisplayRGB, "RED"), "Red channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB, "GREEN"), "Green channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB, "BLUE"), "Blue channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB, "RESET"), "1 on a rising CLOCK clears the whole back buffer." },
			{ (ChipType.DisplayRGB, "WRITE"), "1 on a rising CLOCK stores the colour at ADDRESS in the back buffer." },
			{ (ChipType.DisplayRGB, "REFRESH"), "1 on a rising CLOCK shows the back buffer on the screen." },
			{ (ChipType.DisplayRGB, "CLOCK"), "Writing, clearing and refreshing happen on the rising edge." },
			{ (ChipType.DisplayRGB, "R OUT"), "Red 0-15 of the pixel shown at ADDRESS." },
			{ (ChipType.DisplayRGB, "G OUT"), "Green 0-15 of the pixel shown at ADDRESS." },
			{ (ChipType.DisplayRGB, "B OUT"), "Blue 0-15 of the pixel shown at ADDRESS." },

			// ---- 64 x 64 colour display ----
			{ (ChipType.DisplayRGB64, "X"), "Column 0-63; (0,0) is the bottom-left pixel." },
			{ (ChipType.DisplayRGB64, "Y"), "Row 0-63, counted from the bottom." },
			{ (ChipType.DisplayRGB64, "RED"), "Red channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB64, "GREEN"), "Green channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB64, "BLUE"), "Blue channel 0-15 (4 bits)." },
			{ (ChipType.DisplayRGB64, "RESET"), "1 on a rising CLOCK clears the whole back buffer." },
			{ (ChipType.DisplayRGB64, "WRITE"), "1 on a rising CLOCK stores the colour at (X, Y) in the back buffer." },
			{ (ChipType.DisplayRGB64, "REFRESH"), "1 on a rising CLOCK shows the back buffer on the screen." },
			{ (ChipType.DisplayRGB64, "CLOCK"), "Writing, clearing and refreshing happen on the rising edge." },
			{ (ChipType.DisplayRGB64, "R OUT"), "Red 0-15 of the pixel shown at (X, Y)." },
			{ (ChipType.DisplayRGB64, "G OUT"), "Green 0-15 of the pixel shown at (X, Y)." },
			{ (ChipType.DisplayRGB64, "B OUT"), "Blue 0-15 of the pixel shown at (X, Y)." },

			// ---- Dot display ----
			{ (ChipType.DisplayDot, "ADDRESS"), "Pixel number 0-255 (16x16, same layout as the RGB display)." },
			{ (ChipType.DisplayDot, "PIXEL IN"), "1 lights the pixel." },
			{ (ChipType.DisplayDot, "RESET"), "1 on a rising CLOCK clears every pixel." },
			{ (ChipType.DisplayDot, "WRITE"), "1 on a rising CLOCK stores PIXEL IN at ADDRESS." },
			{ (ChipType.DisplayDot, "REFRESH"), "1 on a rising CLOCK shows the back buffer on the screen." },
			{ (ChipType.DisplayDot, "CLOCK"), "Writing, clearing and refreshing happen on the rising edge." },
			{ (ChipType.DisplayDot, "PIXEL OUT"), "State of the pixel shown at ADDRESS." },

			// ---- LED ----
			{ (ChipType.DisplayLED, "IN"), "Lights the LED when 1." },

			// ---- Port (talking to programs) ----
			{ (ChipType.Port, "SEND"), "The byte sent with WRITE." },
			{ (ChipType.Port, "WRITE"), "1 on a rising CLOCK sends the byte on SEND." },
			{ (ChipType.Port, "READ"), "1 on a rising CLOCK takes DATA and shows the next byte." },
			{ (ChipType.Port, "CLOCK"), "Sending and receiving happen on the rising edge." },
			{ (ChipType.Port, "DATA"), "The oldest byte that has arrived." },
			{ (ChipType.Port, "READY"), "1 while a byte is waiting to be taken." },
			{ (ChipType.Port, "CONNECTED"), "1 while a program is connected to the port." }
		};

		// Fills in every pin of the chip that has no description yet.
		public static void Fill(ChipDescription chip)
		{
			Fill(chip.InputPins, chip.ChipType);
			Fill(chip.OutputPins, chip.ChipType);
		}

		static void Fill(PinDescription[] pins, ChipType type)
		{
			if (pins == null) return;

			for (int i = 0; i < pins.Length; i++)
			{
				if (pins[i].HasDescription) continue;
				pins[i].Description = Describe(type, pins[i]);
			}
		}

		static string Describe(ChipType type, PinDescription pin)
		{
			if (Help.TryGetValue((type, pin.Name), out string text)) return text;

			// Pins whose names are made up in a loop (split, merge, buses, input/output pins)
			// get their text from the rules below, so every one of them ends up described.
			switch (type)
			{
				case ChipType.Split_4To1Bit:
				case ChipType.Split_8To4Bit:
				case ChipType.Split_8To1Bit:
					return pin.Name.StartsWith("IN")
						? "Value to split into single bits."
						: "Single bit: " + pin.Name + " is bit " + BitIndex(pin.Name) + ".";

				case ChipType.Merge_1To4Bit:
				case ChipType.Merge_1To8Bit:
				case ChipType.Merge_4To8Bit:
					return pin.Name.StartsWith("IN")
						? "Single bit: " + pin.Name + " is bit " + BitIndex(pin.Name) + "."
						: "The bits combined into one value.";

				case ChipType.In_1Bit:
				case ChipType.In_4Bit:
				case ChipType.In_8Bit:
					return "Circuit input: you set the value, the rest of the circuit reads it.";

				case ChipType.Out_1Bit:
				case ChipType.Out_4Bit:
				case ChipType.Out_8Bit:
					return "Circuit output: shows the value the circuit computed.";

				case ChipType.Bus_1Bit:
				case ChipType.Bus_4Bit:
				case ChipType.Bus_8Bit:
					return pin.Name == "IN"
						? "Bus input: connect signals here; all their bits appear on OUT."
						: "Bus output: a copy of all the bits on IN.";

				case ChipType.BusTerminus_1Bit:
				case ChipType.BusTerminus_4Bit:
				case ChipType.BusTerminus_8Bit:
					return "Old bus end: kept so projects from older versions still work.";

				default:
					return null;
			}
		}

		// "OUT C" -> 2, "IN A" -> 0
		static int BitIndex(string pinName)
		{
			char c = pinName[pinName.Length - 1];
			return char.IsLetter(c) ? char.ToUpperInvariant(c) - 'A' : 0;
		}
	}
}
