# Proposal: `hmi-designer-and-fullscreen`

類型：**新功能**

## 為什麼做

1. **降低新手建立與管理流程圖的門檻**：目前範本 App 顯示的 3 張流程圖（`PizzaOrder`、`AddressVerification`、`KitchenStation`）皆在程式碼中靜態註冊，`Design` 模式僅提供 `Save JSON`，使用者無法直接從 UI 建立空白狀態機、從既有流程複製修改、刪除不要的文件或從磁碟 `.sm.json` 重新載入。
2. **明確隔離「現場監控」與「離線設計」**：目前 `FlowMonitor` 頁面在整機 `Standby` 時會解鎖 `Design` 模式，容易讓操作員混淆「監控執行中機台」與「離線編輯 `.sm.json`」。將 `Designer` 拆為獨立 HMI 分頁後，`FlowMonitor` 可恆定鎖定唯讀監控，設計工作區則專責離線設計與存檔。
3. **工業 HMI 全螢幕與無邊框主控列**：一般設備 HMI 需要移除作業系統原生標題列、由頂部主控列承載視窗控制並最大化可視範圍，同時支援一鍵／`F11`／`--kiosk` 進入隱藏系統工作列的全螢幕模式。

---

## 要改什麼

### A. `StateMachine.Avalonia` 設計模式文件生命週期（深模組，僅在 `EditorMode.Design` 啟用）

- **`GraphDocumentViewModel`**：
  - 新增 `CreateBlank(string name, string? graphNamespace = null)`：建立含預設 `Start` → `Stop` 兩個節點與連線的最小合法流程圖（通過 `GraphValidator`）。
  - 新增 `SourceFilePath`（`string?`）：記錄關聯的 `.sm.json` 檔案路徑；`SaveToFile(path)` / `LoadFromFile(path)` 成功後自動更新 `SourceFilePath`。
- **`StateMachineWorkspaceViewModel`**：
  - 新增公開 API 與對應 `RelayCommand`（皆檢查 `!IsReadOnlyMonitor && IsDesignMode`）：
    - `CreateNewDocument(string? name = null)`：自動產生唯一名稱（如 `NewMachine1`）、建立空白圖、註冊並於當前窗格開啟。
    - `CloneDocument(GraphDocumentViewModel? source = null, string? newName = null)`：以 `ToDefinition()` 深拷貝（不複製 `SourceFilePath`）、自動產生唯一名稱（如 `<Name>Copy1`）、註冊並開啟。
    - `RemoveDocument(GraphDocumentViewModel? document = null)`：僅於 `Documents.Count > 0` 且文件存在時移除，取消訂閱 `StructureChanged`、從 `_poller` 移除、關閉所有 Dock 窗格中對應的分頁，並更新 `ActiveDocument` 與 `MachineTree`。
    - `OpenDocumentFromFile(string path)`：反序列化 `.sm.json` 並建立／更新文件（記錄 `SourceFilePath`）；若檔案格式錯誤、驗證失敗或讀取失敗，保留原工作區狀態不崩潰並回報可讀失敗原因。
    - `ReloadDocumentFromFile(GraphDocumentViewModel? document = null)`：針對已有 `SourceFilePath` 的文件，從磁碟重新載入 `.sm.json` 覆蓋圖形（重置 Undo/Redo 堆疊，維持安全一致狀態）。
- **`StateMachineWorkspaceView.axaml` / `.cs`**：
  - 於 `Design` 模式工具列新增 `New`、`Clone`、`Open`、`Reload`、`Delete`、`Save` / `Save As` 按鈕；當 `IsReadOnlyMonitor == true` 時完全隱藏。

### B. `AvaloniaTStateMachine` HMI 分頁分離（Option 1）

- **`HmiPage`**：新增 `Designer`（`FlowMonitor` / `Designer` / `Alarms`）。
- **`MainViewModel`** 拆分兩個獨立工作區：
  - `Workspace`（`FlowMonitor` 頁）：恆為 `IsReadOnlyMonitor = true`、`EditorMode = EditorMode.Monitor`、`IsExecutionToolbarVisible = false`，專責即時監控（取代原本依 `Standby` 動態解鎖 `Design` 的行為）。
  - `DesignerWorkspace`（`Designer` 頁）：恆為 `IsReadOnlyMonitor = false`、`EditorMode = EditorMode.Design`、`IsExecutionToolbarVisible = false`、**不掛載 `ScanCoordinator`**，啟動時預載一份 3 台範本機器的定義複本供檢視、複製與另存，與線上運轉完全隔離。
  - 維持輪詢不變量：`Workspace.IsPollingPaused = SelectedPage != HmiPage.FlowMonitor`（切到 `Designer` 或 `Alarms` 均暫停即時監控輪詢）。
