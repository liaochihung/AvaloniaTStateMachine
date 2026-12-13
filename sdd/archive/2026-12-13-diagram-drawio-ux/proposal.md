# Draw.io 手感圖表編輯與節點樣式（Node Styling + Edge Editing）

類型：**新功能**

## 為什麼做
1. 目前節點外觀色彩完全依 `NodeKind` 寫死，無法在設計模式依語意（例如告警、重要分支、子流程）微調框線、填滿與文字顏色。
2. 目前連線雖有 `RoutedStepConnection` 自動閃避，但使用者無法像 Draw.io / XMind 一樣手動拖曳線段調整 X/Y 位置、插入轉折點（Waypoint），或直接拖曳已建立連線的起點／終點把手改接到其他節點。

## 要改什麼
1. **節點自訂樣式（`StateMachine.Core` + `StateMachine.Avalonia`）**
   - 在 [Models.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/Models.cs) 的 `NodeDefinition` 新增可選欄位 `FillColor`、`BorderColor`、`TextColor`（字串 Hex，例如 `"#1E293B"`，`null` 時自動回退至該 `NodeKind` 的預設主題色彩，既有 `.sm.json` 100% 相容）。
   - 在 `NodeViewModel` 與 `GraphDocumentViewModel` 支援樣式屬性與 Undo/Redo 編輯，並於 Design 模式右側 Inspector 提供常用色票／Hex 編輯與「重設預設」按鈕。
2. **連線手調轉折點（`Waypoints`）與線段拖曳調整 X/Y**
   - 在 `StateMachine.Core` 新增純資料型別 `RoutePoint(double X, double Y)`，於 `TransitionDefinition` 新增可選 `IReadOnlyList<RoutePoint>? Waypoints`。
   - `RoutedStepConnection` 優先依 `TransitionViewModel.Waypoints` 繪製正交圓角路徑；在 `Design` 模式選取連線時，支援拖曳水平／垂直中段調整 `Y`/`X` 座標，以及雙擊線段在該處插入新轉折點（可存回 `.sm.json` 且支援 Undo/Redo）。
3. **連線起／終點把手拖曳改接（Rewire）**
   - 在 `GraphDocumentViewModel` 新增 `RewireTransition`，於 `StateMachineCanvas` 支援在 `Design` 模式拖曳已選取連線的起點或終點把手至其他節點／Port 放開完成改接，並同步更新 `IsConnected` 與診斷。

## 狀態與不變量
- **States**：`EditorMode`（`Monitor` / `Design`）。
- **Invariants**：
  - `Monitor` 模式下禁止拖曳線段、插入轉折點、改接端點與修改節點樣式。
  - `StateMachine.Core` 不得參考任何 `Avalonia.*` 或 `Nodify.*` 型別（`RoutePoint` 為純 `double` record）。
  - `StateMachine.Avalonia` 公開 API 不得洩漏 `Nodify.*` 或 `Dock.*` 型別（須通過 `NodifyLeakScanner`）。
  - `FillColor` / `BorderColor` / `TextColor` / `Waypoints` 皆為可選（`null` 時省略於 `.sm.json` 輸出，並回退為 `NodeKind` 預設樣式／自動路由）。

## 影響範圍
- `src/StateMachine.Core/Models.cs`
- `src/StateMachine.Avalonia/ViewModels/NodeViewModel.cs`
- `src/StateMachine.Avalonia/ViewModels/TransitionViewModel.cs`
- `src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`
- `src/StateMachine.Avalonia/Controls/RoutedStepConnection.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineCanvas.axaml`
- `src/StateMachine.Avalonia/Controls/StateMachineCanvas.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`
- `tests/StateMachine.Avalonia.Tests/GraphDocumentEditingTests.cs`
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewSmokeTests.cs`
