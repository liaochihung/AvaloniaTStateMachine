# Proposal: `codebase-hardening-fixes`

- **類型**：修 bug / 重構
- **建議分支**：`fix/codebase-hardening`
- **階段**：全 4 層缺陷修復與效能／邊界加固（本階段實作並歸檔後，再推進下一階段切片：Many-to-1 `ResourceArbiter<TReq, TRes>`）

---

## 為什麼做

在完整檢視現行程式碼庫與執行基線測試後，發現以下具體缺陷、競態／資料遺失風險、效能瓶頸與工具鏈不相容問題，必須優先修復加固再進行新原語擴充：

1. **`.NET 10 SDK` 建置失敗（`CS9057`）**：`StateMachine.Generators` 目前參考 `Microsoft.CodeAnalysis.CSharp 5.9.0`，在環境內建的 `.NET 10.0.110 SDK`（內建 Roslyn 5.0.0）下編譯 `AvaloniaTStateMachine` 時產生 `CS9057` 警告／錯誤導致 Source Generator 無法載入，進而使 `PizzaOrderMachineBase` 等生成類別編譯失敗。
2. **`StateMachine.Supervisory` 可靠性與生命週期缺口**：
   - `ControlPlaneBridge` 將高優先系統控制事件（`SafetyAborted`、`ControlCycleObserved`）與高頻使用者遙測事件（`UserEvent`）混塞同一條 `DropOldest` Channel，遙測爆量時可能擠掉 E-Stop 或站別故障事件。
   - `ControlPlaneBridge.HandleAfterScan` 在全站進入 `Completed` 後，每個 Scan Cycle 仍持續寫入空 `ControlCycleObserved` 訊息洗版。
   - `ControlPlaneBridge.FlushEventsAsync` 註冊 `CancellationTokenRegistration` 後未釋放，傳入長生命週期 Token 會累積記憶體洩漏。
   - `SystemControlActor.HandleStepOnceAsync` 在單步同時多站 Fault 時僅為第一站升警報，且漏發 `StationStateChanged` 事件；此外，`SupervisorRootActor` 重啟 `SystemControlActor` 時 `_state` 會重設為 `Standby`，與仍在運轉或急停中的 `ScanCoordinator` 脫鉤。
3. **`StateMachine.Core` 熱路徑開銷與安全退場語意缺口**：
   - `StateMachineInstance.Tick()` 每個週期皆透過 `NodeById` 線性搜尋與 `Outgoing().ToList()` 配置新集合。
   - `StateMachineInstance.Abort()` 未停止 `_timing` 且未觸發當前 Step 的退場清理（`OnStepExit`），也缺乏 `OnAbort` / `OnReset` 安全清理 Hook；`SubMachine` 節點忽略 `TimeoutMs` 且未處理子機在 `Start()` 即同步完成／故障的邊界；`StateMachineBuilder.SubMachine` 以 `subMachineRef` 為鍵導致同圖多節點引用同子機時 factory 互相覆蓋。
   - `ScanCoordinator` 缺少 `OverrunCount`，且全局累積平均 `_avgScanTimeMs` 在長跑後對近期延遲劣化無感；`GraphValidator` 缺乏不可達節點、死路與靜態 `Link` 環路檢查。
4. **`StateMachine.Avalonia` Undo／診斷缺口與 30fps 熱路徑開銷**：
   - Inspector 屬性輸入框直接雙向綁定 `SelectedNode.*`，繞過 `GraphDocumentViewModel` 受控編輯路徑，不會寫入 Undo Stack、不觸發即時診斷，修改 `SubMachineRef` 也不刷新左側 Tree；節點拖曳亦未納入 Undo。
   - `NodeViewModel` 的 13 個 `ImmutableSolidColorBrush` 欄位漏加 `static`，每個節點重複配置；`StateMachineWorkspaceViewModel` 每 33ms 重複建字典且全量 `Clear()` + 重塞 `RecentTransitions`。
5. **`StateMachine.Generators` 重複驗證與診斷精準度不足**：
   - `SmValidator` 與 `GraphValidator` 雙份維護規則並已出現漂移（例如缺少 `UnresolvedSubMachine` 檢查）；生成的建構子未透傳 `linkHopLimit` / `historyCapacity`；所有 `.sm.json` 錯誤皆固定回報於 `(0, 0)`，IDE 無法定位。

---

## 要改什麼

本切片維持既有 Deep Module 邊界、現有公開簽章向下相容，並嚴格遵守零第三方洩漏（`SupervisoryLeakScanner` / `NodifyLeakScanner`）：

