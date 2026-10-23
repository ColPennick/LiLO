# Yeelight Control – Architektur & Entwicklungsplan

Lokale Windows-Steuerung für Yeelight-Lampen über die LAN-API (TCP 55443, JSON-Zeilen). Keine Cloud.
Ziel-Framework: **.NET 10** (LTS-fähig, ≥ .NET 8 gefordert), UI: **WPF**.

## 1. Technische Risiken

| Risiko | Auswirkung | Gegenmaßnahme |
|---|---|---|
| **60 Befehle/Minute/Lampe** (Rate-Limit der Firmware) | Ambilight/Musik unmöglich per normalem Kanal | Throttle in `YeelightConnection`; für Echtzeit **Music Mode** (`set_music`, Lampe verbindet sich zu uns, kein Limit) – Phase 5 |
| Nur **eine/wenige TCP-Verbindungen** pro Lampe | Offizielle App/HomeAssistant stören sich | Eine Verbindung pro Lampe, geteilt (`DeviceRegistry` cached) |
| Discovery per Multicast (SSDP) wird von Routern/VPN/Firewall geblockt | Lampen nicht gefunden | Manuelles Hinzufügen per IP; später Subnetz-Scan Port 55443 |
| DHCP ändert IP | Lampe nicht mehr erreichbar | Feste ID (aus SSDP), Re-Discovery aktualisiert Host; DHCP-Reservierung empfehlen |
| Lampe trennt Verbindung/Timeouts | Hängende Befehle | Pending-Requests werden bei Disconnect abgebrochen, Auto-Reconnect beim nächsten Senden |
| Screen Capture (Windows.Graphics.Capture) | Hohe CPU/GPU, DRM-Inhalte/Exklusiv-Vollbild schwarz | Downsampling (`SampleStep`), Capture hinter `IScreenCaptureSource`; Spiele im Borderless-Modus |
| Loopback-Audio/Mikrofon | Geräte-Wechsel, Exklusivmodus | NAudio `WasapiLoopbackCapture`/`WasapiCapture` hinter `IAudioSource`, Gerätewechsel behandeln |
| Benachrichtigungs-Trigger (Discord, Mail) | Keine offizielle lokale API | Windows-Notification-Listener (`UserNotificationListener`) als generische Quelle statt App-spezifischer Hooks |
| CPU-Temperatur unter Windows | Ohne Admin/Treiber nicht lesbar | LibreHardwareMonitor (optional, erfordert Admin); Last/RAM per `PerformanceCounter` |
| Farb-Latenz/Flackern | Unruhiges Licht | Glättung + Mindest-Änderungsschwelle in `AmbilightEngine` |
| Lampen mit Ambilight sehen nicht gleich aus (CT vs. RGB) | Falsche Wiederherstellung | `ColorMode`-bewusste Snapshots (`DeviceState.ToLightState`) |

## 2. Verbesserungsvorschläge

- **Music Mode** als eigenes Transportmodul für Ambilight/Audio (Ratenlimit entfällt).
- **Windows-Dienst/Tray-Host**: Scheduler/Trigger sollen auch ohne offenes Fenster laufen (Generic Host ist vorbereitet).
- **Core ohne UI-Abhängigkeit** → später CLI, Tray, ggf. Avalonia-Frontend möglich.
- **Effekte als Snapshot/Restore**: Blink/Pulse stellen den Zustand danach wieder her.
- **Eine Konfigurationsquelle** (`ConfigurationContext`, Copy-on-Write, atomares Speichern) statt verteilter Dateien.
- Trigger-Quellen als **Plugin-Interface** (`ITriggerSource`), damit „individuelle Trigger“ ohne Core-Änderung möglich sind.

## 3. Technologie-Bewertung

| Bereich | Entscheidung | Begründung |
|---|---|---|
| UI | **WPF** + CommunityToolkit.Mvvm | Windows-only Ziel, beste VS-Unterstützung, WinRT-Capture/Tray problemlos. Avalonia nur bei Cross-Platform-Bedarf; Core bleibt unabhängig |
| Netzwerk | `TcpClient` async, Zeilenprotokoll | Kein Fremdpaket nötig |
| Audio | **NAudio** (WASAPI Loopback/Capture) + FFT (z. B. `MathNet.Numerics` o. eigene) | Standard |
| Capture | **Windows.Graphics.Capture** (+ Vortex/`Direct3D11CaptureFramePool`), GPU-Downscale | Niedrige CPU-Last |
| Konfig | `System.Text.Json`, `%APPDATA%\YeelightControl\config.json` | Atomares Schreiben |
| DI/Host | Microsoft.Extensions.Hosting | Lebenszyklus für Scheduler/Trigger |
| Tests | xUnit mit Fake-Lampe (TCP) | Protokoll ohne Hardware testbar |

