# Proposal: `wafer-dicing-demo`

類型：**新功能**

## 為什麼做

1. **補足工業控制進階示範**：`samples/PizzaOrder.Demo` 適合作為入門範例，但較難自然展現工業自動化設備中的 **Cassette Z 軸 Wafer Mapping 掃描**、**安全門互鎖（`PreTickSafetyGuard`）**、**多站資源仲裁（`ResourceArbiter<TReq, TRes>`）**、**非同步視覺結果槽（`AsyncResultSlot<T>`）**、**急停安全退刀（`OnSafetyAbort`）**、**並跑清洗甩乾（Pipeline）** 與 **多站故障級聯（`FaultPolicy.AbortOtherStations`）**。
2. **驗證完整框架能力**：新增 Clean-Room 版 `samples/WaferDicing.Demo`，涵蓋 `StateMachine.Core`（含 `ResourceArbiter`、`StationHandshake`、`AsyncResultSlot`、`PreTickSafetyGuard`）＋ `StateMachine.Supervisory` ＋ `StateMachine.Avalonia`。
3. **Clean-Room / 智財邊界聲明**：本範例為**純教學用虛構模擬（Educational / Fictional Simulation）**，僅依據公開工業狀態機概念（ISA-88 / PackML 風格生命週期）與一般晶圓切割宏觀工序常識（Cassette Mapping → Load → Align → Dice → Wash/Dry → Unload）設計，不包含任何特定設備商的真實流程、錯誤碼、硬體 I/O 點位、演算法或製程參數；所有 Z 軸掃描、主軸轉速、冷卻水、對位與清洗皆為純計時器與布林／列舉模擬，並將於 `samples/WaferDicing.Demo/README.md` 明確標註免責聲明。

---

## 要改什麼

### A. 5 主站 + 1 子機（共 6 張狀態機）

1. **`CassetteStationMachine`**（純 C# `StateMachineBuilder`）
   - Z 軸料匣機構，管理 `N` 片（預設 `N = 5` 槽）Wafer Slot 狀態（`Empty | Unprocessed | InProcess | Completed | Rejected`）。
   - 裝入料匣後先執行 **Wafer Mapping 掃描流程**：Z 軸由下而上逐槽掃描 `0..N-1`，偵測各槽有／無晶圓並建立不可變 `WaferMap` 及統計 `DetectedWaferCount`；若為空匣（`DetectedWaferCount == 0`）則保持待機而不進入製程。
   - 供 `TransferHandler` 取／放片時，將 Z 軸定位至指定目標 `SlotIndex`。
2. **`TransferHandlerMachine`**（純 C# `StateMachineBuilder`）
   - 單一搬運機械手，使用 `StateMachine.Core` 的 **`ResourceArbiter<TransferRequest, TransferResult>`**（Many-to-1 仲裁）服務來自 `DicingSaw` 與 `WashStation` 的搬運請求：
     - `CassetteToChuck`
     - `ChuckToWash`（搬運路徑含 `AirBlowPreClean` 節點：經過吹氣口進行初步清潔後再送入 `WashStation`）
     - `WashToCassette`
     - `ChuckToCassetteReject`
3. **`DicingSawMachine`**（`Machines/DicingSaw.sm.json` + Roslyn Source Generator）
   - 主製程協調機：`Start` → `InitCheck`（檢查 `IsHomed` 已完成復歸、`IsRecipeLoaded` 已載入菜單、安全門關閉與冷卻水就緒）→ `WaitMappedCassette`（等待 Cassette 完成 Mapping 且仍有 `Unprocessed` 槽位）→ `RequestLoadToChuck`（經 `ResourceArbiter` 從 Cassette 取片上 Chuck 並鎖定真空）→ `AlignWafer`（呼叫 `VisionAlignment` 子機；失敗可重試 1 次，仍失敗則經 `ResourceArbiter` 退片回原 Slot 並標記 `Rejected`）→ `RequestDice`（經 `StationHandshake<DiceCommand, DiceResult>` 請 `SpindleStation` 執行測高／換刀判斷與 CH1 → 90° → CH2 模擬切割）→ `WaitWashReady`（等待 `IWashStationStatus.IsReadyForWafer` 互鎖）→ `RequestTransferToWash`（經 `ResourceArbiter` 將晶圓從 Chuck 經吹氣口移至 Wash Station）→ `CheckNextWafer`（若仍有 `Unprocessed` 槽位即刻迴圈取下一片，與 Wash Station 並跑；否則回到 `WaitMappedCassette`）→ `Stop`。
