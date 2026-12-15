# HMI 單機主控台與工程視圖隱藏（hmi-control-panel）

類型：**新功能**（單機 HMI 主控台與工程視圖隱藏）

## 為什麼做

- 目前應用程式啟動後預設進入 `Flow & Control` 流程圖頁，畫面包含頂部分頁導覽列（`Flow & Control` / `Designer` / `Alarms`）、流程圖排版按鈕、左側樹狀機台清單、右側狀態摘要面板與畫布，偏重工程除錯視角，而非現場操作員使用的單機設備 HMI。
- 實務上單機設備開機應直接進入機器專屬的「主控台（Control Panel）」畫面（本範例為 Pizza Store 機台控制面板）：
  - 移除分頁導覽列，保留頂部整機主控列（系統狀態、模式切換、Start / Pause / Resume / Step / Stop、Export Diagnostics、ALERTS、Reset、E-STOP、視窗控制）。
  - 在主控台左側顯示工站運作示意、互鎖／交接狀態與最近作業事件，右側保留 Demo 操作員按鈕（`Make a Call`）、生產計數與模擬開關／故障注入。
  - 將掃描週期（Cycle Time：`LAST` / `AVG` / `MAX`、`TICKS`、`OVR`、`INT`）移至視窗底部單行狀態列。
  - 將 `FlowMonitor` 與 `Designer` 完全隱藏於快捷鍵與啟動參數後方，平常不在操作介面露出工程入口。

## 要改什麼

### 公開介面與模組邊界（深模組設計，不新增轉傳層）

- **`HmiPage` 列舉與 `MainViewModel.SelectedPage`**：
  - 新增 `HmiPage.ControlPanel` 並設為 `MainViewModel.SelectedPage` 預設值；既有 `FlowMonitor`、`Designer`、`Alarms` 保留。
- **`MainViewModel`**（維持既有 `SupervisoryHost` 授權與遙測快照邊界，不引入轉傳層）：
  - 新增 `IsControlPanelPage` 與 `ToggleAlarmsPageCommand`（於 `Alarms ⇄ ControlPanel` 切換）。
  - 於 `RefreshTelemetry()` 直接從 `SupervisoryHost.CurrentSnapshot`、`Simulation.CurrentTelemetry` 及 `Simulation.Coordinator.CurrentSnapshot` 投影以下唯讀狀態：
    - 工站示意狀態：`PizzaOrder`、`AddressVerification` 子機台（是否活動與當前節點／狀態）、`KitchenStation` 之運行狀態／當前節點／停留時間／故障碼，以及 `KitchenHandshakeState` 與 `IsOvenReady` 互鎖狀態。
    - 精簡最近作業事件清單（`RecentActivity`）：自各站快照 `History` 合併並依時間排序取最新 8 筆，來源歷程未變更時不重建集合。
    - 底部狀態列掃描週期指標：`LastScanTimeText`、`AvgScanTimeText`、`MaxScanTimeText`、`TickCountText`、`OverrunCountText`、`HasScanOverruns`、`ActiveInterruptText`。
- **`MainWindow.axaml`**：
  - **保留** Row 0 `SystemControlBar` 所有既有控制項（整機狀態徽章、模式、運轉控制、Export Diagnostics、`ALERTS`、Reset、E-STOP、視窗控制）；將 `ALERTS` 按鈕改綁定 `ToggleAlarmsPageCommand`。
  - **移除**原本 Row 2 的分頁導覽列（`Flow & Control` / `Designer` / `Alarms`）與右側 KPI 列。
  - **新增**預設顯示的 `ControlPanel` 主控頁：
    - 左側（約 65%）：機台工站示意區（Order Intake `PizzaOrder` + 內嵌 `AddressVerification` 子機台徽章 → 中央 `KitchenHandshake` / `OvenReady` 互鎖橋 → Kitchen Oven `KitchenStation`）＋ 下方精簡最近作業事件條（`RecentActivity`）。
    - 右側（約 35%）：主作業按鈕 `Make a Call`（含不可用原因說明）、生產計數卡（`Orders Saved`、`Pizzas Baked`、`Last Receipt`）、製程／模擬條件（`More Pizza`、`Address Valid`、`Confirm Order`、`Simulate Timeout`、`Speed`）與 `Inject Kitchen Fault`。
  - **`Alarms` / `FlowMonitor` / `Designer` 頁面**：於各頁頂部加入精簡返回列（顯示目前頁面名稱與「返回主控台」按鈕）；在 `ControlPanel` 頁面不顯示任何 `FlowMonitor` 或 `Designer` 按鈕。
  - **底部 HMI 狀態列**：新增單行 Status Bar 顯示掃描週期（`LAST` / `AVG` / `MAX`、`TICKS`、`OVR`、`INT`）。
- **隱藏工程入口（`MainWindow.axaml.cs` + `App.axaml.cs`）**：
  - `Ctrl+Shift+M`：切換 `FlowMonitor ⇄ ControlPanel`。
  - `Ctrl+Shift+D`：切換 `Designer ⇄ ControlPanel`。
  - `Escape`：於 `Alarms` / `FlowMonitor` / `Designer` 且按鍵事件未被子控制項處理時返回 `ControlPanel`。
  - `App.CreateMainWindow` 支援選用啟動參數 `--flow-monitor` 與 `--designer`（忽略大小寫，與既有 `--kiosk` 相容）。

## 狀態與不變量

- **States**：`HmiPage = { ControlPanel, FlowMonitor, Designer, Alarms }`；整機控制狀態與模式仍完全由 `SupervisoryHost`（`SystemState`、`SystemMode`）主控。
- **Commands / Events**：`SelectPageCommand`、`ToggleAlarmsPageCommand`、快捷鍵 `Ctrl+Shift+M` / `Ctrl+Shift+D` / `Esc`、啟動參數 `--kiosk` / `--flow-monitor` / `--designer`。
- **Illegal transitions**：無禁止的頁面轉換；所有機台運轉／模式／E-STOP 互鎖維持由 `SupervisoryHost` 授權，HMI 不得繞過。
- **Invariants**：
  - `Workspace.IsPollingPaused == (SelectedPage != HmiPage.FlowMonitor)` 恆成立（啟動於 `ControlPanel` 時流程圖畫布輪詢預設暫停，僅在開啟 `FlowMonitor` 時啟動）。
  - 預設啟動不顯示任何 `FlowMonitor` 或 `Designer` 導覽按鈕、流程圖樹狀清單、排版預設鈕與右側狀態摘要面板。
  - `DesignerWorkspace` 與線上 `Workspace` / `ScanCoordinator` 維持完全隔離。
- **Idempotency**：重複切換至同一 `HmiPage` 為 no-op；重複 `RefreshTelemetry()` 在快照未變時不重建 `RecentActivity` 與警報集合。
- **External boundaries**：`Coordinator.CurrentSnapshot` 為 `null`（掃描尚未啟動前）時，工站狀態與掃描週期安全退回 `Idle` / `0.00 ms` / `None`，不拋例外。

## 影響範圍

- 修改：
  - `AvaloniaTStateMachine/ViewModels/MainViewModel.cs`
  - `AvaloniaTStateMachine/Views/MainWindow.axaml`
  - `AvaloniaTStateMachine/Views/MainWindow.axaml.cs`
  - `AvaloniaTStateMachine/App.axaml.cs`
  - `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`
  - `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs`
- 不修改 `StateMachine.Core`、`StateMachine.Supervisory`、`StateMachine.Avalonia` 函式庫內部（維持既有 `StateMachineWorkspaceView` 供工程模式使用）。
