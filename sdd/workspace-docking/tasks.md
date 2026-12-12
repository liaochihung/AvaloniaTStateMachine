# Tasks: `workspace-docking`

## 實作任務

- [x] **1. 引入 `Dock.Avalonia` 12.x 套件與邊界洩漏護欄**
  - 在 `StateMachine.Avalonia.csproj` 加入與 `Avalonia 12.1.1` 相容的 `Dock.Avalonia`、`Dock.Model.Mvvm`、`Dock.Avalonia.Themes.Fluent`（12.x）。
  - 在 `StateMachineTheme.axaml` 引入 `DockFluentTheme`。
  - 擴充 `NodifyLeakScanner` 與 `PublicApi_DoesNotLeakNodifyTypes`（或新增對應檢查），確保 `StateMachine.Avalonia` 對外 API 同時零外洩 `Nodify.*` 與 `Dock.*`。

- [x] **2. 以內部 `WorkspaceDockFactory` 驅動工作區分頁、Preset 與焦點同步**
  - 新增 `internal` `GraphDockDocument` 與 `WorkspaceDockFactory`，建立 4 種 Preset（`Single` / `SplitHorizontal` / `SplitVertical` / `ThreePane`）的 `ProportionalDock` + `ProportionalDockSplitter` 拓樸。
  - 更新 `StateMachineWorkspaceViewModel` 與 `WorkspacePaneViewModel`：新增 `ApplyLayoutPresetCommand`（保留既有分頁並收回浮動視窗）、單一實例防重複開啟、`OpenDocumentToSide` 自動分割、空窗格保護、`ActiveDocument` 同步與 `Dispose()` 關閉浮動視窗。
  - 確認既有 `WorkspaceViewModelTests` 全數通過。

- [ ] **3. 升級 `StateMachineWorkspaceView` 為 `DockControl`、Preset 工具列與可調寬側欄**
  - 以 `DockControl` 取代固定 4 組 `Grid`，透過 `DataTemplate` 渲染 `StateMachineCanvas` 並經由 `GraphDockDocument` 轉發 `OpenSubMachineRequested` / `OpenCodeRequested`（確保浮動視窗也生效）。
  - 工具列 4 個排版選項從 `RadioButton` 改為 `Button` 並繫結 `ApplyLayoutPresetCommand`。
  - 在「左側樹狀欄｜畫布」與「畫布｜右側檢查器」間加入 `GridSplitter` 與 `MinWidth`。
  - 更新 `WorkspaceViewSmokeTests`，在 Headless 環境驗證 4 種 Preset 切換與 `StateMachineCanvas` 正常掛載。

- [ ] **4. 補齊停靠互動行為測試與 Pizza Order 範例驗證**
  - 新增 `WorkspaceDockingTests`，以行為測試驗證：分頁跨窗格拖曳合併、拖曳分割新窗格、浮動成獨立視窗、關閉浮動視窗同步狀態、清空最後分頁仍保留可停靠窗格、套用 Preset 收回浮動視窗且零遺失分頁、以及 `Dispose()` 清理浮動視窗。
  - 確認 `MainViewModel` 啟動預設三窗格與 `PizzaShopEndToEndTests` 皆正常運作無回歸。

---

## 驗收條件

1. **情境：啟動 Pizza Order 範例三窗格**
   - 啟動後預設顯示左 1（`PizzaOrder`）＋ 右上（`AddressVerification`）＋ 右下（`KitchenStation`）三個停靠窗格，中間皆有可拖曳調整比例的分隔線；左右兩側 Sidebar 與 Inspector 也可拖拉 `GridSplitter` 調整寬度。
2. **情境：拖曳合併分頁**
   - 將 `KitchenStation` 分頁拖曳至 `PizzaOrder` 窗格的中央停靠區後，兩個分頁合併於同一 Tab 群組，原本空的右下窗格自動收合，切換分頁時右側 Inspector 與監控摘要即時同步。
3. **情境：拖曳分割與浮動視窗**
   - 將單一分頁拖曳至任一窗格邊緣停靠指引時會自動分割出新窗格；拖曳至視窗外會變成獨立浮動視窗，且在浮動視窗內雙擊 `SubMachine` 或 `Step` 節點仍會觸發工作區的並排開啟／開碼事件。
4. **情境：一鍵套用 Preset 復原版面**
   - 不論目前版面被拖成合併、多層巢狀或含浮動視窗，點選工具列的「單窗格／左右並排／上下並排／三窗格」任一按鈕，皆會收回所有浮動視窗並重排為該 Preset，且不關閉任何原本已開啟的分頁。
5. **情境：關閉所有分頁不死鎖**
   - 依序關閉工作區內全部狀態機分頁後，主視窗仍保留至少一個空白停靠區且 `ActiveDocument` 為 `null`；接著點擊左側樹狀列表任一機台的「開啟」，能立即重新開啟畫布。
6. **情境：公開 API 邊界乾淨**
   - `StateMachine.Avalonia` 的所有 public 類型與成員不暴露任何 `Dock.*` 或 `Nodify.*` 型別。

---

## 驗證閘門

每完成一條任務打勾前，以下指令皆須實際執行並以 exit code `0` 通過：

```bash
dotnet build AvaloniaTStateMachine.slnx -warnaserror
dotnet test AvaloniaTStateMachine.slnx
```