4. **`VisionAlignmentMachine`**（`Machines/VisionAlignment.sm.json` + Roslyn Source Generator，作為 `DicingSawMachine` 的 `SubMachine`）
   - 流程：`Start` → `TriggerCapture`（發起模擬對位並遞增 `SequenceId`）→ `WaitResult`（輪詢 `AsyncResultSlot<AlignmentResult>`，支援逾時轉移 `Timeout`）→ `EvaluateResult`（`Decision` 分流 `Aligned` / `Failed`）→ `Stop`。
5. **`SpindleStationMachine`**（純 C# `StateMachineBuilder`）
   - 處理主軸升速＋冷卻水互鎖（`SpindleSpinUp`）→ 模擬測高與刃長檢查（`MeasureBladeHeight`）→ `EvaluateBlade`（`Decision` 依 `SimulatedBladeCheckMode` 分流：不需換刀直接切割；需換刀則執行 `ReplaceBlade` 模擬換刀後回到 `MeasureBladeHeight` 複測，單片最多換刀一次避免無限迴圈）→ `DiceCh1` → `Rotate90` → `DiceCh2` 模擬切割（經 `StationHandshake<DiceCommand, DiceResult>`）。
   - 維護 Single-Writer 互鎖 `ISpindleStatus`（`IsSpindleReady`、`IsCoolantFlowOk`、`SimulatedRpm`、`ActiveChannel`、`BladeStatus`、`BladeReplacementsCount`）；支援模擬冷卻水異常故障注入（升起 `COOLANT_LOSS` 故障，觸發 `FaultPolicy.AbortOtherStations`）。
6. **`WashStationMachine`**（純 C# `StateMachineBuilder`）
   - 獨立並跑清洗／甩乾站，維護 Single-Writer 互鎖 `IWashStationStatus`（`IsReadyForWafer`、`CurrentSlotIndex`、`Phase`）。
   - 收到晶圓後依序執行 `Wash`（清洗）→ `SpinDry`（高速甩乾）→ 透過 `ResourceArbiter` 請求 `TransferHandler` 執行 `WashToCassette` 將晶圓送回原本的 Cassette Slot 並標記 `Completed`，隨即恢復 `IsReadyForWafer = true`。

### B. `WaferDicingSimulation`（深模組總裝配）

