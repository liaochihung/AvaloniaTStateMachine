# Tasks: `hmi-ui-polish`

- [x] **1. 故障注入示範與 `MainViewModel` 狀態／站別摘要投影**
  - 於 `PizzaShopContracts.cs`、`PizzaShopSimulation.cs` 與 `KitchenStationMachine.cs` 實作 `InjectKitchenFault()`，於 `WaitOrder`/`BakePizza` 回傳 `StepOutcome.Fault("OVEN_OVERHEAT", ...)`，並於 `HandleReset()` 清除 `KitchenFaultRequested`。
  - 於 `MainViewModel.cs` 新增 `IsAutoMode` / `IsManualMode` / `IsMaintenanceMode`、`IsSystemRunning` / `IsSystemPaused` / `IsSystemFaultOrEStop`、`PizzaOrderStatusText` / `KitchenStatusText` / `LastBakedReceiptText` 與 `InjectKitchenFaultCommand`（僅於 `Running` 生效，否則寫入 `LastCommandFeedback`）。
  - 於 `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs` 補齊行為測試：驗證模式／語意狀態旗標同步、站別摘要更新、非 `Running` 拒絕 `InjectKitchenFault`，以及 `Running` 中注入故障後 `SupervisoryHost` 切入 `Faulted`、級聯 `Abort` `PizzaOrder`、升起阻擋警報，經 `Ack + Reset` 復歸後可正常再啟動。
  - **驗證指令**：
    `/usr/bin/dotnet build AvaloniaTStateMachine.slnx --configuration Release --no-restore && /usr/bin/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --configuration Release --no-build --filter "FullyQualifiedName~HmiSupervisoryTests|FullyQualifiedName~PizzaShopEndToEndTests"`

- [x] **2. `MainWindow.axaml` 語意選中態高亮與卡片式 `Production` 總覽**
  - 於 `AvaloniaTStateMachine/Views/MainWindow.axaml` 加入局部 `active` / 語意狀態樣式，為模式按鈕與分頁按鈕綁定 `Classes.active`，為 `SystemState` 與 `ALERTS` 徽章綁定語意樣式，並將 `Production` 頁改版為「4 張 KPI 卡片 + 左側站別即時狀態卡（含 Open Flow Monitor 按鈕）+ 右側操作員模擬控制卡（含 `Inject Kitchen Fault` 按鈕）」，保留所有既有 `AutomationProperties.Name`。
  - 於 `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs` 補齊 Headless 測試：驗證初始 `Auto` 與 `Production` 按鈕具 `active` 樣式類別、切頁／切模式時 `active` 類別同步切換、卡片區關鍵控制項與 `Inject Kitchen Fault` 按鈕可見，以及點擊 `Open Flow Monitor` 按鈕可切至 `FlowMonitor` 頁。
  - **驗證指令**：
    `/usr/bin/dotnet build AvaloniaTStateMachine.slnx --configuration Release --no-restore && /usr/bin/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --configuration Release --no-build --filter "FullyQualifiedName~HmiWindowSmokeTests"`

- [x] **3. 全方案最終驗證閘門與路線圖狀態更新**
  - 確認 `StateMachine.Core`、`StateMachine.Supervisory`、`StateMachine.Avalonia` 未被改動，更新 `docs/improvement-roadmap.md` 階段 A 進度並通過完整建置與測試閘門。

---

## 驗收條件

1. **情境：模式與分頁選中態高亮**
   啟動 `MainWindow` 時，`Auto Mode` 與 `Production Page` 按鈕帶有 `active` 樣式類別；切換為 `Manual` 或切至 `Flow Monitor` / `Alarms` 後，僅當前選中的按鈕帶有 `active` 類別，其餘移除。
2. **情境：卡片式 `Production` 儀表總覽**
   `Production` 頁顯示頂部 KPI 指標卡（`ORDERS` / `BAKED` / 交握 / 系統狀態）、站別即時狀態卡（含節點摘要與 `Open Flow Monitor` 快速切換鈕）與操作員控制卡（`Make a Call`、模擬開關、`Simulation Speed` 與 `Inject Kitchen Fault`）。
3. **情境：`FaultPolicy.AbortOtherStations` 跨站故障聯動**
   整機處於 `Running` 時執行 `InjectKitchenFaultCommand`，下個掃描週期 `KitchenStation` 進入 `Faulted("OVEN_OVERHEAT")`，`SupervisoryHost` 將整機切為 `Faulted`、級聯 `Abort` `PizzaOrder` 並升起阻擋警報；對警報執行 `Ack + Clear`（或 `Ack All`）並執行 `ResetCommand` 後，`KitchenFaultRequested` 已清零，可再次 `Start` 與正常接單烘烤。
4. **情境：非運行狀態保護**
   在 `Standby` 或 `Paused` 時執行 `InjectKitchenFaultCommand`，不設定故障旗標並於 `LastCommandFeedback` 顯示提示；所有既有 `SetMode` / `StepOnce` / `MakeCall` 拒絕回饋測試維持全數通過。

---

## 驗證閘門

```bash
/usr/bin/dotnet build AvaloniaTStateMachine.slnx --configuration Release --no-restore
/usr/bin/dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build
```

- 兩道指令均須回傳 **exit code 0**，Release 建置 **0 警告、0 錯誤**（含 `TreatWarningsAsErrors=true`），且全部測試全數通過、無失敗或略過。
