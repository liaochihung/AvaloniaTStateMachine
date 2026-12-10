# Tasks: `state-machine-components`

> 依 Vertical Slice（行為切片）拆分為 8 個可獨立驗證步驟；每完成一條必須執行驗證閘門全數通過才打勾。

- [x] **1. 多專案骨架與圖表定義／驗證／`.sm.json` 序列化切片**
  建立 `StateMachine.Core` 與 `StateMachine.Core.Tests` 並加入 `AvaloniaTStateMachine.slnx`；實作 6 種節點與連線純資料模型、`GraphValidator`（含唯一 Start、Stop、Port 完整性、Link 配對與循環 `SubMachine` 偵測）及 `StateMachineJsonSerializer`，以行為測試驗證 JSON 往返與所有診斷情境。

- [x] **2. 單層確定性 Scan 執行引擎切片**
  在 `StateMachine.Core` 實作 `StepOutcome`、`StepContext` 與 `StateMachineInstance` 單層執行邏輯（`Start`/`Stop`/`Step` 的 Enter-Tick-Exit 與 `TimeProvider` 確定性超時/`Decision`/`Link` 防無窮跳轉/`Fault` 與未預期例外防護/環狀轉換歷程與不可變快照），並以行為測試覆蓋所有合法與禁止轉換。

- [x] **3. 階層式 `SubMachine` 執行與級聯控制切片**
  擴充 `StateMachineInstance` 支援多層 `SubMachine` 節點呼叫：進入時重置並啟動子機台、依子機台 `Stop(Outcome)` 映射父層出口、`Fault` 上報、以及 `Pause`/`Resume`/`StepOnce`/`Reset`/`Abort` 完整父子級聯與巢狀快照回報，補齊對應行為測試。

- [x] **4. 多站並跑 `ScanCoordinator`、互鎖、飛拍槽與 Fluent Builder 切片**
  實作 `ScanCoordinator`（單一高優先權 Scan Thread、`ExecuteSingleCycle` 確定性步進、`PreTickSafetyGuard` 與無鎖 `TriggerInterrupt` 中斷快路徑、ScanTime 統計）、無鎖序號防呆 `AsyncResultSlot<T>`，以及 `StateMachineBuilder` 純 C# Fluent API，並以多站互鎖與中斷行為測試驗證。

- [x] **5. `StateMachine.Generators` Roslyn Source Generator 切片**
  建立 `netstandard2.0` 的 `StateMachine.Generators` 增量產生器，解析 `AdditionalFiles` 中的 `*.sm.json` 生成強型別 `partial`/`abstract` 基底與 O(1) 無反射分派器，非法圖表輸出 `SMGxxx` 編譯診斷，並以 `CSharpGeneratorDriver` 編譯測試驗證產碼正確可執行。

- [x] **6. `StateMachine.Avalonia` 畫布核心切片（方案 B：`Nodify.Avalonia 2.0.0`）**
  建立 `StateMachine.Avalonia` 並封裝 `Nodify.Avalonia 2.0.0`（透過自有 `GraphDocumentViewModel` 隔離底層依賴）；實作 6 種工控節點樣式模板、正交連線與出口顏色標籤、執行期 30fps 被動快照拉取高亮／超時條／`SubMachine` 子步驟徽章，以及雙擊 `SubMachine` 與 `Step` 的外部事件。

- [x] **7. `StateMachine.Avalonia` 設計模式編輯與並排多窗格工作區切片**
  實作 `StateMachineWorkspaceView`：左側階層樹與設計工具箱、中央多窗格分割（Single / 左右並排 / 上下並排 / 左 1 右 2 三窗格）與多 Tab、設計期新增/拖曳節點與拉線、屬性檢查器與即時 `GraphValidator` 錯誤提示、Undo/Redo、儲存 `.sm.json` 與頂部統一控制列（含 E-Stop 與 ScanTime 遙測）。

- [ ] **8. `AvaloniaTStateMachine` 經典 PizzaOrder 雙層＋並跑廚房站示範應用切片**
  串接 Core / Generators / Avalonia，將原 `TStateMachine` 經典語音訂餐範例升級為完整驗證平台：以 `.sm.json` + Source Generator 實作第一層 `PizzaOrderMachine` 與第二層子狀態機 `AddressVerificationMachine`（含超時、取消與地址驗證結果分流），以純 C# `StateMachineBuilder` 實作獨立並跑的 `KitchenStation`（與 `PizzaOrderMachine` 同週期無鎖互鎖觸發烘烤），提供精簡互動條（`Make a Call` 按鈕與分支/超時切換開關），預設三窗格並排顯示並完成全套建置、測試與啟動驗證。

---

## 驗收條件

1. **情境（圖表驗證與序列化）**：建立含 6 種節點的合法狀態機圖並序列化為 `.sm.json` 再反序列化，所有節點、座標、Port、Timeout 與 SubMachine 引用完全一致；若存在循環 `SubMachine`、缺少 `Start` 或孤立 `Link`，驗證器回報明確錯誤碼且禁止啟動。
2. **情境（確定性超時與禁止轉換）**：使用可控 `FakeTimeProvider` 將 `Step` 推進超過 `TimeoutMs`，有 `"Timeout"` 出口時自動轉移至目標節點，無出口時進入 `Faulted("STEP_TIMEOUT")`；進入 `Faulted` 或 `Aborted` 後直接呼叫 `Resume()` / `Tick()` 必被拒絕，必須先 `Reset()` 才可重新 `Start()`。
3. **情境（雙層 SubMachine 結果分流與級聯）**：`PickHead` 進入 `PickDieSub` 後，當子狀態機因真空失敗抵達 `Stop("VacuumFail")`，父層自動沿 `"VacuumFail"` 出口進入異常處理；對父層下達 `Pause()` 或 `Abort()` 時，子狀態機在同一週期內同步切換狀態。
4. **情境（飛拍序號防呆與硬體 E-Stop 中斷）**：發起 `Arm(seq=2)` 後，若遲到的 `seq=1` 飛拍結果才 `Publish`，`WaitVisionResult` 必忽略舊結果繼續等待；在任意時刻從另一執行緒觸發 `TriggerInterrupt(EStop)`，下一個 Scan 週期開頭即跳過所有站別 `Tick()` 並將全站級聯切入 `Aborted`。
5. **情境（Source Generator 編譯期保護）**：修改 `.sm.json` 新增一個 `Step` 節點但未在對應 C# 類別實作 `On<Node>Tick`，執行 `dotnet build` 必產生編譯錯誤；補齊後零反射通過編譯且正常運作。
6. **情境（多窗格並排即時監控與設計編輯）**：啟動 `AvaloniaTStateMachine` 後預設三窗格並排顯示 `PizzaOrderMachine`、`AddressVerificationMachine`（第二層）與 `KitchenStation`（並跑站）；按 Start 後點 `Make a Call` 可即時看到三張圖節點同步高亮與互鎖流轉（含 `CollectAddress` 節點徽章顯示子步驟、`SaveOrder` 觸發 `KitchenStation` 烘烤）、Pause + Single-Step 可逐拍推進、切換 More Pizza / Address Valid / Confirm Order / Simulate Timeout / E-Stop 行為完全正確；切換至 Design Mode 可新增/拖拉節點、拉線、Undo/Redo 並儲存 `.sm.json`。

---

## 驗證閘門

每完成一個切片打勾前，以下指令於工作區根目錄執行皆須回傳 exit code `0`：

```bash
dotnet build AvaloniaTStateMachine.slnx --no-incremental -p:TreatWarningsAsErrors=true
dotnet test AvaloniaTStateMachine.slnx --no-build --verbosity normal
```
