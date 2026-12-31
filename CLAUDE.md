# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A Windows-only WPF (.NET 8) desktop app that talks KWP-71 over the K-Line diagnostic bus to the six ECUs of a Porsche 928 S4/GT/GTS (MY1989+): LH Jetronic 2.3 fuel injection, EZK ignition, PSD slip differential, RDK tyre pressure, airbag, and alarm. Hardware is a VAG KKL USB cable (FTDI FT232R) presenting as a COM port. The GitHub remote is `TkBall/928-s4-OBD` and the default branch is **`master`** (not `main`) — the repo name and the local folder name (`Porsche-928-Diagnostics`) differ; that is expected.

## Commands

Both `Porsche928Diagnostics.sln` and `.slnx` exist at the root, so bare `dotnet build`/`dotnet test` fails with MSB1011 — always name the `.sln`:

```powershell
dotnet build Porsche928Diagnostics.sln        # build solution
dotnet test Porsche928Diagnostics.sln         # run all tests
dotnet test Porsche928Diagnostics.sln --filter "FullyQualifiedName~Kwp71SessionTests"          # one test class
dotnet test Porsche928Diagnostics.sln --filter "FullyQualifiedName~LhModuleTests.MethodName"   # one test
dotnet run --project Porsche928Diagnostics    # launch the app (WPF, Windows only)
dotnet publish Porsche928Diagnostics -c Release -r win-x64 --self-contained -o publish   # bundled-runtime exe (see README §2)
```

Tests use xUnit + FluentAssertions + NSubstitute. `net8.0-windows` with `UseWPF` means nothing here builds on non-Windows.

## The single most important constraint

**The 928's diagnostic protocol has never been publicly documented.** The KWP-71 family mechanics (5-baud init, 0x55 sync, block framing, byte-complement handshaking, ACK keepalive, fault read/clear titles) are well-established and implemented in `Protocol/`. But every 928-specific number is an **educated guess awaiting validation against a real car**: the six ECU addresses, all RAM addresses and ADC channel numbers, actuator (drive link) channel numbers, fault-code byte meanings, and the fault-memory entry layout. These are explicitly marked as assumptions in source comments and in README §13.

Consequences for any change you make:
- Never present an assumed address/channel/code as verified, in code comments, UI text, or the README. Preserve the existing "assumption — validate against the car" comments; add the same caveat to any new guessed value.
- **Every 928-specific number flows through `Protocol/ProtocolMap`** (`protocol-map.json` next to the exe): compiled values are fallbacks, file entries override them live, and each entry carries `assumed`/`verified` provenance. A new module constant must be a map-backed property (`Map.GetByte(MapKey, "kind.name", fallback)`), never a bare `const` — otherwise it can't be corrected without a rebuild. The Discovery tab (bus scan, channel explorer, fault capture, actuator probe — see README §15) writes verified entries; `AirbagModule.ProbeActuatorAsync` throws by design and must stay that way.
- The ground truth mechanism is the bus trace log (`kline-trace-<timestamp>.log`, written next to the exe while connected). Diagnostic reasoning about on-car failures starts from that log, not from the code.
- Correctness can only be verified against the fake ECU in tests (`Porsche928Diagnostics.Tests/Protocol/FakeKwp71Ecu.cs`), which simulates byte-level KWP-71 behaviour including echoes, complement handshaking, per-address silence, and bus death. On-car behaviour is unverifiable without the car — say so when it matters.

## Architecture

Strict layering, composed by hand in `MainViewModel`'s constructor (no DI container):

```
Views (XAML)  →  ViewModels (CommunityToolkit.Mvvm)  →  Modules  →  Protocol
```