- **明確排除**：不實作執行期動態編譯 C# 或 `Running` 狀態熱抽換 `ScanCoordinator` 站別（保留作為未來停機重載 / 離線 Dry-Run 獨立提案）。

### C. `MainWindow` 無邊框主控列 + 全螢幕 Kiosk 模式

- **`MainWindow.axaml`**：
  - 啟用 Avalonia 內建無邊框標題列屬性（`ExtendClientAreaToDecorationsHint="True"`、`ExtendClientAreaChromeHints="NoChrome"`、`ExtendClientAreaTitleBarHeightHint="-1"`），並將根容器 `Padding` 綁定 `OffScreenMargin` 避免 Windows 最大化裁切。
  - 頂部整機主控列空白區域支援 `BeginMoveDrag` 拖拉與雙擊切換 `Maximized` / `Normal`；右側新增視窗控制按鈕（`Fullscreen`、`Minimize`、`Maximize/Restore`、`Close`）。
- **全螢幕與啟動參數**：
  - 支援 `F11` 切換 `WindowState.FullScreen`（隱藏 Windows 工作列 / Linux Panel）與進入前的視窗狀態；`App.axaml.cs` / `Program.cs` 支援 `--kiosk` 啟動參數直接以全螢幕啟動。

---

## 狀態與不變量

- **States**：
  - `HmiPage`: `FlowMonitor | Designer | Alarms`
  - `Workspace.EditorMode`: 恆為 `EditorMode.Monitor`（`IsReadOnlyMonitor == true`）
  - `DesignerWorkspace.EditorMode`: 恆為 `EditorMode.Design`（`IsReadOnlyMonitor == false`）
  - `MainWindow.WindowState`: `Normal | Minimized | Maximized | FullScreen`（記錄進入 `FullScreen` 前的恢復狀態 `_preFullScreenState`）
- **Commands / Events**：
  - 文件操作：`CreateNewDocument`、`CloneDocument`、`RemoveDocument`、`OpenDocumentFromFile`、`ReloadDocumentFromFile`、`SaveDocument`
  - 分頁切換：`SelectPageCommand(HmiPage)`
  - 視窗控制：`ToggleFullScreen`（按鈕 / `F11`）、`Minimize`、`ToggleMaximize`、`Close`
- **Illegal transitions**：
  - `IsReadOnlyMonitor == true` 時禁止任何文件建立／複製／刪除／重載或切換至 `EditorMode.Design`（直接 no-op / 拒絕）。
  - `DesignerWorkspace` 不得掛載線上 `ScanCoordinator`，任何設計編輯皆不得干擾線上掃描週期或改變執行中站別。
  - `SourceFilePath` 為空或檔案不存在時，`ReloadDocumentFromFile` 不得清空目前文件內容。
- **Invariants**：
  - 同一個 `StateMachineWorkspaceViewModel` 內 `Documents` 的 `Name` 恆為唯一（`StringComparison.Ordinal`）。
  - 移除文件後，所有 `Panes` 與 `DockLayout` 內不得殘留指向該文件的 `GraphDockDocument`，且無殘留事件訂閱（零記憶體洩漏）。
  - `SelectedPage != HmiPage.FlowMonitor` 時，`Workspace.IsPollingPaused` 恆為 `true`。
  - 離開 `FullScreen` 時恢復至進入前的視窗狀態（`Normal` 或 `Maximized`），不會卡死在無邊框全螢幕。
- **Idempotency**：
  - 重複呼叫 `RemoveDocument` 對已不存在的文件為安全 no-op（回傳 `false`）。
  - 重複呼叫 `ReloadDocumentFromFile` 對相同磁碟內容結果一致且不累積重複節點／連線。
  - `ShutdownAsync()` 同時安全釋放 `Workspace` 與 `DesignerWorkspace` 且保持冪等。
- **External boundaries**：
  - 磁碟 `.sm.json` 損毀、無效 JSON、權限不足或檔案遺失時，不拋未處理例外中斷 UI，維持既有文件狀態並回傳可讀錯誤訊息。
  - Headless 測試環境無原生檔案對話框或 OS 視窗管理員時，檔案選擇器安全降級不崩潰，視窗狀態切換邏輯仍可透過方法／屬性驗證。

---

## 影響範圍

- `src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`
- `src/StateMachine.Avalonia/ViewModels/StateMachineWorkspaceViewModel.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.cs`
- `AvaloniaTStateMachine/ViewModels/MainViewModel.cs`
- `AvaloniaTStateMachine/Views/MainWindow.axaml`
- `AvaloniaTStateMachine/Views/MainWindow.axaml.cs`
- `AvaloniaTStateMachine/App.axaml.cs`（與視需要 `AvaloniaTStateMachine/Program.cs`）
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewModelTests.cs`
- `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`
- `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs`
