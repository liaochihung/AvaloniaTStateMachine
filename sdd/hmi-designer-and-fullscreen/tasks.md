# Tasks: `hmi-designer-and-fullscreen`

- [x] **切片 1：`GraphDocumentViewModel` 空白範本、`SourceFilePath` 與 `StateMachineWorkspaceViewModel` 文件生命週期（New / Clone / Remove / Open / Reload）**
  - 於 `GraphDocumentViewModel` 新增 `CreateBlank(string name, string? graphNamespace = null)`（預設 `Start` → `Stop` 最小合法圖）與 `SourceFilePath`（隨 `SaveToFile` / `LoadFromFile` 更新）。
  - 於 `StateMachineWorkspaceViewModel` 實作 `CreateNewDocument`、`CloneDocument`、`RemoveDocument`、`OpenDocumentFromFile`、`ReloadDocumentFromFile` 與對應 `RelayCommand`（嚴格守衛 `!IsReadOnlyMonitor && IsDesignMode`）。
  - 於 `tests/StateMachine.Avalonia.Tests/WorkspaceViewModelTests.cs` 補齊行為測試：唯一命名、深拷貝（不複製 `SourceFilePath`）、移除清理所有 Dock 窗格與事件訂閱、原檔重載重置 Undo/Redo、壞檔／缺檔保護、唯讀監控下拒絕操作。

- [ ] **切片 2：`StateMachineWorkspaceView` 設計模式文件工具列（New / Clone / Open / Reload / Delete / Save）**
  - 於 `StateMachineWorkspaceView.axaml` 與 `StateMachineWorkspaceView.cs` 的 `Design` 模式工具列綁定 `New`、`Clone`、`Open`、`Reload`、`Delete`、`Save` / `Save As` 按鈕與 `StorageProvider` 開檔／存檔對話框，`IsReadOnlyMonitor` 下完整隱藏。
  - 補齊 Headless UI 測試驗證工具列可見性與基本按鈕互動不崩潰。

- [ ] **切片 3：`MainViewModel` 拆分 `FlowMonitor`（恆唯讀監控）與 `Designer`（離線設計）分頁**
  - `HmiPage` 新增 `Designer`；`MainViewModel` 建立獨立的 `DesignerWorkspace`（`IsReadOnlyMonitor = false`、`EditorMode = EditorMode.Design`、`IsExecutionToolbarVisible = false`、預載 3 台範本定義複本、不掛載 `ScanCoordinator`），並於 `ShutdownAsync()` 一併釋放。
  - 將 `Workspace` 鎖定為恆唯讀監控（`IsReadOnlyMonitor = true`、`EditorMode = EditorMode.Monitor`），維持 `Workspace.IsPollingPaused = SelectedPage != HmiPage.FlowMonitor` 不變量。
  - 更新 `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`（包含將原 `Workspace_LocksToMonitorWhenNotStandby_AndUnlocksInStandby` 調整為驗證雙工作區隔離與輪詢暫停行為）。

- [ ] **切片 4：`MainWindow` 無邊框自訂主控列、視窗控制按鈕、`F11` 全螢幕切換與 `--kiosk` 啟動**
  - 於 `MainWindow.axaml` 啟用 `ExtendClientAreaToDecorationsHint="True"`、`ExtendClientAreaChromeHints="NoChrome"`、`ExtendClientAreaTitleBarHeightHint="-1"` 與根容器 `OffScreenMargin` 內距綁定。
  - 於 `MainWindow.axaml.cs` 實作主控列拖拉（`BeginMoveDrag`）、雙擊切換 `Maximized` / `Normal`、右側 `Fullscreen / Minimize / Maximize / Close` 按鈕、`F11` 全螢幕切換（還原進入前視窗狀態 `_preFullScreenState`）與 `App.axaml.cs` / `Program.cs` `--kiosk` 啟動支援。
  - 於 `MainWindow.axaml` 補上 `Designer` 分頁導覽按鈕與內容區；更新 `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs` 驗證分頁切換（含 `Designer`）與全螢幕狀態切換。

- [ ] **切片 5：全專案建置與完整測試回歸驗證**
  - 執行下方所有驗證閘門指令並確認 0 warnings、全數測試通過。

---

## 驗收條件

1. **情境：新手在 `Designer` 分頁建立與複製流程圖**
   - 切到 `Designer` 分頁時可看到 `Design` 模式文件工具列（`New / Clone / Open / Reload / Delete / Save`）。
   - 點擊 `New` 會產生唯一名稱（如 `NewMachine1`）且含 `Start` → `Stop` 的空白合法圖；對既有流程點擊 `Clone` 會產生獨立副本（如 `PizzaOrderCopy1`），修改副本不影響線上 `FlowMonitor` 運作。
2. **情境：刪除與從磁碟開啟／重載 `.sm.json`**
   - 刪除文件後，該文件從 `MachineTree` 與所有 Dock 窗格中移除，無殘留分頁或例外。
   - 開啟 `.sm.json` 後修改磁碟檔案並執行 `Reload`，畫布更新為磁碟最新內容並清空舊的 Undo/Redo 紀錄；若磁碟檔案損毀或遺失，畫布保持原狀態不崩潰並提示可讀錯誤訊息。
3. **情境：`FlowMonitor` 與 `Designer` 徹底隔離**
   - `FlowMonitor` 分頁永遠鎖定 `IsReadOnlyMonitor = true`（無 `Design` 切換與檔案修改按鈕），切離 `FlowMonitor`（進入 `Designer` 或 `Alarms`）時 `Workspace.IsPollingPaused` 變為 `true`，切回後恢復。
4. **情境：無邊框自訂主控列與 `F11` / `--kiosk` 全螢幕**
   - 視窗移除 OS 原生標題列並由頂部整機主控列承載拖拉、雙擊最大化與右側 `Fullscreen / Minimize / Maximize / Close` 控制。
   - 按 `F11` 或點擊 `Fullscreen` 可進入 `WindowState.FullScreen`（覆蓋工作列），再次切換可還原進入前的 `Normal` 或 `Maximized` 狀態；帶 `--kiosk` 啟動時直接進入全螢幕。

---

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx -warnaserror
dotnet test AvaloniaTStateMachine.slnx --no-build
```
