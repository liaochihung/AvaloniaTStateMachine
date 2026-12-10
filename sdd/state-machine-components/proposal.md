# Proposal: `state-machine-components`

- **類型**：新功能
- **分支**：`feat/state-machine-components`
- **階段**：第一階段 — 核心確定性引擎、Roslyn Source Generator 與 Avalonia 視覺化元件庫（Component First；上層主控框架如 ISA-88/PackML 或 Actor Supervisory Layer 留待第二階段）

---

## 為什麼做

過去在半導體設備（如晶圓切割後的 Die Sorter / Tape & Reel）開發中：
1. 舊版 `ProvSampleProject`（WinForms + `ProVLib.FlowChart`）雖然讓非資深 C# 工程師能「看圖寫控制、看燈號除錯」，但 UI 控制項與執行緒嚴重耦合、仰賴閉源 32-bit DLL 與 Win32 API，無法跨平台與自動化測試，且單一節點只有 `NEXT`/`CASE1`/`CASE2` 三出口。
2. 舊版 `TStateMachine`（WinForms 移植自 Delphi）具備清晰的流程圖語彙與折線概念，但不支援階層子狀態機、綁死 VS WinForms Designer，且採用舊式 `Thread.Sleep` 執行模型。

我們需要在 **.NET 10 + Avalonia 12** 上打造一套現代化、跨平台、**每一步 100% 明確且可預測（Deterministic）** 的視覺化階層式狀態機元件庫，滿足：
- **PLC 風格單執行緒 Scan Loop**：多站並跑無鎖互鎖、支援安全中斷（類 PLC Hardware Interrupt）、飛拍視覺等非同步周邊以序號防呆槽匯入。
- **雙層以上 `SubMachine` 階層封裝**：父流程可呼叫子狀態機，子狀態機結束結果碼決定父層流向，且支援 **多窗格並排** 同步監看父子層與跨站互鎖。
- **低門檻開發體驗**：內建視覺化編輯器存出 `.sm.json` + Roslyn Source Generator 自動生成強型別 `partial`/`abstract` 骨架（取代 WinForms `.Designer.cs`），同時保留純 C# Fluent Builder API。

---

## 要改什麼

採用 **Deep Modules + Functional Core / Imperative Shell** 切分四個模組，嚴格隱藏內部細節，不建立無實質抽象的轉傳層：

### 1. `StateMachine.Core`（純 .NET 10，零外部依賴）
- **對外公開邊界**：
  - 圖表模型與序列化：`StateMachineDefinition`、`NodeDefinition`（6 種節點：`Start` / `Stop` / `Step` / `Decision` / `SubMachine` / `Link`）、`TransitionDefinition`、`GraphValidator.Validate(...)`、`StateMachineJsonSerializer`。
  - 步驟契約：`StepOutcome`（`Stay` / `Next` / `To(port)` / `Fault(code, msg)`，零配置 `readonly record struct`）、`StepContext`。
  - 執行引擎：`StateMachineInstance`（`Start` / `Tick` / `Pause` / `Resume` / `StepOnce` / `Reset` / `Abort` / `CaptureSnapshot`，內建 `System.TimeProvider` 確定性計時與固定容量轉換歷程環狀緩衝區）。
  - 多站協調與周邊交接：`ScanCoordinator`（單一高優先權 Scan Thread + `PreTickSafetyGuard` + Thread-safe `TriggerInterrupt` + `ExecuteSingleCycle` 供確定性測試）、`AsyncResultSlot<T>`（無鎖且帶 `SequenceId` 防呆的飛拍/非同步結果槽）。
  - 純程式碼建構：`StateMachineBuilder` Fluent API（產出與 `.sm.json` 同型的 `StateMachineDefinition` 與執行實例）。
- **設計重點**：`StateMachineInstance` 為純 POCO、不綁定執行緒模型，第一階段由 `ScanCoordinator` 驅動，第二階段可直接嵌入 Proto.Actor / Akka.NET 或 PackML 主控框架。

### 2. `StateMachine.Generators`（`netstandard2.0`，Roslyn Incremental Source Generator）
- **對外公開邊界**：讀取專案中 `AdditionalFiles` 的 `*.sm.json`，編譯期生成 `<Name>MachineBase`：
  - 每個 `Step` 生成選用 `partial void On<Id>Enter/Exit` 與**強制實作** `protected abstract StepOutcome On<Id>Tick`（漏寫即編譯錯誤）。
  - 每個 `Decision` 生成強制實作 `protected abstract string Evaluate<Id>`。
  - 每個 `SubMachine` 生成 `protected abstract StateMachineInstance Create<Id>SubMachine()`。
  - 生成強型別節點/出口常數與 O(1) 無反射 `switch` 分派表；非法 `.sm.json` 直接輸出編譯器診斷（`SMG001`–`SMG010`）。

