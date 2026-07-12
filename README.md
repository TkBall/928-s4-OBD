# Porsche 928 K-Line Diagnostic Tool

A Windows desktop application for reading fault codes, live sensor data, and performing actuator tests on the six ECUs fitted to a Porsche 928 S4 via the factory K-Line diagnostic bus.

There's a single release in the release folder marked DANGEROUS, because this is completely untested. https://github.com/TkBall/928-s4-OBD/releases/tag/dangerous

---

## Contents

1. [Hardware requirements](#1-hardware-requirements)
2. [Running the application](#2-running-the-application)
3. [Connecting to the car](#3-connecting-to-the-car)
4. [Application overview](#4-application-overview)
5. [LH Jetronic 2.3 — fuel injection (0x11)](#5-lh-jetronic-23--fuel-injection-0x11)
6. [EZK ignition — mapped ignition (0x12)](#6-ezk-ignition--mapped-ignition-0x12)
7. [PSD slip differential (0x28)](#7-psd-slip-differential-0x28)
8. [RDK tyre pressure monitor (0x30)](#8-rdk-tyre-pressure-monitor-0x30)
9. [Airbag ECU (0x40)](#9-airbag-ecu-0x40)
10. [Alarm system (0x45)](#10-alarm-system-0x45)
11. [Digital instrument cluster self-test](#11-digital-instrument-cluster-self-test)
12. [Fault code reference](#12-fault-code-reference)
13. [Protocol notes](#13-protocol-notes)
14. [Troubleshooting](#14-troubleshooting)
15. [Protocol discovery and the protocol map](#15-protocol-discovery-and-the-protocol-map)

---

## 1. Hardware requirements

### Interface cable

A standard **VAG KKL interface cable** (often sold as "VAG-COM KKL 409.1"). Choose one built on the **FTDI FT232R** chip — the FTDI driver supports the non-standard automotive baud rates and reliable BREAK signalling this application depends on; the cheapest CH340-based clones are hit-and-miss.

A KKL cable contains the complete K-Line transceiver (typically an L9637D or equivalent): the bus idles at battery voltage, the cable handles all level shifting, and no custom circuitry is needed. The cable presents itself to Windows as an ordinary COM port.

The application holds **RTS and DTR de-asserted** automatically — on some KKL cables these lines drive the L-Line or force the K-Line low, which would jam the bus. Do not override them with FTDI utilities.

### Car-side connector

From MY1989 the 928 has the round **19-pin Porsche diagnostic connector** under the cover next to the passenger seat (the same connector used by the 964, 968 and early 993 — 1987/88 cars have a rectangular 12-pin socket on the ECU mounting bracket instead, which needs a different adapter). The relevant pins:

| Pin | Signal |
|-----|--------|
| 1   | K-Line (bidirectional single-wire diagnostic bus) |
| 2   | Ground |
| 3   | Battery +12 V |

The simplest hookup is an off-the-shelf **"Porsche 19-pin OBD1 to OBD2 16-pin" adapter cable** (sold for the 964/968/928, a few pounds online): plug the adapter into the car and the KKL cable's OBD2 plug into the adapter. The adapter routes K-Line to OBD2 pin 7, ground to pins 4/5 and +12 V to pin 16, which is exactly what the KKL cable expects.

If you wire directly instead: KKL K-Line (OBD2 pin 7) → socket pin 1, ground (OBD2 pins 4/5) → socket pin 2, +12 V (OBD2 pin 16) → socket pin 3 (the cable's transceiver is powered from the car's 12 V).

### Which modules can your car talk to?

Diagnostic capability by model year (per the Jenniskens/Moers *928 Diagnostics Manual*):

| Model year | LH | EZK | RDK | PSD | Airbag | Alarm | Digital dash | Connector |
|-----------|----|-----|-----|-----|--------|-------|--------------|-----------|
| 1987 | Yes¹ | Yes¹ | — | — | — | — | — | 12-pin |
| 1988 | Yes | Yes | — | — | — | — | — | 12-pin |
| 1989 | Yes | Yes | Option M482 | — | — | — | Yes | 19-pin |
| 1990 | Yes | Yes | Yes | Yes | US/CDN only | — | Yes | 19-pin |
| 1991 | Yes | Yes | Yes | Yes | Yes² | Yes | Yes | 19-pin |
| 1992 | Yes | Yes | Yes | Yes | Yes | Yes | Yes | 19-pin |
| 1993–95 | Yes | Yes | — | Yes | Yes | Yes | Yes | 19-pin |

¹ Late-1987 cars only, and only if the ECU label says **DIA** (or the firmware was updated to 1988 standard).
² Standard from February 1991; early-1991 RoW cars may not have it.

A module that is not fitted (or not diagnosable) on your model year simply never answers the 5-baud init — that is expected, not a fault.

### Computer

Windows 10 or Windows 11. No .NET runtime installation is required — the runtime is bundled in the exe. The FTDI CDM driver (v2.12 or later) must be installed; Windows Update usually provides it automatically when the cable is first plugged in.

---

## 2. Running the application

The compiled application lives in the `publish` folder alongside this README. No installation and no .NET SDK are required — the runtime is bundled.

```
publish\Porsche928Diagnostics.exe
```

Double-click the exe, or run it from a terminal. Keep all files in the `publish` folder together — the WPF graphics DLLs alongside the exe are required and cannot be moved away from it.

The application requires no installation and writes no registry entries. To uninstall, delete the folder.

---

## 3. Connecting to the car

1. Plug the KKL cable into a USB port. Note the COM port number assigned by Windows (visible in Device Manager under *Ports (COM & LPT)*).
2. Connect the cable (via the 19-pin adapter) to the car's diagnostic connector.
3. Turn the ignition **ON** (position II — dashboard illuminated, engine not running unless a test requires it).
4. Launch the application.
5. In the connection toolbar, select the correct COM port. Click **Refresh** if the cable was plugged in after the application started. Leave the baud rate at **9600** unless initialisation fails (see below).
6. Click **Connect**. The status bar confirms the port is open and names the trace log file that now records all bus traffic.
7. The module tabs become active. Each tab communicates with one ECU — clicking **Initialize** on a tab performs the 5-baud slow-init and KWP-71 handshake for that ECU. Only one ECU session is active at a time; initialising another module ends the previous session.

### Initialisation sequence (what happens behind Initialize)

1. The TX line is held low for 200 ms per bit to send the ECU address at 5 baud (bit-banged via the serial break signal).
2. The ECU responds with a 0x55 sync byte, then two keyword bytes that identify its protocol variant.
3. The application acknowledges by sending the complement of the second keyword byte.
4. The ECU transmits its identification blocks (Bosch part number, software version), which appear in the module header.
5. The session then stays alive through a continuous exchange of acknowledge blocks — KWP-71 ECUs drop the session if the block exchange stops.

If any step fails the status bar shows the reason (sync timeout, wrong sync byte, handshake error). A sync error usually means the wrong baud rate — try 10400 or 4800 from the toolbar. Everything the ECU sent is in the trace log either way.

---

## 4. Application overview

The window is divided into a **connection toolbar** at the top and a **tabbed module area** below.

### Connection toolbar

| Control | Purpose |
|---------|---------|
| Port drop-down | Select the COM port of the KKL cable |
| Baud drop-down | Bus baud rate — 9600 default; try 10400/4800 if init fails with a sync error |
| Refresh | Re-scan available COM ports |
| Connect | Open the selected port and start the bus trace log |
| Disconnect | Close the port and end all sessions |
| Status bar | Shows the last operation result; red text indicates an error |
| Progress bar | Visible while an operation is in progress |

The module tabs are disabled until the port is connected. The K-Line is a single shared wire and a KWP-71 session requires a continuous block exchange with its ECU, so **one module session is active at a time**: initialise LH, read what you need, then initialise EZK (which ends the LH session), and so on.

### Colour coding

Throughout the application, indicator tiles use a consistent colour scheme:

- **Green** — value is healthy / switch is closed / signal is active
- **Red** — value is out of range / switch is open / fault is present

---

## 5. LH Jetronic 2.3 — fuel injection (0x11)

### Initialise

Click **Initialize LH Session**. The ECU ID (chip code and Bosch part number) is shown in the header on success.

### Fault codes

| Button | Action |
|--------|--------|
| Read Fault Codes | Retrieves all stored DTCs and displays them in the list |
| Clear Fault Codes | Erases all stored fault codes from the ECU's non-volatile RAM |

Fault codes are displayed with their description where known. See [Fault code reference](#12-fault-code-reference).

### Actual values

**Read Static Values** — engine not required to be running. Returns:

| Value | Notes |
|-------|-------|
| Battery voltage | Raw byte × 0.065 V. Normal range: 13.8–14.4 V with engine running |
| Engine temperature | NTC thermistor lookup. Operating temperature: 80–95 °C |
| EZK On signal | Whether the ignition ECU is sending its synchronisation signal to LH |

**Read Active Values** — engine must be running. Returns:

| Value | Notes |
|-------|-------|
| MAF voltage | 0–5 V from the Bosch hot-wire air mass meter |
| Lambda voltage | 0–1000 mV from the heated oxygen sensor. Oscillates 200–800 mV at idle in closed loop |

### Input signals

**Read Input Signals** — returns live switch states:

| Signal | Description |
|--------|-------------|
| Throttle Idle | Idle contact on throttle potentiometer — closed at rest, opens above ~3% throttle |
| WOT | Wide open throttle contact — closed at full load only |
| A/C Demand | Air conditioning compressor clutch demand signal from the climate control unit |

### Drive link tests

These tests command the ECU to activate an output actuator directly, bypassing normal control strategy. Engine should be at idle or off.

| Actuator | Normal operation | Test use |
|----------|-----------------|----------|
| Tank Vent Valve | Opens during deceleration to purge evaporative canister | Verify audible click and correct vacuum routing |
| Resonance Flap | Opens above ~4500 RPM to connect both intake plenums | Verify mechanical operation; listen for flap movement |
| Fuel Injectors | Normally pulsed by injection calculation | Activates all injectors simultaneously — use briefly; flooding risk |
| Idle Stabilizer Valve | Bypasses air past the throttle plate to maintain idle | Click **Activate** and listen for valve opening; idle speed should rise |

Click **Activate** to start, then **Stop** to end. Do not leave actuators running unattended.

### System Adaptation Program (SAP)

The SAP recalibrates the base injection pulse width to correct for long-term fuel trim drift. It monitors closed-loop lambda correction and writes the adapted value to non-volatile RAM.

**Prerequisites before running SAP:**
- Engine fully warm (coolant temperature 80 °C or above)
- Idle smooth with no misfires
- Lambda sensor at operating temperature (at least 2 minutes after start)
- Air conditioning **off**
- All electrical loads **off** (rear demister, headlights, fan blower)

Click **Run SAP**. The adaptation runs for up to 90 seconds, polling every 5 seconds. The status bar reports progress. Click **Stop** to abort early. On completion the adapted value is stored and the engine should idle more smoothly.

---

## 6. EZK ignition — mapped ignition (0x12)

### Sensor data

Click **Read Sensor Data**. The following live values are returned:

| Value | Notes |
|-------|-------|
| Engine RPM | Derived from crankshaft position sensor |
| Load % | Throttle/MAF-derived load signal, 0–100 % |
| Engine temperature | Should match LH reading within ±5 °C |
| Transmission coding | EZK reads the transmission type from its coding plug: Automatic or Manual |

### Knock registration

Click **Read Knock Counts**. Eight values are returned — one per cylinder (the 928 S4 is a V8, cylinders 1–8). Each value represents the number of knock events registered by the piezoelectric sensor for that cylinder since the last clear or ignition cycle.

Non-zero values indicate retarded timing on that cylinder. Values above ~10 per cylinder warrant investigation (fuel quality, sensor wiring, mechanical condition).

---

## 7. PSD slip differential (0x28)

### Overview

The PSD (Porsche Slip Differential) is an electronically controlled limited-slip differential. A hydraulic pump maintains clutch pack pressure. The ECU monitors wheel speeds and modulates a solenoid valve.

> **Model year note:** The electronic PSD was standard from MY1990 only. Pre-1990 928 S4s (most 1989 cars, unless factory-optioned) have the mechanical ZF 40% limited-slip differential instead, which has no electronic module to query. If this ECU doesn't respond on a pre-1990 car, that's expected — not a fault.

### Hydraulic bleed procedure

The bleed procedure is required after any hydraulic work on the PSD circuit (pump replacement, hose work, fluid change).

**Safety critical: read completely before starting.**

**Required equipment:**
- Vehicle on a lift or stands with all four wheels off the ground
- Clear plastic bleed tube fitted to the PSD slave cylinder bleeder screw (located on the differential casing, accessible from underneath)
- A container for used fluid
- Porsche ATF (Dexron II or equivalent) to top up

**Procedure:**

1. Ensure the PSD bleeder screw is accessible and the tube and container are in place.
2. Top up the fluid reservoir.
3. Initialise the PSD session (click **Initialize PSD Session**).
4. Click **Start 60s Bleed Sequence**.
   - The application activates the hydraulic pump and solenoid valve via drive link command.
   - The status bar counts down from 60 seconds.
5. Crack the bleeder screw **after** the status bar confirms the pump is active.
6. Allow fluid to flow until the stream is clear with no air bubbles.
7. Tighten the bleeder screw **before** the 60-second timer expires, or click **Emergency Stop**.
   - The application sends a stop command in its `finally` block regardless of whether the timer completes normally or is cancelled. The pump will stop. If communication is lost the ECU will time out and stop the actuator independently.
8. Check and top up the fluid level.
9. Repeat if air bubbles were observed.

**Do not click Emergency Stop mid-bleed unless the screw is already tight.** Air will be drawn back into the circuit.

---

## 8. RDK tyre pressure monitor (0x30)

The RDK system (German: *Reifendruckkontrolle*) uses pressure switches inside each wheel that send an RF signal to a receiver under the car. The ECU decodes the signals.

> **Model year note:** RDK was an optional extra (M482) on the 1989 928 S4, standard from MY1990, and dropped again for MY1993-on. If your car wasn't ordered with the option (or is a 1993+ car), this ECU will not respond — that's expected, not a fault.

### Pressure switch states

Click **Read Pressure Sensors**. Four tiles show the state of each wheel:

| Tile colour | Meaning |
|-------------|---------|
| Green | Pressure switch closed — tyre pressure above threshold |
| Red | Pressure switch open — pressure below threshold, or wheel removed |

The pressure switches operate at approximately 1.8 bar. They indicate loss, not exact pressure; use a gauge for accurate readings.

The **HF Receiver** indicator shows whether the RF receiver module is active and responding.

### Interpreting results

All four green at rest with the car on its wheels is the normal state. Red on a wheel that is fitted and inflated suggests:

- Pressure genuinely low — check with a gauge
- Wheel valve not seating correctly in the RDK transmitter cap
- RDK transmitter battery depleted (the transmitters are sealed units)
- RF receiver fault (check fuse and receiver mounting under the car)

---

## 9. Airbag ECU (0x40)

**Warning: do not perform electrical work on the airbag circuit while the ECU has power or the capacitor has charge. The downtime clock on this tab tells you how much charge remains.**

> **Model year note:** A driver airbag was optional on 1989 928 S4s and did not become standard until MY1990 — if your car wasn't ordered with the option, this ECU will not respond. From MY1990, UK/RHD cars received a driver-side airbag only; no passenger airbag was ever fitted to RHD cars due to dashboard packaging, so the passenger field will read empty/false by design. Note also that airbag *diagnostics* over the bus only arrived with the MY1990 US/CDN cars and MY1991 elsewhere (per the Jenniskens manual) — an earlier airbag ECU may be fitted yet not answer the tester.

### Airbag data

Click **Read Airbag Data**.

**Downtime clock** — The ECU contains an internal capacitor that retains enough energy to fire the airbags for several minutes after the main battery is disconnected. The downtime clock shows how long the ECU has been powered from its capacitor alone (i.e. how long since battery power was removed). Wait until this reads more than the capacitor's rated holdover time (typically 15–30 minutes for a 30-year-old unit) before touching the wiring.

**Crash event recorded** — If this reads `True`, the ECU's non-volatile memory contains deployment data. This does **not** necessarily mean the airbags fired (the ECU records hard decelerations even if the threshold to fire was not met), but it must be investigated before clearing.

**Deployment status** — Three indicators show whether the driver airbag, passenger airbag, or seatbelt pretensioner has been fired. Green = not fired. Red = fired. A fired unit requires replacement before the circuit can function again; clearing fault codes does not re-arm a physically deployed device.

### Fault codes

Read and clear as with other modules. Common codes include squib resistance out of range, low battery voltage, and sensor faults. Persistent codes after clearing indicate a wiring fault or failed component.

---

## 10. Alarm system (0x45)

> **Feature note:** The factory alarm (option code M533) was optional equipment across the whole 928 production run, not tied to a specific model year. However, the alarm ECU only became *diagnosable over the bus* from MY1991 (per the Jenniskens manual). If your car wasn't ordered with the alarm, or is pre-1991, this ECU will not respond — that's expected, not a fault.

### Input switch states

Click **Read Input Signals**. Four tiles show the status of perimeter switches:

| Switch | Location |
|--------|---------|
| Engine lid | Bonnet (front) microswitch |
| Luggage lid | Boot (rear) microswitch |
| Glove box | Interior glove compartment microswitch |
| Interior motion | Ultrasonic interior motion sensor |

Green = switch closed (lid shut / motion sensor idle). Red = switch open (lid ajar or sensor triggered). Useful for diagnosing false alarm triggers — leave the ignition on with the alarm ECU session active and open each panel in turn to identify a faulty switch.

### Country coding

The alarm ECU contains a country-specific coding byte that determines the alarm sequence behaviour (duration of siren, indicator flash pattern, etc.) according to local regulations.

The current code read from the ECU is shown next to **Current code**. To change it:

1. Select the desired country code from the drop-down (DE, GB, US, FR, IT, JP).
2. Click **Write Country Code**.
3. The new code is confirmed in the status bar.

### Drive link tests

| Test | Duration | Purpose |
|------|---------|---------|
| Test Horn | 2 seconds | Verify horn relay and horn |
| Flash Indicators | 3 seconds | Verify indicator relay wiring |

The application activates the output for the stated duration and stops automatically.

---

## 11. Digital instrument cluster self-test

The 928 digital instrument cluster (MY1989-on) has a built-in self-test mode. This tab guides you through a hardware-triggered procedure step by step.

> **Unverified:** the trigger pin below has not been confirmed against factory documentation. The cluster is also reachable over the diagnostic bus on MY1989+ cars (the factory-tool route), and cluster software versions K25–K29 differ in capability. Treat this guided sequence as a starting point and cross-check with the workshop manual before relying on it.

### Equipment needed

- A short jumper wire (a paperclip works)
- Access to the 19-pin diagnostic connector

### Procedure

Click **Start Guided Sequence**. The application walks through 10 timed steps:

| Step | Action | Duration |
|------|--------|---------|
| 1 | Turn ignition ON (do not start engine) | 5 s |
| 2 | Ground Pin 6 of the 19-pin connector to Pin 1 (chassis ground) using the jumper wire. Hold for 3 seconds. | 3 s |
| 3 | Release the jumper. The cluster enters segment-check mode — all LCD segments illuminate simultaneously. | 4 s |
| 4–9 | The cluster cycles through six sensor readings (see below) | 5–8 s each |
| 10 | Self-test complete. The cluster returns to normal display. Turn ignition off. | 3 s |

### Readings available in self-test mode

| Reading | Normal range | Notes |
|---------|-------------|-------|
| Oil pressure | 2.0–4.5 bar at idle | Low oil pressure is a critical fault — do not start engine |
| Oil level | Min line ≈ 4.0 L low | Top up if below minimum |
| Brake fluid level | OK | LOW = check reservoir and inspect for leaks |
| Engine temperature | 80–95 °C when warm | Should agree with LH ECU reading |
| Coolant level | OK | LOW = check expansion tank |
| **Toothed belt tension** | **OK** | **FAULT = stop using vehicle immediately. Inspect tensioner roller.** |

The toothed belt tension reading is the most safety-critical item. The 928 S4's 32-valve DOHC V8 drives four camshafts from a single toothed rubber belt; a failed tensioner allows belt slip or breakage with catastrophic engine damage. If this reads FAULT, the car must not be driven until the tensioner and belt are inspected and replaced as necessary.

### Notes on the checklist panel

The right side of the tab shows a static checklist of all six readings. Use it to record what the cluster displays during the sequence — the self-test mode does not transmit data digitally, so you must read the LCD directly and note down the values.

---

## 12. Fault code reference

> **Unverified:** the 928's fault-code byte values have never been publicly documented — this table is a placeholder mapping and the descriptions should not be trusted until confirmed against the car (compare with the flash codes from the workshop manual, which use the same underlying fault numbering). Any code not in this list displays its raw hex bytes; always note the raw bytes.

The following codes are pre-loaded with descriptions.

| Code bytes | Description |
|-----------|-------------|
| 0x11 0x11 | Air mass meter signal missing or out of range |
| 0x11 0x12 | Air mass meter signal implausible |
| 0x12 0x11 | Throttle position sensor — idle contact fault |
| 0x12 0x12 | Throttle position sensor — WOT contact fault |
| 0x13 0x11 | Engine temperature sensor (NTC) — signal missing |
| 0x13 0x12 | Engine temperature sensor — signal implausible |
| 0x14 0x11 | Lambda sensor — signal missing |
| 0x14 0x12 | Lambda sensor — no switching activity (control loop open) |
| 0x21 0x11 | Ignition timing — knock detected bank 1 |
| 0x21 0x12 | Ignition timing — knock detected bank 2 |
| 0x22 0x11 | Crankshaft position sensor — signal missing |
| 0x23 0x11 | Camshaft sensor — signal missing |
| 0x31 0x11 | Idle stabilizer valve — electrical fault |
| 0x32 0x11 | Tank vent valve — electrical fault |
| 0x33 0x11 | Resonance flap — electrical fault |
| 0x41 0x11 | EZK/LH synchronisation signal fault |
| 0x44 0x11 | Vehicle speed signal missing |

---

## 13. Protocol notes

This section is for reference and troubleshooting; it is not required for normal use.

### What is verified, and what is not

The 928's on-bus diagnostic protocol has **never been publicly documented**. The tools that speak it — the Bosch KTS 300/301 "Hammer" (Porsche 9288), and the community-built DT9xx/UDT999 — are closed; the DT9xx authors explicitly protected their reverse-engineering work. What *is* well established:

- The 928 S4/GT/GTS modules (LH, EZK, PSD, RDK, airbag, alarm) all hang off the K/L line of the diagnostic bus (Jenniskens/Moers, *928 Diagnostics Manual*).
- The era's Bosch ECUs — and the Bosch Hammer that services them — speak the **KWP-71 keyword protocol family**: 5-baud init, 0x55 sync, keyword bytes, then a half-duplex block exchange with byte-wise complement handshaking, usually at 9600 baud. Community tools talk to the sibling 964's Motronic this way over exactly the KKL cables this application targets.

This application therefore implements KWP-71. The parts that are family-standard (init, block framing, ACK keepalive, read/clear fault memory titles) have a good chance of being right; the **928-specific details are educated guesses**, marked as such in the source: the six ECU addresses, the RAM addresses and ADC channel numbers behind the live-data buttons, the actuator channel numbers, and the fault-code byte meanings.

### Validating against the car

Every byte on the bus is written to `kline-trace-<timestamp>.log` next to the exe while connected. To pin the protocol down:

1. Connect, pick a module, click **Initialize**, and watch the status bar.
2. If you get *sync* errors at 9600 baud, try 10400 then 4800.
3. A successful init prints the ECU's keyword bytes and identification into the trace log — the keywords identify the protocol variant conclusively.
4. Send the trace log along with what you clicked; the byte-level record is enough to correct any wrong assumption in the module code.

### Physical layer

- Single-wire K-Line bus, idle high at approximately 12 V (battery voltage)
- Logic: mark/idle = 12 V, space = 0 V. A KKL cable maps this 1:1 onto the UART — no inversion anywhere
- Because tester and ECU share one wire, the tester hears its own transmissions; the application reads back and verifies this echo on every byte (a missing echo means the cable is not on the bus)

### Initialisation (5-baud slow init)

1. Tester sends the ECU address at **5 baud** by toggling the serial BREAK state (200 ms per bit, LSB first)
2. ECU responds with sync byte **0x55** within 60–300 ms, followed by two keyword bytes
3. Tester waits ~30 ms, then sends **~keyword2**
4. Some ECUs confirm with **~address** (ISO 9141-2 style) — tolerated either way
5. ECU pushes its identification blocks; tester acknowledges each one

### Block format (KWP-71)

```
[Length] [Counter] [Title] [Data...] [0x03]
```

- **Length** counts every byte after itself, including the 0x03 terminator
- **Counter** increments with every block, shared by both sides
- **Title** is the service ID (see below)
- No checksum — instead, the receiver acknowledges **every byte except the terminator** by echoing its bitwise complement before the sender continues
- When idle, tester and ECU exchange ACK blocks (title 0x09) continuously; if the exchange stops, the ECU ends the session

### Block titles used

| Title | Direction | Meaning |
|-------|-----------|---------|
| 0x01 | request | Read RAM |
| 0x02 | request | Write RAM |
| 0x04 | request | Actuator (drive link) test |
| 0x05 | request | Clear fault memory |
| 0x06 | request | End communication |
| 0x07 | request | Read fault memory |
| 0x08 | request | Read ADC channel |
| 0x09 | both | Acknowledge (also the keepalive) |
| 0x0A | response | Not acknowledged (rejected) |
| 0xF6 | response | ASCII data (ECU identification) |
| 0xFB | response | RAM contents |
| 0xFC | response | Fault codes |
| 0xFD | response | ADC value |

### ECU addresses (assumed — to be confirmed from the car)

| ECU | Address |
|-----|---------|
| LH Jetronic 2.3 | 0x11 |
| EZK ignition | 0x12 |
| PSD differential | 0x28 |
| RDK tyre pressure | 0x30 |
| Airbag | 0x40 |
| Alarm | 0x45 |

If a module does not respond at its listed address, that address is likely wrong rather than the module missing — 5-baud init simply gets no answer from an unused address, so trying candidate addresses is harmless.

---

## 14. Troubleshooting

### "K-Line timeout: no byte received" during Initialize

The ECU did not respond to the 5-baud address. Check:

- Ignition is ON (position II)
- Wiring is correct — K-Line to socket pin 1, ground to pin 2 (or the 19-pin adapter is fully seated)
- The correct COM port is selected
- The FTDI CDM driver is installed (check Device Manager)
- The ECU fuse is intact (see wiring diagram for fuse box location)
- The module is actually fitted and diagnosable on your model year (see the notes on each tab)
- The ECU address may be wrong — see [Protocol notes](#13-protocol-notes)

### "Init failed: expected sync byte 0x55, got 0x.."

The ECU answered, but the byte was mangled — almost always the wrong baud rate. Try 10400, then 4800, from the toolbar drop-down. The keyword bytes recorded in the trace log after a successful init identify the ECU's protocol variant.

### "No bus echo for transmitted byte"

Everything the application transmits must be heard back on the shared K-Line wire. No echo means the cable is not electrically on the bus: adapter not seated, broken K wire, or a non-KKL cable (a plain USB-serial adapter without a K-Line transceiver cannot work).

### "ECU rejected request block (NACK)"

The ECU is alive and the session works, but it refused that particular function. On this car that most often means the assumed RAM address / actuator channel for the button you pressed is wrong for the 928 — send the trace log so the assumption can be corrected.

### "Unexpected error: Access to port COM3 is denied"

Another application (or a previous crashed instance) holds the COM port open. Check Task Manager for other instances of the application. Some FTDI utilities also hold the port open — close them.

### Communication is unreliable on a MY1989+ car

The digital instrument cluster sits on the same K-Line and its input capacitance is known to distort the bus on 1989-on cars — the JDS 928 tester documentation recommends temporarily disconnecting the cluster's K-Line feed if communication is marginal.

### Drive link tests do not produce any response

Ensure the relevant fuse and relay for the actuator circuit are intact. The ECU confirms receipt of the command but cannot confirm the actuator physically moved — a failed relay or broken wire will produce no visible result at the actuator even though the command was sent successfully.

### PSD bleed pump does not appear to run

Check PSD hydraulic pump fuse (see car wiring diagram). Verify the PSD ECU session initialised successfully before attempting the bleed. The pump is only activated after the drive link command is accepted — if the session was not established the button press will fail with an ECU error.

### Digital dash self-test does not start

Verify the ignition is ON before grounding pin 6. The ground must be held for at least 2.5 seconds — a brief touch is not enough. The cluster microcontroller is the trigger point, not the diagnostic ECU, so K-Line connection state has no bearing on this test.

---

## 15. Protocol discovery and the protocol map

Every 928-specific number this application assumes — the six ECU addresses, the ADC channel and RAM address behind each live-data button, the actuator channel numbers, and the fault-code meanings — lives in **`protocol-map.json`** next to the exe. The compiled values are only fallbacks: anything in the file overrides them, **immediately, with no rebuild and no restart**. Each entry is tagged `assumed` (unverified guess) or `verified` (confirmed on a real car, with a date). The file is created automatically and fills itself in as you use the app, so it always documents exactly what the app currently believes. It is plain JSON — hand-edit it, diff it, and share it with other 928 owners.

The **Discovery** tab corrects the assumptions on the car:

### Bus scan — find the real ECU addresses

Probes each candidate address with a 5-baud init. An unused address simply never answers (harmless — this is what the factory tester does); a responder pushes its Bosch part number, which identifies the module. Scan the curated candidate list first (a couple of minutes); the full 0x01–0x7F sweep takes under ten. Select a responder, tell the app which module it is, and the verified address is saved and used from that moment on. You can also probe a single address.

### Channel explorer — find the live-data channels

Polls ADC channels 0x00–0x1F (or a 16-byte RAM window) continuously in a grid. Channels the ECU rejects (NACK) are greyed out — they don't exist. Change something physical and watch which cell highlights as changed: blip the throttle (MAF/load), watch the slow monotonic climb from cold start (engine temperature), rev to 2000 rpm (battery voltage rises ~0.5 V with the alternator), press the pedal to the floor (WOT switch bit). Assign the identified channel to its map key (e.g. `adc.mafVoltage`).

### Fault code capture — learn code meanings by provocation

The only ground truth for fault-code bytes is causing a known fault. Capture a baseline of stored codes, provoke the fault (e.g. unplug the air mass meter with ignition ON), capture again — the difference is the code for exactly that fault. Describe it and save; the description is displayed everywhere from then on. Reconnect the sensor and clear codes afterwards. Codes may need an ignition cycle to be logged.

### Actuator probe — identify drive link channels

Strictly manual: one brief pulse per click (duration clamped to 5 s) with the stop command guaranteed on every exit path. You do not know what an unprobed channel drives, so: engine OFF, be ready to observe, one channel at a time. **The airbag ECU is excluded from probing at the code level** — an unknown channel there could command a squib circuit.

### What still needs the trace log

Discovery can correct every *number*, but not the protocol mechanics themselves. If a module answers the scan yet the handshake or block exchange fails oddly (wrong keywords, framing errors at all baud rates), that is a code-level protocol variant issue — capture the `kline-trace-*.log` and open an issue with it.
