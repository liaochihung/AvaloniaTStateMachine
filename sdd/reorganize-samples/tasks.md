# Tasks: `reorganize-samples`

- [x] 搬移 `AvaloniaTStateMachine/` 至 `samples/PizzaOrder.Demo/` 並完成專案檔、`ProjectReference`、命名空間與 `.sm.json` `$schema` 調整
- [x] 更新 `AvaloniaTStateMachine.slnx`、`tests/StateMachine.Avalonia.Tests` 參照與命名空間，並將 `GraphAndSerializationTests` 改為掃描 `samples/*/Machines`
- [x] 更新 `.vscode/launch.json` 與 `README.md` 中的路徑與啟動指令
- [x] 執行 Release 全量建置與測試回歸驗證，確認無殘留舊路徑

---

## 驗收條件

- **情境 1**：根目錄不再有 `AvaloniaTStateMachine/` 專案目錄，Pizza Order 範例完整位於 `samples/PizzaOrder.Demo/` 且可透過 `dotnet run --project samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj` 成功建置並啟動。
- **情境 2**：`GraphAndSerializationTests.SampleMachineFiles_Deserialize_And_Validate_Cleanly` 自動掃描 `samples/*/Machines/*.sm.json`（每個 sample 各自獨立解析與驗證）並通過測試。
- **情境 3**：`AvaloniaTStateMachine.slnx` 在 Release 組態下零警告編譯通過，所有現有測試全數通過。

---

## 驗證閘門

```bash
dotnet build AvaloniaTStateMachine.slnx --configuration Release
dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build
```
