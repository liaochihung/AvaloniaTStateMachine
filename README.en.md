# AvaloniaTStateMachine

[![CI](https://github.com/liaochihung/AvaloniaTStateMachine/actions/workflows/ci.yml/badge.svg)](https://github.com/liaochihung/AvaloniaTStateMachine/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Avalonia](https://img.shields.io/badge/Avalonia-12.1.1-8B44AC)

🌐 [繁體中文](README.md) | **English**

A cross-platform, deterministic, visual hierarchical state machine framework and UI component library built on **.NET 10** and **Avalonia 12**, designed for PC-based automation equipment and multi-station concurrent control systems. The entire architecture follows **Functional Core / Imperative Shell** and **Deep Modules** boundaries, ensuring deterministic execution on the underlying Scan Thread with complete isolation from the UI thread.

At the supervisory control layer (`StateMachine.Supervisory`), the framework uses the **Actor Model ([`Proto.Actor`](https://proto.actor/))** as its concurrency backbone, providing key architectural benefits:
- **Mailbox Serialization & Lock-Free State Consistency**: System lifecycle commands, operating mode transitions, alarm deduplication, and `FaultPolicy` fault cascades are processed sequentially through actor mailboxes—eliminating race conditions and deadlock risks without explicit locking.
- **Supervision Tree Fault Isolation & Self-Healing**: System control (`SystemControlActor`), alarm management (`AlarmManagerActor`), and the event bus (`EventBusActor`) are isolated into supervised child actors, so faults in one subsystem are contained and recovered by supervision strategies without disrupting the deterministic Scan Thread.
- **Asynchronous Decoupling & Zero-Leak Facade**: Non-blocking bounded `Channel<T>` queues bridge the real-time scan loop and the supervisory actor system, preserving scan determinism alongside responsive UI/telemetry updates while hiding all `Proto.*` types behind `SupervisoryHost`.

> **About This Project & UI Style**: This repository is an **MVP (Minimum Viable Product)** bringing my architectural ideas to life. The demo interfaces intentionally use a **classic button style**—personally, I really like that look! If you prefer a more modern aesthetic, you can easily customize or swap the Avalonia styles and theme resources to match your preference.

---

## Screenshots

| PizzaOrder.Demo (Multi-Layer + Concurrent Kitchen Monitor) | WaferDicing.Demo (Clean-Room Wafer Dicing HMI Running) |
| :---: | :---: |
| ![PizzaOrder Demo Monitor](docs/screenshots/pizza-order-monitor.png) | ![WaferDicing Demo Running](docs/screenshots/wafer-dicing-running.png) |

| WaferDicing.Demo (Offline Flowchart Designer Mode) |
| :---: |
| ![WaferDicing Demo Designer](docs/screenshots/wafer-dicing-designer.png) |

👉 [View more screenshots (`docs/screenshots/`)](docs/screenshots/)

---

## Core Features

- **PLC-Style Single-Thread `ScanCoordinator`**: Advances multiple registered state machines in deterministic order on a dedicated high-priority Scan Thread, supporting pre-cycle `PreTickSafetyGuard` checks, lock-free `TriggerInterrupt` emergency stops (`EStop` / `SafetyGuard`), immutable `SystemRuntimeSnapshot` publishing, and thread-free `ExecuteSingleCycle()` deterministic testing.
- **Hierarchical Flowchart Execution Engine (`StateMachine.Core`)**: Includes six node types (`Start` / `Stop` / `Step` / `Decision` / `SubMachine` / `Link`), multi-level `SubMachine` encapsulation with parent-child state cascading (pause / E-stop / reset synchronization), `TimeProvider`-based deterministic timing and timeout transitions, a fixed-capacity transition history ring buffer, and `Link` jump loop guards.
- **Dual Definition Modes (`.sm.json` + Source Generator / Fluent Builder)**:
  - `StateMachine.Generators` (Roslyn Incremental Source Generator) reads `*.sm.json` from `AdditionalFiles` to emit `<Name>MachineBase`, strongly typed exit constants, and an O(1) reflection-free `switch` dispatch table at compile time, reporting semantic errors directly as compiler diagnostics (`SMG001`–`SMG010`).
  - Pure C# `StateMachineBuilder` Fluent API builds identical `StateMachineDefinition` and `StateMachineInstance` models in code.
- **Built-In Inter-Station & Peripheral Communication Primitives**: Provides Single-Writer read-only interlocks, `StationHandshake<TReq, TRes>` (1-to-1 sequence-checked handshake), `ResourceArbiter<TReq, TRes>` (Many-to-1 resource arbitration with `PriorityFifo` / `FairRoundRobin` and bounded quotas), and `AsyncResultSlot<T>` (lock-free CAS + `SequenceId` slot for on-the-fly vision or asynchronous peripherals).
- **Generic Supervisory Layer (`StateMachine.Supervisory`)**: Internally runs a `Proto.Actor` supervision tree while exposing `SupervisoryHost` with zero `Proto.*` type leakage—providing machine-wide lifecycle commands, operating modes (`Auto` / `Manual` / `Maintenance`), centralized alarm deduplication and ack/clear workflows, `FaultPolicy` cascading, and non-blocking bounded `Channel<T>` bridging.
- **Avalonia 12 Visual Workspace (`StateMachine.Avalonia`)**: Offers an embeddable `StateMachineCanvas` (`Monitor` / `Design` modes) and multi-pane `StateMachineWorkspaceView` (powered by `Dock.Avalonia` with drag-to-split/merge/float panes, 4 one-click layout presets, OLED Dark theme, contextual Inspector, virtualized transition history, clickable severity diagnostics, full-width E-Stop banner, and keyboard shortcuts), without leaking any `Nodify.*` or `Dock.*` types externally.

---

## Module Architecture

```mermaid
flowchart TB
    App["samples/PizzaOrder.Demo<br/>(Pizza Shop Multi-Layer + Concurrent Kitchen Demo)"]
    App2["samples/WaferDicing.Demo<br/>(Wafer Dicing 5 Main Stations + Alignment SubMachine Clean-Room Demo)"]
    UI["StateMachine.Avalonia<br/>(Canvas / WorkspaceView / Dock / Themes)"]
    Sup["StateMachine.Supervisory<br/>(SupervisoryHost / Proto.Actor / AlarmBook)"]
    Core["StateMachine.Core<br/>(Engine / ScanCoordinator / Handshake / Arbiter / AsyncResultSlot)"]
    Gen["StateMachine.Generators<br/>(Roslyn Incremental Source Generator)"]

    App --> UI
    App --> Core
    App -. "Analyzer (AdditionalFiles: *.sm.json)" .-> Gen
    App2 --> UI
    App2 --> Core
    App2 -. "Analyzer (AdditionalFiles: *.sm.json)" .-> Gen
    UI --> Core
    Sup --> Core
```

| Project | Target Framework | Responsibility |
| :--- | :--- | :--- |
| `src/StateMachine.Core` | `net10.0` | Core state machine engine, graph validation & serialization, Fluent Builder, `ScanCoordinator`, and inter-station communication primitives (zero external dependencies) |
| `src/StateMachine.Generators` | `netstandard2.0` | Roslyn Incremental Source Generator converting `*.sm.json` into strongly typed `<Name>MachineBase` classes with `SMG001`–`SMG010` compile diagnostics |
| `src/StateMachine.Supervisory` | `net10.0` | Upper supervisory control layer using `Proto.Actor` internally to coordinate system states, modes, alarm lifecycle, and event bus |
| `src/StateMachine.Avalonia` | `net10.0` | Avalonia 12 visual component library wrapping `Nodify.Avalonia` canvas and `Dock.Avalonia` multi-pane workspace |
| `samples/PizzaOrder.Demo` | `net10.0` | Interactive desktop demo with two-layer flow (`PizzaOrder` → `AddressVerification`) + concurrent `KitchenStation` |
| `samples/WaferDicing.Demo` | `net10.0` | Clean-Room wafer dicing machine HMI demo (Cassette Z-axis Mapping / `ResourceArbiter` transfer arbitration / `AsyncResultSlot` vision alignment / blade check & replace branch / concurrent Wash / `COOLANT_LOSS` fault cascade) |
| `tests/StateMachine.Core.Tests` | `net10.0` | Behavioral tests for core engine, hierarchical cascading, timeouts, Source Generator, and Handshake / Arbiter / AsyncResultSlot |
| `tests/StateMachine.Supervisory.Tests` | `net10.0` | Tests for supervisory lifecycle, fault cascading, alarm management, E-Stop, non-blocking bridge, and zero public API leakage |
| `tests/StateMachine.Avalonia.Tests` | `net10.0` | ViewModel, editing Undo/Redo, Dock layout, headless UI smoke tests, and end-to-end Pizza Shop tests |
| `tests/WaferDicing.Demo.Tests` | `net10.0` | Public boundary behavioral tests for wafer dicing simulation (homing/recipe gates, Z-axis mapping & empty-cassette guard, blade check/replace, multi-wafer concurrent wash + air blow + cassette return, alignment retry/reject, safety door & coolant cascades) |

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (cross-platform: Linux / Windows / macOS)

### Build, Test & Run Demos

```bash
# Restore and build the entire solution
dotnet build AvaloniaTStateMachine.slnx --configuration Release

# Run all tests (Core + Supervisory + Avalonia Headless + WaferDicing)
dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build

# Launch the Pizza Shop desktop demo
dotnet run --project samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj

# Launch the Wafer Dicing desktop demo
dotnet run --project samples/WaferDicing.Demo/WaferDicing.Demo.csproj
```

By default, the Pizza Shop demo monitors three state machines side by side:
1. **`PizzaOrderMachine`** (`PizzaOrder.sm.json` + Source Generator): Main order-intake flow.
2. **`AddressVerificationMachine`** (`AddressVerification.sm.json` + Source Generator): Invoked by `PizzaOrder`'s `SubMachine` node, returning `Done` or `InvalidAddress` to drive parent branching.
3. **`KitchenStationMachine`** (pure C# `StateMachineBuilder`): Independent concurrent kitchen oven station publishing oven-ready interlocks via `KitchenInterlock` and exchanging orders 1-to-1 via `StationHandshake<BakeOrderCommand, BakeOrderResult>`.

### Wafer Dicing Demo

`samples/WaferDicing.Demo` is a Clean-Room (educational fictional simulation) wafer dicing machine demo with 5 main stations + 1 alignment sub-machine running on a single `ScanCoordinator` and supervised by `SupervisoryHost`. It demonstrates `CassetteStation` (Z-axis wafer mapping & N-slot state tracking), `TransferHandler` (`ResourceArbiter` transfer arbitration including `AirBlowPreClean`), `DicingSaw` / `VisionAlignment` (`.sm.json` + Source Generator main flow and `AsyncResultSlot` async alignment sub-machine), `SpindleStation` (blade height check / replacement branch and `COOLANT_LOSS` fault injection), and `WashStation` (concurrent washing/spinning and returning wafers to original slots). The HMI features one-key Home / Load Recipe, Cassette slot bar, interlock lamps, fault injection & alarm center, and dual Flow Monitor / Designer workspaces. See [samples/WaferDicing.Demo/README.md](samples/WaferDicing.Demo/README.md) for details and disclaimer.

---

## Usage Examples

### Option A: `.sm.json` + Roslyn Source Generator

Add the Analyzer reference and `AdditionalFiles` to your `.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/StateMachine.Generators.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="Machines/*.sm.json" />
</ItemGroup>
```

Define a `.sm.json` file, then inherit from the generated `<Name>MachineBase` and implement the strongly typed step and decision methods (missing implementations produce compile-time errors):

```csharp
using StateMachine.Core;

public sealed class AddressVerificationMachine : AddressVerificationMachineBase
{
    private readonly IShopControlStatus _shopStatus;

    public AddressVerificationMachine(IShopControlStatus shopStatus, TimeProvider? timeProvider = null)
        : base(timeProvider: timeProvider)
    {
        _shopStatus = shopStatus;
    }

    protected override StepOutcome OnGetStreetTick(StepContext context) =>
        _shopStatus.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;

    protected override string EvaluateStreetValid(DecisionContext context) =>
        _shopStatus.AddressValid ? StreetValidPorts.True : StreetValidPorts.False;

    // Remaining step and decision methods...
}
```

### Option B: Pure C# `StateMachineBuilder` + `ScanCoordinator`

```csharp
using StateMachine.Core;

var machine = new StateMachineBuilder("ConveyorStation")
    .Start("Start", "Start")
    .Step("WaitPart", title: "Wait for Part", onTick: _ => StepOutcome.Next)
    .Step("Move", timeoutMs: 3000, title: "Move Conveyor", onTick: _ => StepOutcome.Next)
    .Stop("Done", "Done")
    .Transition("Start", "WaitPart")
    .Transition("WaitPart", "Move")
    .Transition("Move", "Done")
    .BuildInstance();

using var coordinator = new ScanCoordinator();
coordinator.AddStation(machine);
coordinator.StartAll();

// Deterministic single-cycle advance (or use StartLoop(cycleDelay) on a background Scan Thread)
coordinator.ExecuteSingleCycle();
```

### Option C: `SupervisoryHost` Control & Event Subscription

```csharp
using StateMachine.Core;
using StateMachine.Supervisory;

using var coordinator = new ScanCoordinator();
coordinator.AddStation(machine);

await using var host = new SupervisoryHost(coordinator, new SupervisoryOptions
{
    FaultPolicy = FaultPolicy.AbortOtherStations,
});

using var subscription = host.Subscribe(evt =>
{
    if (evt is SupervisoryEvent.AlarmChanged alarm)
        Console.WriteLine($"[{alarm.Alarm.Severity}] {alarm.Alarm.Code}: {alarm.Alarm.Message}");
});

var startResult = await host.StartAsync();
if (!startResult.IsAccepted)
    Console.WriteLine($"Rejected: {startResult.RejectionCode} - {startResult.Message}");
```

---

## Workspace Controls & Shortcuts

`StateMachineWorkspaceView` supports `Dock.Avalonia` drag-to-merge tabs, split panes, and floating windows, plus four one-click layout presets:
- **Single**
- **SplitHorizontal** (side by side)
- **SplitVertical** (top and bottom)
- **ThreePane** (1 left, 2 right)

| Shortcut | Applicable Mode | Action |
| :--- | :--- | :--- |
| `F10` | Monitor (when paused) | Single-step execution (`SingleStep`) |
| `Ctrl+S` | Design | Save current state machine to `.sm.json` |
| `Ctrl+Z` | Design | Undo |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Design | Redo |
| `Arrow` / `Shift+Arrow` | Design (canvas focused) | Nudge selected node coordinates by 10px / 20px |
| `Delete` / `Backspace` | Design (canvas focused) | Delete selected node or connection |

---

## Further Reading

- [Inter-Machine Communication Guide](docs/inter-machine-communication.md): Explains why simulating PLC global variables with `static class` should be avoided, and details Single-Writer Interlocks, `StationHandshake<TReq, TRes>`, `ResourceArbiter<TReq, TRes>`, `AsyncResultSlot<T>`, Bounded Channels, and Control/Supervisory layering.
