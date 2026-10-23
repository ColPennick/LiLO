# LiLO – Architektur

LiLO (**L**ilith's **Li**ght **O**rganizer) steuert Lichtquellen lokal und ohne Cloud. Ziel-Framework: **.NET 10**, UI: **WPF** (MVVM, CommunityToolkit.Mvvm), Hosting: Microsoft.Extensions.Hosting.

Der Kern ist herstellerunabhängig aufgebaut. Der erste implementierte Treiber ist **Yeelight** (LAN-API); weitere Hersteller und Lichtquellen sollen als zusätzliche Treiber hinzukommen, ohne Trigger, Szenen, Scheduler, Ambilight oder Audio-Sync zu ändern.

## Projektstruktur

```
src/
  LiLO.Core/            keine UI-Abhängigkeit
    Devices/      ILightDevice, DeviceRegistry, Modelle (RgbColor, DeviceState, LightState, Gruppen)
                  YeelightDevice            ← Treiber (Hersteller-spezifisch)
    Protocol/     YeelightConnection, MusicChannel ← Treiber-Transport
    Discovery/    IDeviceDiscovery, SsdpDeviceDiscovery
    Scenes/       Szenen speichern/laden
    Presets/      Benutzer-Presets
    Effects/      Blink/Pulse, Farbabläufe (ColorFlow), ActionExecutor
    Scheduling/   Zeitpläne
    Triggers/     TriggerEngine, ITriggerSource + System-/Zustandsquellen
    Gauges/       Live-Anzeigen (Messwert → fließende Farbe)
    Ambilight/    IScreenCaptureSource, ColorAnalyzer, AmbilightEngine
    Audio/        IAudioSource (Loopback, Mikrofon, Anwendung), FFT-Bänder, Visualizer
    Sync/         SyncService (Ambilight/Audio-Sitzung über IColorSink)
    Persistence/  ConfigurationContext, JSON-Speicher
  LiLO.App/             WPF-Oberfläche, Tray, Autostart, DI-Verdrahtung
tests/LiLO.Core.Tests/  xUnit, Fake-Lampe über TCP
docs/                   diese Dokumentation
```

## Erweiterungspunkte

| Schnittstelle | Zweck | Neuer Hersteller / neue Quelle |
|---|---|---|
| `ILightDevice` | Power, Helligkeit, Weiß, RGB/HSV, `ApplyAsync(LightState)` | neuer Treiber implementiert dieses Interface |
| `LightDeviceFactory` | erzeugt ein Gerät aus `DeviceInfo` | Treiber-Auswahl anhand eines Herstellerfelds |
| `IDeviceDiscovery` | Geräte im Netz finden | eigene Discovery je Hersteller |
| `IColorSink` | Echtzeit-Farbziel (Ambilight, Audio) | Hersteller mit Streaming-Kanal (analog `MusicChannel`) |
| `IMusicCapable` | optionale Fähigkeit für Echtzeit-Streaming | Treiber bieten Streaming optional an |
| `ITriggerSource` | WENN-Ereignisse | neue Auslöser ohne Core-Änderung |
| `IScreenCaptureSource` | Bildschirmquelle | z. B. DXGI/Windows.Graphics.Capture |
| `IAudioSource` | Audioquelle | Loopback, Mikrofon, einzelne Anwendung |

## Wichtige Entwurfsentscheidungen

- **Echtzeit am Rate-Limit vorbei:** Yeelight begrenzt auf 60 Befehle/Minute. Ambilight und Audio nutzen den Music Mode (`set_music`): Die Lampe verbindet sich zurück zum LiLO-Listener, Befehle werden ohne Antwort und ohne Limit verarbeitet (`MusicChannel`).
- **Eine Verbindung pro Lampe**, geteilt über die `DeviceRegistry`; offene Anfragen werden bei Verbindungsverlust abgebrochen, Reconnect beim nächsten Senden.
- **Zustand sichern und wiederherstellen:** Effekte, Live-Anzeigen und Sync-Sitzungen speichern den Zustand (`DeviceState.ToLightState`, farbmodusbewusst) und stellen ihn danach wieder her.
- **Eine Konfigurationsquelle:** `ConfigurationContext` (Copy-on-Write, atomares Speichern) unter `%APPDATA%\LiLO\config.json`. Konfiguration der Vorgängerversion (`%APPDATA%\YeelightControl`) wird beim ersten Start übernommen.
- **Aktionen zentral:** `ActionExecutor` ist der gemeinsame „DANN“-Teil für Scheduler und Trigger.
- **Sync vs. Live-Anzeige:** Beide schreiben auf die Lampe. Beim Start einer Sync-Sitzung werden Live-Anzeigen deaktiviert.
- **Audio pro Anwendung:** `ProcessLoopbackSource` nutzt die Windows-Process-Loopback-API (Windows 10 ab Build 19041) und nimmt Kindprozesse mit auf.
- **Screen Capture:** aktuell GDI mit Downsampling (hinter `IScreenCaptureSource`); Exklusiv-Vollbild kann schwarz erscheinen.

## Datenfluss

```mermaid
flowchart LR
  UI[WPF UI] --> Reg[DeviceRegistry]
  Sched[SchedulerService] --> Exec[ActionExecutor]
  Trig[TriggerEngine] --> Exec
  Src[ITriggerSource] --> Trig
  Gauge[GaugeService] --> Reg
  Exec --> Reg
  Sync[SyncService] --> Amb[AmbilightEngine] & Viz[AudioVisualizer]
  Amb --> Sink[IColorSink]
  Viz --> Sink
  Reg --> Dev[ILightDevice] --> Drv[Treiber, z. B. Yeelight] --> Lamp((Lichtquelle))
  Sink --> Drv
```

## Entwicklung

```powershell
dotnet build
dotnet test
dotnet run --project src\LiLO.App
```

Veröffentlichung als einzelne EXE:

```powershell
dotnet publish src\LiLO.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Roadmap

- Treiber-Abstraktion schärfen (Hersteller-Feld in `DeviceInfo`, Fähigkeiten pro Gerät) und weitere Hersteller anbinden.
- Bessere Bildschirmaufnahme (DXGI Desktop Duplication / Windows.Graphics.Capture) und Zonen-Feintuning für mehrere Lampen.
- Hotkeys und Tray-Schnellstart für Sync-Modi.
- Installer (MSIX), strukturiertes Logging, Benachrichtigungs-Trigger.
