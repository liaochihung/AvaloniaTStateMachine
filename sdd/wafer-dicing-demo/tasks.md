# Tasks: `wafer-dicing-demo`

- [x] 建立 `samples/WaferDicing.Demo` 專案骨架、`samples/WaferDicing.Demo/README.md`（含 Clean-Room 免責聲明）並註冊至 `AvaloniaTStateMachine.slnx`（驗收：`dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release`）
- [x] 實作 `Simulation/WaferDicingContracts.cs`（Slot/WaferMap、互鎖、`DicingRecipe`、`SimulatedBladeCheckMode`、Handshake/Arbiter 訊息、`AlignmentResult`、Command 與含 `IsHomed`/`IsRecipeLoaded`/`IsAirBlowActive` 之遙測快照）及 `Machines/VisionAlignment.sm.json` + `Machines/VisionAlignmentMachine.cs`（驗收：`dotnet test tests/StateMachine.Core.Tests/StateMachine.Core.Tests.csproj --filter SampleMachineFiles_Deserialize_And_Validate_Cleanly`）
- [x] 實作 `Machines/CassetteStationMachine.cs`（Z 軸 Wafer Mapping 掃描與 N-Slot 狀態管理）與 `Machines/WashStationMachine.cs`（並跑清洗／甩乾與回匣請求）（驗收：`dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release`）
- [x] 實作 `Machines/TransferHandlerMachine.cs`（`ResourceArbiter` 搬運仲裁與 `ChuckToWash` 內含 `AirBlowPreClean`）與 `Machines/SpindleStationMachine.cs`（`MeasureBladeHeight` → `EvaluateBlade` → `ReplaceBlade` 分支、CH1 → 90° → CH2 模擬切割與 `COOLANT_LOSS` 故障注入）（驗收：`dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release`）
- [x] 實作 `Machines/DicingSaw.sm.json` + `Machines/DicingSawMachine.cs` 與 `Simulation/WaferDicingSimulation.cs`（總裝配、`CompleteHoming` / `LoadRecipe` / `SetBladeCheckMode`、`PreTickSafetyGuard`、`OnSafetyAbort`、`OnReset`）（驗收：`dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release`）
- [ ] 建立 `tests/WaferDicing.Demo.Tests` 撰寫公開邊界行為測試（復歸／載入菜單前置門檻、Cassette Z 軸 Mapping 掃描與空匣防護、測高／換刀分支、多片並跑切割＋吹氣初清＋清洗回匣、對位重試／失敗／逾時退片、安全門 `SafetyGuard` 與冷卻水異常級聯）（驗收：`dotnet test tests/WaferDicing.Demo.Tests/WaferDicing.Demo.Tests.csproj --configuration Release`）
- [ ] 實作 `ViewModels/ViewModelBase.cs` 與 `ViewModels/MainViewModel.cs`（對接 `SupervisoryHost`、一鍵復歸與載入菜單按鈕、測高／換刀 Radio 選項、Cassette N-Slot 狀態、Wash 並跑狀態與 Air Blow 指示、故障模擬、警報中心與 Monitor／Designer 雙工作區）（驗收：`dotnet build samples/WaferDicing.Demo/WaferDicing.Demo.csproj --configuration Release`）
- [ ] 實作 `App.axaml`、`App.axaml.cs`、`Program.cs`、`ViewLocator.cs`、`Views/MainWindow.axaml(.cs)`，更新 `.vscode/launch.json` 與根目錄 `README.md`，執行全量建置與測試回歸驗證（驗收：`dotnet build AvaloniaTStateMachine.slnx --configuration Release && dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build`）

---

## 驗收條件

- **情境 1（Cassette Z 軸 Wafer Mapping 與空匣防護）**：載入混合有片配置（例如 5 槽中 3 片有晶圓、2 槽空）後，`CassetteStation` 的 Z 軸逐槽掃描 `0..4` 建立 `WaferMap`（`IsCassetteMapped == true`、`DetectedWaferCount == 3`）；若載入全空匣，掃描完成後 `DetectedWaferCount == 0` 且不發起任何搬運請求。
- **情境 2（多片切割＋吹氣初清＋Wash Station 並跑回匣）**：完成一鍵復歸（`CompleteHoming`）與載入菜單（`LoadRecipe`）、安全門關閉且冷卻水就緒下完成 Mapping 後，系統透過 `ResourceArbiter` 取出第 1 片進行對位、測高與 CH1 → 90° → CH2 切割，經 `TransferHandler` 的 `AirBlowPreClean` 初步清潔後送往 `WashStation` 清洗／甩乾；在 `WashStation` 處理第 1 片的同時，`DicingSaw` 取第 2 片同步進站對位切割；各片甩乾完成後經 `ResourceArbiter` 送回原本的 Slot 並標記 `Completed`，最終 `WafersCompleted == DetectedWaferCount`。
- **情境 3（視覺對位重試／失敗／逾時退片）**：切換視覺模擬為 `RetryThenPass` 時重試 1 次後順利進入切割；切換為 `Fail` 或 `Timeout`（超過 `WaitResult` 時限）時進入 `AlignmentFault`，經 `ResourceArbiter` 退片回原 Slot 標記 `Rejected`，不卡死在待機狀態。
- **情境 4（安全門互鎖與安全退刀）**：運轉中將安全門設為開啟（`SetSafetyDoorClosed(false)`），`PreTickSafetyGuard` 立即觸發 `InterruptSignal.SafetyGuard`，`OnSafetyAbort` 將 `IsSpindleReady` 設為 `false`、`SimulatedRpm == 0` 且 `IsHomed` 設為 `false`；未關閉安全門前無法復歸運行，關閉安全門、Reset 並重新復歸後可恢復。
- **情境 5（冷卻水異常故障級聯）**：運轉中注入冷卻水異常（`InjectCoolantFault`），`SpindleStation` 升起 `COOLANT_LOSS` 故障，經 `SupervisoryHost`（`FaultPolicy.AbortOtherStations`）同週期級聯中止其他站別並發布警報，確認／清除警報並 Reset 後系統回到 `Standby`。
- **情境 6（前置門檻與測高／換刀分支）**：未復歸（`!IsHomed`）或未載入菜單（`!IsRecipeLoaded`）時機台停在 `InitCheck` 不取片；完成兩者後切換為「需換刀（`ReplaceRequired`）」Radio 選項，`SpindleStation` 走 `MeasureBladeHeight → EvaluateBlade → ReplaceBlade → MeasureBladeHeight → DiceCh1 → Rotate90 → DiceCh2` 並遞增 `BladeReplacementsCount`（單片最多換刀一次不卡死）。

---

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx --configuration Release
dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build
```