## 4. Projektstruktur

```
YeelightControl/
  src/
    Yeelight.Core/            (keine UI-Abhängigkeit)
      Protocol/    YeelightConnection (TCP, Id-Korrelation, Throttle, Notifications)
      Devices/     YeelightDevice, DeviceRegistry, Modelle (RgbColor, DeviceState, LightState, Groups)
      Discovery/   SsdpDeviceDiscovery
      Scenes/      Scene, SceneService
      Effects/     LightAction, EffectService (Blink/Pulse), ActionExecutor
      Scheduling/  ScheduleRule, SchedulerService
      Triggers/    TriggerRule, TriggerEngine, ITriggerSource (+ Netzwerk-Quelle)
      Ambilight/   IScreenCaptureSource, ColorAnalyzer, AmbilightEngine, IColorSink
      Audio/       IAudioSource, AudioAnalysis (Pegel), BeatDetector
      Persistence/ ConfigurationContext, JsonConfigurationStore
    Yeelight.App/             WPF (MVVM): Dashboard; später Scene/Trigger/Scheduler/Ambilight-Editoren
  tests/Yeelight.Core.Tests/
```

## 5. Kernklassen & Datenmodelle

- `IYeelightConnection` / `YeelightConnection` – Transport.
- `ILightDevice` / `YeelightDevice` – typisierte API (Power, Brightness, CT, RGB, HSV, `ApplyAsync(LightState)`).
- `IDeviceRegistry` – Geräte, Gruppen, Auflösung `DeviceTarget` → Lampen.
- Modelle: `DeviceInfo`, `DeviceGroup`, `DeviceState`, `LightState`, `RgbColor`, `Scene`, `ScheduleRule`, `TriggerRule`, `TriggerEvent`, `LightAction`, `AppConfiguration`.
- `IActionExecutor` – gemeinsamer „DANN“-Teil für Scheduler und Trigger (Zustand, Szene, Effekt).
- Ambilight: `ScreenFrame`, `AmbilightZone(Region, IColorSink)`, `AmbilightSettings`.
- Audio: `AudioFrame`, `IAudioSource`.

## 6. Datenfluss

```mermaid
flowchart LR
  UI[WPF UI] --> Reg[DeviceRegistry]
  Sched[SchedulerService] --> Exec[ActionExecutor]
  Trig[TriggerEngine] --> Exec
  Src[ITriggerSource*] --> Trig
  Exec --> Scn[SceneService] & Fx[EffectService] & Reg
  Amb[AmbilightEngine] --> Sink[IColorSink] --> Dev
  Aud[IAudioSource] --> Viz[Visualizer] --> Sink
  Reg --> Dev[YeelightDevice] --> Conn[YeelightConnection] --> Lamp((Lampe))
```

## 7. Implementierungsreihenfolge / Entwicklungsplan

| Phase | Inhalt | Status |
|---|---|---|
| 1 | Protokoll, Device-API, Modelle, Konfiguration, Tests mit Fake-Lampe | ✅ |
| 2 | Discovery, Registry, Gruppen, Szenen, Dashboard (Ein/Aus, Helligkeit, Kelvin, Farbe) | ✅ (UI: Basis) |
| 3 | UI-Ausbau: Farbwahldialog, Gruppen-/Szenen-/Preset-Verwaltung, Tray | offen |
| 4 | Scheduler- und Trigger-Editor, Quellen: CPU/RAM-Schwellwerte, Prozessstart, Download, Notifications | Engine ✅, Quellen/UI offen |
| 5 | **Music Mode** (`set_music` + eigener TCP-Listener), `IColorSink` darauf | offen |
| 6 | Ambilight: `IScreenCaptureSource` mit Windows.Graphics.Capture, Zonen-Konfiguration, Gaming-Profil (20–30 FPS) | Engine ✅, Capture offen |
| 7 | Audio: NAudio-Quellen, FFT-Bänder (Bass/Mitten/Höhen), Visualizer-Modi | Pegel/Beat ✅, Quellen/FFT offen |
| 8 | Installer (MSIX), Autostart, Logging (Serilog), Telemetrie-freie Diagnose | offen |

## 8. Hinweise

- Befehle: `dotnet build`, `dotnet test tests\Yeelight.Core.Tests`, Start: `dotnet run --project src\Yeelight.App` (Windows).
- Konfiguration liegt in `%APPDATA%\YeelightControl\config.json`.
- Die verifizierten Befehle (`set_power`, `set_bright`, `set_ct_abx`, `set_hsv`/`set_rgb`, `get_prop`) sind 1:1 abgebildet.
