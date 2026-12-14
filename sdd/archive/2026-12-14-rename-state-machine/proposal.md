# Proposal: `rename-state-machine`

類型：**新功能**

## 為什麼做

1. **建立後無法改名**：`GraphDocumentViewModel.Name` 目前是 `required string { get; init; }`（`GraphDocumentViewModel.cs:32`），物件一經建立名字就永久固定，整個 codebase 沒有任何 rename 路徑（`grep -rn "Rename" src` 僅命中測試裡的 `CloneDocument(doc, "RenamedCopy")`）。
2. **UI 沒有命名入口**：`New` 按鈕不带参数（`StateMachineWorkspaceView.axaml:145` → `CreateNewDocument(null)`），一律自動產生 `NewMachine1/2/…`（`StateMachineWorkspaceViewModel.cs:612`、`UniqueName()` `:786`）；`Clone` 同理產生 `<Name>Copy1`。使用者只能靠名字編號辨認流程圖。
3. **左側機器樹只有「開啟」功能**：`TreeNodeTemplate`（`StateMachineWorkspaceView.axaml:22`）每列只有「開啟」與「並排開啟」兩個按鈕，沒有右鍵選單、沒有內聯編輯，設計模式下也無法從清單改名。
4. **現有唯一繞路方式太彆扭**：`Save As` → 手動改 `.sm.json` 的 `"name"` → `Open` 該檔 → 刪掉舊文件；而 `ReloadDocumentFromFile` 還會因「檔案內容的機器名稱與目前文件不符」直接擋下（`:743`）。

---

## 要改什麼

### A. `GraphDocumentViewModel`：名稱可變（不納入 per-document Undo）

- `Name` 由 `required { get; init; }` 改為可觀察屬性（`[ObservableProperty] private string _name = string.Empty;`）。
  - 保持**唯一建立入口**：`private GraphDocumentViewModel(...)`（`:327`）不開放，實際建立仍只經 `FromDefinition` / `CreateBlank` 設定名稱，故移除 `required` 不會產生「沒設名字」的漏洞。
- 新增兩個內部（`internal`）意圖級 API，**不新增公開轉傳層**：
  - `ApplyRename(string newName)`：**不呼叫 `PushUndo()`**。記錄 `oldName` → 設 `Name = newName` → 若自身含有暫態自參照 `SubMachineRef == oldName` 的節點一併更新為 `newName`（若 `SelectedNode` 受影響則 `OnPropertyChanged(nameof(SelectedNodeSubMachineRef))`）→ 呼叫 `RefreshDiagnostics()` → 觸發一次 `StructureChanged`。不做唯一性/識別字驗證（驗證屬工作區層，因為唯一性跨文件）。
  - `ApplySubMachineRename(string oldName, string newName)`：**不呼叫 `PushUndo()`**。若沒有節點引用 `oldName` 則直接回傳 `0`；否則一次更新所有 `SubMachineRef == oldName` 的節點（`NodeViewModel._subMachineRef` 是 `[ObservableProperty]`，畫布自動重繪），若 `SelectedNode` 在受影響節點內則 `OnPropertyChanged(nameof(SelectedNodeSubMachineRef))`，呼叫 `RefreshDiagnostics()` 並觸發一次 `StructureChanged`，回傳受影響節點數。
- `ReplaceGraph(definition)`（`:1133`，`Undo`/`Redo`/`ResetToDefinition`/`LoadFromJson` 共用）**不覆寫 `Name`**。原因：改名是工作區層級操作，若納入單文件 Undo 棧，會造成跨文件撞名、`GraphDockDocument.Title` 脫鉤、跨文件 `SubMachineRef` 斷鏈，以及 `LoadFromJson` 繞過工作區唯一性檢查的副作用。

### B. `StateMachineWorkspaceViewModel.RenameDocument`：唯一的新公開操作點

