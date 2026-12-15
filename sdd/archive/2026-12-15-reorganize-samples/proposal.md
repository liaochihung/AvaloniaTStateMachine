# Proposal: `reorganize-samples`

類型：**重構**

## 為什麼做

1. **專案層級不對稱**：目前 Pizza Order 示範應用直接放在 repo 根目錄 `AvaloniaTStateMachine/`，與核心函式庫 `src/StateMachine.*`、測試專案 `tests/` 的目錄層級不對稱。
2. **為多範例架構鋪路**：後續將新增 Clean-Room 版工業控制示範應用 `WaferDicing.Demo`，需先建立清晰的 `src/`（Library）、`samples/`（Demo Apps）、`tests/`（Tests）三層結構，同時保留 GitHub Repo 與 `AvaloniaTStateMachine.slnx` 名稱不破壞既有連結。
3. **測試路徑寫死**：`GraphAndSerializationTests.SampleMachineFiles_Deserialize_And_Validate_Cleanly` 目前寫死讀取 `AvaloniaTStateMachine/Machines`，無法自動驗證未來新增至 `samples/` 的其他範例 `.sm.json`。

---

## 要改什麼

### 1. 目錄搬移與專案重命名
- 使用 `git mv AvaloniaTStateMachine samples/PizzaOrder.Demo` 將範例應用移至 `samples/` 底下。
- 將 `samples/PizzaOrder.Demo/AvaloniaTStateMachine.csproj` 重新命名為 `samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj`。
- 更新 `PizzaOrder.Demo.csproj` 內的 4 條 `ProjectReference` 相對路徑，從 `../src/...` 調整為 `../../src/...`。

### 2. 命名空間與 `.sm.json` Schema 路徑統一
- 將 `samples/PizzaOrder.Demo/` 內所有 `.cs`、`.axaml` 以及 `Machines/*.sm.json` 的命名空間（`namespace` / `using` / `x:Class` / `clr-namespace` 等）從 `AvaloniaTStateMachine` 統一更新為 `PizzaOrder.Demo`。
- 將 `Machines/AddressVerification.sm.json` 的 `"$schema"` 更新為 `"../../../schemas/sm-schema.json"`（若 `PizzaOrder.sm.json` 亦有 `$schema` 欄位則一併更新）。

### 3. Solution 與測試更新
- **Solution**：`AvaloniaTStateMachine.slnx` 保留檔名不變，將 `<Project Path="AvaloniaTStateMachine/AvaloniaTStateMachine.csproj" />` 更新為 `samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj`。
- **Avalonia UI 測試**：
  - `tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj` 的 `ProjectReference` 更新為 `../../samples/PizzaOrder.Demo/PizzaOrder.Demo.csproj`。
  - 更新 `WorkspaceDockingTests.cs`、`PizzaShopEndToEndTests.cs`、`HmiWindowSmokeTests.cs`、`HmiSupervisoryTests.cs` 內的 `using` 命名空間至 `PizzaOrder.Demo`。
- **Core 契約測試**：
  - 更新 `tests/StateMachine.Core.Tests/GraphAndSerializationTests.cs` 中的 `SampleMachineFiles_Deserialize_And_Validate_Cleanly`，改為掃描 `samples/*/Machines` 下的每個範例資料夾。
  - 每個 sample 目錄各自建立獨立的 `Resolver` 驗證該範例的所有 `*.sm.json`，避免未來多範例間若出現相同機台名稱造成衝突，並能自動涵蓋後續新增的 Demo（如 `WaferDicing.Demo`）。

### 4. 開發設定與文件同步
- 更新 `.vscode/launch.json` 的 `program` 與 `cwd` 指向 `samples/PizzaOrder.Demo/` 與 `PizzaOrder.Demo.dll`。
- 更新 `README.md` 中的架構說明、專案清單表格與 `dotnet run` 啟動指令。

### 明確排除
- 不變更 GitHub Repo 名稱與 `AvaloniaTStateMachine.slnx` 檔名。
- 不變更 `src/StateMachine.*` 任何實作或對外公開 API。
- 不在本案建立 `WaferDicing.Demo`（待本重構完成並歸檔後，另立獨立 SDD 提案規劃）。

---

## 影響範圍

- **搬移／重命名**：`AvaloniaTStateMachine/` → `samples/PizzaOrder.Demo/`（含 `AvaloniaTStateMachine.csproj` → `PizzaOrder.Demo.csproj` 及底下 `.cs` / `.axaml` / `Machines/*.sm.json`）
- **Solution 與設定**：`AvaloniaTStateMachine.slnx`、`.vscode/launch.json`、`README.md`
- **測試專案**：
  - `tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj`
  - `tests/StateMachine.Avalonia.Tests/WorkspaceDockingTests.cs`
  - `tests/StateMachine.Avalonia.Tests/PizzaShopEndToEndTests.cs`
  - `tests/StateMachine.Avalonia.Tests/HmiWindowSmokeTests.cs`
  - `tests/StateMachine.Avalonia.Tests/HmiSupervisoryTests.cs`
  - `tests/StateMachine.Core.Tests/GraphAndSerializationTests.cs`