### 3. `StateMachine.Avalonia`（.NET 10 + Avalonia 12.1.1 + `Nodify.Avalonia 2.0.0`）
- **畫布底層策略（方案 B，保留退回方案 A 邊界）**：
  - 優先採用 **`Nodify.Avalonia 2.0.0`** 作為底層節點圖畫布（直接獲得高效 Pan/Zoom、多選框選、Auto-pan、Step/Circuit 連線基礎）。
  - **隔離邊界**：所有對外 API 僅暴露自家 `GraphDocumentViewModel`（包裝 `StateMachineDefinition` 與 `MachineRuntimeSnapshot`）及 `StateMachineCanvas` / `StateMachineWorkspaceView` 控制項；`Nodify` 類型僅封裝在 `StateMachine.Avalonia` 內部視圖與 adapter 中，若開發過程遇到任何 Avalonia 12 相容或客製限制，可無痛替換內部畫布為方案 A（自研 DrawingContext 畫布）而不改動 Core、Generators 或 App 層。
- **對外公開邊界**：
  - `StateMachineCanvas`：可獨立內嵌的單張狀態機畫布（支援 `Monitor` / `Design` 雙模式；6 種工控節點樣式、執行期高亮、超時進度條、`SubMachine` 子步驟即時徽章、雙擊觸發 `OpenSubMachineRequested` / `OpenCodeRequested`）。
  - `StateMachineWorkspaceView`：多窗格並排工作區（左側階層樹＋設計工具箱、中央支援 Single / 左右並排 / 上下並排 / 左 1 右 2 三窗格與多 Tab、右側屬性與即時轉換追蹤面板、頂部統一控制列與 E-Stop 按鈕）。
  - UI 與引擎完全解耦：UI 端透過 `DispatcherTimer`（~30fps）被動讀取 `ScanCoordinator` 發布的不可變 `SystemRuntimeSnapshot`，Control Thread 永不觸碰 UI。

### 4. `AvaloniaTStateMachine`（經典 PizzaOrder 雙層＋並跑廚房站示範應用）
- 承襲原 `TStateMachine` 經典語音電話訂披薩範例並升級為完整多層＋多站互鎖驗證平台：
  - `PizzaOrderMachine`（第一層主流程，`.sm.json` + Source Generator）呼叫第二層 `AddressVerificationMachine`（地址驗證子狀態機，`.sm.json` + Source Generator，回傳 `Done` / `InvalidAddress` 結果碼分流）。
  - `KitchenStation`（獨立並跑廚房站，純 C# `StateMachineBuilder`），與 `PizzaOrderMachine` 共用同週期無鎖訊號互鎖（點餐儲存後自動觸發烘烤並通知完成）。
  - 精簡互動控制列（`Make a Call` 按鈕與 `More Pizza` / `Address Valid` / `Confirm Order` / `Simulate Timeout` 開關，加上工作區內建 Start / Pause / Step / Reset / E-Stop），預設三窗格並排同步監看。

---

## 狀態與不變量

### States（合法狀態集合）
以 `MachineRunState` 列舉強型別表示（每張 `StateMachineInstance` 獨立持有，父子層狀態同步約束）：
- `Idle`：尚未啟動或已 `Reset`，無活動節點。
- `Running`：正常受 `Tick()` 推進中。
- `Paused`：暫停於當前節點邊界，忽略一般 `Tick()`，僅接受 `StepOnce()`、`Resume()`、`Reset()`、`Abort()`。
- `Completed`：已抵達 `Stop` 節點並固定 `FinalOutcome`。
- `Faulted`：步驟回傳未處理 `Fault`、步驟超時且無 `"Timeout"` 出口、或出口目標缺失（記錄 `FaultCode` / `FaultMessage`）。
- `Aborted`：被 `Abort(reason)` 或安全/硬體中斷（E-Stop）強制終止。

### Commands / Events（觸發狀態轉換的指令與事件）
- 生命週期指令：`Start()`、`Tick()`、`Pause()`、`Resume()`、`StepOnce()`、`Reset()`、`Abort(reason)`。
- 節點結果事件：`StepOutcome.Stay`、`StepOutcome.Next`、`StepOutcome.To(port)`、`StepOutcome.Fault(code, msg)`、子狀態機抵達 `Stop(outcome)`、計時器超過 `TimeoutMs`。
- 系統安全事件：`ScanCoordinator.TriggerInterrupt(InterruptSignal)`、`PreTickSafetyGuard()` 回傳非 null 訊號。

### Illegal transitions（明確禁止的轉換）
- `Idle` 不可直接 `Pause()`、`Resume()`、`StepOnce()` 或 `Tick()`（無效操作不應改變狀態，明確回傳 false/拒絕）。
- `Completed` / `Faulted` / `Aborted` 終態 **嚴禁** 直接 `Resume()`、`Tick()` 或 `StepOnce()`，必須先明確呼叫 `Reset()` 回到 `Idle` 後才可重新 `Start()`（防止異常未排除就誤續跑）。
- 不可在圖表驗證失敗（缺 `Start`、缺 `Stop`、循環 `SubMachine` 參照）的定義上建立執行實例。
- `Running` / `Paused` 期間 `ScanCoordinator` 不可動態增刪站別列表。