- 新增 `public bool RenameDocument(GraphDocumentViewModel? document, string? newName)`，並提供 `IRelayCommand<string?> RenameActiveDocumentCommand`（對齊既有的 `CloneActiveDocumentCommand`，操作 `ActiveDocument`；本 App 的 UI 走 code-behind，與既有 `Open`/`Delete`/`Save` 的做法一致）。
- 入口先清除既有錯誤（`DocumentOperationError = null;`），接著先對 `newName` 執行 `Trim()`（`var trimmed = newName?.Trim() ?? string.Empty;`）。
- 拒絕條件（一律回傳 `false`；除安全 no-op 外將原因寫入既有 `DocumentOperationError`，不拋例外）：
  - `document is null || !Documents.Contains(document)` → 安全 no-op，回傳 `false`。
  - `!CanEditDocuments`（`:126`，即 `IsReadOnlyMonitor` 或 Monitor 模式）。
  - `_coordinator is not null`：執行期快照是以 `document.Name` 對應（`RuntimeSnapshotPoller.cs:90` `_byName.TryGetValue(document.Name, …)`），改名會斷掉 runtime 綁定 → 直接禁止（現況 App 的 `DesignerWorkspace` 恆不掛 `ScanCoordinator`，故離線設計不受影響；此守衛保護的是掛了 coordinator 的宿主）。
  - `trimmed == document.Name`（以 `StringComparison.Ordinal` 比較）→ 安全 no-op，回傳 `false`、不寫錯誤（且入口已清空先前殘留的 `DocumentOperationError`）。
  - `trimmed` 未通過 `GraphValidator.IsValidIdentifier`（字母或底線開頭、其後字母數字底線、非保留字）。
  - `trimmed` 已被其他文件佔用（沿用 `StringComparison.Ordinal` 唯一性不變量）。
- 成功時的順序（使用 `_suppressTreeRebuild` flag 包在 `try/finally` 內，避免中間態重複觸發 `BuildTree()`）：
  1. 目標文件 `ApplyRename(trimmed)`（含自身暫態自參照節點）。
  2. 對**所有其他文件** `ApplySubMachineRename(oldName, trimmed)`（cascade，避免 SubMachine 連結斷掉、維持 `BuildTree()` 的巢狀父子關係）。
  3. 更新所有對應 `GraphDockDocument` 的 `Title` 與 `Id`（現為建構時定死：`GraphDockDocument.cs:26-27`；`WorkspaceDockFactory` 以 `ReferenceEquals(dockDoc.Document, document)` 查找、不依賴 `Id`，改 `Id` 風險低；若實作發現 Dock 內部不一致，會停下回報，不硬改）。
  4. `finally` 解除 `_suppressTreeRebuild` 後執行一次 `BuildTree()` + `SyncFromDockTree()`，並把焦點留在原分頁。

### C. 左側機器樹內聯改名（`TreeNodeTemplate`）

- `MachineTreeItemViewModel` 新增 `[ObservableProperty] bool _isEditing`、`[ObservableProperty] string _renameDraft = string.Empty`，以及 `BeginRename()`（以現名初始化草稿並設 `IsEditing = true`）與 `CancelRename()`（設 `IsEditing = false` 並還原 `RenameDraft = Name`）。
- `TreeNodeTemplate` 結構修正：**不可將 `TextBox` 放進 `<Button>` 內**（否則點擊 `TextBox`、按空白鍵或 Enter 會被外層 `Button` 攔截或觸發 `OpenTreeItemCommand`）：
  - 在 `Grid.Column="0"` 中，原本的 `<Button Classes="treeRow" ...>` 加上 `IsVisible="{Binding !IsEditing}"`。
  - 在 `Grid.Column="0"` 新增同層（sibling）的 `<TextBox>`（`IsVisible="{Binding IsEditing}"`、`Text="{Binding RenameDraft, Mode=TwoWay}"`），編輯時隱藏整個 `<Button>`、顯示 `<TextBox>`。
- `StateMachineWorkspaceView.cs` 在樹的 `ItemsControl` 上以路由事件集中處理（不在模板內逐一掛事件，避免每個模板執行個體各自訂閱）：
  - **進入編輯**：設計模式且非唯讀時，在列上**雙擊**（`DoubleTapped`）或焦點在列上按 **F2**（由 `e.Source` 往上找 `DataContext is MachineTreeItemViewModel`）→ 先取消樹上其他任何 `IsEditing = true` 的項目（確保全樹至多一列編輯中）→ 呼叫 `item.BeginRename()` → 透過 `Dispatcher.UIThread.Post(..., DispatcherPriority.Input)` 聚焦該列的 `TextBox` 並 `SelectAll()`。
  - **提交（Enter）**：先檢查 `item.IsEditing` 防重入 → 呼叫 `workspace.RenameDocument(item.Document, item.RenameDraft)`；成功或同名 no-op（`DocumentOperationError is null`）時結束編輯（`CancelRename()` / 隨 `BuildTree()` 重建）；若驗證失敗（`DocumentOperationError is not null`）則**保持編輯狀態**並維持 `TextBox` 焦點，錯誤沿用工具列既有的 `DocumentOperationErrorText`（`axaml:~205`）顯示。
  - **取消（Esc）**：先呼叫 `item.CancelRename()`（`IsEditing = false`）再移開焦點，避免後續觸發 `LostFocus` 時被誤當成提交。
  - **離焦（LostFocus）**：僅在 `item.IsEditing` 為 `true` 時處理；嘗試提交 `workspace.RenameDocument(item.Document, item.RenameDraft)`，**若提交失敗則自動 `item.CancelRename()` 還原原名**，避免畫面殘留未聚焦的編輯框。
  - **模式切換收尾**：`EditorMode` 切回 `Monitor` 或 `IsReadOnlyMonitor` 變為 `true` 時，自動取消任何進行中的編輯（並清除或避免誤提交）。
  - 編輯中按 Enter/Escape 須設 `e.Handled = true`，不得觸發該列開啟或其他工作區快捷鍵。

