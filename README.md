<p align="center">
  <img src="src/LiLO.App/Assets/app.png" alt="LiLO" width="128" />
</p>

# LiLO – Lilith's Light Organizer

Lokale Windows-Anwendung zur Steuerung von Lichtquellen – ohne Cloud, ohne Hersteller-App. Derzeit unterstützt: **Yeelight** über die LAN-API. Weitere Hersteller und Lichtquellen sind geplant; die Architektur ist dafür herstellerunabhängig ausgelegt (siehe [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)).

> Privates Projekt in aktiver Entwicklung. Nicht mit Yeelight, Xiaomi oder Microsoft verbunden.

<p align="center">
  <img src="docs/media/lilo-preview.gif" alt="LiLO Vorschau" width="640" />
</p>

## Funktionen

- **Geräte:** automatische Suche (SSDP), manuelles Hinzufügen, mehrere Lampen, Gruppen
- **Steuerung:** Ein/Aus, Helligkeit, Weißton (Kelvin), RGB/HSV, Farbwahl, Presets
- **Szenen und Animationen:** Zustände speichern/laden, lampenseitige Farbabläufe
- **Profile und Farben:** Profile anlegen, bearbeiten, duplizieren, löschen; Farbfelder überall; Eingabe als Hex, RGB, HSV oder Farbname; eigene Farben für Musik-Modi und Ambilight-Sättigung; Sync-Profile speichern
- **Einstellungen:** Geräteverwaltung, Farbschema, Autostart, Tray-Verhalten; Export/Import der gesamten Konfiguration sowie einzelner Profile
- **Ambilight:** ganzer Bildschirm, Bereiche (oben/unten/links/rechts), Zonen für mehrere Lampen, Gaming-Modus (bis 30 FPS); Monitorauswahl bei mehreren Bildschirmen, frei aufziehbarer Bildbereich (z. B. für Teamfarben) mit Durchschnitts- oder dominanter Farbe und Filter für graue Pixel. Die Helligkeit kann fest eingestellt werden oder zwischen Mindest- und Maximalwert der Bildhelligkeit folgen. Im bildabhängigen Modus kann die Lampe bei dunklem Bild wahlweise minimal dimmen, ausschalten oder halten (mit einstellbarer Schwelle). Die Helligkeit wird unabhängig vom Farbfilter über den ausgewählten Bereich gemessen.
- **Musik:** Windows-Wiedergabe oder Mikrofon mit auswählbarem Audiogerät, alternativ eine einzelne Anwendung. Automatische Pegelanpassung gleicht unterschiedliche Lautstärken aus, ohne die Wiedergabe zu verändern. Im Pegelmodus beziehen sich die Farben für leise und laut auf den jüngsten Musikverlauf statt auf absolute Lautstärke; bei gleichmäßigem Material bleiben die Farben entsprechend ruhiger. Die Lichtwirkung ist zwischen ruhig, ausgewogen und lebendig wählbar. Rauschschwelle und Eingangspegel sind unter erweiterten Einstellungen verfügbar; die voreingestellte Rauschschwelle unterscheidet Mikrofon und digitale Quellen, wird aber nicht automatisch eingemessen. Die Auswahl und Einstellungen lassen sich in Sync-Profilen speichern. Anwendungs-Audio nutzt die Windows-Prozessaufnahme und keine einzelne Geräteauswahl.
- **Beat-Ausschlag:** Ein eigener Musikmodus erkennt Bassimpulse und erzeugt Helligkeitsimpulse statt einen Takt vorherzusagen. Ruhe- und Impulshelligkeit sowie feste oder wechselnde Farben sind einstellbar. Ohne erkannte Beats bleibt die Lampe auf der Ruhehelligkeit; die Erkennung ist abhängig vom Audiomaterial und kann Schläge übersehen oder andere Bassimpulse erkennen.
- **Musik:** Pegel, Frequenzbänder (Bass/Mitten/Höhen) und Beat-Impulse; Quellen: Windows-Wiedergabe, Mikrofon oder einzelne Anwendung
- **Live-Anzeigen:** Messwerte (CPU, RAM, Akku, Datenträger …) als fließender Farbverlauf
- **Trigger (WENN → DANN):** Netzwerk, CPU/RAM, Prozess gestartet/beendet, Akku, Netzteil, Sitzung gesperrt, Leerlauf, Download fertig u. a.
- **Zeitpläne:** zeitgesteuerte Regeln (z. B. 6500 K morgens, 2700 K abends)
- **Komfort:** Hell/Dunkel-Design, Tray-Icon, Autostart, einzelne Instanz; ein erneuter Start öffnet das bereits laufende Fenster

## Voraussetzungen

- Windows 10 (Build 19041) oder neuer, Windows 11 empfohlen
- .NET 10 SDK zum Bauen (die veröffentlichte EXE ist eigenständig)
- Yeelight: *LAN Control* in der Lampen-Einstellung aktiviert; Lampe und PC im selben Netz

## Bauen und starten

```powershell
dotnet build
dotnet test
dotnet run --project src\LiLO.App
```

Einzelne, eigenständige EXE (`publish\LiLO.exe`):

```powershell
dotnet publish src\LiLO.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Die Lösung `LiLO.sln` lässt sich direkt in Visual Studio öffnen. Autostart funktioniert nur mit der veröffentlichten EXE.

## Hinweise zum Betrieb

- **Firewall:** Ambilight und Musik nutzen den Yeelight-Music-Mode; die Lampe verbindet sich zu LiLO zurück. Beim ersten Start bitte den Zugriff im privaten Netz erlauben.
- **Spiele:** Im exklusiven Vollbild kann die Bildschirmaufnahme schwarz bleiben; Fenster- oder randloser Modus funktioniert.
- **Sync und Live-Anzeige:** Beim Start einer Sync-Sitzung werden Live-Anzeigen deaktiviert; beim Stoppen wird der vorherige Lampenzustand wiederhergestellt.
- **Daten:** Konfiguration in `%APPDATA%\LiLO\config.json`, Fehlerprotokoll in `%APPDATA%\LiLO\error.log`.

## Projektstruktur

| Pfad | Inhalt |
|---|---|
| `src/LiLO.Core` | Kernlogik ohne UI (Geräte, Treiber, Szenen, Trigger, Ambilight, Audio, Sync) |
| `src/LiLO.App` | WPF-Oberfläche |
| `tests/LiLO.Core.Tests` | Unit-Tests mit Fake-Lampe |
| `docs` | Architektur und Entwicklungsnotizen |

## Technologien

.NET 10, WPF, [NAudio](https://github.com/naudio/NAudio) (MIT), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT), Microsoft.Extensions.Hosting/Logging (MIT).

## Autorin und Lizenz

Entwickelt von **Lilith Frahm**. Copyright © 2026 Lilith Frahm. Alle Rechte vorbehalten.
