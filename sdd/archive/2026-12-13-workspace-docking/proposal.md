# Proposal: `workspace-docking`

- **類型**：新功能
- **建議分支**：`feat/workspace-docking`

---

## 為什麼做

目前 `StateMachineWorkspaceView` 的中央畫布區是以 4 組靜態 `Grid`（`Single` / `SplitHorizontal` / `SplitVertical` / `ThreePane`）切換顯示，搭配固定的 `Pane0`–`Pane2`。

在 Pizza Order 範例啟動預設三窗格監看 `PizzaOrder`、`AddressVerification`、`KitchenStation` 時，使用者無法：
- 把不同窗格的分頁**拖曳合併**到同一個 Tab 群組；
- 自由**拖曳分割**（上下／左右／巢狀）或調整窗格比例；
- 把單一台狀態機**拖出成獨立浮動視窗**（例如移至副螢幕監看）；
- 自由調整左側樹狀欄與右側屬性檢查器的寬度。

我們希望在不破壞 `StateMachine.Avalonia` 深模組邊界的前提下，以 `Dock.Avalonia`（12.x）取代中央固定窗格宿主，同時將工具列 4 個排版選項升級為「一鍵套用預設排版（Preset）」按鈕。

---

## 要改什麼

維持 **Deep Module** 邊界：所有 `Dock.*` 型別封裝在 `StateMachine.Avalonia` 內部（`internal`），對外公開介面維持簡潔且不外洩任何第三方 UI 套件型別。

### 1. 套件與主題整合（內部細節）
- 在 `StateMachine.Avalonia` 引入與 `Avalonia 12.1.1` 相容的 `Dock.Avalonia`、`Dock.Model.Mvvm`、`Dock.Avalonia.Themes.Fluent`（12.x）。
- 在 `Themes/StateMachineTheme.axaml` 引入 `DockFluentTheme`，讓使用本元件庫的 App 與 Headless 測試自動套用 Dock 樣式與停靠指引視覺。

### 2. `StateMachineWorkspaceViewModel`（公開邊界）
- 保留既有公開 API（`Documents`、`Panes`、`ActivePane`、`ActiveDocument`、`RegisterDocument`、`OpenDocument`、`OpenDocumentToSide`、`OpenSubMachineSide`、`LayoutMode`、`OpenCodeRequested`），**不新增 `Dock.*` 公開屬性**。
- 新增公開指令 `ApplyLayoutPresetCommand`（對應方法 `ApplyLayoutPreset(WorkspaceLayoutMode mode)`）：
  - 保留目前已開啟的所有狀態機分頁（含浮動視窗內的分頁），關閉既有浮動視窗並將分頁重新配置到指定 Preset（`Single` / `SplitHorizontal` / `SplitVertical` / `ThreePane`），恢復原本的 `ActiveDocument` 焦點。
  - 設定 `LayoutMode` 屬性時直接委派至 `ApplyLayoutPreset`，保持既有呼叫端與測試相容。
- 內部以 `WorkspaceDockFactory`（繼承 `Dock.Model.Mvvm.Factory`）與 `GraphDockDocument`（繼承 `Dock.Model.Mvvm.Controls.Document`）管理停靠樹（`RootDock` → `ProportionalDock` + `ProportionalDockSplitter` → `DocumentDock` → `GraphDockDocument`）：
  - 使用者在 UI 上拖曳合併分頁、拖曳分割新窗格、關閉分頁、拖出浮動視窗或切換分頁焦點時，自動同步 `Panes`、`ActivePane`、`ActiveDocument`（進而驅動右側 Inspector 與 Monitor 歷程）。
  - `Dispose()` 時主動關閉所有開啟中的浮動視窗，避免主視窗關閉後殘留背景視窗。

### 3. `StateMachineWorkspaceView`（UI 介面）
- **中央畫布區**：移除固定 4 組 `Grid`（`SinglePaneHost`、`SplitHorizontalHost`、`SplitVerticalHost`、`ThreePaneHost`），改為單一 `DockControl`（`x:Name="DockHost"`），透過內部屬性繫結至 `WorkspaceDockFactory` 產生的 `IRootDock`。
- **分頁內容模板**：在 `DockHost` 與浮動視窗共用 `DataTemplate` 渲染 `StateMachineCanvas`，並透過 `GraphDockDocument` 轉發 `OpenSubMachineRequested` 與 `OpenCodeRequested`，確保**浮動視窗內的雙擊操作也能正確通知主工作區**。
- **工具列**：將原本 4 個互斥 `RadioButton`（單窗格／左右並排／上下並排／三窗格）改為 4 個普通 `Button`，點擊即套用對應 Preset。
- **左右側欄**：維持固定於 `DockControl` 兩側，並在「左側欄｜畫布」與「畫布｜右側欄」之間各加一個 `GridSplitter`（設定合理 `MinWidth`），支援拖拉調寬。

---

## 狀態與不變量

### States（合法狀態集合）
- **文件開啟狀態**（針對每份已註冊的 `GraphDocumentViewModel`）：
  - `Closed`：未存在於任何 `DocumentDock`（含主視窗與浮動視窗）。
  - `Docked(pane)`：停靠於主視窗某個 `DocumentDock` 內。
  - `Floating(window, pane)`：位於某個獨立 `HostWindow` 的 `DocumentDock` 內。
- **工作區佈局拓樸**：一棵由 `IRootDock` 根節點管轄的停靠樹（主視窗子樹 + 0..N 個浮動 `IDockWindow`）。

