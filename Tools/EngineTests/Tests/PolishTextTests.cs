using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Game;
using NUnit.Framework;

namespace DLS.Tests
{
	public class PolishTextTests
	{
		static IEnumerable<string> Lines => PolishText.Table.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);

		[Test]
		public void EveryLineIsATextAndItsTranslation()
		{
			foreach (string line in Lines)
			{
				int split = line.IndexOf(" = ", StringComparison.Ordinal);
				Assert.Greater(split, 0, line);
				Assert.Greater(line.Length, split + 3, line);
			}
		}

		// Texts are found whether or not they are in capitals, so one text has one translation.
		[Test]
		public void NoTextIsTranslatedInTwoWays()
		{
			foreach (IGrouping<string, string> same in Lines.GroupBy(line => line.Substring(0, line.IndexOf(" = ", StringComparison.Ordinal)).ToLowerInvariant()))
			{
				Assert.AreEqual(1, same.Select(line => line.Substring(line.IndexOf(" = ", StringComparison.Ordinal))).Distinct().Count(), same.Key);
			}
		}
	
		[TearDown]
		public void BackToEnglish() => Language.Set(Language.Choice.English);

		static string Polish(string text)
		{
			Language.Set(Language.Choice.Polish);
			return Language.Translate(text);
		}

		// Messages put together from known sentences come out whole in Polish.
		[TestCase("Are you sure you want to delete this chip? It is not used anywhere.", "Na pewno usunąć ten układ? Nigdzie go nie użyto.")]
		[TestCase("This chip has changes that are not saved. Save them first?", "Ten układ ma niezapisane zmiany. Zapisać je najpierw?")]
		[TestCase("AT MOST 15", "Najwyżej 15")]
		[TestCase("DISPLAY:", "Wyświetlanie:")]
		[TestCase("PIN: CLK", "Pin: CLK")]
		[TestCase("Single bit: OUT 3 is bit 3.", "Pojedynczy bit: OUT 3 to bit 3.")]
		[TestCase("8 bits", "8 bitów")]
		[TestCase("4 bits", "4 bity")]
		[TestCase("Computer  •  not saved", "Computer  •  niezapisane")]
		[TestCase("v1.0.0  •  12 Dec 2026", "v1.0.0  •  12 gru 2026")]
		[TestCase("Only on the processor here: no Vulkan driver.", "Tu tylko na procesorze: brak sterownika Vulkana.")]
		[TestCase("Are you sure you want to delete this chip? It is used by the CURRENT CHIP and 3 others.", "Na pewno usunąć ten układ? Używają go otwarty układ i 3 inne.")]
		public void ComposedTextsAreTranslated(string english, string polish) => Assert.AreEqual(polish, Polish(english));

		// A sentence nobody translated stays as it is, and so does the rest of its message.
		[Test]
		public void UnknownSentencesStayAsTheyAre()
		{
			const string text = "Something new happened. Nobody wrote this down.";
			Assert.AreEqual(text, Polish(text));
		}

		// Every pin description is in the table, so hovering a pin never shows English.
		[Test]
		public void EveryPinDescriptionIsTranslated()
		{
			ChipLibrary library = TestLibrary.Create();
			List<string> missing = new();
			foreach (DLS.Description.ChipDescription chip in library.allChips)
			{
				if (!library.IsBuiltinChip(chip.Name)) continue;
				foreach (DLS.Description.PinDescription pin in chip.InputPins.Concat(chip.OutputPins))
				{
					if (string.IsNullOrEmpty(pin.Description)) continue;
					if (Polish(pin.Description) == pin.Description) missing.Add(chip.Name + " / " + pin.Name + ": " + pin.Description);
				}
			}

			CollectionAssert.IsEmpty(missing);
		}
	}
}
