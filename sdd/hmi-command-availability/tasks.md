# Tasks: `hmi-command-availability`

- [x] **切片 1：`ScanCoordinator.StartAllPaused()` 與 `StateMachine.Supervisory` 公開 `SupervisoryCapabilities` + Standby 直接單步**
  - 於 `ScanCoordinator.cs` 新增原子方法 `StartAllPaused()`，於單一 `_cycleGate` 鎖內完成 `Start()` → `Pause()` 並發布快照；補齊 `ScanCoordinatorTests.cs` 行為測試。
  - 於 `SupervisoryContracts.cs` 新增 `CommandAvailability`、`SupervisoryCapabilities` 與 `SupervisorySnapshot.Capabilities`。
  - 擴充 `SupervisoryStateMachine.EvaluateStepOnce(...)` 允許 `Standby` + `Manual/Maintenance`（含阻擋警報與站數檢查），並實作 `EvaluateCapabilities(...)` 供 `SupervisoryHost` 與 `SystemControlActor` 填入快照；更新 `HandleStepOnceAsync` 在 `Standby` 呼叫 `StartAllPaused()` 進入 `Paused`。
  - 於 `tests/StateMachine.Supervisory.Tests/SystemControlLifecycleTests.cs` 補齊行為測試：驗證各狀態／模式／阻擋警報下的 `Snapshot.Capabilities`，以及從 `Standby` + `Manual` 直接 `StepOnceAsync()` 進入 `Paused` 再逐步推進的完整流程。

- [x] **切片 2：`MainViewModel` 串接 `Capabilities` 至所有控制指令 `CanExecute` 與停用原因**
  - 為 `Start`、`Pause`、`Resume`、`StepOnce`、`Stop`、`Reset`、`TriggerEmergencyStop`、`SetMode`、`MakeCall`、`InjectKitchenFault` 加上 `CanExecute` 並暴露停用原因屬性。
  - 於 `RefreshTelemetry()` 更新快照投影時通知所有受控指令重新評估 `CanExecute`（`NotifyCanExecuteChanged()`）。
  - 更新並擴充 `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`：驗證各狀態／模式／阻擋警報下各指令的 `CanExecute(...)`、從 `Standby` + `Manual` 直接按 `StepOnceCommand` 進入 `Paused`、以及直接透過 `SupervisoryHost` 驗證後端權威拒絕與競態回饋。

- [ ] **切片 3：`MainWindow.axaml` 四分區主控列、`Reset` 移位高亮、停用 `ToolTip` 與 Headless UI 驗證**
  - 將頂部主控列重組為 4 個語意分區，將 `Reset` 移至右側 `[ALERTS] [Reset] [E-STOP]` 安全復歸區並加上 `Classes.resetReady="{Binding CanReset}"` 高亮樣式。
  - 於 `MainWindow.axaml` 為整機主控列與模擬控制列按鈕綁定 `ToolTip.ShowOnDisabled="True"` 及對應停用原因屬性，確保停用按鈕視覺清楚且有明確原因提示。
  - 擴充 `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs`：驗證按鈕 `IsEnabled`（與 `HMI Reset` 的 `resetReady` 樣式類別）隨 `Standby (Auto vs Manual)` → `Step (直接進 Paused)` / `Start (Running)` → `EmergencyStopped` → `Ack` → `Reset` 正確切換。

- [ ] **切片 4：全專案建置與完整測試回歸驗證**
  - 執行下方所有驗證閘門指令並確認 0 warnings、全數測試通過。

---

## 驗收條件

1. **情境：Standby 初始狀態（Auto 模式、無警報）**
   - `Start`、`Make a Call`、`Manual`、`Maintenance`、`E-STOP` 可點擊。
   - `Pause`、`Resume`、`Step`、`Stop`、`Reset`、`Auto`（當前模式）、`Inject Kitchen Fault` 皆反灰不可點擊；滑鼠移上 `Step` 顯示僅限 `Manual`／`Maintenance` 模式。
2. **情境：Standby 切到 Manual 直接按 Step 進入單步模式**
   - 切到 `Manual` 後，`Step` 立即變為可點擊。
   - 直接按 `Step`：整機原子進入 `Paused`（停在初始節點、未多跑額外週期），此時 `Step`、`Resume`、`Stop`、`E-STOP` 可點，`Start` 與模式鈕反灰；再按 `Step` 逐步推進。
3. **情境：按下 Start 進入 Running**
   - `Start` 立即反灰不可再點，`Step`、`Resume`、`Reset` 與所有模式按鈕（`Auto`/`Manual`/`Maintenance`）皆反灰。
   - `Pause`、`Stop`、`Make a Call`、`Inject Kitchen Fault`、`E-STOP` 可點擊。
4. **情境：阻擋警報（Error）生效時**
   - 在 `Standby`（即使處於 `Manual` 模式）升起阻擋警報：`Start`、`Step`、`Make a Call` 立即反灰並提示存在阻擋警報；清除後恢復可點擊。
5. **情境：觸發 E-STOP 與復歸**
   - 按下 `E-STOP` 進入 `EmergencyStopped`：`E-STOP` 自身反灰不可重複點擊；警報未確認前 `Reset` 反灰並提示需先確認阻擋警報；確認警報後 `Reset` 可點，按 `Reset` 回到 `Standby` 後 `Start` 與 `E-STOP` 恢復可點擊。
6. **情境：後端雙層防線不退化**
   - 繞過 UI 直接呼叫 `SupervisoryHost.StartAsync()`（在 `Running` 時）或 `StepOnceAsync()`（在 `Auto` 時），後端仍回傳 `CommandResult.Rejected(...)`；重複呼叫 `SupervisoryHost.TriggerEmergencyStopAsync()` 仍冪等接受。

---

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx -warnaserror
dotnet test AvaloniaTStateMachine.slnx --no-build
```
