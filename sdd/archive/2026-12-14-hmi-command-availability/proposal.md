# Proposal: `hmi-command-availability`

- **類型**：重構
- **分支**：`refactor/hmi-command-availability`

---

## 為什麼做

目前 HMI 頂部主控列（`Start`、`Pause`、`Resume`、`Step`、`Stop`、`Reset`、`Auto/Manual/Maintenance`、`E-STOP`）與模擬控制列（`Make a Call`、`Inject Kitchen Fault`）的指令都沒有綁定 `CanExecute`。操作員在 `Running` 狀態仍可點擊 `Start` 或 `Step`，點擊後才彈出紅色錯誤橫幅告知「目前狀態不可執行」，屬於明顯的 HMI 互動缺陷。

此外，目前想單步執行（Step）必須走 `Manual` → `Start`（全速開跑）→ 搶按 `Pause` → `Step`，無法乾淨地從第一個節點開始單步追蹤。

主因是 `SupervisoryStateMachine` 為 `internal`，`SupervisorySnapshot` 未對外投影目前合法的指令集合，導致 UI 若不重複手寫狀態機規則就只能放任所有按鈕可點。本提案以 **Single Source of Truth（單一真相來源）＋ 雙層防線（UI 預先停用 + Actor 端最終裁決）** 重新設計此區指令，並支援在 `Standby` + `Manual/Maintenance` 下直接按 `Step` 進入單步暫停態（做法 A）。

---

## 要改什麼

### 1. `StateMachine.Core`（原子「啟動即暫停」原語）
- 於 [ScanCoordinator.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/ScanCoordinator.cs) 新增 `public int StartAllPaused()`：
  - 在單一 `lock (_cycleGate)` 臨界區內依序對各站執行 `Start()`，對成功進入 `Running` 的站立即執行 `Pause()`，再呼叫 `PublishCurrentSnapshot(ActiveInterrupt)` 發布快照；確保背景 Scan Loop 不會在 `Start` 與 `Pause` 之間偷跑任何一個週期，讓操作員能精準停在第一個節點開始單步執行。

### 2. `StateMachine.Supervisory`（Functional Core 公開指令可用性投影 + Standby 直接進入單步）
- 於 [SupervisoryContracts.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/SupervisoryContracts.cs) 新增兩個不可變資料型別，並將 `Capabilities` 加入 `SupervisorySnapshot`：
  - `public readonly record struct CommandAvailability(bool IsAllowed, string? Reason = null)`（提供 `Allowed` 與 `Blocked(string reason)` 工廠成員）。
  - `public sealed record SupervisoryCapabilities(CommandAvailability Start, CommandAvailability Pause, CommandAvailability Resume, CommandAvailability StepOnce, CommandAvailability Stop, CommandAvailability Reset, CommandAvailability SetMode, CommandAvailability EmergencyStop)`。
  - `SupervisorySnapshot` 新增 `SupervisoryCapabilities Capabilities` 屬性。
- 於 [SupervisoryStateMachine.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/Internal/SupervisoryStateMachine.cs)：
  - 擴充 `EvaluateStepOnce(SystemState state, SystemMode mode, int stationCount, bool hasActiveBlockingAlarms)`：
    - 僅允許 `state is SystemState.Paused or SystemState.Standby`（其餘狀態回傳 `INVALID_STATE`）。
    - 禁止 `mode == SystemMode.Auto`（回傳 `INVALID_MODE`）。
    - 當 `state == SystemState.Standby` 時，同步套用啟動互鎖：`hasActiveBlockingAlarms` 回傳 `ACTIVE_BLOCKING_ALARMS`、`stationCount <= 0` 回傳 `NO_STATIONS`。
  - 新增純函式 `EvaluateCapabilities(SystemState state, SystemMode mode, int stationCount, bool hasActiveBlockingAlarms, bool hasUnacknowledgedBlockingAlarms)`：
    - 直接複用 `EvaluateStart`、`EvaluatePause`、`EvaluateResume`、`EvaluateStepOnce`、`EvaluateStop`、`EvaluateReset`、`EvaluateSetMode` 轉換為 `CommandAvailability`，確保後端裁決與 UI 可用性 100% 同源。
    - `EmergencyStop`：`state != SystemState.EmergencyStopped` 為允許，已處於 `EmergencyStopped` 時為停用並附原因（`"System is already in EmergencyStopped state."`）；Actor 端 `TriggerEmergencyStopAsync` 仍維持冪等接受，確保硬體／API 重複急停安全無誤。