- 封裝 `ScanCoordinator`、Command Queue（於 `OnBeforeScan` 排空）、`PreTickSafetyGuard`（安全門開啟即觸發 `InterruptSignal.SafetyGuard`）、`OnSafetyAbort`（安全退刀：重置 `IsSpindleReady = false`、`SimulatedRpm = 0` 與 `IsHomed = false`）、`OnReset`（清空 `ResourceArbiter`、`StationHandshake`、`AsyncResultSlot` 並重設機台狀態）、`ResourceArbiter<TransferRequest, TransferResult>`、`StationHandshake<DiceCommand, DiceResult>`、`AsyncResultSlot<AlignmentResult>`，以及不可變 `WaferDicingTelemetrySnapshot`（含 `IsHomed`、`IsRecipeLoaded`、`BladeCheckMode`、`BladeReplacementsCount`、`IsAirBlowActive`、`CassetteSlots`、`CassetteZSlot`、`IsCassetteMapped`、`DetectedWaferCount`、`WafersCompleted`、`WafersRejected`、`WashPhase`、`TransferBusy`、`SimulatedRpm` 等）。
- 對外公開清楚的控制與遙測邊界：
  - `CompleteHoming()`（一鍵濃縮復歸：按下即設 `IsHomed = true`，無實際多軸移動；`OnSafetyAbort` / E-Stop 後需重新復歸）
  - `LoadRecipe()`（一鍵濃縮載入菜單：按下即設 `IsRecipeLoaded = true` 並套用預設 `DicingRecipe`，無實際編輯流程）
  - `LoadCassette(bool[]? slotOccupancy = null)`（預設或自訂 N 槽有／無片配置，觸發 Z 軸 Mapping 掃描）
  - `SetSafetyDoorClosed(bool closed)`
  - `SetCoolantFlowOk(bool ok)`
  - `SetVisionOutcome(SimulatedVisionMode mode)`
  - `SetBladeCheckMode(SimulatedBladeCheckMode mode)`（`Ok` 不需換刀 / `ReplaceRequired` 需換刀）
  - `SetStepDwellMs(int dwellMs)`
  - `InjectCoolantFault()`
  - `CurrentTelemetry`、`Coordinator`、`Resolver`、`DicingSaw`、`CassetteStation`、`TransferHandler`、`SpindleStation`、`WashStation`

### C. `MainViewModel` 與 `MainWindow`（Avalonia 12 工業 HMI 殼層）

- 對接 `SupervisoryHost`（`FaultPolicy.AbortOtherStations`）：整機 `Start` / `Pause` / `Resume` / `StepOnce` / `Stop` / `Reset` / `E-Stop`、`Auto` / `Manual` / `Maintenance` 模式切換、警報中心（`ActiveAlarms` / `AlarmHistory` / `Acknowledge` / `Clear`）、Monitor（唯讀即時監控）與 Designer（離線設計）雙工作區。
- 主控台提供：
  - **開機前置一鍵動作**：**一鍵復歸（Home）** 與 **載入菜單（Load Recipe）** 按鈕（按下即標記完成並亮燈，無實際多軸動作）。
  - **Cassette N-Slot 狀態列**：顯示各槽 `Empty / Unprocessed / InProcess / Completed / Rejected` 與目前 Z 軸掃描／定位高度（Slot Index），支援 Load Cassette（預設混合有片／空匣測試）。
  - **並跑清洗站狀態**：顯示 `WashStation` 目前處理槽號與階段（`Idle / Washing / SpinDrying / WaitingReturn`）及搬運機械手狀態（含 `Air Blow` 初清指示）。
  - **安全與模擬切換**：安全門開關（觸發 `SafetyGuard`）、冷卻水異常注入、視覺對位模式切換（`Pass` / `RetryThenPass` / `Fail` / `Timeout`）、**測高／換刀 Radio 選項**（「不需換刀」／「需換刀」），以及互鎖狀態燈（Homed、Recipe Loaded、Safety Door、Vacuum Chuck、Spindle RPM、Coolant Flow、Air Blow、Blade Replacements、Wafers Completed / Rejected）。

### D. 行為測試與文件

- 新增 `tests/WaferDicing.Demo.Tests`，針對 `WaferDicingSimulation` 與 `SupervisoryHost` 公開邊界撰寫行為測試（使用 `FakeTimeProvider` + `ExecuteSingleCycle()` 確定性推進）。
- 新增 `samples/WaferDicing.Demo/README.md`（含 Clean-Room 免責聲明與架構圖），並更新 `.vscode/launch.json`（新增 WaferDicing 啟動組態）與根目錄 `README.md`。

---

## 狀態與不變量

- **States**：
  - 整機由 `SupervisoryHost` 控管：`Standby | Running | Paused | Faulted | EmergencyStopped`。
  - 各站由 `MachineRunState` 控管：`Idle | Running | Paused | Completed | Faulted | Aborted`。
  - Cassette 槽位狀態：`Empty | Unprocessed | InProcess | Completed | Rejected`。
