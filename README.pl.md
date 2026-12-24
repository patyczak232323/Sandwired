<p align="center"><img src="Docs/logo.png" width="128" alt="Logo Sandwired"></p>

<h1 align="center">Sandwired</h1>

<p align="center">
<b>Zacznij od jednej bramki NAND i zbuduj, co chcesz: logikę, pamięć, procesor, cały komputer.</b><br>
Darmowy symulator układów logicznych o otwartym kodzie: Windows, Linux, Android i przeglądarka.<br>
<sub>Od piasku do krzemu, bramka po bramce.</sub>
</p>

<p align="center">
<a href="https://github.com/patyczak232323/Sandwired/releases/latest"><img src="https://img.shields.io/github/v/release/patyczak232323/Sandwired?label=wydanie&color=f5c518" alt="Najnowsze wydanie"></a>
<a href="https://github.com/patyczak232323/Sandwired/releases"><img src="https://img.shields.io/github/downloads/patyczak232323/Sandwired/total?label=pobrania&color=3b82f6" alt="Pobrania"></a>
<a href="LICENSE"><img src="https://img.shields.io/github/license/patyczak232323/Sandwired?label=licencja&color=22c55e" alt="Licencja MIT"></a>
</p>

<p align="center">
<a href="https://patyczak232323.github.io/Sandwired/play/"><b>▶ Zagraj w przeglądarce</b></a> ·
<a href="https://github.com/patyczak232323/Sandwired/releases/latest"><b>Pobierz</b></a> ·
<a href="https://patyczak232323.github.io/Sandwired/pl/">Strona</a> ·
<a href="README.md">English</a>
</p>

<p align="center"><img src="Docs/images/next/editor-pl.png" alt="Sandwired po polsku z otwartym przykładem Computer: 8-bitowy komputer z bramek NAND gra w Snake na kolorowym ekranie 64×64" width="900"></p>

W Sandwired zaczynasz od jednej bramki NAND, łączysz bramki we własne układy, z nich składasz większe układy i tak dalej, aż powstaną rejestry, pamięć RAM i działający procesor. Przykładowe projekty to prawdziwe komputery zbudowane w ten sposób: każdą część możesz otworzyć i zajrzeć do środka, aż do pojedynczych bramek.

**Wszystko jest symulowane od bramek NAND w górę.** Nie ma ukrytych modeli zachowania: procesor w Sandwired to ten sam układ, który połączyłbyś ręcznie. Silnik jest po prostu na tyle szybki, że tego nie czuć.

## Co potrafi

- 🔩 **Prawdziwy sprzęt aż do samego dołu.** Każdy układ, od sumatora po cały procesor, składa się z bramek NAND i układów z nich zbudowanych. Przyspieszenia nigdy nie podmieniają układu na skrót, który działa inaczej; testy porównują je z silnikiem bramkowym.
- ⚡ **Szybki przy dużych układach.** Deterministyczny silnik zdarzeniowy, z układami kompilowanymi w locie (JIT) i zapamiętanymi w tablicach, uruchamia 8-bitowe procesory z prędkością tysięcy taktów zegara na sekundę. [Jak to działa (po angielsku)](Docs/how-it-works.md).
- 🎮 **Albo na karcie graficznej (eksperymentalnie).** Przez Vulkan, na kartach NVIDIA, AMD i Intel, bez instalowania czegokolwiek: Ustawienia > Symulacja. Dalej liczy każdą bramkę; tryb AUTO sam mierzy, co jest szybsze dla Twojego układu.
- 🎯 **Zawsze ten sam wynik.** Wszystkie bramki w kroku przełączają się jednocześnie, więc wynik nie zależy od kolejności liczenia bramek.
- 🔌 **Rozmowa z prawdziwymi programami.** Układ PORT wymienia bajty z programami na Twoim komputerze przez TCP, a ROM potrafi wczytać program z pliku i odświeżyć go, gdy plik się zmieni.
- ☁️ **Pokazuj, co budujesz.** Galeria projektów innych ludzi ze zrzutami i opisami, linki otwierające projekt w przeglądarce i zapis projektów w chmurze na wszystkich twoich urządzeniach. Wszystko dobrowolne, bez e-maila. [Jak to działa](Docs/cloud.pl.md).
- 🕹️ **Ekran, klawisze i dźwięk.** Kolorowy ekran 64×64, klawiatura i brzęczyk: wystarczy, żeby pisać gry na własnoręcznie zbudowany sprzęt.
- 🐞 **Narzędzia do szukania błędów.** Tablice prawdy, pułapki na pinach, przebiegi czasowe, powtórki i diagnostyka układów, które się nie stabilizują.
- 📤 **Eksport** do Veriloga, SVG i PNG.
- 🇵🇱 **Po polsku i po angielsku.**
- 📱 **Działa wszędzie.** Windows, Linux, Android (z obsługą dotykiem i klawiszami na ekranie) i każda nowoczesna przeglądarka.

## Pobieranie

