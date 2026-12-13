# Tasks: `codebase-hardening-fixes`

## 實作任務

- [x] **1. 修復 `StateMachine.Generators` 在 `.NET 10 SDK` 的 Roslyn 版本相容性（`CS9057`）並驗證全方案基線**
  - 對齊 `StateMachine.Generators.csproj`（及相關測試專案）的 `Microsoft.CodeAnalysis.CSharp` 版本與 `.NET 10.0.110 SDK` 內建編譯器相容，解決 `AvaloniaTStateMachine` 建置失敗的 `CS9057` / `CS0246`。
  - 確認全方案可於 `.NET 10 SDK` 下零警告建置並執行所有測試專案。

- [x] **2. `StateMachine.Supervisory`：雙通道隔離（控制事件 vs 遙測）、`AllCompleted` 邊緣觸發與修復 `FlushEventsAsync` 註冊洩漏**
  - 將 `ControlPlaneBridge` 拆分為無背壓遺失的控制事件通道與維持 `DropOldest` + `DroppedEventCount` 的遙測通道，確保高頻遙測滿載時 `SafetyAborted` 與站別 `Faulted`/`Completed` 仍必達 Actor。
  - 將 `HandleAfterScan` 的 `AllCompleted` 通知改為邊緣觸發，並於 `ResetObservedStates()` 重設旗標，消除全站完成後每週期洗版。
  - 在 `FlushEventsAsync` 釋放 `CancellationTokenRegistration`，消除長生命週期 Token 洩漏並補上行為測試。

- [x] **3. `StateMachine.Supervisory`：修正 `StepOnce` 多站故障事件與 Actor 重啟狀態對齊／快照新鮮度**
  - 修正 `SystemControlActor.HandleStepOnceAsync` 在單步多站變更或同時 Fault 時，補發各站 `StationStateChanged` 事件並為所有故障站升起警報。
  - 於 `SystemControlActor` 啟動／重啟時依 `ScanCoordinator` 現況對齊系統狀態，並確保快照查詢整合最新 `ControlSnapshot`，補上對應行為測試與維持 `SupervisoryLeakScanner` 零洩漏。

- [x] **4. `StateMachine.Core`：`StateMachineInstance` O(1) 熱路徑查表、`Abort`/`Reset` 安全退場 Hook、`SubMachine` 逾時與 `StateMachineBuilder` Factory 鍵修正**
  - 在 `StateMachineInstance` 建構時預先建立節點與 `(NodeId, Port)` O(1) 查找表，消除 `Tick()` 期間線性掃描與 `ToList()` 配置。
  - 強化 `Abort()` / `Reset()` 清理契約：停止計時、對當前 Step 執行例外隔離的 `OnStepExit`，並新增 `OnAbort` / `OnReset`（含 `MachineStepHandlers` 選用委派）。
  - 補齊 `SubMachine` 節點 `TimeoutMs` 檢查與 `Start()` 同步完成／故障處理；修正 `StateMachineBuilder.SubMachine` 優先以 `node.Id` 索引 factory（fallback `subMachineRef`）。

- [x] **5. `StateMachine.Core`：`ScanCoordinator` 滑動統計／`OverrunCount` 與 `GraphValidator` Warning 層級靜態檢查**
  - 於 `SystemRuntimeSnapshot` 末端新增帶預設值 `long OverrunCount = 0`，於 `ScanCoordinator.Loop` 累計超時週期數並改以 EMA 計算近期 `AvgScanTimeMs`。
  - 為 `GraphDiagnostic` 導入 `GraphDiagnosticSeverity`（`Error` / `Warning`），保持 `IsValid` 僅受 `Error` 影響，並新增 `UnreachableNode`、`DeadEndNode`、`LinkCycle` 三項 `Warning` 靜態檢查與對應測試。

- [ ] **6. `StateMachine.Avalonia`：Inspector 屬性編輯與節點拖曳接入 Undo、即時診斷與 Tree 連動**
  - 將 `StateMachineWorkspaceView` 的 Inspector 屬性編輯改走 `GraphDocumentViewModel` 受控編輯路徑（含同值不入棧、即時 `RefreshDiagnostics()`、修改 `SubMachineRef` 時連動更新 `StateMachineWorkspaceViewModel` 左側 Tree）。
  - 為畫布節點拖曳補上起始／結束合併單筆 Undo 紀錄（確保無多餘 Undo 項目並可 Undo/Redo 還原位置）。

- [ ] **7. `StateMachine.Avalonia`：靜態筆刷與 30fps 快照查表共用／`RecentTransitions` 增量更新**
  - 將 `NodeViewModel` 的 13 個 `ImmutableSolidColorBrush` 欄位改為 `static readonly` 共享實例。
  - 在 `RuntimeSnapshotPoller` 與 `StateMachineWorkspaceViewModel` 之間共用單次建立的快照字典，並讓 `UpdateRecentTransitions` 偵測變化才增量更新，避免 30fps 全量重建集合；確保 `NodifyLeakScanner` 通過。