- 於 [SystemControlActor.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/Internal/Actors/SystemControlActor.cs) 與 [SupervisoryHost.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/SupervisoryHost.cs)：
  - 建構初始快照與每次 `PublishCurrentSnapshot()` 皆填入 `Capabilities`。
  - `HandleStepOnceAsync` 支援自 `Standby` 啟動：清除 `_softwareEStopLatchPending` 後呼叫 `_coordinator.StartAllPaused()`，依既有規則處理站別狀態變更、即時 `Fault`（含 `FaultPolicy` 與警報）或 `Completed`，正常時將整機轉為 `SystemState.Paused`（理由 `"StepStart"`）；之後於 `Paused` 狀態再按 `Step` 即走原本 `_coordinator.StepAllOnce()` 單步推進。
- **`StateMachine.Avalonia` 維持零修改、零參考 `StateMachine.Supervisory`。**

### 3. `AvaloniaTStateMachine` — `MainViewModel` 接上 `CanExecute` 與停用原因
- 於 [MainViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/ViewModels/MainViewModel.cs) 投影最新快照的 `SupervisoryCapabilities`：
  - `StartCommand`：`CanExecute = nameof(CanStart)`（`Capabilities.Start.IsAllowed`）
  - `PauseCommand`：`CanExecute = nameof(CanPause)`（`Capabilities.Pause.IsAllowed`）
  - `ResumeCommand`：`CanExecute = nameof(CanResume)`（`Capabilities.Resume.IsAllowed`）
  - `StepOnceCommand`：`CanExecute = nameof(CanStepOnce)`（`Capabilities.StepOnce.IsAllowed`）
  - `StopCommand`：`CanExecute = nameof(CanStop)`（`Capabilities.Stop.IsAllowed`）
  - `ResetCommand`：`CanExecute = nameof(CanReset)`（`Capabilities.Reset.IsAllowed`）
  - `TriggerEmergencyStopCommand`：`CanExecute = nameof(CanTriggerEmergencyStop)`（`Capabilities.EmergencyStop.IsAllowed`）
  - `SetModeCommand(SystemMode mode)`：`CanExecute = nameof(CanSetMode)`（`Capabilities.SetMode.IsAllowed && mode != SystemMode`）
  - `MakeCallCommand`：`CanExecute = nameof(CanMakeCall)`（`IsSystemRunning || Capabilities.Start.IsAllowed`）
  - `InjectKitchenFaultCommand`：`CanExecute = nameof(CanInjectKitchenFault)`（`IsSystemRunning`）
- 暴露對應停用原因唯讀屬性（可用時為 `null`，停用時回傳 `Capabilities.*.Reason` 或對應原因字串），供 View 層綁定 `ToolTip.Tip`。
- 於 `RefreshTelemetry()` 更新快照投影時，自動觸發所有受控指令的 `NotifyCanExecuteChanged()` 與原因屬性變更通知。
- `LastCommandFeedback` 保留給「真正送出後被後端拒絕（如競態條件）或執行期例外」的回饋，不再承擔一般狀態防呆。

### 4. `AvaloniaTStateMachine` — `MainWindow.axaml` 四分區主控列、`Reset` 移至安全復歸區與停用提示
- **頂部整機主控列重組為 4 個語意分區**（將 `Reset` 自日常運轉控制區移出，與 `ALERTS`、`E-STOP` 組成「警報與安全復歸區」）：
  - `[SYSTEM] | [Auto] [Manual] [Maintenance] | [Start] [Pause] [Resume] [Step] [Stop] | [Export Diagnostics] | [ALERTS] [Reset] [E-STOP]`
- 為 `Reset` 新增可復歸高亮樣式 `Button.toolbar.resetReady`（綁定 `Classes.resetReady="{Binding CanReset}"`），在可復歸時以琥珀色邊框／文字引導操作員。
- 於 [MainWindow.axaml](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Views/MainWindow.axaml) 為上述控制按鈕加上 `ToolTip.ShowOnDisabled="True"` 與 `ToolTip.Tip="{Binding ...BlockedReason}"`（當指令可用時 `Tip` 為 `null`，不彈出空白提示）。
- 確認 `Button.toolbar:disabled`、`Button.toolbar.primary:disabled`、`Button.estop:disabled` 在禁用時清楚呈現反灰且無 hover 誤導。

---

## 狀態與不變量

- **States**：
  - `SystemState`：`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`
  - `SystemMode`：`Auto` / `Manual` / `Maintenance`
  - `AlarmBook` 阻擋旗標：`HasActiveBlockingAlarms`、`HasUnacknowledgedBlockingAlarms`