| Platforma | Plik |
| --- | --- |
| 🌐 Przeglądarka | **[Zagraj teraz](https://patyczak232323.github.io/Sandwired/play/)**, bez instalacji |
| 🪟 Windows | [`Sandwired-Windows-x64.zip`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Windows-x64.zip) |
| 🐧 Linux | [`Sandwired-Linux-x86_64.zip`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Linux-x86_64.zip) |
| 🤖 Android | [`Sandwired-Android-arm64.apk`](https://github.com/patyczak232323/Sandwired/releases/latest/download/Sandwired-Android-arm64.apk) (eksperymentalnie) |

Na Linuksie najpierw nadaj prawo uruchamiania: `chmod +x Sandwired && ./Sandwired`.

Aplikacja sama sprawdza nowe wersje i potrafi się zaktualizować na Windowsie, Linuksie i Androidzie. Można to wyłączyć w ustawieniach.

## Przykłady do rozebrania

Przy pierwszym uruchomieniu Sandwired instaluje trzy przykładowe projekty. Są zbudowane tak, jak zbudowałbyś je ręcznie: najpierw małe układy, potem większe z nich złożone, a części ułożone w kolejności, w jakiej płyną sygnały. Każdy z nich to bramki NAND aż do samego dołu.

| Projekt | Co to jest |
| --- | --- |
| **Basics** | NOT, AND, OR, XOR i multiplekser z bramek NAND, półsumator i sumator, sumator 4-bitowy, zatrzaski, przerzutnik D, liczniki i dekoder 7-segmentowy, z przełącznikami i wyświetlaczem do wypróbowania. |
| **Clock** | Zegar cyfrowy GG:MM:SS na sześciu cyfrach, tyka co sekundę. H i M go ustawiają, R zeruje. |
| **Computer** | 8-bitowy komputer: ALU, rejestry, flagi, układ sterujący z bramek, 64 bajty RAM z przerzutników, ROM z programem, kolorowy ekran 64×64 i wyświetlacz wyniku. Gra w Snake; sterujesz klawiszami W A S D. Program to plik tekstowy w folderze `Programs` projektu. |

## Programy i porty

**ROM z pliku.** Kliknij ROM prawym przyciskiem, wybierz Edytuj, naciśnij Otwórz folder i wrzuć tam plik. Potem wybierz go w polu Plik z programem. Gdy plik się zmieni, ROM wczyta go od nowa, a symulacja zacznie się od początku, więc możesz trzymać własny asembler otwarty obok Sandwired. Pliki `.hex`/`.txt` (słowa 16-bitowe szesnastkowo, jak w Logisimie i `$readmemh` Veriloga) i `.bin`.

**Układ PORT** wymienia bajty z każdym programem, który połączy się przez TCP z `127.0.0.1`. Numer portu ustawisz w Edytuj (na start 5050). Połączyć się mogą tylko programy z tego samego komputera. Pełny opis po polsku, z pinami, przykładami i obwodem echa: [Docs/port.pl.md](Docs/port.pl.md).

<p align="center"><img src="Docs/images/next/port-pl.png" alt="Układ PORT czekający na połączenie przez TCP" width="700"></p>

## Pomoc w rozwoju

Zgłoszenia błędów, układy, które psują symulator, przykładowe projekty i pull requesty są mile widziane. Jak zbudować Sandwired, uruchomić testy silnika bez Unity i wysłać zmianę: [CONTRIBUTING.md](CONTRIBUTING.md) (po angielsku). Zgłoszenia możesz pisać po polsku.

## Podziękowania i licencja

Sandwired zaczął się od [Digital Logic Sim](https://github.com/SebLague/Digital-Logic-Sim) Sebastiana Lague'a i wyrósł na osobny projekt:

| | Digital Logic Sim | Sandwired 1.0 |
|---|---|---|
| Kod C# w `Assets/Scripts` | ok. 21 700 linii | ok. 49 800 linii |
| Silnik symulacji | ok. 1 300 linii | ok. 13 800 linii, napisany od nowa |
| Testy silnika i narzędzia (`Tools/`) | brak | ok. 8 500 linii |

Z 175 plików skryptów Sandwired 71 jest nowych, a tylko 47 zostało bez zmian względem Digital Logic Sim. Nowy jest silnik (zawsze ten sam wynik, dużo szybszy przy dużych układach, sprawdzany testami względem symulacji bramka po bramce), a także kolorowy ekran, narzędzia do debugowania, PORT, eksport do Veriloga, wersje na Androida i do przeglądarki oraz przykładowe komputery. Wygląd edytora i format projektów nadal opierają się na pracy Sebastiana.

Wielkie dzięki dla [Sebastiana](https://github.com/SebLague) za Digital Logic Sim, od którego wszystko się zaczęło.

Licencja MIT, zobacz [LICENSE](LICENSE).

<p align="center"><sub>Jeśli Sandwired Ci się podoba, ⭐ pomaga innym go znaleźć.</sub></p>