### 明確排除

- 不做 `.sm.json` 磁碟檔名的自動改名（`Save`/`Save As` 行為不變，檔名由選擇對話框決定）。
- 不做「執行中熱抽換站別名稱」：coordinator 掛載期間一律禁止改名。
- 不做改名的 per-document Undo/Redo（改名屬工作區層級操作，避免撞名、Dock 標題脫鉤與跨文件斷鏈；欲還原直接改回原名）。
- 不改變數/節點 ID 的 rename（節點改名不在此案）。

---

## 狀態與不變量

- **States**：`MachineTreeItemViewModel`：`Displaying | Editing`（僅 Design 且非唯讀可進入 `Editing`，全樹至多一列處於 `Editing`，切至 Monitor 自動退出）。
- **Commands / Events**：`RenameDocument(document, newName)`（與 `RenameActiveDocumentCommand`；UI 由雙擊/F2 → Enter/LostFocus 觸發）、`StructureChanged`（改名後驅動單次 `BuildTree()`，既有 `:1174`）。
- **Illegal transitions**：
  - `IsReadOnlyMonitor` 或 Monitor 模式 → 不得進入 `Editing`、不得改名。
  - 已掛載 `ScanCoordinator`（`_coordinator != null`）→ 不得改名。
  - 名字不合法或重複 → 不產生任何狀態變更（名稱、節點、Dock、樹全部維持原樣）。
- **Invariants**：
  - `Documents` 內 `Name` 恆唯一（`StringComparison.Ordinal`）。
  - 改名後任何文件的 `SubMachineRef` 不得仍指向舊名。
  - 開啟中的 `GraphDockDocument.Title` 恆等於其 `Document.Name`。
  - 改名不寫入 per-document Undo 棧，且 `ReplaceGraph` 不覆寫 `Name`（既有的圖形 Undo/Redo 不會意外改回舊名）。
  - 全樹至多一列處於 `Editing`，切至 Monitor 自動退出。
- **Idempotency**：`RenameDocument(doc, 同名)` 回傳 `false` 且為安全 no-op；對 `null` 或已移除的文件改名為安全 no-op；`Enter` / `LostFocus` 重入不重複執行改名。
- **External boundaries**：草稿含前後空白 → `Trim()` 後才進行同名比對與驗證；輸入空白字元/連字號/點 → 以可讀訊息拒絕；`LostFocus` 提交失敗時自動取消編輯並還原原名，不留下失去焦點的輸入框。

---

## 影響範圍

- `src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`（`Name` 可觀察、`ApplyRename`、`ApplySubMachineRename`、`ReplaceGraph` 保留既有 `Name`）
- `src/StateMachine.Avalonia/ViewModels/StateMachineWorkspaceViewModel.cs`（`RenameDocument` + 守衛 + cascade + dock/tree 更新）
- `src/StateMachine.Avalonia/ViewModels/MachineTreeItemViewModel.cs`（`IsEditing` / `RenameDraft` / `BeginRename` / `CancelRename`）
- `src/StateMachine.Avalonia/Docking/GraphDockDocument.cs`（`Title` / `Id` 可更新）
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`（`TreeNodeTemplate` 隱藏列按鈕並顯示同層內聯 `TextBox`）
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.cs`（雙擊 / F2 / Enter / Esc / LostFocus 與模式切換收尾）
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewModelTests.cs`（改名行為、cascade、Undo 隔離、守衛）
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewSmokeTests.cs`（樹列內聯改名 UI 流程）
