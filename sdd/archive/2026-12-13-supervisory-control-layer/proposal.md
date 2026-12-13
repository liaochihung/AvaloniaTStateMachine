# Proposal: `supervisory-control-layer`

- **類型**：新功能
- **建議分支**：`feat/supervisory-control-layer`
- **階段**：第二階段 — 通用上層主控與 Proto.Actor Supervisory 元件庫（不含 PackML、不動示範 App UI）

---

## 為什麼做

第一階段與近期跨機通訊重構已完成底層 Deterministic Control Plane（`StateMachineInstance`、`ScanCoordinator`、`StationHandshake<TReq, TRes>`、`AsyncResultSlot<T>`）與單一 Scan Thread 互鎖基礎。

在實際 PC-based 自動化控制系統中，除了底層毫秒級 Scan Loop 之外，還需要一層**不綁定特定產業規範（如 PackML / SEMI GEM）的通用上層主控與監督層（Supervisory Plane）**，負責：
- **整機生命週期協調與模式管理**：統一控制多個站別的啟動、暫停、恢復、單步、停機與異常復歸，並區分 `Auto` / `Manual` / `Maintenance` 操作模式。
- **集中式警報生命週期與啟動／復機互鎖**：處理警報去重、確認（Ack）、清除（Clear）與有界歷史紀錄，並在存在未排除的阻擋警報時禁止啟動或強制兩段式復機。
- **非阻塞控制橋接與弱耦合事件匯流排**：以 `Bounded Channel` 隔離底層 Scan Thread 與上層邏輯，確保事件訂閱者（UI、Log、MES、產能統計）的延遲或例外絕對不會反壓拖慢控制迴圈。