### 1. 工具鏈與編譯基線（`StateMachine.Generators` / 測試）
- 將 `StateMachine.Generators`（及對應測試專案）之 `Microsoft.CodeAnalysis.CSharp` 版本對齊與 `.NET 10.0.110 SDK` 相容的版本（例如 `4.12.0` / `5.0.0`，於實作階段依離線還原與 SDK 相容性驗證擇定），確保整個 Solution 在 `.NET 10 SDK` 下以 `-warnaserror` 通過建置與全套測試。

### 2. `StateMachine.Supervisory`（通道分流、邊緣觸發、Actor 對齊與資源釋放）
- **`ControlPlaneBridge` 雙通道分流**：拆分為「高優先控制通道」（`ControlCycleObserved` / `SafetyAborted` / `FlushBarrier`，絕不因遙測背壓被丟棄）與「低優先遙測通道」（`UserEvent`，保留 `BoundedChannelOptions` + `DropOldest` 並原子累加 `DroppedEventCount`）。
- **`AllCompleted` 邊緣觸發**：`HandleAfterScan` 僅在偵測到狀態轉換（`transitions is not null`）或「由非全完成首次進入全完成（`!_wasAllCompleted && allCompleted`）」時送出 `ControlCycleObserved`，並於 `ResetObservedStates()` 重設邊緣旗標。
- **`FlushEventsAsync` 註冊清理**：妥善儲存並在 `tcs` 完成後 `Dispose` `CancellationTokenRegistration`，消除長期 Token 洩漏。
- **`HandleStepOnceAsync` 多站故障與事件完整性**：遍歷所有於單步中進入 `Faulted`（或狀態變更）的站別，補齊各站 `StationStateChanged` 事件發送與全部故障站的警報升起，維持與 `HandleControlCycleObservedAsync` 一致之 `FaultPolicy` 聯動。
- **`SystemControlActor` 啟動對齊與快照新鮮度**：於 `Started` 時依據 `ScanCoordinator` 當前狀態（含 `ActiveInterrupt` 與各站執行狀態）初始化／對齊 `_state`，避免監督重啟後與控制層脫鉤；透過 `CurrentSnapshot` / `GetSnapshotAsync` 確保整合最新 `ScanCoordinator.CurrentSnapshot`，無狀態轉換期間遙測不致停滯。

### 3. `StateMachine.Core`（O(1) 熱路徑、安全退場、SubMachine 與靜態診斷分級）
- **`StateMachineInstance` O(1) 熱路徑查表**：建構時預先建立 `Dictionary<string, NodeDefinition>` 與 `(NodeId, Port) -> NodeDefinition` 查找表，消除 `Tick()` 期間的線性搜尋與 `ToList()` 配置。
- **`Abort` / `Reset` 安全退場契約**：
  - `Abort(string reason)` 停止計時（`_timing = false`），在從 `NodeKind.Step` 中止時呼叫當前 Step 的退場清理（`OnStepExit`，採與 `Fault` 相同的例外隔離），並新增可覆寫虛擬方法 `OnAbort(string reason)` 與 `OnReset()`（同步於 `MachineStepHandlers` 提供選用委派 `OnAbort` / `OnReset`，維持原有建構與既有呼叫端零破壞）。
- **`SubMachine` 逾時與同步完成處理**：`TickSubMachine` 檢查節點 `TimeoutMs`（逾時優先走 `Timeout` 出口，無則以 `SUBMACHINE_TIMEOUT` Fault 結束並安全中止子機）；`Enter(NodeKind.SubMachine)` 在 `child.Start()` 後若子機已同步 `Completed` 或 `Faulted`，立即推進避免延遲一個 Tick。
- **`StateMachineBuilder.SubMachine` 索引修正**：優先以 `node.Id` 索引子機 factory，並保留以 `subMachineRef` 作為 fallback，避免同圖多個 `SubMachine` 節點共用同一定義參考時彼此覆蓋。
- **`ScanCoordinator` 滑動統計與 `OverrunCount`**：`SystemRuntimeSnapshot` 末端新增帶預設值參數 `long OverrunCount = 0`（保持既有位置建構子與解構相容）；在 `Loop()` 追蹤實際掃描超過 `targetCycleMs` 的 `OverrunCount`，並以指數滑動平均（EMA）計算 `AvgScanTimeMs` 以反映近期延遲趨勢。
- **`GraphValidator` 靜態檢查分級**：
  - 新增 `GraphDiagnosticSeverity`（`Error` / `Warning`），於 `GraphDiagnostic` 末端加上預設值 `GraphDiagnosticSeverity Severity = GraphDiagnosticSeverity.Error`。
  - `GraphValidationResult.IsValid` 定義為「不存在任何 `Error`」（`Warning` 不阻斷狀態機建置與執行，不破壞既有 standalone fixture 或 runtime `LINK_LOOP` 測試）。
  - 新增 `Warning` 層級診斷（`GraphIssue` 新增 `UnreachableNode`、`DeadEndNode`、`LinkCycle`），涵蓋從 `Start` 不可達節點、無任何出口之非 `Stop`/`Link` 節點，以及靜態 `Link` 環路偵測。