- [ ] **8. `StateMachine.Generators`：與 Core 共用驗證核心、建構參數透傳與精準 JSON 行列診斷位置**
  - 透過 `<Compile Include>` 共用 `StateMachine.Core` 圖表驗證核心，消除 `SmValidator` 規則重複並補齊 `UnresolvedSubMachine` 檢查。
  - 生成的 `*MachineBase` 建構子透傳選用 `linkHopLimit` 與 `historyCapacity` 參數。
  - 擴充 `MinimalJson` 追蹤字元區間與行列位置，使 `StateMachineSourceGenerator` 回報 `.sm.json` 錯誤時附帶精準 `Location`，並補齊 Generator 測試。

---

## 驗收條件

1. **情境：`.NET 10 SDK` 全方案建置與測試通過**
   - 使用 `.NET 10 SDK` 執行 `build -warnaserror` 與 `test`，含 `StateMachine.Generators` 與 `AvaloniaTStateMachine` 在內所有專案皆無 `CS9057` 且全部測試通過。
2. **情境：遙測洪峰不遺失控制／急停事件**
   - 將 `EventChannelCapacity` 設為極小容量並從 Scan Thread 連續高頻呼叫 `TryPublishEvent` 觸發大量 `DropOldest`，同時觸發站別故障或 `TriggerInterrupt(EStop)`；高優先控制事件必達 `SystemControlActor`，系統正確轉入 `Faulted` / `EmergencyStopped`，同時 `DroppedEventCount` 正確統計遙測遺失。
3. **情境：全站完成僅觸發一次通知且 `FlushEventsAsync` 不洩漏**
   - 全站進入 `Completed` 後繼續執行多個空轉 Scan Cycle，訂閱者只收到一次系統轉態且不再產生多餘處理；以長生命週期 `CancellationToken` 反覆執行並完成 `FlushEventsAsync`，不遺留未釋放之 `CancellationTokenRegistration`。
4. **情境：單步多站故障與監督重啟同步**
   - `Manual` + `Paused` 下執行 `StepOnceAsync` 使兩站同時進入 `Faulted`，兩站皆發出 `StationStateChanged` 並各自升起警報；模擬 `SystemControlActor` 重啟後仍能對齊 `ScanCoordinator` 當前安全／運行狀態。
5. **情境：`Abort` 安全退場、`SubMachine` 逾時與多節點共用子機**
   - `Step` 執行中呼叫 `Abort()` 時必觸發 `OnStepExit`、`OnAbort` 且 `StepElapsed` 停止增長；`SubMachine` 超過 `TimeoutMs` 會依 `Timeout` 出口跳轉或以 `SUBMACHINE_TIMEOUT` Fault 並中止子機；同一張圖上兩個 `SubMachine` 節點指向同一個 `subMachineRef` 時各自使用對應的 factory。
6. **情境：`OverrunCount` 與 `Warning` 診斷向下相容**
   - 單週期掃描耗時超過 `targetCycleMs` 時 `SystemRuntimeSnapshot.OverrunCount` 遞增且 `AvgScanTimeMs` 反映近期趨勢；圖表含孤立節點或 `Link` 環路時 `GraphValidator` 回報 `Warning` 診斷但 `IsValid` 維持 `true`，不影響 `StateMachineInstance` 建置。
7. **情境：Inspector 編輯與節點拖曳納入 Undo 且 30fps 無冗餘重建**
   - 在 Design 模式修改節點 `Title` / `TimeoutMs` / `SubMachineRef` 或拖曳節點位置後，可經 `Undo()` / `Redo()` 完整還原、`Diagnostics` 與左側 Tree 同步更新；無新轉換的 Monitor 週期不重複清空重建 `RecentTransitions`。
8. **情境：Source Generator 精準定位錯誤並共用驗證**
   - `.sm.json` 含格式錯誤或圖表錯誤（含未解析 `SubMachineRef`）時，Roslyn 診斷 `Location` 指向實際出錯行號而非 `(0, 0)`，且生成類別支援自訂 `linkHopLimit` / `historyCapacity`。

---

## 驗證閘門

> 注意：本機預設 PATH 中的 `~/.dotnet/dotnet` 為 8.0.422，`.NET 10.0.110 SDK` 位於 `/usr/bin/dotnet`。每完成一條任務打勾前，以下指令皆須實際執行並以 exit code `0` 通過：

```bash
/usr/bin/dotnet build AvaloniaTStateMachine.slnx -warnaserror
/usr/bin/dotnet test AvaloniaTStateMachine.slnx
```
