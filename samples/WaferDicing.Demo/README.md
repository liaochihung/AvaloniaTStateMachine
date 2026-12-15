# WaferDicing.Demo — Clean-Room 晶圓切割（Dicing Saw）工業控制示範

> ⚠️ **Clean-Room / 智財免責聲明（Educational / Fictional Simulation）**
>
> 本範例是**純教學用虛構模擬**，僅依據公開的工業狀態機概念（ISA-88 / PackML 風格生命週期）
> 與一般晶圓切割的宏觀工序常識（Cassette Mapping → Load → Align → Dice → Wash/Dry → Unload）
> 設計。**不包含**任何特定設備商的真實流程、錯誤碼、硬體 I/O 點位、演算法或製程參數；
> 所有 Z 軸掃描、主軸轉速、冷卻水、視覺對位與清洗甩乾皆為純計時器與布林／列舉模擬。

---

## 目的

`samples/PizzaOrder.Demo` 適合作為入門範例，但較難自然展現工業自動化設備的高級場景。
本範例以 Clean-Room 方式重新設計一台虛構的晶圓切割機，完整涵蓋框架的高級能力：

- **Cassette Z 軸 Wafer Mapping 掃描**（逐槽偵測、不可變 `WaferMap`、空匣防護）
- **安全門互鎖**（`PreTickSafetyGuard` + `InterruptSignal.SafetyGuard`）與**急停安全退刀**（`OnSafetyAbort`）
- **多站資源仲裁**（`ResourceArbiter<TReq, TRes>`，搬運機械手 Many-to-1）
- **非同步視覺結果槽**（`AsyncResultSlot<T>` + `SequenceId` 防呆 + 逾時退片）
- **1-to-1 序號握手**（`StationHandshake<DiceCommand, DiceResult>`）
- **並跑清洗／甩乾 Pipeline**（Wash Station 與 DicingSaw 同步並跑、回匣原 Slot）
- **多站故障級聯**（`COOLANT_LOSS` → `FaultPolicy.AbortOtherStations` → 警報中心）

## 架構概覽

整機由 `StateMachine.Supervisory` 的 `SupervisoryHost` 控管生命週期、模式與警報；
5 台主站 + 1 台對位子機掛在 `ScanCoordinator` 的單一 Scan Thread 上確定性推進。

```mermaid
flowchart TB
    subgraph Sup["SupervisoryHost（Standby / Running / Paused / Faulted / E-Stop）"]
        direction LR
        Cassette["CassetteStation<br/>(Z 軸 Mapping、N-Slot 狀態)"]
        Transfer["TransferHandler<br/>(ResourceArbiter 搬運仲裁)"]
        Saw["DicingSaw<br/>(.sm.json + Source Generator<br/>主製程協調機)"]
        Spindle["SpindleStation<br/>(測高／換刀／CH1→90°→CH2)"]
        Wash["WashStation<br/>(清洗／甩乾並跑)"]
        Vision["VisionAlignment<br/>(.sm.json SubMachine<br/>AsyncResultSlot 非同步)"]
        Saw -. "SubMachine" .-> Vision
        Saw -. "StationHandshake" .-> Spindle
        Saw & Wash -. "TransferRequest" .-> Transfer
        Cassette --- Transfer
    end
```

### 狀態機一覽

