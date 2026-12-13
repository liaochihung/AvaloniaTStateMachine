# Proposal: `hmi-ui-polish`

- **類型**：新功能
- **分支**：`feat/hmi-ui-polish`
- **階段**：階段 A — HMI 視覺與互動打磨 ＋ `FaultPolicy` 跨站故障聯動示範

---

## 為什麼做

目前 `AvaloniaTStateMachine` 已完成 `SupervisoryHost` 與分頁式 HMI 骨架，但仍有四個明顯影響現場體感與展示效果的缺口：
1. 頂部模式按鈕（`Auto` / `Manual` / `Maintenance`）與分頁按鈕（`Production` / `Flow Monitor` / `Alarms`）沒有選中態高亮，無法一眼看出目前所在模式與分頁。
2. 系統狀態徽章與 `ALERTS` 徽章缺乏語意著色（正常運行／暫停／故障急停／活動警報）。
3. `Production` 頁目前僅有一條貼在底部的控制列，缺少工業 HMI 常見的 KPI 卡片總覽與站別狀態面板。
4. 缺少從 HMI 觸發真實站別 Fault 的示範入口，無法現場展示 `SupervisoryHost` 的 `FaultPolicy.AbortOtherStations` 跨站聯動。

本提案嚴格維持 **`StateMachine.Core`、`StateMachine.Supervisory`、`StateMachine.Avalonia` 零修改**，僅在 `AvaloniaTStateMachine` 應用層完成打磨。

---

## 要改什麼

### 1. 站別故障注入示範（`PizzaShopContracts.cs` / `PizzaShopSimulation.cs` / `KitchenStationMachine.cs`）
- [PizzaShopContracts.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Simulation/PizzaShopContracts.cs)：
  - `ShopCommand` 新增 `InjectKitchenFault`；`IShopControlStatus` / `ShopControlInterlock` 新增 `bool KitchenFaultRequested`。
- [PizzaShopSimulation.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Simulation/PizzaShopSimulation.cs)：
  - 新增 `public void InjectKitchenFault()`（將 `ShopCommand.InjectKitchenFault` 入隊，於 Scan Thread `DrainCommands` 套用）。
  - 於 `HandleReset()` 自動清除 `_shopControl.KitchenFaultRequested = false`（並丟棄未處理的殘留 `InjectKitchenFault` 命令），確保復機後不會立即重複觸發 Fault。
- [KitchenStationMachine.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Machines/KitchenStationMachine.cs)：
  - 於 `WaitOrder` 與 `BakePizza` 偵測到 `_shopStatus.KitchenFaultRequested` 時，回傳 `StepOutcome.Fault("OVEN_OVERHEAT", "Kitchen oven over-temperature fault detected.")`。
  - 觸發後由 `SupervisoryHost` 的 `FaultPolicy.AbortOtherStations` 自動將 `SystemState` 切入 `Faulted`、級聯 `Abort` `PizzaOrder`，並升起對應警報。

### 2. `MainViewModel` 狀態與站別摘要投影（不改變既有命令 `CanExecute`）
- 在 [MainViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/ViewModels/MainViewModel.cs) 新增：
  - **模式選中旗標**：`IsAutoMode`、`IsManualMode`、`IsMaintenanceMode`（於 `SystemMode` 變更時自動通知）。
  - **語意狀態旗標**：`IsSystemRunning`（`Running`）、`IsSystemPaused`（`Paused`）、`IsSystemFaultOrEStop`（`Faulted` 或 `EmergencyStopped`），於 `SystemState` 變更時自動通知。
  - **站別與產線摘要投影**（於 `RefreshTelemetry()` 更新）：`PizzaOrderStatusText`（含狀態與當前節點）、`KitchenStatusText`（含狀態與當前節點）、`LastBakedReceiptText`（無回執時顯示預設字串 `"None yet"`）。
  - **故障注入指令**：`InjectKitchenFaultCommand`（僅當 `SystemState == SystemState.Running` 時呼叫 `Simulation.InjectKitchenFault()`，否則寫入明確 `LastCommandFeedback`）。
- **重要設計約束**：不改變既有 `SetModeCommand`、`StepOnceCommand`、`StartCommand` 等指令的 `CanExecute`，確保所有「由 `SupervisoryHost` 授權並回傳明確拒絕回饋」的行為維持不變。

