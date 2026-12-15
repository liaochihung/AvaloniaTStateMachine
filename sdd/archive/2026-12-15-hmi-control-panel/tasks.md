# 實作任務清單（hmi-control-panel）

- [x] 新增 `HmiPage.ControlPanel` 預設頁與主控台遙測／掃描週期／最近事件投影（`MainViewModel` + `HmiSupervisoryTests`）
- [x] 實作單機 `ControlPanel` 主頁版面、底部掃描週期狀態列與移除分頁導覽列（`MainWindow.axaml`）
- [x] 接線隱藏工程入口（`Ctrl+Shift+M`、`Ctrl+Shift+D`、`Esc`、`--flow-monitor`、`--designer`）與 `ALERTS` 切換／頁面返回列（`MainWindow.axaml.cs` + `App.axaml.cs`）
- [x] 更新與補強 Headless UI 冒煙測試以驗證單機主控台預設啟動、工程入口隱藏與既有安全／全螢幕／Kiosk 行為（`HmiWindowSmokeTests`）

## 驗收條件

1. **情境：開機預設進入單機主控台（Control Panel）**
   - 應用程式啟動後預設頁為 `ControlPanel`，畫面上**沒有** `Flow & Control` / `Designer` / `Alarms` 分頁導覽列，也**不顯示**流程圖畫布、排版預設按鈕、左側樹狀清單或右側狀態摘要面板；`Workspace.IsPollingPaused` 為 `true`。
2. **情境：主控台即時反映工站狀態、互鎖與生產計數**
   - 主控台左側可即時看到 `PizzaOrder`（含內嵌 `AddressVerification` 子機台狀態）、`KitchenHandshake` + `IsOvenReady` 互鎖橋、`KitchenStation` 狀態與最近作業事件（`RecentActivity`）；右側可操作 `Make a Call`（含不可用原因顯示）、生產計數卡（`Orders Saved` / `Pizzas Baked` / `Last Receipt`）、模擬開關（`More Pizza` / `Address Valid` / `Confirm Order` / `Simulate Timeout` / `Speed`）與 `Inject Kitchen Fault`。
3. **情境：底部狀態列顯示掃描週期（Cycle Time）**
   - 視窗底部單行狀態列持續顯示 `LAST`、`AVG`、`MAX`、`TICKS`、`OVR`、`INT`；掃描尚未啟動時安全顯示 `0.00 ms` / `0` / `None`，不拋例外。
4. **情境：隱藏工程入口與 ALERTS 切換**
   - 主控台上看不到任何 `FlowMonitor` 或 `Designer` 按鈕；按下 `Ctrl+Shift+M` 可切換 `FlowMonitor ⇄ ControlPanel`（進入時恢復 `Workspace` 輪詢，離開時暫停）；按下 `Ctrl+Shift+D` 可切換 `Designer ⇄ ControlPanel`；點擊頂部 `ALERTS` 可切換 `Alarms ⇄ ControlPanel`；於子頁面按 `Esc` 或點擊返回按鈕可回到 `ControlPanel`；啟動參數 `--flow-monitor` / `--designer` 可直接開啟對應工程頁面。
5. **情境：既有控制列與安全／視窗功能不退化**
   - 頂部 `SystemControlBar` 的模式切換、運轉控制、Tooltip、Export Diagnostics、`ALERTS`、`Reset`、`E-STOP`、雙擊拖曳、`F11` 全螢幕與 `--kiosk` 均維持原有行為並通過測試。

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx
dotnet test AvaloniaTStateMachine.slnx
```
