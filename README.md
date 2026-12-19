# Bifröst Storage (Valheim)

Lagernetzwerk-Mod für Valheim (BepInEx + Jötunn). Ein **Bifröst-Terminal** verbindet
alle **Bifröst-Truhen** im Umkreis zu einem breiten Fenster rechts neben dem Inventar.

Voraussetzungen: [BepInEx](https://thunderstore.io/c/valheim/p/denikson/BepInExPack_Valheim/) und
[Jötunn](https://thunderstore.io/c/valheim/p/ValheimModding/Jotunn/), auf dem Server und bei allen Spielern.

## Installieren

Fertige Versionen gibt es unter **Releases** (`BifrostStorage-<Version>.zip`). Das Zip hat das Thunderstore-Format,
alles auf oberster Ebene: `BifrostStorage.dll`, `manifest.json` (Version, Abhängigkeiten) und diese README.

- **Vortex / r2modman:** **Mods → Install From File** (oder das Zip ins Fenster ziehen), dann aktivieren und deployen.
- **Von Hand / Server:** `BifrostStorage.dll` nach `BepInEx/plugins` kopieren (gern in einen eigenen Unterordner).

**Dedizierter Server:** Die DLL muss auch auf den Server und zu jedem Mitspieler (Jotunn prüft das beim Verbinden).

## Bauen

Benötigt das .NET SDK (8 oder neuer) und eine Valheim-Installation (Spiel oder Dedicated Server) für die
Spiel-Assemblies. BepInEx, Harmony und Jötunn kommen als NuGet-Pakete.

```powershell
dotnet build -c Release
```

Erzeugt `dist/BifrostStorage-<Version>.zip`. Die `manifest.json` im Repo ist die Vorlage: `version_number` setzt der
Build automatisch, Beschreibung und Abhängigkeiten pflegt man dort. Ein `icon.png` (256×256) im Repo-Ordner kommt
automatisch mit ins Zip. Valheim wird in den Standard-Steam-Ordnern gesucht. Liegt es woanders:
`dotnet build -c Release -p:VALHEIM_INSTALL="<Pfad zu Valheim>"`, die Umgebungsvariable `VALHEIM_INSTALL`, oder
`Local.props.example` nach `Local.props` kopieren (git-ignoriert) und den Pfad eintragen.

## Releases

Jeder Push auf `main` baut die Mod mit GitHub Actions und veröffentlicht ein Release. Die Version kommt aus
`<Version>` in `BifrostStorage.csproj`. Ist diese Version schon veröffentlicht, nimmt der Workflow die nächste freie
Patch-Version (0.6.0 → 0.6.1 → …). Für eine neue Minor- oder Major-Version `<Version>` in der csproj erhöhen.
Gebaut wird dort gegen den Valheim Dedicated Server (per SteamCMD, anonym), Spiel-Dateien liegen nie im Repo.

## Bauteile (Hammer → Sonstiges, Werkbank)

| Teil | Modell | Größe | Kosten (Standard) |
|---|---|---|---|
| Bifröst-Terminal | Runentisch | – | 10 Feines Holz, 2 Bronze, 5 Grauzwergenauge |
| Bifröst-Truhe | verstärkte Truhe | 8×4 | 10 Feines Holz, 2 Eisen, 1 Raffiniertes Eitr |
| Große Bifröst-Truhe | persönliche Truhe, auf die Größe der verstärkten Truhe skaliert | 8×6 | 10 Feines Holz, 4 Schwarzmetall, 2 Raffiniertes Eitr |
| Riesige Bifröst-Truhe | Schwarzmetalltruhe | 8×8 | 10 Yggdrasilholz, 6 Schwarzmetall, 4 Raffiniertes Eitr |

Der Runentisch ist sonst eine Erweiterung des Galdr-Tischs. Beim Terminal ist diese Funktion entfernt, es braucht
keinen Galdr-Tisch. Die große Truhe nutzt das Modell der persönlichen Truhe, öffnet sich aber für alle (Schutzrune
gilt wie bei den anderen Truhen). Die Skalierung wird beim Start aus den Modellmaßen berechnet und steht im Log.

Größe, Kosten und ob eine Stufe baubar ist, stellt der Server ein (`1 - Network` und `4 - Chest tiers`, admin only).
Kosten als Item-Prefabnamen, z. B. `FineWood:10,Iron:2`; Kostenänderungen wirken nach einem Neustart. Größen gelten
für Truhen, die nach der Änderung geladen werden. **Verkleinern kann Gegenstände außerhalb der neuen Größe
verstecken.** Eine abgeschaltete Stufe verschwindet nur aus dem Baumenü, gebaute Truhen bleiben samt Inhalt.

## Bedienung

| Aktion | Wirkung |
|---|---|
| E am Terminal | Netzwerk öffnen |
| E gedrückt halten | Stapel einlagern (wie bei Truhen), weiter halten schließt |
| Klick auf Gegenstand | einen Stapel nehmen |
| Rechtsklick | 1 Stück nehmen |
| Strg + Klick | einen Stapel nehmen (wie Klick) |
| Shift + Klick | Mengendialog: Zahlenfeld, ±1/±10/±100, Slider, „1 Stapel"/„Hälfte"/„Maximum"; Mausrad ±1, mit Shift ±10, mit Strg ±1 Stapel; Enter nimmt, Esc bricht ab. Maximum = was ins Inventar passt |
| Strg + Klick im Inventar / Gegenstand aufs Fenster ziehen | einlagern |
| „Stapeln" | lagert alles ein, was es im Netzwerk schon gibt |
| „Alles einlagern" | lagert alles ein (außer Hotbar, ausgerüstet, EAQS-Slots) |
| Kategorien links | Alle / Waffen / Rüstung / Werkzeug / Essen / Material / Sonstiges |
| „Aufräumen" links unten | räumt die Truhen selbst auf: Teilstapel werden zusammengelegt (bevorzugt in Truhen, die von dem Gegenstand schon am meisten haben, Filter-Truhen zuerst), mit Routing holen Filter-Truhen ihre Gegenstände aus normalen Truhen, danach wird jede Truhe nach Typ und Name sortiert. Die Meldung zeigt, wie viele Slots frei geworden sind |
| Sortieren-Knopf links unten | wechselt Typ → Name → Menge → Gewicht (Gesamtgewicht), wird gespeichert |
| Alt + Fenster ziehen | Fenster verschieben (wird gespeichert) |

Die Statuszeile zeigt Truhen, freie Slots (grün, unter 25 % gelb, unter 10 % rot) und die Gesamtzahl der
Gegenstände. Beim Anschauen zeigt eine Bifröst-Truhe, ob ein Terminal in Reichweite ist und wie voll sie ist.
Das Terminal zeigt, wie viele Bifröst-Truhen in Reichweite stehen.

**Reichweite sehen:** Wie bei Werkbank und Schutzrune erscheint der gestrichelte Kreis des Terminals (Radius =
`Range`), wenn man das Terminal oder eine Bifröst-Truhe anschaut. Beim Platzieren eines Terminals zeigt die
Vorschau ihre künftige Reichweite. Beim Platzieren von Terminal oder Bifröst-Truhe erscheinen außerdem die Kreise
aller Terminals in der Nähe. Der Terminal-Kreis ist hellblau (Config `RangeColor`), damit man ihn nicht mit den
weißen Kreisen von Werkbank & Co. verwechselt.

## Technik & Kompatibilität

- **Inventarzeilen:** Keine feste Zeilenzahl. Jede Zeile des echten Inventars zählt, also auch die beim Händler
  gekaufte Zeile, Zeilen von ValheimPlus und Extra-Zeilen von EAQS. Ausgelassen werden nur Zellen, die
  Equipment & Quick Slots über seine API (`IsSlotCell`) als eigene Slots meldet, sowie ausgerüstete Gegenstände.
- **UI:** Das Fenster liegt rechts neben dem Inventar. Das Crafting-Panel ist ausgeblendet, solange das Terminal
  offen ist. Das Fenster liegt in der UI-Reihenfolge unter den Dialogen des Spiels und kann sie nicht verdecken.
  Die Slots sind das `InventoryGrid` des Spiels (gleiche Icons, Tooltips, Haltbarkeit).
- **Performance:** Truhen werden über eine Liste gefunden, nicht über eine Szenensuche. Alle Truhen werden
  gleichzeitig angefragt, mit dem Öffnen-Mechanismus des Spiels. Der Inhalt erscheint sofort aus den schon geladenen
  Daten. Die Liste wird nur bei Änderungen neu berechnet, die Slots nur seitenweise neu erzeugt.
  Mit `TimingLog = true` stehen die Zeiten in `BepInEx\LogOutput.log`.

## Routing (optional, standardmäßig aus)

Nur wenn der Server `5 - Routing` → `Enabled = true` setzt. Dann öffnet die Taste **^** (links neben der 1, auf
US-Tastaturen **`**), während man eine Bifröst-Truhe anschaut, deren Filter-Dialog:

- Oben der Modus: **Aus**, **Alles, was drin liegt** oder **Ausgewählte Items**.
- Darunter die ausgewählten Items (Klick entfernt), die Items, die gerade in der Truhe liegen (Klick fügt hinzu), und
  eine Suche über alle Items im Spiel (Klick fügt hinzu). Wer ein Item wählt, schaltet damit auf „Ausgewählte Items“.
- **Übernehmen** (oder Enter) speichert, **Abbrechen** (oder Esc / ^) verwirft. Der Hover-Text zeigt den Filter.
- Die Taste lässt sich unter `5 - Routing` → `FilterKey` ändern.

| Modus | Nimmt vom Terminal an | Beim Aufräumen |
|---|---|---|
| aus | alles (normale Truhe) | nimmt Überlauf auf |
| alles, was drin liegt | nur Gegenstände, die schon drin liegen (zuerst) | holt diese aus normalen Truhen |
| ausgewählte Items | nur die gewählten Items, auch wenn die Truhe leer ist (zuerst) | gibt alles andere ab (an passende Filter-Truhen, sonst an normale Truhen) und holt die gewählten Items aus normalen Truhen |

- Was keinen Platz findet, bleibt liegen. Ist eine Filter-Truhe voll, geht der Rest an normale Truhen.
- Eine leere Truhe im Modus „alles, was drin liegt“ nimmt vom Terminal nichts an (steht im Hover-Text).
- Von Hand (oder durch andere Mods) kann weiter alles hineingelegt werden. Der Filter wirkt beim Einlagern über das
  Terminal und beim Aufräumen, das Fremdes wieder ausräumt.
- Die Statuszeile zählt freie Slots getrennt: normale Truhen (für alles) und Filter-Truhen (nur für ihre
  Gegenstände). Die Farbe richtet sich nach den normalen Truhen.
- Ist Routing aus, wird die Einstellung ignoriert (bleibt aber an der Truhe gespeichert).

## Mehrspieler

Truhen werden mit dem Spiel-eigenen `RPC_RequestOpen` beansprucht. Solange das Terminal offen ist, sind sie
„in Benutzung" wie eine geöffnete Truhe. Andere Spieler bekommen „wird benutzt" und können sie nicht gleichzeitig
ändern. Bei einem Verbindungsabbruch gibt das Spiel sie automatisch frei. Reichweite, Schließdistanz und
Truhengröße werden vom Server vorgegeben (admin only).

## Config

`BepInEx\config\info.rusty.bifrost.cfg` (auch im Configuration Manager mit F1)

## Noch nicht drin (Kandidaten für später)

- Favoriten anpinnen
- **Optional, standardmäßig aus:** Crafting direkt aus dem Netzwerk, nur per Server-Config, wegen
  Mod-Kompatibilität und Balance.
- Gamepad-Navigation im Netzwerkfenster