- **Commands / Events**：
  - 製程與模擬命令：`CompleteHoming`、`LoadRecipe`、`LoadCassette`、`SetSafetyDoorClosed`、`SetCoolantFlowOk`、`SetVisionOutcome`、`SetBladeCheckMode`、`SetStepDwellMs`、`InjectCoolantFault`。
  - 監督控制指令：`StartAsync`、`PauseAsync`、`ResumeAsync`、`StepOnceAsync`、`StopAsync`、`ResetAsync`、`TriggerEmergencyStopAsync`、`SetModeAsync`、`AcknowledgeAlarmAsync`、`ClearAlarmAsync`。
- **Illegal transitions**：
  - 未完成復歸（`!IsHomed`）或未載入菜單（`!IsRecipeLoaded`）前，機台停留於 `InitCheck` 不得進入取片與切割流程。
  - Cassette 未完成 Mapping 掃描前不得取片；空匣（`DetectedWaferCount == 0`）不得發起搬運。
  - 安全門未關閉（`!IsSafetyDoorClosed`）時，`PreTickSafetyGuard` 阻擋掃描推進並觸發 `InterruptSignal.SafetyGuard`。
  - 安全門未關閉前，即使呼叫 `Reset` 亦無法進入正常運轉。
  - 存在未清除的 Blocking Alarm 時，`SupervisoryHost.StartAsync` 拒絕啟動。
- **Invariants**：
  - 任何時刻 Cassette 各 Slot 數總和恆等於 `N`，且 `WafersCompleted + WafersRejected <= DetectedWaferCount`。
  - 同一片晶圓必回放至原本取出的 `SlotIndex`（完成標記 `Completed`，對位失敗退片標記 `Rejected`）。
  - 搬運機械手一次至多持有一片晶圓（`ResourceArbiter` 確保不重複搶占）。
  - `OnSafetyAbort` 觸發後，`IsSpindleReady == false`、`SimulatedRpm == 0` 且 `IsHomed == false`（需重新復歸）。
  - 單片製程於 `ReplaceRequired` 模式下執行 `ReplaceBlade` 後必重新測高再進入切割，不會無限換刀。
  - `AsyncResultSlot<AlignmentResult>` 嚴格比對 `SequenceId`，過期或舊序號的對位結果一律丟棄。
  - `Workspace.IsPollingPaused == (SelectedPage != HmiPage.FlowMonitor)`。
- **Idempotency**：
  - 重複呼叫 `CompleteHoming()`、`LoadRecipe()`、重複 `Reset`、重複設定相同 `SafetyDoorClosed` 狀態、重複呼叫 `ShutdownAsync` 皆為安全 no-op。
- **External boundaries**：
  - 視覺對位逾時走 `WaitResult` 的 `Timeout` 出口，不得無限等待或卡死。
  - 所有 UI 操作一律透過 Command Queue 入隊並於 `OnBeforeScan` 套用，不跨執行緒直接修改機台內部狀態。

### 明確排除

- 不抽取跨 sample 的共用 HMI 框架層（維持 `PizzaOrder.Demo` 與 `WaferDicing.Demo` 各自獨立易讀）。
- 不串接任何真實硬體通訊協定（SECS/GEM、PLC I/O、真實視覺相機）。

---

## 影響範圍

- **新增範例專案**：`samples/WaferDicing.Demo/`（`WaferDicing.Demo.csproj`、`README.md`、`Machines/`、`Simulation/`、`ViewModels/`、`Views/`、`App.axaml(.cs)`、`Program.cs`、`ViewLocator.cs`、`app.manifest`）
- **新增測試專案**：`tests/WaferDicing.Demo.Tests/`
- **修改設定與文件**：`AvaloniaTStateMachine.slnx`、`.vscode/launch.json`、`README.md`