**Protocol layer** (`Porsche928Diagnostics/Protocol/`):
- `KLineInterface` (: `IKLineInterface`) — wraps `SerialPort`. Physical-layer invariants live here and must not be broken: RTS/DTR held de-asserted (asserted lines jam the bus on some cables), 5-baud init bit-banged via serial BREAK, ~5 ms inter-byte gap, and **every transmitted byte's echo is read back and verified** (the K-Line is one shared wire; a missing echo means not wired to the bus). Emits `Trace` events consumed by `MainViewModel` for the trace log.
- `Kwp71Session` (: `IDiagnosticSession`) — one session with one ECU: slow-init handshake, block send/receive with per-byte complement acks, and a background ACK-keepalive loop (KWP-71 ECUs drop the session if the block exchange stops). A `SemaphoreSlim` serialises bus access; `SessionStateChanged` fires on init, keepalive death, disconnect, and end-of-session — possibly from a background thread (ViewModels marshal via `ViewModelBase.OnUi`). Re-initialising to another ECU sends End Communication (0x06) to the previous one first. All timing constants (W-times) are documented at the top of the file.
- `Kwp71Block` / `Kwp71Title` — block framing `[Length][Counter][Title][Data...][0x03]` and the service-title bytes (0x07 read faults, 0x05 clear, 0x01/0x02 RAM, 0x08 ADC, 0x04 actuator, 0x09 ACK...).

**Module layer** (`Modules/`): `BaseEcuModule` implements the family-standard services (DTC read/clear, ID) plus `ReadRamAsync`/`ReadAdcAsync`/`ActuateAsync`/`WriteRamAsync` helpers. Each ECU subclass (`LhModule`, `EzkModule`, `PsdModule`, `RdkModule`, `AirbagModule`, `AlarmModule`) holds that ECU's address and its assumed RAM/ADC/actuator numbers, and parses raw bytes into the `Models/` records. `DigitalDashModule` is the odd one out: the instrument-cluster self-test is a hardware-triggered guided checklist (jumper wire on the 19-pin connector), not bus communication — it never touches the session. Its tab is removed in the read-only version.

**Session exclusivity**: there is exactly one `KLineInterface` and one `Kwp71Session`, shared by all modules — the K-Line is a single wire and only one ECU session can exist at a time. Initialising one module's session kills the previous one. Every `BaseEcuModule` method guards that the active session belongs to its own address. Don't design anything that assumes two ECUs are reachable concurrently.

**ViewModel layer**: one ViewModel per module tab, exposing `RelayCommand`s that wrap module calls with busy/status handling from `ViewModelBase`. `MainViewModel` owns port selection (9600 default; 4800/10400 offered because the real rate is unknown), connect/disconnect, the trace-log writer, and theming (`Theme/ThemeService`, Fluent-2-styled Light/Dark/Auto).

## Safety-critical code paths

**Read-only version:** `Kwp71Session.RequestAsync` sends only the titles in `ReadOnlyTitles` (read RAM, read fault memory, read ADC) and throws `ReadOnlyModeException` for everything else, before any byte is sent. The actuator, write and clear code below is therefore dormant, and the screens have no buttons for it. Do not add a title to that list, or a second send path, without the owner's explicit approval.

This tool commands real actuators on a real car. Treat these as such when editing:
- **PSD hydraulic bleed** (`PsdModule`/`PsdViewModel`): the pump activation sits *inside* the try; the stop runs on every exit path via `TrySendActuatorCancelAsync` (which returns failures instead of throwing, so a failed stop never masks the original exception) and a failed stop is escalated with a pump-may-still-be-running warning. Any refactor must preserve all three properties.
- **Timed actuator tests** (transverse lock, horn, indicators): use `BaseEcuModule.ActuateTimedAsync`, which guarantees the stop. Never write activate → delay → stop inline; the keepalive holds the session (and the actuator) alive indefinitely if the stop is skipped.
- **SAP** commands the ECU to abort in its `finally` unless the ECU reported completion — cancelling only the polling loop would leave the adaptation running in the ECU.
- **Airbag ECU**: identification and fault reading only. Do not show its guessed status values or add anything that writes to it.
- **Fault codes** are shown as raw bytes. Never add a built-in description table; meanings are learned on the car and stored per ECU in the protocol map.

## Conventions

- README.md is the user manual and the protocol reference (§13) — keep it in sync with behavioural changes; it is the most complete statement of what the app claims to do.
- Nullable reference types enabled; MVVM via CommunityToolkit source generators (`[ObservableProperty]`, `[RelayCommand]` on `partial` classes).
- `publish/`, `bin/`, `obj/`, and `.claude/` are gitignored. The published exe is distributed via GitHub releases (the sole existing release is tagged `dangerous` — untested on a real car).
