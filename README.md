# AvaloniaTStateMachine

[![CI](https://github.com/liaochihung/AvaloniaTStateMachine/actions/workflows/ci.yml/badge.svg)](https://github.com/liaochihung/AvaloniaTStateMachine/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Avalonia](https://img.shields.io/badge/Avalonia-12.1.1-8B44AC)

🌐 **繁體中文** | [English](README.en.md)

基於 **.NET 10** 與 **Avalonia 12** 的跨平台、確定性（Deterministic）視覺化階層式狀態機框架與元件庫，專為 PC-based 自動化設備與多站並跑控制系統設計。全架構採用 **Functional Core / Imperative Shell** 與 **Deep Modules** 邊界切分，確保底層 Scan Thread 的執行確定性與 UI 執行緒的完全隔離。

在上層監督與整機主控層（`StateMachine.Supervisory`），本專案導入 **Actor Model（[`Proto.Actor`](https://proto.actor/)）** 作為內部並發骨幹，帶來以下關鍵效益：
- **Mailbox 序列化與無鎖狀態一致性**：整機生命週期指令、操作模式切換、警報去重與 `FaultPolicy` 故障聯動皆透過 Actor Mailbox 循序處理，無需顯式鎖即可消除競爭條件與死鎖風險。
- **監督樹（Supervision Tree）故障隔離與自癒**：將系統控制（`SystemControlActor`）、警報管理（`AlarmManagerActor`）與事件匯流排（`EventBusActor`）隔離為受監督的子 Actor，單一模組異常可由監督策略隔離復原，不會干擾底層確定性 Scan Thread。
- **非同步解耦與零洩漏邊界**：透過非阻塞 Bounded `Channel<T>` 橋接底層掃描迴圈與上層 Actor 系統，兼顧即時控制確定性與高響應度，且對外透過 `SupervisoryHost` 完全隱藏所有 `Proto.*` 實作型別。

> **關於本專案與 UI 風格**：這是一個將我個人構想實作落地的 **MVP（Minimum Viable Product）** 原型作品。示範介面中刻意選用了**經典復古風格按鈕**，這純粹是出於我個人的喜好；如果您偏好更現代化的視覺外觀，也能輕鬆透過 Avalonia 的樣式（Styles）與主題資源自行替換成現代風格。

---

## 畫面預覽

| PizzaOrder.Demo（雙層流程＋廚房並跑監控） | WaferDicing.Demo（Clean-Room 晶圓切割 HMI 運行中） |
| :---: | :---: |
| ![PizzaOrder Demo Monitor](docs/screenshots/pizza-order-monitor.png) | ![WaferDicing Demo Running](docs/screenshots/wafer-dicing-running.png) |

| WaferDicing.Demo（離線流程設計器 Designer 模式） |
| :---: |
| ![WaferDicing Demo Designer](docs/screenshots/wafer-dicing-designer.png) |

👉 [查看更多示範截圖（`docs/screenshots/`）](docs/screenshots/)

---

## 核心特色

- **PLC 風格單執行緒 `ScanCoordinator`**：單一高優先權 Scan Thread 依註冊順序推進多站狀態機，支援週期前 `PreTickSafetyGuard` 檢查、無鎖 `TriggerInterrupt` 急停（`EStop` / `SafetyGuard`）、不可變 `SystemRuntimeSnapshot` 發布，以及 `ExecuteSingleCycle()` 無執行緒確定性測試。
- **階層式流程圖執行引擎（`StateMachine.Core`）**：內建 `Start` / `Stop` / `Step` / `Decision` / `SubMachine` / `Link` 六種節點、多層 `SubMachine` 階層封裝與父子狀態聯動（暫停／急停／復歸同步）、`TimeProvider` 確定性計時與超時轉移、固定容量轉換歷程環狀緩衝區，以及 `Link` 跳轉防呆上限。
- **雙軌定義方式（`.sm.json` + Source Generator / Fluent Builder）**：
  - `StateMachine.Generators`（Roslyn Incremental Source Generator）讀取 `AdditionalFiles` 中的 `*.sm.json`，編譯期自動生成 `<Name>MachineBase`、強型別出口常數與 O(1) 無反射 `switch` 分派表，並在語意錯誤時直接輸出編譯診斷（`SMG001`–`SMG010`）。
  - 純 C# `StateMachineBuilder` Fluent API 可建構與 `.sm.json` 同型的 `StateMachineDefinition` 與 `StateMachineInstance`。
- **內建跨站與周邊通訊原語**：提供 Single-Writer 唯讀介面互鎖、`StationHandshake<TReq, TRes>`（1-to-1 序號握手）、`ResourceArbiter<TReq, TRes>`（Many-to-1 資源仲裁，支援 `PriorityFifo` / `FairRoundRobin` 與有界配額），以及 `AsyncResultSlot<T>`（無鎖 CAS + `SequenceId` 防呆的飛拍／非同步周邊結果槽）。
- **通用上層主控與監督層（`StateMachine.Supervisory`）**：內部以 `Proto.Actor` 實作監督樹，對外透過 `SupervisoryHost` 隱藏所有 `Proto.*` 型別，提供整機生命週期指令、操作模式（`Auto` / `Manual` / `Maintenance`）、集中式警報去重與確認／清除流程、`FaultPolicy` 故障聯動，以及非阻塞 Bounded `Channel<T>` 橋接。
- **Avalonia 12 視覺化工作區（`StateMachine.Avalonia`）**：提供可獨立內嵌的 `StateMachineCanvas`（`Monitor` / `Design` 雙模式）與多窗格 `StateMachineWorkspaceView`（基於 `Dock.Avalonia` 的拖曳分割／合併／浮動視窗、4 種一鍵 Preset 排版、OLED Dark 主題、情境式 Inspector、虛擬化轉換歷程、可點擊跳轉的分級診斷、全寬急停橫幅與快捷鍵），且不對外洩漏任何 `Nodify.*` 或 `Dock.*` 型別。

---

## 模組架構

```mermaid
flowchart TB
    App["samples/PizzaOrder.Demo<br/>(Pizza Shop 多層 + 並跑廚房示範應用)"]
    App2["samples/WaferDicing.Demo<br/>(晶圓切割 5 主站 + 對位子機 Clean-Room 示範應用)"]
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

| 專案 | 目標框架 | 職責說明 |
| :--- | :--- | :--- |
| `src/StateMachine.Core` | `net10.0` | 核心狀態機引擎、圖表驗證與序列化、Fluent Builder、`ScanCoordinator` 與跨站通訊原語（零外部依賴） |
| `src/StateMachine.Generators` | `netstandard2.0` | Roslyn Incremental Source Generator，將 `*.sm.json` 轉為強型別 `<Name>MachineBase` 與 `SMG001`–`SMG010` 編譯診斷 |
| `src/StateMachine.Supervisory` | `net10.0` | 上層主控與監督層，內部以 `Proto.Actor` 協調整機狀態、模式、警報生命週期與事件匯流排 |
| `src/StateMachine.Avalonia` | `net10.0` | Avalonia 12 視覺化元件庫，封裝 `Nodify.Avalonia` 畫布與 `Dock.Avalonia` 多窗格工作區 |
| `samples/PizzaOrder.Demo` | `net10.0` | 雙層（`PizzaOrder` → `AddressVerification`）＋並跑廚房站（`KitchenStation`）互動示範桌面應用 |
| `samples/WaferDicing.Demo` | `net10.0` | Clean-Room 晶圓切割機（Cassette Z 軸 Mapping／`ResourceArbiter` 搬運仲裁／`AsyncResultSlot` 視覺對位／測高換刀分支／Wash 並跑／`COOLANT_LOSS` 故障級聯）工業 HMI 示範桌面應用 |
| `tests/StateMachine.Core.Tests` | `net10.0` | 核心引擎、階層級聯、超時、Source Generator、Handshake / Arbiter / AsyncResultSlot 行為測試 |
| `tests/StateMachine.Supervisory.Tests` | `net10.0` | 整機主控生命週期、故障聯動、警報管理、急停、非阻塞橋接與公開 API 零洩漏測試 |
| `tests/StateMachine.Avalonia.Tests` | `net10.0` | ViewModel、編輯 Undo/Redo、Dock 停靠、Headless UI 冒煙測試與端對端 Pizza Shop 測試 |
| `tests/WaferDicing.Demo.Tests` | `net10.0` | 晶圓切割模擬公開邊界行為測試（復歸／載入菜單門檻、Z 軸 Mapping 與空匣防護、測高／換刀分支、多片並跑＋吹氣初清＋回匣、對位重試／退片、安全門與冷卻水級聯） |

---

## 快速開始

### 環境需求

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（跨平台支援 Linux / Windows / macOS）

### 建置、測試與啟動示範應用

```bash
# 還原並建置整個方案
dotnet build AvaloniaTStateMachine.slnx --configuration Release

# 執行全部測試（Core + Supervisory + Avalonia Headless）
dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build

# 啟動 Pizza Shop 示範桌面應用
dotnet run --project samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj

# 啟動 Wafer Dicing（晶圓切割）示範桌面應用
dotnet run --project samples/WaferDicing.Demo/WaferDicing.Demo.csproj
```

示範應用預設以三窗格並排同步監看三台狀態機：
1. **`PizzaOrderMachine`**（`PizzaOrder.sm.json` + Source Generator）：主接單流程。
2. **`AddressVerificationMachine`**（`AddressVerification.sm.json` + Source Generator）：由 `PizzaOrder` 的 `SubMachine` 節點呼叫，回傳 `Done` 或 `InvalidAddress` 決定父流程分流。
3. **`KitchenStationMachine`**（純 C# `StateMachineBuilder`）：獨立並跑的廚房烘烤站，透過 `KitchenInterlock` 發布爐溫許可，並以 `StationHandshake<BakeOrderCommand, BakeOrderResult>` 與主流程進行 1-to-1 訂單交接。

### Wafer Dicing 示範應用

`samples/WaferDicing.Demo` 為 Clean-Room（純教學用虛構模擬）晶圓切割機示範，5 主站＋1 對位子機掛於單一 `ScanCoordinator`，由 `SupervisoryHost` 控管整機生命週期、模式與警報，示範 `CassetteStation`（Z 軸 Wafer Mapping 與 N-Slot 狀態）、`TransferHandler`（`ResourceArbiter` 搬運仲裁，含 `AirBlowPreClean`）、`DicingSaw`／`VisionAlignment`（`.sm.json` + Source Generator 主流程與 `AsyncResultSlot` 非同步對位子機）、`SpindleStation`（測高／換刀分支與 `COOLANT_LOSS` 故障注入）與 `WashStation`（清洗／甩乾並跑回匣）。HMI 提供一鍵復歸／載入菜單、Cassette Slot 狀態列、互鎖指示燈、故障注入與警報中心，以及 Flow Monitor／Designer 雙工作區。細節與免責聲明見 [samples/WaferDicing.Demo/README.md](samples/WaferDicing.Demo/README.md)。

---

## 使用方式範例

### 方式 A：`.sm.json` + Roslyn Source Generator

在 `.csproj` 中加入 Analyzer 參考與 `AdditionalFiles`：

```xml
<ItemGroup>
  <ProjectReference Include="path/to/StateMachine.Generators.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="Machines/*.sm.json" />
</ItemGroup>
```

撰寫 `.sm.json` 後，繼承生成的 `<Name>MachineBase` 並實作強型別步驟與決策方法（漏寫即於編譯期報錯）：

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

    // 其餘步驟與決策方法...
}
```

### 方式 B：純 C# `StateMachineBuilder` + `ScanCoordinator`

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

// 確定性單週期推進（亦可使用 StartLoop(cycleDelay) 在背景 Scan Thread 連續執行）
coordinator.ExecuteSingleCycle();
```

### 方式 C：`SupervisoryHost` 上層主控與事件訂閱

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

## 工作區操作與快捷鍵

`StateMachineWorkspaceView` 支援 `Dock.Avalonia` 拖曳合併分頁、分割窗格、拖出獨立浮動視窗，並提供四種一鍵排版 Preset：
- **Single**（單窗格）
- **SplitHorizontal**（左右並排）
- **SplitVertical**（上下並排）
- **ThreePane**（左 1 右 2 三窗格）

| 快捷鍵 | 適用模式 | 動作 |
| :--- | :--- | :--- |
| `F10` | Monitor（暫停時） | 單步執行（`SingleStep`） |
| `Ctrl+S` | Design | 儲存目前狀態機為 `.sm.json` |
| `Ctrl+Z` | Design | 復原（Undo） |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Design | 重做（Redo） |
| `Arrow` / `Shift+Arrow` | Design（畫布聚焦） | 以 10px / 20px 微調選取節點座標 |
| `Delete` / `Backspace` | Design（畫布聚焦） | 刪除選取節點或連線 |

---

## 深入文件

- [跨狀態機通訊架構指南（Inter-Machine Communication）](docs/inter-machine-communication.md)：說明為何避免使用 `static class` 模擬 PLC Global Variable，以及 Single-Writer Interlock、`StationHandshake<TReq, TRes>`、`ResourceArbiter<TReq, TRes>`、`AsyncResultSlot<T>`、Bounded Channel 與 Control/Supervisory 分層設計。
