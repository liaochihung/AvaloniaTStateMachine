# Tasks: `hmi-supervisory-shell`

- [x] **1. `StateMachine.Avalonia` 嵌入式唯讀監控與輪詢暫停原語**
  - 於 `StateMachineWorkspaceViewModel` 新增 `IsReadOnlyMonitor`（鎖定 `EditorMode.Monitor`）與 `IsPollingPaused`（暫停/恢復 `RuntimeSnapshotPoller`，恢復時立即套用最新快照；若於 `AttachCoordinator` 前已為 `true` 則暫緩啟動計時器）。
  - 於 `StateMachineWorkspaceView.axaml` 在 `IsReadOnlyMonitor == true` 時隱藏 Monitor/Design 切換列與直連 `ScanCoordinator` 的執行/E-Stop 按鈕（保留版面預設、Scan 遙測與中斷橫幅）。
  - 補齊 `WorkspaceViewModelTests` 與 `WorkspaceViewSmokeTests` 行為測試。

- [x] **2. `AvaloniaTStateMachine` 接入 `SupervisoryHost` 與整機生命週期控制**
  - 於 `AvaloniaTStateMachine.csproj` 加入 `StateMachine.Supervisory` 專案參考（維持 `StateMachine.Avalonia` 零依賴 `StateMachine.Supervisory`）。
  - 新增 `PizzaShopSimulation.EnqueueCall()`，並於 `MainViewModel` 封裝 `SupervisoryHost` 管理 `Start` / `Pause` / `Resume` / `StepOnce` / `Stop` / `Reset` / `TriggerEmergencyStop` / `SetMode`、`MakeCall` 互鎖與 `ShutdownAsync()` / `Shutdown()` 安全關閉。
  - 補齊整機模式切換、生命週期指令、拒絕回饋與 `MakeCall` 互鎖的行為測試。

- [x] **3. `MainViewModel` 警報中心投影與阻擋啟動互鎖**
  - 從 `SupervisorySnapshot` 投影 `ActiveAlarms`、`AlarmHistory`、`ActiveAlarmCount`。
  - 實作 `AcknowledgeAlarmCommand`、`AcknowledgeAllAlarmsCommand`、`ClearAlarmCommand` 與示範用 `RaiseWarningAlarmCommand` / `RaiseBlockingAlarmCommand`。
  - 補齊行為測試：阻擋警報（`Error`/`Critical`）存在時拒絕啟動與來電，Ack + Clear 排除後可正常恢復啟動。

- [x] **4. 診斷 JSON 匯出與分頁可見性聯動**
  - 新增 `HmiDiagnosticExporter.BuildJson(SupervisorySnapshot, PizzaShopTelemetrySnapshot, DateTimeOffset)` 輸出結構化診斷 JSON（含整機快照、Pizza Shop 遙測、各站 `TransitionRingBuffer` 歷程與警報紀錄）。
  - 於 `MainViewModel` 實作 `HmiPage`（`Production` / `FlowMonitor` / `Alarms`）與 `SelectedPage`，維持 `Workspace.IsPollingPaused == (SelectedPage != HmiPage.FlowMonitor)` 不變量。
  - 補齊 `HmiDiagnosticExporter` 與分頁可見性聯動單元／行為測試。

- [x] **5. `MainWindow` 分頁式設備 HMI 殼層與 Headless UI 冒煙測試**
  - 重構 `MainWindow.axaml` 與 `MainWindow.axaml.cs`：頂部整機主控列（狀態徽章、模式切換、生命週期指令、警報計數徽章、匯出診斷、`E-STOP`）、命令回饋列、分頁內容區（生產主頁 / 唯讀流程監控 / 警報中心）與 `StorageProvider` 存檔處理。
  - 補齊 Headless UI 冒煙測試驗證分頁切換、內嵌 Workspace 唯讀工具列隱藏與 E-Stop 顯示。

- [ ] **6. 更新路線圖狀態與全方案最終驗證**
  - 更新 `docs/improvement-roadmap.md` 中第二步進度狀態。
  - 執行完整建置與全測試閘門（含既有全部測試與公開 API 零洩漏檢查）。

---

## 驗收條件

1. **情境：唯讀監控鎖定**
   在 `StateMachineWorkspaceViewModel` 設定 `IsReadOnlyMonitor = true` 後，嘗試切回 `EditorMode.Design` 會被忽略且維持 `Monitor`；`StateMachineWorkspaceView` 畫面上隱藏 Monitor/Design 切換與直連 `ScanCoordinator` 的 Start/Pause/Resume/Step/Reset/E-Stop 按鈕，但仍保留版面切換、遙測與中斷橫幅。
2. **情境：隱藏分頁暫停輪詢與切回即時同步**
   當 `MainViewModel.SelectedPage` 停在 `Production` 或 `Alarms` 時，`Workspace.IsPollingPaused` 為 `true` 且 `RuntimeSnapshotPoller` 不觸發背景刷新；切回 `FlowMonitor` 時 `Workspace.IsPollingPaused` 轉為 `false` 並立即套用最新 `SystemRuntimeSnapshot` 高亮當前節點。
3. **情境：整機模式與阻擋警報互鎖**
   透過 `MainViewModel` 切換 `Auto`/`Manual`/`Maintenance` 僅於 `Standby` 成功，非 `Standby` 時保留原模式並於 `LastCommandFeedback` 顯示原因；若觸發 `RaiseBlockingAlarmCommand` 產生未清除之阻擋警報，執行 `StartCommand` 或 `MakeCallCommand` 皆被 `SupervisoryHost` 拒絕且不會偷啟動 `Coordinator`。
4. **情境：警報生命週期與復機**
   在警報中心對活動警報執行 Ack 與 Clear 後，阻擋警報解除，再次執行 `StartCommand` 與 `MakeCallCommand` 可正常啟動並完成訂單與烘烤流程；觸發 `E-STOP` 後整機進入 `EmergencyStopped`，需經 `ResetCommand` 復歸回 `Standby` 才可重新啟動。
5. **情境：一鍵匯出診斷 JSON**
   呼叫 `HmiDiagnosticExporter.BuildJson(...)` 產出的 JSON 可完整解析，且包含當前 `SystemState`、`SystemMode`、Pizza Shop 遙測（`OrdersSaved`、`PizzasBaked`）、各站狀態與轉換歷程（`History`），以及 `ActiveAlarms` / `AlarmHistory`。
6. **情境：Headless HMI 殼層與生命週期關閉**
   `MainWindow` 在 Avalonia Headless 環境下可正常啟動與切換三頁籤（`Production` / `FlowMonitor` / `Alarms`），觸發關閉時可乾淨停止計時器、停止 `ScanCoordinator` 並釋放 `SupervisoryHost` 不拋例外。

---

## 驗證閘門

```bash
/usr/bin/dotnet build AvaloniaTStateMachine.slnx --configuration Release --no-restore
/usr/bin/dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build
```

- 兩道指令均須回傳 **exit code 0**，Release 建置 **0 警告、0 錯誤**（含 `TreatWarningsAsErrors=true`），且全部測試（`Core` + `Supervisory` + `Avalonia`）全數通過、無失敗或略過。