| 狀態機 | 定義方式 | 職責 |
| :--- | :--- | :--- |
| `CassetteStationMachine` | 純 C# `StateMachineBuilder` | Z 軸料匣機構：裝匣後逐槽掃描 `0..N-1` 建立 `WaferMap`；管理 Slot 狀態（`Empty / Unprocessed / InProcess / Completed / Rejected`） |
| `TransferHandlerMachine` | 純 C# `StateMachineBuilder` | 單臂搬運機械手，經 `ResourceArbiter` 服務 `CassetteToChuck` / `ChuckToWash`（含 `AirBlowPreClean`）/ `WashToCassette` / `ChuckToCassetteReject` |
| `DicingSawMachine` | `Machines/DicingSaw.sm.json` + Source Generator | 主流程：`InitCheck` → `WaitMappedCassette` → 取片 → 對位 → 切割 → 送洗 → `CheckNextWafer` 迴圈（與 Wash 並跑） |
| `VisionAlignmentMachine` | `Machines/VisionAlignment.sm.json` + Source Generator | 對位子機：`TriggerCapture` → `WaitResult`（`AsyncResultSlot` 輪詢＋逾時）→ `EvaluateResult` |
| `SpindleStationMachine` | 純 C# `StateMachineBuilder` | 主軸升速＋冷卻水互鎖 → `MeasureBladeHeight` → `EvaluateBlade`（可選 `ReplaceBlade` 分支）→ CH1 → 90° → CH2；`COOLANT_LOSS` 故障注入 |
| `WashStationMachine` | 純 C# `StateMachineBuilder` | 並跑清洗／甩乾，完成後經仲裁回匣原 Slot 並標記 `Completed` |

### 深模組總裝配（`Simulation/WaferDicingSimulation`）

封裝 `ScanCoordinator`、Command Queue（`OnBeforeScan` 排空）、`PreTickSafetyGuard`、
`OnSafetyAbort` / `OnReset`、`ResourceArbiter` / `StationHandshake` / `AsyncResultSlot`，
以及不可變遙測快照 `WaferDicingTelemetrySnapshot`。對外控制邊界：
`CompleteHoming` / `LoadRecipe` / `LoadCassette` / `SetSafetyDoorClosed` / `SetCoolantFlowOk` /
`SetVisionOutcome` / `SetBladeCheckMode` / `SetStepDwellMs` / `InjectCoolantFault`。

### HMI（Avalonia 12 工業殼層）

`MainViewModel` 對接 `SupervisoryHost`，提供一鍵復歸／載入菜單、Cassette N-Slot 狀態列、
Wash 並跑與 Air Blow 指示、測高／換刀 Radio、故障模擬、警報中心，
以及 Monitor（即時監控）／ Designer（離線設計）雙工作區（`StateMachine.Avalonia`）。

## 目前的實作狀態

本範例已**完整實作**（sdd/wafer-dicing-demo 任務 1–8 全部完成）：

- `Machines/`：6 張狀態機（`CassetteStation`／`TransferHandler`／`SpindleStation`／`WashStation` 純 C# Builder；`DicingSaw` 與 `VisionAlignment` 為 `.sm.json` + Source Generator）。
- `Simulation/`：`WaferDicingContracts`（Slot/WaferMap、互鎖、`DicingRecipe`、遙測快照）與 `WaferDicingSimulation` 深模組總裝配。
- `ViewModels/`：`MainViewModel` 對接 `SupervisoryHost`（一鍵復歸／載入菜單、測高／換刀 Radio、Cassette N-Slot 與 Wash 並跑狀態、警報中心、Monitor／Designer 雙工作區）。
- `App.axaml(.cs)`／`Program.cs`／`ViewLocator.cs`／`Views/MainWindow.axaml(.cs)`：完整 Avalonia 12 工業 HMI 殼層，與 `PizzaOrder.Demo` 相同的 FluentTheme + StateMachine 主題資源、無邊框壳層、關窗 `Shutdown` 與 Designer 髒文件關閉確認；Scan 迴圈於視窗 `Opened` 時以 20 ms 目標週期啟動。
- `tests/WaferDicing.Demo.Tests`：公開邊界行為測試（含六個驗收情境）。

啟動（亦可由 VS Code 執行與除錯面板選取 “Launch Wafer Dicing App (F5)”）：

```bash
dotnet run --project samples/WaferDicing.Demo/WaferDicing.Demo.csproj
```

## 建置

```bash
dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release
```