### 4. `StateMachine.Avalonia`（Undo／診斷完整性與 30fps 熱路徑優化）
- **Inspector 屬性受控編輯與 Undo 整合**：將 `StateMachineWorkspaceView.axaml` 的 Inspector 編輯路徑接入 `GraphDocumentViewModel.UpdateNodeProperties`（或受控編輯命令），確保編輯 `Title`、`TimeoutMs`、`StopOutcome`、`SubMachineRef`、`LinkTarget` 皆產生單筆有效 Undo 紀錄、即時觸發 `RefreshDiagnostics()`，並在 `SubMachineRef` 變更時自動刷新左側 Tree。
- **節點拖曳合併 Undo**：於畫布／節點拖曳生命週期記錄起始座標，於拖曳結束且位置確有變更時推入單筆 Undo 紀錄（支援拖曳位置復原／重做）。
- **筆刷靜態化與 30fps 快照去重複**：
  - 將 `NodeViewModel` 內 13 個 `ImmutableSolidColorBrush` 改為 `static readonly`。
  - `RuntimeSnapshotPoller` 與 `StateMachineWorkspaceViewModel` 共用單次建立之快照索引字典；`UpdateRecentTransitions` 僅在作用中機台之歷程尾端或狀態版本變化時增量／差異更新，避免每 33ms 清空並重塞最多 256 筆集合項目。

### 5. `StateMachine.Generators`（共用驗證核心、建構參數透傳與精準位置）
- **共用驗證邏輯**：透過 `<Compile Include>` 將 `StateMachine.Core` 的純圖表驗證核心共用至 `StateMachine.Generators`（`SmValidator` 改為輕量轉接與 Namespace／重複機名檢查），消除雙份實作漂移並補齊 `UnresolvedSubMachine` 檢查。
- **建構參數透傳**：產生的 `*MachineBase` protected 建構子新增帶預設值的 `int linkHopLimit = StateMachineInstance.DefaultLinkHopLimit` 與 `int historyCapacity = StateMachineInstance.DefaultHistoryCapacity` 選用參數（完全向下相容）。
- **精準 JSON 診斷位置**：擴充 `MinimalJson` 記錄關鍵物件／欄位／值之文字區間（`TextSpan`）與行列位置，使 `StateMachineSourceGenerator` 報告語法或圖表驗證錯誤時帶入對應檔案與精準行列 `Location`，取代 `(0, 0)`。
- **公開簽章不變**：保留既有 `Evaluate*` 回傳 `string` 與 `{NodeId}Ports` 常數，確保現有生成碼呼叫端零破壞相容。

---

## 狀態與不變量

### States（合法狀態集合）
- **上層主控狀態 `SystemState`**：`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`
- **底層機台狀態 `MachineRunState`**：`Idle` / `Running` / `Paused` / `Completed` / `Faulted` / `Aborted`
- **通道分流類別**：高優先控制通道（無丟棄）vs 低優先遙測通道（`DropOldest`）
- **診斷嚴重度 `GraphDiagnosticSeverity`**：`Error`（阻斷建立）／ `Warning`（警示但不阻斷執行）

### Commands / Events（觸發轉換的指令與事件）
- **控制與監督事件**：`StartAsync` / `PauseAsync` / `ResumeAsync` / `StepOnceAsync` / `StopAsync` / `ResetAsync` / `TriggerEmergencyStopAsync`、`SafetyAborted`、`ControlCycleObserved`、`UserEvent`
- **引擎與生命週期事件**：`Tick()`、`Abort(reason)`、`Reset()`、`SubMachine` 逾時或同步完成
- **編輯器動作**：Inspector 屬性提交、畫布節點拖曳起始／結束、`Undo` / `Redo`