本階段採用 **Proto.Actor**（`Proto.Actor 1.8.0`）作為上層 Actor 監督核心，同時維持嚴格的深模組邊界（不洩漏任何 `Proto.*` 型別），並完整落實 [跨狀態機通訊架構指南](file:///home/jack/projects/AvaloniaTStateMachine/docs/inter-machine-communication.md) 的非阻塞規範。

---

## 要改什麼

採用 **Deep Module + Functional Core / Imperative Shell** 設計，新增 `StateMachine.Supervisory` 類別庫（`.NET 10`，參考 `StateMachine.Core` 與 `Proto.Actor 1.8.0`）及對應測試專案 `StateMachine.Supervisory.Tests`；**不修改 `StateMachine.Core`、`StateMachine.Generators`、`StateMachine.Avalonia` 與 `AvaloniaTStateMachine` UI**。

### 1. 對外公開邊界（Public API，零 `Proto.*` 洩漏）

#### 核心門面：`SupervisoryHost : IAsyncDisposable`
建構子接收 `ScanCoordinator` 與選用 `SupervisoryOptions`（包含 `TimeProvider?`、`EventChannelCapacity = 1024`、`MaxAlarmHistory = 256`、`FaultPolicy = FaultPolicy.AbortOtherStations`、`CommandTimeout = 5s`）。

- **整機主控指令**（全部回傳 `Task<CommandResult>`，預期拒絕不拋例外）：
  - `StartAsync(CancellationToken ct = default)`
  - `PauseAsync(CancellationToken ct = default)`
  - `ResumeAsync(CancellationToken ct = default)`
  - `StepOnceAsync(CancellationToken ct = default)`（僅限 `Paused` 狀態，且僅於 `Manual` / `Maintenance` 模式執行）
  - `StopAsync(CancellationToken ct = default)`（從 `Running` / `Paused` / `Completed` 正常停機並重置回 `Standby`）
  - `ResetAsync(CancellationToken ct = default)`（從 `Faulted` / `EmergencyStopped` / `Completed` 復歸回 `Standby`）
  - `SetModeAsync(SystemMode mode, CancellationToken ct = default)`（僅限 `Standby` 切換）
  - `TriggerEmergencyStopAsync(string reason, CancellationToken ct = default)`（立即無鎖觸發 `ScanCoordinator.TriggerInterrupt(InterruptSignal.EStop)`，不等待 Actor Mailbox 排隊，再同步更新上層狀態並升起 `Critical` 警報）
  - `EnqueueControlAction(Action action)`（下行無鎖指令佇列，統一於 `ScanCoordinator.OnBeforeScan` 由 Scan Thread 消費）
- **警報管理指令**：
  - `RaiseAlarmAsync(string source, string code, string message, AlarmSeverity severity, CancellationToken ct = default)`
  - `AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default)`
  - `AcknowledgeAllAlarmsAsync(CancellationToken ct = default)`
  - `ClearAlarmAsync(Guid alarmId, CancellationToken ct = default)`
- **查詢、觀測與事件訂閱**：
  - `CurrentSnapshot`（透過 `Volatile.Read` 讀取不可變 `SupervisorySnapshot`，零 await 供外部輪詢）
  - `GetSnapshotAsync(CancellationToken ct = default)`（經由 Actor 讀取最新強一致快照）
  - `Subscribe(Action<SupervisoryEvent> handler)`（回傳 `IDisposable` 取消訂閱；單一訂閱者例外不影響系統或其他訂閱者）
  - `TryPublishEvent(SupervisoryEvent evt)`（供 Scan Thread 或背景周邊非阻塞寫入事件通道）
  - `FlushEventsAsync(CancellationToken ct = default)`（通道＋Actor 屏障，供確定性測試與優雅關機等待既有控制事件全數處理完畢）

#### 不可變公開值型別與模型
- `SystemState`：`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`
- `SystemMode`：`Auto` / `Manual` / `Maintenance`
- `FaultPolicy`：`AbortOtherStations` / `PauseOtherStations` / `ContinueOtherStations`
- `AlarmSeverity`：`Info` / `Warning` / `Error` / `Critical`
- `AlarmState`：`ActiveUnacknowledged` / `ActiveAcknowledged` / `ClearedUnacknowledged` / `Cleared`
- `CommandResult`（`readonly record struct`：`IsAccepted`、`RejectionCode`、`Message`；提供 `Accepted` 與 `Rejected(code, message)` 工廠方法）
- `AlarmRecord`（`AlarmId`、`Source`、`Code`、`Message`、`Severity`、`State`、`FirstOccurredAt`、`LastOccurredAt`、`OccurrenceCount`、`AcknowledgedAt`、`ClearedAt`）
- `SupervisorySnapshot`（`State`、`Mode`、`ActiveAlarms`、`AlarmHistory`、`DroppedEventCount`、`ControlSnapshot`、`Timestamp`）
- `SupervisoryEvent` 階層不可變紀錄：`SystemStateChanged`、`SystemModeChanged`、`StationStateChanged`、`AlarmChanged`、`CustomTelemetryEvent`

### 2. 內部封裝架構（全部 `internal`，不暴露於公開邊界）

- **Functional Core（純函式領域核心）**：
  - `SupervisoryStateMachine`：純函式整機狀態轉換與 `FaultPolicy` 決策規則。
  - `AlarmBook`：純函式警報去重、確認／清除狀態機、阻擋判斷與有界歷史裁切。
- **Proto.Actor 監督樹（Imperative Shell）**：
  - `SupervisorRootActor`：以 `OneForOneStrategy` 監督重啟子 Actor。
  - `SystemControlActor`：序列化處理整機主控指令、站別狀態彙整與故障聯動。
  - `AlarmManagerActor`：管理 `AlarmBook` 狀態並發佈 `AlarmChanged` 事件。
  - `EventBusActor`：維護訂閱者清單，隔離每個訂閱者呼叫的例外。
- **非阻塞控制層橋接（`ControlPlaneBridge`）**：
  - 以委派鏈結（Chaining）掛入 `ScanCoordinator` 的 `OnBeforeScan` / `OnAfterScan` / `OnSafetyAbort` / `OnReset`（保留既有的委派邏輯，並在 `DisposeAsync` 時完整還原）。
  - 上行使用 `Channel.CreateBounded<SupervisoryEvent>`（`BoundedChannelFullMode.DropOldest` + `itemDropped` 回呼原子累加 `DroppedEventCount`），由背景 Pump 轉送至 Actor，絕不阻塞 Scan Thread。
  - 下行使用 `ConcurrentQueue<Action>`，於 `OnBeforeScan` 由 Scan Thread 批次消費。

---

## 狀態與不變量

### States（合法狀態集合）
- **整機主控狀態 `SystemState`**：`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`
- **系統操作模式 `SystemMode`**：`Auto` / `Manual` / `Maintenance`
- **單一警報狀態 `AlarmState`**：`ActiveUnacknowledged` / `ActiveAcknowledged` / `ClearedUnacknowledged` / `Cleared`

### Commands / Events（觸發狀態轉換的指令與事件）
- **外部控制指令**：`StartAsync`、`PauseAsync`、`ResumeAsync`、`StepOnceAsync`、`StopAsync`、`ResetAsync`、`SetModeAsync`、`TriggerEmergencyStopAsync`、`EnqueueControlAction`
- **警報管理指令**：`RaiseAlarmAsync`、`AcknowledgeAlarmAsync`、`AcknowledgeAllAlarmsAsync`、`ClearAlarmAsync`
- **控制層上行事件**：`StationStateChanged`（偵測站別進入 `Faulted` / `Completed` / `Aborted`）、`SafetyAborted(InterruptSignal)`、`CustomTelemetryEvent`

### Illegal transitions（明確禁止的轉換）
- 非 `Standby` 狀態嚴禁切換 `SystemMode`（回傳 `CommandResult.Rejected("INVALID_STATE", ...)`）。
- 存在任何 `Error` / `Critical` 等級的活躍警報（`ActiveUnacknowledged` 或 `ActiveAcknowledged`）時，嚴禁 `StartAsync`（回傳 `CommandResult.Rejected("ACTIVE_BLOCKING_ALARMS", ...)`）。
- `Faulted` / `EmergencyStopped` 嚴禁直接 `StartAsync` 或 `ResumeAsync`；且若存在未確認（`ActiveUnacknowledged`）阻擋警報，嚴禁 `ResetAsync`（回傳 `CommandResult.Rejected("UNACKNOWLEDGED_ALARMS", ...)`，強制人工先確認再復機）。
- `Standby` / `Completed` / `Faulted` / `EmergencyStopped` 嚴禁 `PauseAsync`、`ResumeAsync` 或 `StepOnceAsync`；`Auto` 模式下禁止 `StepOnceAsync`（僅限 `Manual` / `Maintenance` 模式的 `Paused` 狀態，防止自動生產誤觸單步）。
- `Standby` 下呼叫 `StartAsync` 時若 `ScanCoordinator.Stations` 為空，拒絕啟動（回傳 `CommandResult.Rejected("NO_STATIONS", ...)`）。

### Invariants（任何時候都必須成立的不變量）
1. **控制層零阻塞不變量**：`ScanCoordinator` 的 `OnBeforeScan` / `OnAfterScan` / `OnSafetyAbort` 絕不執行 `await`、同步 Actor 請求或同步呼叫外部事件訂閱者。
2. **零第三方 API 洩漏不變量**：`StateMachine.Supervisory` 所有 `public` 型別與成員簽章中不可出現任何 `Proto.*` 型別（由自動化反射測試把關）。
3. **警報去重不變量**：同一個 `(Source, Code)` 在 `ActiveAlarms` 中同一時間最多只存在 1 筆活躍紀錄，重複觸發只遞增 `OccurrenceCount` 並更新 `LastOccurredAt`。
4. **急停優先不變量**：呼叫 `TriggerEmergencyStopAsync` 後，即使上層 Actor Mailbox 處於繁忙狀態，`ScanCoordinator.ActiveInterrupt` 仍立即呈現 `InterruptSignal.EStop`。
5. **掛勾無損不變量**：`SupervisoryHost` 掛接 `ScanCoordinator` 時保留原本的 `OnBeforeScan` / `OnAfterScan` / `OnSafetyAbort` / `OnReset` 委派，且 `DisposeAsync` 後完整還原。
6. **歷史有界不變量**：`AlarmHistory.Count <= MaxAlarmHistory`，避免長期運轉記憶體無限成長。

### Idempotency（重複指令與事件行為）
- 同 `(Source, Code)` 重複 `RaiseAlarmAsync` → 累加 `OccurrenceCount`，不產生重複活躍警報。
- 對已 `ActiveAcknowledged` 重複 `AcknowledgeAlarmAsync`，或對已 `Cleared` 重複 `ClearAlarmAsync` → 冪等成功無副作用。
- 在 `EmergencyStopped` 狀態再次收到 `TriggerEmergencyStopAsync` 或硬體重複 `SafetyAbort` → 維持 `EmergencyStopped`，保留既有警報並累加次數，不重複重置狀態。
- 重複呼叫 `DisposeAsync()` → 冪等安全無例外；已釋放後呼叫公開指令或訂閱拋出 `ObjectDisposedException`。
- 重複呼叫 `IDisposable.Dispose()` 取消同一事件訂閱 → 冪等安全。

### External boundaries（外部邊界：背壓、硬體中斷、例外訂閱者與測試模式）
- **上行背壓／滿佇列**：Bounded Channel 滿載時採 `DropOldest`（保留最新狀態與安全事件）並以原子操作累加 `DroppedEventCount`，絕不阻塞 Scan Thread。
- **硬體直接觸發中斷**：即使 E-Stop / SafetyGuard 是由外部硬體直接呼叫 `ScanCoordinator.TriggerInterrupt` 或由 `PreTickSafetyGuard` 觸發（繞過 `SupervisoryHost`），`ControlPlaneBridge` 仍會從 `OnSafetyAbort` 非阻塞上報，驅動系統轉為 `EmergencyStopped` 並升起 `Critical` 警報（因 `ScanCoordinator` 在中斷鎖存期間會跳過 `OnBeforeScan` / `OnAfterScan`，因此必須依賴 `OnSafetyAbort` 上報，且 `ResetAsync` 直接同步呼叫 `ScanCoordinator.ResetAll()` 清除中斷）。
- **慢速或拋例外的事件訂閱者**：`EventBusActor` 捕捉每個訂閱者的例外，確保單一異常訂閱者不會中斷其他訂閱者或影響控制層。
- **與既有 `ScanCoordinator` 使用模式相容**：同時支援背景 `StartLoop()` 與無執行緒確定性 `ExecuteSingleCycle()` 測試；`FlushEventsAsync()` 確保測試無需依賴脆弱的 `Task.Delay` / `Thread.Sleep`。

---

## 影響範圍

### 修改既有檔案
- `AvaloniaTStateMachine.slnx`（加入 `StateMachine.Supervisory` 與 `StateMachine.Supervisory.Tests`）

### 新增專案與檔案
- `src/StateMachine.Supervisory/StateMachine.Supervisory.csproj`
- `src/StateMachine.Supervisory/`：
  - `SupervisoryContracts.cs`
  - `SupervisoryOptions.cs`
  - `SupervisoryHost.cs`
  - `Internal/SupervisoryStateMachine.cs`
  - `Internal/AlarmBook.cs`
  - `Internal/ControlPlaneBridge.cs`
  - `Internal/Actors/`（`SupervisorRootActor.cs`、`SystemControlActor.cs`、`AlarmManagerActor.cs`、`EventBusActor.cs` 與內部訊息契約）
- `tests/StateMachine.Supervisory.Tests/StateMachine.Supervisory.Tests.csproj`
- `tests/StateMachine.Supervisory.Tests/`：
  - `SupervisoryLeakScanner.cs`
  - `SystemControlLifecycleTests.cs`
  - `ControlPlaneBridgeTests.cs`
  - `AlarmManagementTests.cs`
  - `FaultAndEmergencyStopTests.cs`
  - `EventBusAndEndToEndTests.cs`

### 明確不修改
- `src/StateMachine.Core/`
- `src/StateMachine.Generators/`
- `src/StateMachine.Avalonia/`
- `AvaloniaTStateMachine/`
