# Tasks: `supervisory-control-layer`

## 實作任務

- [x] **1. 建立 `StateMachine.Supervisory` 專案、引入 `Proto.Actor 1.8.0` 與零洩漏邊界護欄**
  - 建立 `src/StateMachine.Supervisory/StateMachine.Supervisory.csproj`（參考 `StateMachine.Core` 與 `Proto.Actor 1.8.0`）及 `tests/StateMachine.Supervisory.Tests/StateMachine.Supervisory.Tests.csproj`，並加入 `AvaloniaTStateMachine.slnx`。
  - 定義公開契約型別（`SystemState`、`SystemMode`、`FaultPolicy`、`AlarmSeverity`、`AlarmState`、`CommandResult`、`AlarmRecord`、`SupervisorySnapshot`、`SupervisoryEvent`、`SupervisoryOptions`）與 `SupervisoryHost` 骨架（內部啟動／優雅關閉 `ActorSystem`、重複 `DisposeAsync()` 冪等、已釋放後呼叫拋 `ObjectDisposedException`）。
  - 新增 `SupervisoryLeakScanner` 反射測試，驗證 `StateMachine.Supervisory` 所有 `public` 型別與成員簽章零洩漏 `Proto.*` 型別。

- [ ] **2. 實作通用整機主控生命週期（`Standby` / `Running` / `Paused` / `Completed`）與模式切換**
  - 實作純函式 `SupervisoryStateMachine` 與 `SystemControlActor`，串接 `StartAsync`、`PauseAsync`、`ResumeAsync`、`StepOnceAsync`、`StopAsync`、`ResetAsync`、`SetModeAsync` 與 `GetSnapshotAsync` / `CurrentSnapshot`。
  - 確保非 `Standby` 禁止切換 `SystemMode`、`Auto` 模式禁止 `StepOnceAsync`、空站別清單禁止 `StartAsync`、多執行緒並發控制指令經 Actor Mailbox 序列化且不產生競態。
  - 當 `ScanCoordinator` 內所有站別均抵達 `Completed` 時，自動將系統狀態轉換為 `Completed`。

- [ ] **3. 實作非阻塞 Control-to-Supervisory 橋接（`Bounded Channel`）與下行指令佇列**
  - 實作 `ControlPlaneBridge`：以委派鏈結掛接 `ScanCoordinator` 的 `OnBeforeScan` / `OnAfterScan` / `OnSafetyAbort` / `OnReset`（保留既有委派並於 `DisposeAsync` 完整還原）。
  - 上行以 `Channel.CreateBounded<SupervisoryEvent>`（`DropOldest` + 原子計數 `DroppedEventCount`）結合背景 Pump 轉送至 Actor；公開 `TryPublishEvent` 與 `FlushEventsAsync` 屏障。
  - 下行以 `ConcurrentQueue<Action>` 實作 `EnqueueControlAction`，並於 `OnBeforeScan` 由 Scan Thread 批次消費。

- [ ] **4. 實作警報管理子系統（`AlarmManagerActor`）與去重／確認／清除生命週期**
  - 實作純函式 `AlarmBook` 與 `AlarmManagerActor`，串接 `RaiseAlarmAsync`、`AcknowledgeAlarmAsync`、`AcknowledgeAllAlarmsAsync` 與 `ClearAlarmAsync`。
  - 實作同 `(Source, Code)` 活躍警報去重（更新 `LastOccurredAt` 與累加 `OccurrenceCount`）、有界歷史緩衝區（`MaxAlarmHistory`）與狀態變更發布。
  - 整合 `SystemControlActor` 互鎖：存在任何 `Error` / `Critical` 活躍警報時拒絕 `StartAsync`。

- [ ] **5. 實作故障聯動、急停（E-Stop）零延遲攔截與兩段式安全復機**
  - 實作任一站別進入 `Faulted` 時，依 `SupervisoryOptions.FaultPolicy`（`AbortOtherStations` / `PauseOtherStations` / `ContinueOtherStations`）對其餘站別聯動處置，升起 `Error` 警報並將系統轉為 `Faulted`。
  - 實作 `TriggerEmergencyStopAsync` 立即無鎖呼叫 `ScanCoordinator.TriggerInterrupt(InterruptSignal.EStop)`，以及外部硬體直接觸發中斷時經由 `OnSafetyAbort` 非阻塞上報，升起 `Critical` 警報並轉為 `EmergencyStopped`。
  - 實作兩段式復機互鎖：存在未確認（`ActiveUnacknowledged`）阻擋警報時拒絕 `ResetAsync`；確認並清除後，`ResetAsync` 同步呼叫 `ScanCoordinator.ResetAll()` 重置全站與中斷回到 `Standby`。