### Illegal transitions（明確禁止）
- 禁止遙測通道滿載時丟棄 `SafetyAborted` 或 `ControlCycleObserved` 關鍵控制事件。
- 禁止 `Abort` 後仍保留 `_timing = true` 或跳過當前 `Step` 的 `OnStepExit` 清理。
- 禁止在 Inspector 修改屬性或拖曳節點時繞過 Undo Stack 與即時診斷刷新。
- 禁止 `SupervisorRootActor` 重啟 `SystemControlActor` 後使其狀態與仍在 `Running`/`Faulted`/`EmergencyStopped` 的 `ScanCoordinator` 不一致。

### Invariants（任何時候都必須成立的不變量）
1. **控制事件零背壓遺失不變量**：即使遙測事件持續超載觸發 `DropOldest`，`SafetyAborted` 與站別 `Faulted`/`Completed` 仍必達 `SystemControlActor`。
2. **控制層零阻塞與 O(1) 熱路徑不變量**：雙通道寫入與 Scan 熱路徑皆零阻塞；`StateMachineInstance.Tick()` 查表為 O(1) 且無重複 `ToList()` 配置。
3. **AllCompleted 邊緣觸發不變量**：全站進入 `Completed` 後若無新狀態轉換，後續 Scan Cycle 不重複寫入 `ControlCycleObserved`。
4. **安全退場清理不變量**：任何 Step 節點經 `Abort` 或 `Fault` 離開時皆停止計時並呼叫 `OnStepExit`（例外隔離），`SubMachine` 逾時必安全中止子機。
5. **診斷分級向下相容不變量**：`GraphValidationResult.IsValid` 僅於存在 `GraphDiagnosticSeverity.Error` 時為 `false`；`Warning` 診斷不影響既有合法圖表或 runtime `LINK_LOOP` 測試。
6. **零第三方 API 洩漏不變量**：`SupervisoryLeakScanner`（零 `Proto.*`）與 `NodifyLeakScanner`（零 Nodify/Dock 洩漏）持續通過。

### Idempotency（重複指令與邊界冪等）
- 對非執行／已終止狀態重複呼叫 `Abort()` 或對 `Idle` 重複呼叫 `Reset()`，不重複觸發 `OnStepExit` 或 `OnAbort`。
- 對 `FlushEventsAsync` 取消與正常完成並發時，註冊僅被清理一次且不拋出多餘例外。
- 屬性提交值未變更或節點拖曳前後位置相同時，不產生空 Undo 紀錄。

### External boundaries（外部邊界）
- 高頻 `TryPublishEvent` 洪峰與極小 `EventChannelCapacity` 並發下的控制事件保底傳遞。
- 傳入長生命週期或已取消之 `CancellationToken` 呼叫 `FlushEventsAsync`。
- `SubMachine` 於 `Start()` 即同步完成／故障，或執行超過 `TimeoutMs`。
- `.NET 10.0.110 SDK` 下 Roslyn Analyzer/SourceGenerator 版本載入相容性。

---

## 影響範圍

### 修改既有檔案
- `src/StateMachine.Generators/`：`StateMachine.Generators.csproj`、`MinimalJson.cs`、`SmDocument.cs`、`SmValidator.cs`、`GeneratedCodeEmitter.cs`、`StateMachineSourceGenerator.cs`
- `src/StateMachine.Supervisory/`：`SupervisoryHost.cs`、`Internal/ControlPlaneBridge.cs`、`Internal/Actors/SystemControlActor.cs`、`Internal/Actors/SupervisorRootActor.cs`
- `src/StateMachine.Core/`：`Models.cs`、`Execution.cs`、`StateMachineInstance.cs`、`StateMachineBuilder.cs`、`ScanCoordinator.cs`、`GraphValidator.cs`
- `src/StateMachine.Avalonia/`：`Controls/StateMachineWorkspaceView.axaml`、`Controls/StateMachineWorkspaceView.axaml.cs`（或 `.cs`）、`Controls/StateMachineCanvas.cs`、`ViewModels/NodeViewModel.cs`、`ViewModels/GraphDocumentViewModel.cs`、`ViewModels/StateMachineWorkspaceViewModel.cs`、`RuntimeSnapshotPoller.cs`
- `tests/`：`StateMachine.Core.Tests/`、`StateMachine.Supervisory.Tests/`、`StateMachine.Avalonia.Tests/`

### 明確不在本次範圍
- 新增 Many-to-1 `ResourceArbiter<TReq, TRes>`（留待本切片歸檔後之下一切片進行）。
- 將 `SupervisoryHost` 與 Alarm Panel 接入 `AvaloniaTStateMachine` Demo UI。