- **Commands / Events**：
  - `Start` / `Pause` / `Resume` / `StepOnce` / `Stop` / `Reset` / `SetMode(mode)` / `TriggerEmergencyStop` / `MakeCall` / `InjectKitchenFault`
  - 新增合法轉換：`Standby`（`Manual` / `Maintenance`、無阻擋警報、站數 > 0）經 `StepOnce` 原子轉為 `Paused`（各站進入初始節點並暫停）。
  - 警報變更（`Raise` / `Ack` / `AckAll` / `Clear`）與站別 Fault／Completed 事件皆會發布新 `SupervisorySnapshot`，進而更新 `Capabilities`。
- **Illegal transitions**：
  - `Running` 禁止 `Start`、`Resume`、`StepOnce`、`Reset`、`SetMode`。
  - `Standby` 禁止 `Pause`、`Resume`、`Stop`、`Reset`、`InjectKitchenFault`；在 `Auto` 模式禁止 `StepOnce`；存在活動阻擋警報或無註冊站別時禁止 `Start`、`StepOnce`、`MakeCall`。
  - `Paused` 於 `Auto` 模式禁止 `StepOnce`；僅 `Manual` / `Maintenance` 模式允許 `StepOnce`。
  - `Faulted` / `EmergencyStopped` / `Completed` 存在未確認阻擋警報時禁止 `Reset`。
  - `EmergencyStopped` 禁止 `TriggerEmergencyStop`（UI 端停用）。
  - `SetMode` 禁止切換至目前的 `SystemMode` 或於非 `Standby` 切換。
- **Invariants**：
  - **原子暫停啟動**：`ScanCoordinator.StartAllPaused()` 執行期間持有 `_cycleGate`，背景 Scan Loop 無法插隊執行任何一次 `Tick()`。
  - **同源不變量**：對任意 `SupervisorySnapshot`，`Capabilities.<Cmd>.IsAllowed` 與 `SupervisoryStateMachine.Evaluate<Cmd>(...)` 之 `IsAccepted` 恆等（`EmergencyStop` 除外，UI 端於 `EmergencyStopped` 停用、Host API 端維持冪等）。
  - **即時同步**：`MainViewModel.RefreshTelemetry()` 呼叫後，所有受控 `IRelayCommand.CanExecute(...)` 與最新 `SupervisoryHost.CurrentSnapshot.Capabilities` 一致。
  - **零耦合邊界**：`StateMachine.Avalonia` 維持不參考 `StateMachine.Supervisory`。
- **Idempotency**：
  - `SupervisoryHost.TriggerEmergencyStopAsync` 直接透過 API 重複呼叫仍維持冪等接受；`RefreshTelemetry()` 重複呼叫僅同步最新投影無副作用。
- **External boundaries**：
  - 若 UI 按下瞬間背景剛好發生 Fault／E-Stop 導致競態，Actor 端仍執行完整狀態檢查並回傳 `CommandResult.Rejected(...)`，由 `LastCommandFeedback` 呈現原因且不崩潰。

---

## 影響範圍

### 修改檔案
- [src/StateMachine.Core/ScanCoordinator.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/ScanCoordinator.cs)
- [src/StateMachine.Supervisory/SupervisoryContracts.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/SupervisoryContracts.cs)
- [src/StateMachine.Supervisory/Internal/SupervisoryStateMachine.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/Internal/SupervisoryStateMachine.cs)
- [src/StateMachine.Supervisory/Internal/Actors/SystemControlActor.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/Internal/Actors/SystemControlActor.cs)
- [src/StateMachine.Supervisory/SupervisoryHost.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Supervisory/SupervisoryHost.cs)
- [AvaloniaTStateMachine/ViewModels/MainViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/ViewModels/MainViewModel.cs)
- [AvaloniaTStateMachine/Views/MainWindow.axaml](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Views/MainWindow.axaml)
- [tests/StateMachine.Core.Tests/ScanCoordinatorTests.cs](file:///home/jack/projects/AvaloniaTStateMachine/tests/StateMachine.Core.Tests/ScanCoordinatorTests.cs)
- [tests/StateMachine.Supervisory.Tests/SystemControlLifecycleTests.cs](file:///home/jack/projects/AvaloniaTStateMachine/tests/StateMachine.Supervisory.Tests/SystemControlLifecycleTests.cs)
- [tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs](file:///home/jack/projects/AvaloniaTStateMachine/tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs)
- [tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs](file:///home/jack/projects/AvaloniaTStateMachine/tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs)