- [ ] **6. 實作非阻塞事件訂閱匯流排（`EventBusActor`）與多站端對端整合驗證**
  - 實作 `EventBusActor` 與 `SupervisoryHost.Subscribe(Action<SupervisoryEvent>)`：支援即時取消訂閱、重複取消冪等，且單一訂閱者拋例外時不影響其他訂閱者、Actor 監督樹與 Scan Thread。
  - 為 `SupervisorRootActor` 配置 `OneForOneStrategy` 監督重啟策略，並驗證異常復原行為。
  - 撰寫搭配 `ScanCoordinator.StartLoop` 的多站端對端行為測試，涵蓋啟動、暫停／恢復、單步、故障聯動、急停復機與完整資源釋放。

---

## 驗收條件

1. **情境：正常啟停與模式切換**
   - `SupervisoryHost` 初始處於 `Standby` + `Auto`；切換為 `Manual` 後啟動雙站機台，執行中切換模式或執行 `StepOnceAsync` 均被明確拒絕（`CommandResult.Rejected`）；執行 `PauseAsync` 後可單步推進，再 `ResumeAsync` 跑至全站完成後系統自動轉為 `Completed`，最後 `StopAsync` 或 `ResetAsync` 回到 `Standby`。
2. **情境：上行事件背壓滿佇列不阻塞控制迴圈**
   - 將 `EventChannelCapacity` 設為極小容量（例如 `4`）並從 Scan Thread 連續高頻送出遠超容量的自訂事件時，`TryPublishEvent` 與 `ExecuteSingleCycle` 皆立即返回不阻塞，舊事件依 `DropOldest` 淘汰且 `SupervisorySnapshot.DroppedEventCount` 正確記錄遺失數。
3. **情境：ScanCoordinator 原有掛勾無損共存**
   - 在掛載 `SupervisoryHost` 前已設定 `ScanCoordinator.OnBeforeScan` / `OnAfterScan` / `OnSafetyAbort` / `OnReset` 的情況下，掛載期間原有回呼仍正常觸發；呼叫 `SupervisoryHost.DisposeAsync()` 後，四個掛勾均還原為掛載前狀態。
4. **情境：警報去重、確認、清除與啟動互鎖**
   - 同一 `(Source, Code)` 連續觸發 3 次 `Error` 警報時，活躍警報清單僅有 1 筆且 `OccurrenceCount == 3`；活躍阻擋警報存在期間呼叫 `StartAsync` 被拒絕（`ACTIVE_BLOCKING_ALARMS`）；經確認與清除後始可正常啟動。
5. **情境：急停零延遲攔截與兩段式安全復機**
   - 呼叫 `TriggerEmergencyStopAsync`（或外部直接觸發 `ScanCoordinator.TriggerInterrupt`）後，無需等待 Actor Mailbox 排隊，`ScanCoordinator.ActiveInterrupt` 立即為 `EStop`、系統轉為 `EmergencyStopped` 且自動升起 `Critical` 警報；未先 `Acknowledge` 警報前呼叫 `ResetAsync` 被拒絕（`UNACKNOWLEDGED_ALARMS`），確認並清除後呼叫 `ResetAsync` 統一重置全站與清除中斷回到 `Standby`。
6. **情境：事件訂閱者拋例外不拖垮系統**
   - 註冊兩個訂閱者，其中一個在收到事件時拋出例外；系統轉態或警報變更時，另一個正常訂閱者仍完整收到所有事件，且 Scan Loop 與後續控制指令不受影響。
7. **情境：公開 API 零洩漏 Proto.Actor**
   - 透過反射掃描 `StateMachine.Supervisory` 組件所有 `public` 類型、屬性、欄位、方法參數與回傳值，完全不出現任何 `Proto.*` 命名空間型別。

---

## 驗證閘門

每完成一條任務打勾前，以下指令皆須實際執行並以 exit code `0` 通過：

```bash
dotnet build AvaloniaTStateMachine.slnx -warnaserror
dotnet test AvaloniaTStateMachine.slnx
```
