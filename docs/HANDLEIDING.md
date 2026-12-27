# Handleiding Mr.index

[English](MANUAL.md)

Op Linux is het menu de knop **☰** rechtsboven. Op Windows staan dezelfde onderdelen in de menu's **Catalogus**, **Schijf** en **Help**.

## Een schijf indexeren

1. Sluit de schijf of USB-stick aan en klik op **Schijf toevoegen...** (Ctrl+T).
2. Kies de schijf, of klik op **Alleen een map kiezen...** om één map te indexeren.
3. Geef ze een naam, en als je wilt een bewaarplaats zoals "doos 3 in de kelder".
4. Klik op **Indexeren**. Je kunt de schijf nu doorzoeken, ook als ze niet meer aangesloten is.

Opties in dat venster:

| Optie | Wat het doet |
|---|---|
| Archieven indexeren | toont ook wat er in `.zip`-bestanden zit, en met 7-Zip ook in `.rar`, `.7z`, `.tar`, `.iso`... Dit kost de meeste tijd |
| Bij wachtwoord | wachtwoord vragen, of het archief overslaan |
| Bij leesfouten | overslaan en verdergaan, of telkens vragen |
| Bewaren in | waar dit indexbestand komt. Elke schijf heeft een eigen bestand |

**Systeemschijf:** afgeschermde mappen zijn alleen leesbaar met beheerdersrechten. Vink op Linux **Als beheerder indexeren** aan.
Klik op Windows op **Herstarten als administrator**.

## De balk bovenaan

De balk toont info over de gekozen schijf. Tijdens het indexeren zie je de voortgang, en daarna het resultaat.

| Knop | Wat hij doet |
|---|---|
| ▶ Bijwerken | leest de gekozen schijf opnieuw. Staat "Alle schijven" aan: alle aangesloten schijven |
| ⏸ Pauze / ▶ Verder | pauzeert tussen twee mappen |
| ⏹ | stopt, en maakt ook de wachtrij leeg. De bestaande index blijft zoals hij was |

Je kunt intussen gewoon zoeken. Schijven die je ondertussen toevoegt, komen in een wachtrij.

Kleuren van het resultaat: groen is klaar, oranje is klaar maar onvolledig, rood is mislukt, grijs is door jou gestopt.
Na het bijwerken zie je ook hoeveel bestanden nieuw, verdwenen en gewijzigd zijn.

## Tekens in de lijst met schijven

- **Groen bolletje** (Windows: groen schijficoon): de schijf is nu aangesloten.
- **Oranje driehoekje**: de index is onvolledig, omdat er iets niet leesbaar was. **Leesfouten bekijken...** toont wat.
  Een beschadigd archief telt ook mee, dus het betekent niet altijd dat de schijf zelf kapot is.

## Zoeken

| Typ | Vindt |
|---|---|
| `vakantie 2019` | beide woorden, in de naam of in een bovenliggende map |
| `"mijn vakantie"` | exact deze woordgroep |
| `vakantie *.jpg` | `*` is eender wat, `?` is één teken |
| `vakantie -2019` | zonder 2019 in naam of map |
| `doos3 *.mkv` | schijfnaam en bewaarplaats tellen mee |

Naast het zoekvak kun je filteren op type, grootte en schijf.

## Een index bijwerken

Druk op **F5** voor de gekozen schijf, of op **Shift+F5** voor alle aangesloten schijven.

Een schijf wordt herkend aan het serienummer van de partitie. Een andere stationsletter of USB-poort maakt dus niet uit.
Heb je de schijf geformatteerd of naar een nieuwe gekopieerd, dan is dat nummer veranderd: druk op F5 en kies **Aanwijzen...**

Komen er bij het bijwerken leesfouten bij, dan vraagt Mr.index welke index je wilt houden. Houd de oude als de schijf het aan het begeven is.

## Waar alles bewaard wordt

Indexen worden automatisch bewaard, standaard in de map `Mr.index` bij je documenten. Die map wijzig je bij **Instellingen...**
De vorige versie blijft telkens ernaast staan als `.bak`. De bestanden werken op Windows en op Linux.

De instellingen staan in `~/.config/mrindex` (Linux) of `%APPDATA%\Mr.index` (Windows). Bij het verwijderen van het programma blijven je indexen staan.

## Versleuteling

Met **Versleuteling...** worden al je indexen versleuteld met één sleutelbestand en een wachtwoord. Om ze te openen heb je drie dingen nodig:
de indexbestanden, het sleutelbestand en het wachtwoord.

- **Zonder versleuteling is een index alleen ingepakt.** In een teksteditor lijkt hij onleesbaar, maar iedereen kan hem met Mr.index openen.
- Je stelt dit één keer in. Het geldt voor al je huidige indexen en voor elke nieuwe.
- **Maak een reservekopie van het sleutelbestand en onthoud het wachtwoord.** Zonder die twee kan niemand de indexen nog openen.
- Klik je het wachtwoord bij het opstarten weg, dan staan je indexen met een slotje in de lijst. Je ziet de inhoud niet en kunt niet zoeken tot je op **Ontgrendelen** klikt.
- Zet het sleutelbestand niet in de cloudmap waar je indexen staan. Mr.index weigert ze samen te bewaren.
- Alleen de indexen worden versleuteld, niet de bestanden op je schijven.

## Taal en thema

Beide staan in het menu, bij **Taal** en **Thema**. Standaard volgen ze je systeem.

## Toetsen

| Toets | |
|---|---|
| Ctrl+T | schijf toevoegen |
| Ctrl+F | zoeken |
| Esc | zoekopdracht wissen |
| F5 / Shift+F5 | gekozen schijf / alle aangesloten schijven bijwerken |
| F2 | eigenschappen: naam, bewaarplaats en opties |
| Ctrl+O | een indexbestand uit een andere map openen |
| Ctrl+E | lijst exporteren naar CSV |
| F1 | zoektips |
