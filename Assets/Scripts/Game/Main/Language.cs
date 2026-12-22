using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Game
{
	// The language of the interface. Texts are written in English where they are drawn, and the
	// UI passes each through Translate: known texts (PolishText) come out in the chosen language,
	// anything else, such as the names of chips and projects, as it is.
	//
	// Known texts in capitals come out in ordinary letters in English too.
	public static class Language
	{
		public enum Choice
		{
			Automatic, // the computer's language
			English,
			Polish
		}

		static readonly Dictionary<string, string> polish = new(StringComparer.OrdinalIgnoreCase);
		// What texts that are not in the table came out as (they are made of a pattern, or unknown).
		static readonly Dictionary<string, string> cache = new();
		const int MaxCached = 4000;

		static bool isPolish;
		static Choice currentChoice;

		public static bool IsPolish => isPolish;

		static Language()
		{
			foreach (string line in PolishText.Table.Split('\n'))
			{
				int split = line.IndexOf(" = ", StringComparison.Ordinal);
				if (split > 0) polish[line.Substring(0, split).Trim()] = line.Substring(split + 3).Trim();
			}
		}

		public static void Set(Choice choice)
		{
			currentChoice = choice;
			bool polishNow = choice == Choice.Polish || choice == Choice.Automatic && Application.systemLanguage == SystemLanguage.Polish;
			if (polishNow != isPolish) cache.Clear();
			isPolish = polishNow;
			UI.Translate = Translate;
		}

		public static string Translate(string text)
		{
			if (string.IsNullOrEmpty(text) || IsChipName(text)) return text;
			if (polish.TryGetValue(text, out string known)) return isPolish ? known : OrdinaryLetters(text);
			if (cache.TryGetValue(text, out string made)) return made;

			if (cache.Count > MaxCached) cache.Clear();
			return cache[text] = Make(text);
		}

		// A chip that happens to have the name of a button keeps it.
		static bool IsChipName(string text)
		{
			Project project = Project.ActiveProject;
			return project?.chipLibrary != null && project.chipLibrary.TryGetChipDescription(text, out Description.ChipDescription chip) && chip.Name == text;
		}

		static string Make(string text)
		{
			// Texts of several lines, and texts padded with spaces.
			if (text.IndexOf('\n') >= 0)
			{
				string[] lines = text.Split('\n');
				for (int i = 0; i < lines.Length; i++) lines[i] = Translate(lines[i]);
				return string.Join("\n", lines);
			}

			// A mark before a name, as on the collections: ▶ BASIC.
			if (text.Length > 2 && text[1] == ' ' && !char.IsLetterOrDigit(text[0])) return text.Substring(0, 2) + Translate(text.Substring(2));

			string trimmed = text.Trim();
			if (trimmed.Length == 0) return text;
			if (trimmed.Length != text.Length && polish.ContainsKey(trimmed))
			{
				string inside = Translate(trimmed);
				string before = text.Substring(0, text.IndexOf(trimmed[0]));
				return (before + inside).PadRight(text.Length);
			}

			return isPolish ? MakePolish(text) : text;
		}

		// Words that stay in capitals.
		static readonly HashSet<string> abbreviations = new() { "GPU", "CPU", "ROM", "RAM", "NAND", "HEX", "TCP", "LUT", "OK", "I/O", "IN/OUT" };

		// NEW CHIP becomes New chip; a text that already has small letters is left alone.
		static string OrdinaryLetters(string text)
		{
			bool anyLetter = false;
			foreach (char c in text)
			{
				if (char.IsLower(c)) return text;
				anyLetter |= char.IsLetter(c);
			}

			if (!anyLetter) return text;
			if (ordinary.TryGetValue(text, out string known)) return known;

			string[] words = text.Split(' ');
			for (int i = 0; i < words.Length; i++)
			{
				string bare = words[i].Trim('(', ')', ':', '.', ',');
				if (!abbreviations.Contains(bare)) words[i] = words[i].ToLowerInvariant();
			}

			string joined = string.Join(" ", words);
			return ordinary[text] = char.ToUpperInvariant(joined[0]) + joined.Substring(1);
		}

		static readonly Dictionary<string, string> ordinary = new();

		// ---- Polish texts with names and numbers in them ----

		static readonly (Regex pattern, Func<Match, string> make)[] patterns =
		{
			Pattern(@"^(\d+) chips?(.*)$", m => Count(m, "układ", "układy", "układów") + Rest(m.Groups[2].Value)),
			Pattern(@"^(\d+) likes?$", m => Count(m, "polubienie", "polubienia", "polubień")),
			Pattern(@"^opened (\d+)$", m => "otwarcia: " + m.Groups[1].Value),
			Pattern(@"^(\d+) in, (\d+) out$", m => $"wejść: {m.Groups[1].Value}, wyjść: {m.Groups[2].Value}"),
			Pattern(@"^(\d+) parts$", m => Count(m, "część", "części", "części")),
			Pattern(@"^(\d+) pins$", m => Count(m, "pin", "piny", "pinów")),
			Pattern(@"^(\d+) programs connected$", m => "połączone programy: " + m.Groups[1].Value),
			Pattern(@"^(\d+) SELECTED$", m => "Zaznaczone: " + m.Groups[1].Value),
			Pattern(@"^\+(\d+) more$", m => "i jeszcze " + m.Groups[1].Value),
			Pattern(@"^(\d+) more: keep typing or use the arrow keys$", m => $"Jeszcze {m.Groups[1].Value}: pisz dalej albo użyj strzałek"),
			Pattern(@"^PLACING (.+)$", m => "Stawianie: " + m.Groups[1].Value),
			Pattern(@"^INSIDE (.+)$", m => "Wnętrze: " + m.Groups[1].Value),
			Pattern(@"^(.+)  •  view only$", m => m.Groups[1].Value + "  •  tylko podgląd"),
			Pattern(@"^  •  NOT SAVED$", m => "  •  niezapisane"),
			Pattern(@"^  •  PAUSED, STEP (\d+)$", m => "  •  pauza, krok " + m.Groups[1].Value),
			Pattern(@"^  •  BREAKPOINT: (.+)$", m => "  •  punkt zatrzymania: " + m.Groups[1].Value),
			Pattern(@"^of (.+)$", m => "z " + m.Groups[1].Value),
			Pattern(@"^Label: (.+)$", m => "Etykieta: " + m.Groups[1].Value),
			Pattern(@"^Key: (.+)$", m => "Klawisz: " + m.Groups[1].Value),
			Pattern(@"^File: (.+)$", m => "Plik: " + m.Groups[1].Value),
			Pattern(@"^input of this chip, (.+)$", m => "wejście tego układu, " + Translate(m.Groups[1].Value)),
			Pattern(@"^output of this chip, (.+)$", m => "wyjście tego układu, " + Translate(m.Groups[1].Value)),
			Pattern(@"^Delete (.+)\?$", m => $"Usunąć {m.Groups[1].Value}?"),
			Pattern(@"^v(\S+)  •  (\d+) ([A-Z][a-z]{2}) (\d{4})$", m => $"v{m.Groups[1].Value}  •  {m.Groups[2].Value} {Rest(" " + m.Groups[3].Value).Trim()} {m.Groups[4].Value}"),
			Pattern(@"^Only on the processor here: (.+)\.$", m => $"Tu tylko na procesorze: {Translate(m.Groups[1].Value)}."),
			Pattern(@"^(.*)  •  not saved$", m => m.Groups[1].Value + "  •  niezapisane"),
			Pattern(@"^Remove: (.+)$", m => "Usuń: " + m.Groups[1].Value),
			Pattern(@"^FULL LUT: ENABLED \((\d+) bits\)$", m => "Włączona, wejście: " + Count(m, "bit", "bity", "bitów")),
			Pattern(@"^CACHE: HYBRID \((\d+) LUT\)$", m => "Włączona dla układów w środku: " + m.Groups[1].Value),
			Pattern(@"^Reason: too many input bits \((\d+) > (\d+)\)$", m => $"Za dużo bitów na wejściu ({m.Groups[1].Value}, najwięcej {m.Groups[2].Value})."),
			Pattern(@"^Reason: LUT too large \((.+) > (.+)\)$", m => $"Wyniki zajęłyby za dużo pamięci ({m.Groups[1].Value}, najwięcej {m.Groups[2].Value})."),
			Pattern(@"^RAM: (\d+) nested LUT\(s\), background$", m => "Pamięć: układy w środku: " + m.Groups[1].Value),
			Pattern(@"^RAM: queued \| (.+)$", m => "Pamięć: czeka w kolejce | " + m.Groups[1].Value),
			Pattern(@"^RAM: queued (.+) \(background\)$", m => "Pamięć: czeka w kolejce " + m.Groups[1].Value),
			Pattern(@"^RAM: building (.+) \(background\)$", m => "Pamięć: liczenie w tle " + m.Groups[1].Value),
			Pattern(@"^RAM: (\S+/\S+ \| [^|]+?)( \| build (.+))?$", m => "Pamięć: " + m.Groups[1].Value + (m.Groups[2].Success ? " | policzone w " + m.Groups[3].Value : "")),
			Pattern(@"^DISK: loaded in (.+)$", m => "Dysk: wczytane w " + m.Groups[1].Value),
			Pattern(@"^(DISK: [A-Z ]+?) \| (.+)$", m => Translate(m.Groups[1].Value) + " | " + m.Groups[2].Value),
			Pattern(@"^STOPPED: (.+)$", m => "Zatrzymano: " + m.Groups[1].Value),
			Pattern(@"^TAP THE BOARD TO PLACE (.+)$", m => "Stuknij planszę, żeby postawić: " + PlacingWhat(m.Groups[1].Value)),
			Pattern(@"^(.+) can't go inside itself\. Start a NEW CHIP to use it\.$", m => $"{m.Groups[1].Value} nie wejdzie sam w siebie. Zacznij nowy układ, żeby go użyć."),
			Pattern(@"^Move ""(.+)"" to deleted projects\?$", m => $"Przenieść „{m.Groups[1].Value}” do usuniętych projektów?"),
			Pattern(@"^Requires version (.+) or later\.$", m => $"Wymaga wersji {m.Groups[1].Value} lub nowszej."),
			Pattern(@"^Single bit: (.+) is bit (\d+)\.$", m => $"Pojedynczy bit: {m.Groups[1].Value} to bit {m.Groups[2].Value}."),
			Pattern(@"^(\d+) bits$", m => Count(m, "bit", "bity", "bitów")),
			Pattern(@"^WIRE: (.+)$", m => "Przewód: " + m.Groups[1].Value),
			Pattern(@"^PIN: (.+)$", m => "Pin: " + m.Groups[1].Value),
			Pattern(@"^(.+)  \[ALL PROJECTS\]$", m => m.Groups[1].Value + "  [wszystkie projekty]"),
			Pattern(@"^(.+)  \[GLOBAL\]$", m => m.Groups[1].Value + "  [globalny]"),
			Pattern(@"^(.+) Find it in (.+)\.$", m => $"{Translate(m.Groups[1].Value)} Znajdziesz go w {m.Groups[2].Value}."),
			Pattern(@"^(.+) Copy to Downloads failed\.$", m => $"{Translate(m.Groups[1].Value)} Nie udało się skopiować do Pobranych."),
			Pattern(@"^It is used by (.+) and (\d+) others\.$", m => $"Używają go {Translate(m.Groups[1].Value)} i {Count(m, 2, "inny", "inne", "innych")}."),
			Pattern(@"^It is used by (.+) and (.+)\.$", m => $"Używają go {Translate(m.Groups[1].Value)} i {m.Groups[2].Value}."),
			Pattern(@"^It is used by (.+)\.$", m => $"Używa go {Translate(m.Groups[1].Value)}."),
			Pattern(@"^Are you sure you want to delete this collection\? The chips inside of it will be moved to (.+)\.$", m => $"Na pewno usunąć tę kolekcję? Jej układy trafią do {m.Groups[1].Value}."),
			Pattern(@"^Programs connect to (.+)$", m => "Programy łączą się z " + m.Groups[1].Value),
			Pattern(@"^AT MOST (\d+)$", m => "Najwyżej " + m.Groups[1].Value),
			Pattern(@"^A number from (\d+) to (\d+)$", m => $"Liczba od {m.Groups[1].Value} do {m.Groups[2].Value}"),
			Pattern(@"^line (\d+): not an Intel HEX record$", m => $"wiersz {m.Groups[1].Value}: to nie jest rekord Intel HEX"),
			Pattern(@"^line (\d+): the checksum is wrong$", m => $"wiersz {m.Groups[1].Value}: zła suma kontrolna"),
			Pattern(@"^line (\d+): (.+) is not a 16-bit word$", m => $"wiersz {m.Groups[1].Value}: {m.Groups[2].Value} to nie 16-bitowe słowo"),
			Pattern(@"^(\d+) WORDS  /  (\d+) BIT$", m => $"słowa: {m.Groups[1].Value}, bity: {m.Groups[2].Value}"),
			Pattern(@"^TRUTH TABLE  /  (.+)$", m => "Tabela prawdy  /  " + m.Groups[1].Value),
			Pattern(@"^EXPORT  /  (.+)$", m => "Eksport  /  " + m.Groups[1].Value),
			Pattern(@"^BREAKPOINT  /  (.+)$", m => "Punkt zatrzymania  /  " + m.Groups[1].Value),
			Pattern(@"^(\d+) ROWS$", m => "wiersze: " + m.Groups[1].Value),
			Pattern(@"^Nothing matches (.+)$", m => "Nic nie pasuje do " + m.Groups[1].Value),
			Pattern(@"^FRAME (\d+)   \|   (.+)$", m => $"krok {m.Groups[1].Value}   |   {Translate(m.Groups[2].Value)}"),
			Pattern(@"^gates (\d+)   signals (\d+)   targets (\d+)$", m => $"bramki {m.Groups[1].Value}   sygnały {m.Groups[2].Value}   cele {m.Groups[3].Value}"),
			Pattern(@"^Last profile: (.+) ms   \|   gates (\d+)   \|   delta (\d+)$", m => $"Ostatni pomiar: {m.Groups[1].Value} ms   |   bramki {m.Groups[2].Value}   |   fale {m.Groups[3].Value}"),
			Pattern(@"^(\S+) steps/s   \|   (\S+) us avg   \|   (\S+) us max$", m => $"{m.Groups[1].Value} kroków/s   |   średnio {m.Groups[2].Value} µs   |   najwyżej {m.Groups[3].Value} µs"),
			Pattern(@"^Recording (\d+) frames\.\.\.$", m => $"Nagrywam, kroki: {m.Groups[1].Value}..."),
			Pattern(@"^Replay OK: (\d+) frames matched$", m => $"Powtórka zgodna: {m.Groups[1].Value} kroków"),
			Pattern(@"^Replay FAILED: (.+)$", m => "Powtórka niezgodna: " + m.Groups[1].Value),
			Pattern(@"^\+ (\d+) MORE PROBES$", m => $"i jeszcze próbniki: {m.Groups[1].Value}"),
			Pattern(@"^(\d+)b   NOW (\S+)   TRANSITIONS (\d+)$", m => $"{m.Groups[1].Value} b   teraz {m.Groups[2].Value}   zmiany {m.Groups[3].Value}"),
			Pattern(@"^steps/s(.*)$", m => "kroki/s" + m.Groups[1].Value),
			Pattern(@"^(\d+) SAMPLED ROWS / (\d+) INPUT BITS$", m => $"wiersze (próbka): {m.Groups[1].Value}, bity wejść: {m.Groups[2].Value}"),
			Pattern(@"^Test recorded \((\d+) rows\)\.$", m => $"Zapisano test ({m.Groups[1].Value} wierszy)."),
			Pattern(@"^TEST PASSED \((.+)\)$", m => $"Test zaliczony ({m.Groups[1].Value})"),
			Pattern(@"^TEST FAILED: (\d+) rows\. Row (\d+): (.+) = (.+), expected (.+)$", m => $"Test niezaliczony: wiersze {m.Groups[1].Value}. Wiersz {m.Groups[2].Value}: {m.Groups[3].Value} = {m.Groups[4].Value}, oczekiwano {m.Groups[5].Value}"),
			Pattern(@"^No truth table: (.+)$", m => "Brak tabeli prawdy: " + m.Groups[1].Value),
			Pattern(@"^Now: pause when (.+)$", m => "Teraz: zatrzymaj, gdy " + m.Groups[1].Value),
			Pattern(@"^DISPLAYS \((\d+)\):?$", m => $"Wyświetlacze ({m.Groups[1].Value})"),
			Pattern(@"^Show grid(.*)$", m => "Pokazuj siatkę" + m.Groups[1].Value, RegexOptions.Singleline),
			Pattern(@"^Sim Status(.*)$", m => "Symulacja" + m.Groups[1].Value, RegexOptions.Singleline),
			Pattern(@"^This project requires version (.+) or later\.$", m => $"Ten projekt wymaga wersji {m.Groups[1].Value} lub nowszej."),
			Pattern(@"^Drag parts in from the left, or press (.+) and type a name\. Drag from pin to pin to wire them\.$", m => $"Przeciągnij części z lewej albo naciśnij {m.Groups[1].Value} i wpisz nazwę. Przewód pociągnij od pinu do pinu."),
			Pattern(@"^Sandwired v(\S+) is the latest version$", m => $"Masz najnowszą wersję, v{m.Groups[1].Value}"),
			Pattern(@"^Sandwired v(\S+) is available$", m => $"Jest nowa wersja, v{m.Groups[1].Value}"),
			Pattern(@"^Downloading v(\S+): (.+)$", m => $"Pobieram v{m.Groups[1].Value}: {m.Groups[2].Value}"),
			Pattern(@"^Unpacking v(\S+)\.\.\.$", m => $"Rozpakowuję v{m.Groups[1].Value}..."),
			Pattern(@"^Installing v(\S+)\.\.\.$", m => $"Instaluję v{m.Groups[1].Value}..."),
			Pattern(@"^Update failed: (.+)$", m => "Aktualizacja się nie udała: " + m.Groups[1].Value),
			Pattern(@"^CLEAR (\d+) BREAKPOINTS?$", m => $"Usuń punkty zatrzymania ({m.Groups[1].Value})"),
			Pattern(@"^Version (\S+) \((.+)\)$", m => $"Wersja {m.Groups[1].Value} ({m.Groups[2].Value})"),
			Pattern(@"^Taken out of (.+): (.+)$", m => $"Wyjęto z {m.Groups[1].Value}: {m.Groups[2].Value}"),
			Pattern(@"^And (\d+) more\.$", m => $"I jeszcze: {m.Groups[1].Value}."),
			Pattern(@"^Changes from (.+)\.$", m => $"Zmiany z {m.Groups[1].Value}."),
			Pattern(@"^UPDATE TO v(\S+)$", m => "Aktualizuj do v" + m.Groups[1].Value),
			Pattern(@"^DOWNLOAD v(\S+)$", m => "Pobierz v" + m.Groups[1].Value)
		};

		static (Regex, Func<Match, string>) Pattern(string pattern, Func<Match, string> make, RegexOptions options = RegexOptions.None) => (new Regex(pattern, options | RegexOptions.CultureInvariant), make);

		static string MakePolish(string text)
		{
			foreach ((Regex pattern, Func<Match, string> make) in patterns)
			{
				Match match = pattern.Match(text);
				if (match.Success) return make(match);
			}

			// A heading with a colon: DISPLAY: is DISPLAY.
			if (text.Length > 1 && text[^1] == ':' && polish.ContainsKey(text[..^1])) return Translate(text[..^1]) + ":";

			// A message put together from known sentences.
			List<string> sentences = Sentences(text);
			if (sentences.Count > 1)
			{
				bool any = false;
				for (int i = 0; i < sentences.Count; i++)
				{
					string translated = Translate(sentences[i]);
					any |= !ReferenceEquals(translated, sentences[i]) && translated != sentences[i];
					sentences[i] = translated;
				}

				if (any) return string.Join(" ", sentences);
			}

			return text;
		}

		// Splits after . ? or ! followed by spaces.
		static List<string> Sentences(string text)
		{
			List<string> sentences = new();
			int start = 0;
			for (int i = 0; i < text.Length - 1; i++)
			{
				if (text[i] is not ('.' or '?' or '!') || text[i + 1] != ' ') continue;
				int next = i + 1;
				while (next < text.Length && text[next] == ' ') next++;
				if (next == text.Length) break;
				sentences.Add(text.Substring(start, i + 1 - start));
				start = next;
				i = next - 1;
			}

			sentences.Add(text.Substring(start));
			return sentences;
		}

		static string PlacingWhat(string what) => what switch
		{
			"IT" => "część",
			"THEM" => "części",
			"THE INPUT" => "wejście",
			"THE OUTPUT" => "wyjście",
			_ => what
		};

		static string Count(Match match, string one, string few, string many) => Count(match, 1, one, few, many);

		static string Count(Match match, int group, string one, string few, string many)
		{
			string number = match.Groups[group].Value;
			if (!int.TryParse(number, out int n)) return number + " " + many;
			bool isFew = n % 10 is >= 2 and <= 4 && n % 100 is not (>= 12 and <= 14);
			return number + " " + (n == 1 ? one : isFew ? few : many);
		}

		static readonly string[] englishMonths = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
		static readonly string[] polishMonths = { "sty", "lut", "mar", "kwi", "maj", "cze", "lip", "sie", "wrz", "paź", "lis", "gru" };

		// The part of a project's summary about when it was saved.
		static string Rest(string text)
		{
			text = text.Replace("in the cloud", "w chmurze").Replace("saved today", "zapisany dziś").Replace("saved yesterday", "zapisany wczoraj").Replace("saved ", "zapisany ");
			for (int i = 0; i < englishMonths.Length; i++) text = text.Replace(" " + englishMonths[i], " " + polishMonths[i]);
			return text;
		}
	}
}