### 3. `MainWindow.axaml` 工業級 HMI 視覺打磨
- **頂部主控列**：
  - `Auto` / `Manual` / `Maintenance` 模式按鈕與 `Production` / `Flow Monitor` / `Alarms` 分頁按鈕透過 `Classes.active="{Binding ...}"` 高亮目前選中項目。
  - `SystemState` 徽章依 `IsSystemRunning` / `IsSystemPaused` / `IsSystemFaultOrEStop` 套用語意樣式（綠 / 琥珀 / 紅）。
  - `ALERTS` 徽章於 `HasActiveAlarms` 為 `true` 時套用告警強調色。
- **`Production` 頁改版為卡片式儀表總覽**（保留所有既有 `AutomationProperties.Name` 以維持既有測試相容）：
  - **頂部 4 張 KPI 卡片**：`ORDERS SAVED`、`PIZZAS BAKED`、`KITCHEN HANDSHAKE`、`SYSTEM STATE & MODE`。
  - **下方左右雙欄卡片**：
    - 左欄「站別即時狀態卡」：顯示 `PizzaOrderStatusText`、`KitchenStatusText`、`LastBakedReceiptText` 與一鍵「Open Flow Monitor」按鈕（綁定 `SelectPageCommand` + `FlowMonitor`）。
    - 右欄「操作員模擬控制卡」：收納 `Make a Call` 主按鈕、`More Pizza` / `Address Valid` / `Confirm Order` / `Simulate Timeout` 開關、`Speed` 下拉選單與 `Inject Kitchen Fault` 按鈕。

---

## 狀態與不變量

- **States**：
  - 既有 `SystemState`、`SystemMode`、`HmiPage` 不變；新增純投影布林旗標（`IsAutoMode` / `IsManualMode` / `IsMaintenanceMode`、`IsSystemRunning` / `IsSystemPaused` / `IsSystemFaultOrEStop`）。
- **Commands / Events**：
  - 新增 `InjectKitchenFaultCommand` → `PizzaShopSimulation.InjectKitchenFault()` → `KitchenStationMachine` 回傳 `StepOutcome.Fault("OVEN_OVERHEAT", ...)` → `ControlPlaneBridge` 上報 `SupervisoryHost` 觸發 `FaultPolicy.AbortOtherStations`。
- **Illegal transitions**：
  - 非 `Running` 狀態下呼叫 `InjectKitchenFaultCommand` 不得向 `Simulation` 寫入故障旗標，僅更新 `LastCommandFeedback`。
  - 不繞過 `SupervisoryHost` 在 UI 層新增重複的 `CanExecute` 阻擋既有生命週期與模式按鈕。
- **Invariants**：
  - `StateMachine.Core`、`StateMachine.Supervisory`、`StateMachine.Avalonia` 維持零修改。
  - `HandleReset()` 執行後 `_shopControl.KitchenFaultRequested` 恆為 `false`，確保復歸回 `Standby` 並重新 `Start` 時不會立刻重演上一次的故障。
  - 頂部模式選中態永遠滿足 `IsAutoMode ^ IsManualMode ^ IsMaintenanceMode` 與 `SystemMode` 一致。
- **Idempotency**：
  - `RefreshTelemetry()` 重複呼叫僅同步最新投影值無副作用；`Running` 中重複觸發 `InjectKitchenFault` 僅維持故障旗標待下個 Scan 週期消費。
- **External boundaries**：
  - 若 `Coordinator` 尚未跑出第一份快照（`CurrentSnapshot` 為 null），`PizzaOrderStatusText` / `KitchenStatusText` 安全退回讀取 `Simulation.PizzaOrder.State` / `KitchenStation.State` 而不發生 `NullReferenceException`。

---

## 影響範圍

### 修改檔案
- `AvaloniaTStateMachine/Simulation/PizzaShopContracts.cs`
- `AvaloniaTStateMachine/Simulation/PizzaShopSimulation.cs`
- `AvaloniaTStateMachine/Machines/KitchenStationMachine.cs`
- `AvaloniaTStateMachine/ViewModels/MainViewModel.cs`
- `AvaloniaTStateMachine/Views/MainWindow.axaml`
- `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`
- `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs`
- `docs/improvement-roadmap.md`
