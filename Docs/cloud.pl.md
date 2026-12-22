# Chmura, udostępnianie i galeria

[In English](cloud.md)

Sandwired działa bez konta i bez internetu. Wszystko na tej stronie jest dodatkiem.

## Galeria

GALERIA w menu głównym pokazuje projekty innych ludzi, z ich zrzutami ekranu i opisami. Przeglądanie, szukanie i otwieranie kopii działa bez konta. Kopia zapisuje się wśród twoich projektów, więc możesz ją dowolnie zmieniać, a oryginał zostaje bez zmian.

Żeby dodać własny projekt, naciśnij przy nim UDOSTĘPNIJ, wpisz tytuł i opis, zrób do czterech zrzutów i naciśnij OPUBLIKUJ W GALERII. ZRÓB ZRZUT otwiera projekt, żeby można było ustawić widok. Na komputerze możesz też włożyć pliki PNG albo JPG do folderu `Exports` projektu. Pierwszy projekt nowego autora pojawia się, gdy obejrzy go człowiek. Ponowna publikacja pod tym samym tytułem zastępuje starszą wersję.

## Linki

UDOSTĘPNIJ > UTWÓRZ LINK daje adres, który możesz wysłać każdemu. Otwiera on stronę z przyciskiem uruchamiającym projekt w przeglądarce i z kodem w rodzaju `ABCD-EFGH` do wpisania w GALERIA > Link albo kod. Kto go otworzy, dostaje kopię projektu z chwili utworzenia linku.

## Zapis w chmurze

W CHMURZE wybierasz projekty, które mają być w niej trzymane. Są wysyłane po każdej zmianie i pojawiają się wszędzie, gdzie się zalogujesz. Projekt zawsze zapisuje się najpierw na twoim komputerze, więc nic nie czeka na internet.

Gdy projekt zmieni się w dwóch miejscach naraz, zostają obie wersje: ta z chmury dostaje w nazwie „(z chmury)”. Chmura trzyma 10 ostatnich wersji projektu, a usunięte projekty przez 30 dni.

## Konto

Nazwa i hasło, bez e-maila. Przy zakładaniu konta raz pokazuje się kod odzyskiwania; to jedyny sposób na powrót, gdy zapomnisz hasła. CHMURA > USUŃ KONTO kasuje konto oraz wszystko, co zapisało i udostępniło.

Limity: 2 MB na projekt, 100 projektów i 50 MB na konto.

## Co jest wysyłane

Do chmury nic, dopóki nie otworzysz galerii, nie wpiszesz kodu albo się nie zalogujesz. Potem:

- projekty włączone w CHMURZE, udostępnione albo opublikowane: ich układy, testy i pliki programów z pamięci ROM, tytuł, opis i wybrane zrzuty,
- twoja nazwa i hasło. Serwer przechowuje hasło tylko jako skrót Argon2,
- adres IP, jak na każdej stronie internetowej. Serwer używa go do ograniczania nadużyć.

Połączenie jest zawsze szyfrowane. Cudze projekty są sprawdzane przed zapisaniem: mogą zawierać tylko układy i dane, nigdy programy uruchamiane na twoim komputerze. Gdy projekt ma układ [PORT](port.pl.md), Sandwired ostrzega przed otwarciem.

Serwer działa pod adresem `https://nea.ovh/api/sandwired/`. CHMURA > INNY SERWER (po wylogowaniu) pozwala wybrać inny.