### Invariants（任何時候都必須成立的不變量）
1. **單一活動節點不變量**：處於 `Running` 或 `Paused` 的 `StateMachineInstance`，`CurrentNodeId` 必不為 null 且必存在於 `Definition.Nodes` 中；處於 `Idle` 時 `CurrentNodeId` 必為 null。
2. **父子狀態一致性**：當父機台位於 `SubMachine` 節點且處於 `Paused` / `Aborted` 時，對應子機台必然也處於 `Paused` / `Aborted`（絕不出現父已急停或暫停、子機台仍在跑的分裂狀態）。
3. **單週期確定性與零無窮迴圈**：單次 `Tick()` 內對 `Link` 跳轉設有上限保護（例如最多 16 跳），超過立即進入 `Faulted("LINK_LOOP")`，絕不卡死 Scan Thread。
4. **飛拍序號嚴格一致**：`AsyncResultSlot<T>.TryConsume(expectedSeq, out _)` 僅在 `publishedSeq == expectedSeq` 時成功並消費一次，舊序號結果永遠不會被後續 Die 誤用。
5. **Control / UI 執行緒絕對隔離**：`StateMachine.Core` 不參考任何 UI 套件；`CaptureSnapshot()` 產出純不可變物件，Control Thread 永遠不等待 UI。

### Idempotency（重複指令與事件行為）
- 已在 `Running` 再次 `Start()` → 無副作用（忽略 / 回傳 false），不重置當前步驟。
- 已在 `Paused` 再次 `Pause()`、已在 `Running` 再次 `Resume()` → 冪等無副作用。
- 已在 `Idle` 再次 `Reset()` → 冪等無副作用。
- 已在 `Aborted` 再次收到重複 `TriggerInterrupt(EStop)` → 維持 `Aborted`，保留首次觸發原因不覆蓋。
- `AsyncResultSlot<T>.Publish(sameSeq, ...)` 重複送達 → 以首次發布或明確覆寫語意保持無鎖安全，且被 `TryConsume` 消費後不可重複讀出同一結果。

### External boundaries（外部邊界：逾時、亂序、髒資料與中斷）
- **步驟超時（Timeout）**：以注入的 `TimeProvider` 計算 `StepElapsed`；超過 `TimeoutMs` 時，若有定義 `"Timeout"` 出口則確定性轉移，否則立即切入 `Faulted("STEP_TIMEOUT")`。
- **飛拍結果亂序 / 遲到**：若上一顆 Die 的結果在發起下一顆 `Arm(seq + 1)` 後才遲到，`Publish(oldSeq, ...)` 必被 `AsyncResultSlot` 直接丟棄，不污染當前序號。
- **髒 `.sm.json` / 手動改壞 JSON**：`StateMachineJsonSerializer` 與 `GraphValidator` 回傳明確結構化錯誤診斷（絕不吞例外或留半殘狀態）；Source Generator 直接轉成編譯錯誤 `SMGxxx`。
- **硬體中斷（E-Stop / Safety Guard）**：`TriggerInterrupt` 以原子操作立旗，下一個 Scan 週期最開頭（執行任何站別 `Tick()` 之前）即攔截並全站級聯 `Abort`，同時呼叫 `OnSafetyAbort` 下發硬體安全停止命令。
- **節點未處理例外（Unexpected Exception）**：雖然預期失敗應回傳 `StepOutcome.Fault`，但若使用者寫的步驟程式碼仍拋出未預期例外，`StateMachineInstance.Tick()` 邊界會捕捉並轉為 `Faulted("UNHANDLED_EXCEPTION", ex.Message)`，同時透過 `ScanCoordinator` 通知安全停止，避免 Scan Thread 靜默崩潰。

---

## 影響範圍

### 修改既有檔案
- `AvaloniaTStateMachine.slnx`（加入新專案）
- `AvaloniaTStateMachine/AvaloniaTStateMachine.csproj`（參考 Core / Avalonia / Generators 與 `*.sm.json`）
- `AvaloniaTStateMachine/App.axaml`、`Views/MainWindow.axaml`、`Views/MainWindow.axaml.cs`、`ViewModels/MainViewModel.cs`

### 新增專案與檔案
- `src/StateMachine.Core/`：模型、驗證器、JSON 序列化、執行引擎、`ScanCoordinator`、`AsyncResultSlot`、`StateMachineBuilder`
- `src/StateMachine.Generators/`：Roslyn Incremental Source Generator（`netstandard2.0`）
- `src/StateMachine.Avalonia/`：基於 `Nodify.Avalonia 2.0.0` 的 `StateMachineCanvas`、`StateMachineWorkspaceView`、ViewModels、Fluent 主題資源
- `tests/StateMachine.Core.Tests/`：涵蓋引擎、階層級聯、超時、多站互鎖與中斷、JSON/驗證、Source Generator 的行為測試
- `AvaloniaTStateMachine/Machines/` & `Simulation/`：PizzaOrder 雙層與並跑廚房示範機台（`PizzaOrder.sm.json` + `PizzaOrderMachine.cs`、`AddressVerification.sm.json` + `AddressVerificationMachine.cs`、`KitchenStationMachine.cs`、`PizzaShopSimulation.cs`）
