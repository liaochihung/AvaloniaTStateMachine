# Tasks: `rename-state-machine`

- [x] **切片 1：`GraphDocumentViewModel` 名稱可變 + 內部改名/cascade API（不納入 Undo）**
  - 將 `Name` 從 `required { get; init; }` 改為 `[ObservableProperty]`；確認 `ReplaceGraph(definition)` **不**覆寫 `Name`。
  - 新增 `internal ApplyRename(string newName)`（不推 undo、含自身暫態自參照更新、通知受影響的 `SelectedNodeSubMachineRef`、`RefreshDiagnostics()`、一次 `StructureChanged`）與 `internal int ApplySubMachineRename(string oldName, string newName)`（不推 undo、無引用直接回傳 `0`、通知受影響的 `SelectedNodeSubMachineRef`、`RefreshDiagnostics()`、一次 `StructureChanged`）。
  - 行為測試：改名後 `ToDefinition().Name` / `ToJson()` 的 `name` 欄位為新名；`ApplyRename` 與 `ApplySubMachineRename` 均不推 undo；先改名再對既有圖形編輯按 `Undo` 不會把 `Name` 還原為舊名；`ApplySubMachineRename` 更新全部引用節點並通知 `SelectedNodeSubMachineRef`。

- [x] **切片 2：`StateMachineWorkspaceViewModel.RenameDocument`（守衛 + cascade + Dock/Tree 同步）**
  - 實作 `RenameDocument(GraphDocumentViewModel?, string?)` 與 `RenameActiveDocumentCommand`：入口先清空 `DocumentOperationError`、`Trim()` 後判斷同名 no-op；拒絕 `null`/未註冊文件、唯讀/Monitor、已掛載 `ScanCoordinator`、非合法識別字、名稱重複；錯誤寫入 `DocumentOperationError`。
  - 成功路徑（`_suppressTreeRebuild` 保護）：目標文件改名 → 其他文件 `SubMachineRef` cascade → 更新所有 `GraphDockDocument.Title`/`Id` → 單次 `BuildTree()`/`SyncFromDockTree()` → 維持原分頁焦點。
  - 行為測試：樹與 `Documents` 名稱同步、`SubMachineRef` 無殘留舊名（含自參照）、巢狀父子樹在改名後仍正確、`GraphDockDocument.Title`/`Id` 同步、前後空白正常 `Trim`、各守衛回傳 `false` 且圖形未被改動、改名後 `SaveToFile` 內容為新名。

- [x] **切片 3：左側機器樹內聯改名（雙擊 / F2 → Enter 提交、Esc/失焦保護）**
  - `MachineTreeItemViewModel` 新增 `IsEditing` / `RenameDraft` / `BeginRename()` / `CancelRename()`；`TreeNodeTemplate` 在編輯時隱藏整顆列 `<Button>`，改以 `Grid.Column="0"` 的 sibling `<TextBox>` 顯示。
  - `StateMachineWorkspaceView.cs` 以樹 `ItemsControl` 上的路由事件集中處理：雙擊/F2 進入編輯（單列互斥、以 `Dispatcher.UIThread.Post(..., DispatcherPriority.Input)` 聚焦並 `SelectAll()`）、Enter 提交（失敗維持編輯並顯示 `DocumentOperationError`）、Esc 先退編輯再移焦防重入、LostFocus 提交失敗時自動 `CancelRename()` 還原、切至 Monitor 模式自動取消編輯；編輯中不得觸發該列的開啟命令。
  - Headless UI 測試：雙擊/F2 進入編輯 → 輸入新名 → Enter 生效；非法名 Enter 後仍保持編輯；非法名 LostFocus 自動取消且不殘留輸入框；Esc 不改變名稱；Monitor/唯讀模式雙擊不進入編輯。

- [x] **切片 4：全專案建置與完整測試回歸驗證**
  - 執行下方所有驗證閘門指令並確認 0 warnings、全數測試通過。

---

## 驗收條件

1. **情境：設計模式下從左側清單改名**
   - 在 `Designer` 分頁雙擊左側清單的 `NewMachine1`（或焦點在列上按 `F2`）→ 該列變成輸入框並帶入且全選現名；輸入 `PizzaPrep` 按 Enter 後，清單列名與畫布分頁標題立即變為 `PizzaPrep`。
   - 輸入含空格的名字（如 `Pizza Prep`）按 Enter：仍維持編輯狀態、不改任何狀態，並在工具列看到「不是合法的狀態機識別字」訊息；按 Esc 則回復原名並結束編輯；若在非法名稱狀態下直接失焦（點擊畫布其他處），會自動取消編輯並還原原名，不殘留未聚焦輸入框。
2. **情境：改名不會斷掉 SubMachine 連結**
   - 把 `KitchenStation` 改名為 `KitchenPrep` 後，`PizzaOrder` 中原本 `SubMachineRef = KitchenStation` 的節點自動指向 `KitchenPrep`，左側清單的巢狀父子結構不變，節點仍可「並排開啟」子流程。
3. **情境：改名不污染既有圖形 Undo 且維持不變量**
   - 先對畫布節點做編輯，再把 `KitchenStation` 改名為 `KitchenPrep`，接著在畫布按 `Ctrl+Z`：節點編輯會正常還原，但文件名稱維持 `KitchenPrep`、畫布分頁標題與左側清單保持一致，不會與其他同名文件衝突。
4. **情境：監控/執行中不可改名**
   - `FlowMonitor` 分頁（`IsReadOnlyMonitor = true`）雙擊清單列不會進入編輯；若工作區已 `AttachCoordinator(...)`，`RenameDocument` 回傳 `false` 並提示需先停止或改用離線 Designer。

---

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx -warnaserror
dotnet test AvaloniaTStateMachine.slnx --no-build
```