### Commands / Events（觸發狀態轉換的操作）
- 程式／UI 指令：`OpenDocument(name)`、`OpenDocumentToSide(name)`、`OpenSubMachineSide(ref)`、`CloseTab(doc)`、`SelectTab(doc)`、`ApplyLayoutPreset(mode)`、`Dispose()`。
- 使用者互動事件（由 `Dock.Avalonia` 驅動並回呼 `WorkspaceDockFactory`）：拖曳分頁重新排序、拖曳分頁合併至另一 `DocumentDock`、拖曳分頁往上下左右分割出新 `DocumentDock`、拖曳分頁浮動成獨立視窗、關閉單一分頁、關閉整個浮動視窗、點擊切換聚焦分頁。

### Illegal transitions（明確禁止的轉換）
- 同一份 `GraphDocumentViewModel` 不可同時在工作區內出現兩份重複的分頁實例。
- 不可把主視窗內**最後一個** `DocumentDock` 收合刪除至零窗格狀態（避免畫面失去停靠目標、無法再開新分頁）。
- 不可開啟未透過 `RegisterDocument` 註冊的未知文件名稱（回傳 `false`，不改動既有版面）。

### Invariants（任何時候都必須成立的不變量）
1. **單一實例不變量（No Duplicate Tabs）**：所有活著的 `DocumentDock`（主視窗 + 浮動視窗）中，每個 `GraphDocumentViewModel` 最多出現一次。
2. **至少一窗格不變量（Non-Empty Dock Host）**：主視窗的停靠樹永遠至少存在 1 個 `DocumentDock`（`Panes.Count >= 1`），即使目前 0 個分頁開啟。
3. **焦點一致不變量（ActiveDocument Sync）**：若目前存在已開啟且聚焦的分頁，`Workspace.ActiveDocument` 必等於該聚焦分頁的 `GraphDocumentViewModel`；若所有分頁皆已關閉，`ActiveDocument` 為 `null`。
4. **Preset 無損不變量（Lossless Preset Switch）**：執行 `ApplyLayoutPreset(...)` 前後，工作區內已開啟的 `GraphDocumentViewModel` 集合完全相同（不丟失分頁），且浮動視窗數歸零。
5. **零洩漏封裝不變量（Zero Third-Party API Leak）**：`StateMachine.Avalonia` 的所有 public 型別與成員簽章中，不可出現 `Nodify.*` 或 `Dock.*` 型別。

### Idempotency（重複操作行為）
- 對已開啟的文件重複呼叫 `OpenDocument(name)`：不新增重複分頁，僅將焦點切換至該分頁並回傳 `true`。
- 對已在相鄰窗格的文件重複呼叫 `OpenDocumentToSide(name)`：不額外新增第三個窗格，僅聚焦該分頁並回傳 `true`。
- 連續兩次呼叫相同 `ApplyLayoutPreset(mode)`：最終窗格數、已開啟分頁集合與焦點保持一致。
- 重複呼叫 `Dispose()`：安全無例外。

### External boundaries（外部邊界）
- **視覺樹脫離與重建（Nodify Canvas 跨窗格／跨浮動視窗）**：分頁在主視窗與浮動視窗之間移動時，`StateMachineCanvas` 會 detach 並重新 attach 至新視窗；`OpenSubMachineRequested` / `OpenCodeRequested` 不可依賴主視窗 Visual Tree 祖先，必須透過分頁模型直接路由回 `StateMachineWorkspaceViewModel`。
- **使用者直接點浮動視窗系統關閉鈕（×）**：視為關閉該浮動視窗內所有分頁，並立即同步移除對應 `Panes` 與更新 `ActiveDocument`。
- **Headless 測試環境**：無真實作業系統視窗管理員時，Preset 切換、拖曳模型操作（透過 `Factory` 方法如 `MoveDockable` / `SplitToDock` / `FloatDockable`）與 `DockControl` 渲染皆需可確定性執行。

---

## 影響範圍

### 修改既有檔案
- `src/StateMachine.Avalonia/StateMachine.Avalonia.csproj`（加入 `Dock.Avalonia`、`Dock.Model.Mvvm`、`Dock.Avalonia.Themes.Fluent`）
- `src/StateMachine.Avalonia/Themes/StateMachineTheme.axaml`（加入 `DockFluentTheme`）
- `src/StateMachine.Avalonia/ViewModels/StateMachineWorkspaceViewModel.cs`（整合內部 `DockLayout`、`ApplyLayoutPresetCommand`、焦點與窗格同步、`Dispose` 清理浮動視窗）
- `src/StateMachine.Avalonia/ViewModels/WorkspacePaneViewModel.cs`（改為對應內部 `IDocumentDock` 的深層外觀，維持既有公開方法）
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml` & `.cs`（改用 `DockControl`、Preset 工具列按鈕、雙側 `GridSplitter`、浮動視窗事件轉發）
- `tests/StateMachine.Avalonia.Tests/NodifyLeakScanner.cs`（擴充檢查 `Dock.*` 洩漏）
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewModelTests.cs`（調整／新增 Preset 與 Dock 行為測試）
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewSmokeTests.cs`（改為驗證 `DockControl`、四種 Preset 與 `StateMachineCanvas` 渲染）

### 新增檔案（皆為 `internal` 實作細節）
- `src/StateMachine.Avalonia/Docking/GraphDockDocument.cs`
- `src/StateMachine.Avalonia/Docking/WorkspaceDockFactory.cs`
- `tests/StateMachine.Avalonia.Tests/WorkspaceDockingTests.cs`（涵蓋合併、分割、浮動、空窗格保護、Preset 保留分頁與收回浮動視窗等行為測試）
