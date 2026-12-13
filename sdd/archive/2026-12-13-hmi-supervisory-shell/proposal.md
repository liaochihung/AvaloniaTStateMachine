# Proposal: `hmi-supervisory-shell`

- **類型**：新功能
- **分支**：`feat/hmi-supervisory-shell`
- **階段**：HMI 參考樣板與 `StateMachine.Supervisory` 端到端整合

---

## 為什麼做

目前 `StateMachine.Supervisory`（`SupervisoryHost`、模式管理、集中警報與故障聯動）僅於單元測試驗證，`AvaloniaTStateMachine` 示範 App 仍直接操作 `ScanCoordinator`，缺乏真實 HMI 端到端 dogfooding。

依 [improvement-roadmap.md](file:///home/jack/projects/AvaloniaTStateMachine/docs/improvement-roadmap.md) 定位，本提案將示範 App 升級為「Modern `ProvSampleProject` 模式」的 **Runtime HMI + 內嵌即時流程監控**參考樣板，並於 `StateMachine.Avalonia` 補齊最小、正交的嵌入式監控原語，同時維持 `StateMachine.Avalonia` 與 `StateMachine.Supervisory` 零耦合。

---

## 要改什麼

採用 **Deep Modules + Functional Core / Imperative Shell** 切分邊界，維持既有模組依賴方向不變：

### 1. `StateMachine.Avalonia`（零 `StateMachine.Supervisory` 依賴，僅新增 2 個正交公開屬性）

- **`StateMachineWorkspaceViewModel.IsReadOnlyMonitor`**（`bool`，預設 `false`）：
  - 設為 `true` 時強制鎖定 `EditorMode = EditorMode.Monitor`（忽略外部或 UI 切換至 `EditorMode.Design`）。
  - 於 [StateMachineWorkspaceView.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml) 隱藏 Monitor/Design 切換列，以及直連 `ScanCoordinator` 的執行控制（Start / Pause / Resume / Step / Reset）與 E-Stop 按鈕（保留版面預設切換、Scan 遙測指示與中斷橫幅），避免 HMI 內嵌時旁路 `SupervisoryHost`。
- **`StateMachineWorkspaceViewModel.IsPollingPaused`**（`bool`，預設 `false`）：
  - 設為 `true` 時暫停內部 `RuntimeSnapshotPoller`（背景分頁不空燒 30fps UI 配置與 GC）。
  - 設回 `false` 時若已附加 `ScanCoordinator`，則恢復輪詢並立即套用最新快照一次，確保切回流程監控頁瞬間同步。
  - 若在 `AttachCoordinator` 前已為 `true`，附加後不自動啟動計時器，直到解除暫停。

### 2. `AvaloniaTStateMachine`（HMI 殼層整合 `StateMachine.Supervisory`）

- **專案相依**：[AvaloniaTStateMachine.csproj](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/AvaloniaTStateMachine.csproj) 新增參考 `src/StateMachine.Supervisory/StateMachine.Supervisory.csproj`（`StateMachine.Avalonia` 維持不參考 `StateMachine.Supervisory`）。
- **模擬層不旁路主控**：[PizzaShopSimulation.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Simulation/PizzaShopSimulation.cs) 新增 `EnqueueCall()`（僅將來電入隊，不呼叫 `Coordinator.StartAll()`）；保留既有 `MakeCall()` 以維持既有端對端測試相容。
- **`MainViewModel` 整合 `SupervisoryHost`**：
  - 封裝 `SupervisoryHost`（包裝 `Simulation.Coordinator`，`FaultPolicy.AbortOtherStations`），並訂閱 `SupervisoryEvent` 與同步快照投影。
  - **分頁導覽**：定義 `HmiPage` 列舉（`Production`、`FlowMonitor`、`Alarms`）與 `SelectedPage`；切換分頁時同步更新 `Workspace.IsPollingPaused = (SelectedPage != HmiPage.FlowMonitor)`。預設開啟 `Production` 頁，並支援一鍵切換至 `FlowMonitor`。
  - **整機主控指令（全走 `SupervisoryHost`）**：提供 `StartCommand`、`PauseCommand`、`ResumeCommand`、`StepOnceCommand`、`StopCommand`、`ResetCommand`、`TriggerEmergencyStopCommand`、`SetModeCommand(SystemMode)`；指令被拒絕時透過 `LastCommandFeedback` 呈現原因。`MakeCallCommand` 僅於 `Running`（或於 `Standby` 先經 `SupervisoryHost.StartAsync()` 核准後）才呼叫 `Simulation.EnqueueCall()`。
  - **警報中心**：從 `SupervisorySnapshot` 投影 `ActiveAlarms`、`AlarmHistory`、`ActiveAlarmCount`，提供 `AcknowledgeAlarmCommand`、`AcknowledgeAllAlarmsCommand`、`ClearAlarmCommand`，並提供示範用 `RaiseWarningAlarmCommand` / `RaiseBlockingAlarmCommand` 以於現場 Demo 驗證警報去重與阻擋啟動互鎖。
  - **一鍵診斷匯出**：新增純函式類別 `HmiDiagnosticExporter.BuildJson(SupervisorySnapshot, PizzaShopTelemetrySnapshot, DateTimeOffset)` 序列化結構化診斷 JSON（整機狀態／模式／丟棄事件數、Pizza Shop 遙測、各站快照與 `TransitionRingBuffer` 轉換歷程、Active 與歷史警報），並於 HMI 頂部提供「匯出診斷」動作（由 View 層透過 Avalonia `StorageProvider` 存檔）。
  - **生命週期安全關閉**：提供 `ShutdownAsync()`（及同步包裝 `Shutdown()` 供 `MainWindow.Closed` 呼叫），依序停用 UI 計時器與 `ScanCoordinator.StopLoop()`，再釋放 `SupervisoryHost`、`Simulation`、`Workspace`。
- **`MainWindow.axaml` / `MainWindow.axaml.cs` 分頁式設備 HMI 殼層**（沿用 `StateMachineTheme.axaml` OLED Dark 設計語彙）：
  - **頂部整機主控列**：整機狀態徽章、`Auto` / `Manual` / `Maintenance` 模式選擇、Start / Pause / Resume / Step / Stop / Reset 按鈕、警報計數徽章、匯出診斷按鈕與醒目 `E-STOP` 鍵。
  - **命令回饋列**：有回饋時顯示原因並提供關閉按鈕。
  - **主內容區分頁**：
    - `生產主頁`（`Production`）：Pizza Shop 控制開關、速度選擇、產能指標卡與站別狀態摘要。
    - `流程監控`（`FlowMonitor`）：內嵌 `IsReadOnlyMonitor = true` 之 `StateMachineWorkspaceView`。
    - `警報中心`（`Alarms`）：Active 清單含逐筆 Ack / Clear、全部 Ack、歷史清單與測試警報按鈕。

---

## 狀態與不變量

- **States**：
  - `SystemState`：`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`
  - `SystemMode`：`Auto` / `Manual` / `Maintenance`
  - `HmiPage`：`Production` / `FlowMonitor` / `Alarms`
  - `EditorMode`：於 HMI 內嵌（`IsReadOnlyMonitor == true`）時鎖定 `Monitor`
- **Commands / Events**：
  - 整機生命週期指令（Start / Pause / Resume / StepOnce / Stop / Reset / E-Stop）、模式切換（SetMode）、警報操作（Raise / Ack / AckAll / Clear）、分頁切換、診斷匯出、來電（`MakeCall`），以及 `SupervisorySnapshot` / `SystemRuntimeSnapshot` 輪詢同步。
- **Illegal transitions**：
  - `IsReadOnlyMonitor == true` 時禁止切入 `EditorMode.Design`，且禁止透過 Workspace 工具列直接觸發 `ScanCoordinator`。
  - 存在未清除之阻擋警報（`Error` / `Critical`）時，`StartAsync` 與 `MakeCall` 必須被拒絕，不可偷跑 `Coordinator.StartAll()`。
  - 非 `Standby` 禁止切換 `SystemMode`；非 `Paused` 或模式為 `Auto` 禁止 `StepOnce`。
- **Invariants**：
  - `Workspace.IsPollingPaused == (SelectedPage != HmiPage.FlowMonitor)` 恆成立。
  - `StateMachine.Avalonia` 零參考 `StateMachine.Supervisory`，且公開 API 不洩漏 `Proto.*`、`Nodify.*`、`Dock.*`。
  - 單一控制權威：所有整機狀態變更皆由 `SupervisoryHost` 授權，HMI 不在 UI 層繞過重寫控制規則。
- **Idempotency**：
  - 重複設定 `IsPollingPaused` 為相同值、重複設定 `IsReadOnlyMonitor = true`、重複點選已選分頁、重複觸發 E-Stop 或重複 Ack / Clear 皆冪等無副作用且不拋例外。
- **External boundaries**：
  - `SupervisoryHost` 指令被拒或逾時時回傳明確 `LastCommandFeedback` 而不崩潰。
  - 使用者取消匯出檔案對話框時靜默返回不報錯。
  - 視窗關閉時於有限時間內釋放 `SupervisoryHost` 與 `ScanCoordinator`，不死鎖 UI 執行緒。

---

## 影響範圍

### 修改檔案
- `src/StateMachine.Avalonia/ViewModels/StateMachineWorkspaceViewModel.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`
- `AvaloniaTStateMachine/AvaloniaTStateMachine.csproj`
- `AvaloniaTStateMachine/Simulation/PizzaShopSimulation.cs`
- `AvaloniaTStateMachine/ViewModels/MainViewModel.cs`
- `AvaloniaTStateMachine/Views/MainWindow.axaml`
- `AvaloniaTStateMachine/Views/MainWindow.axaml.cs`
- `docs/improvement-roadmap.md`

### 新增檔案
- `AvaloniaTStateMachine/Simulation/HmiDiagnosticExporter.cs`（與 `HmiPage` 列舉或獨立檔案）
- 對應行為與 Headless UI 測試（`tests/StateMachine.Avalonia.Tests/` 內新增或擴充測試檔）
