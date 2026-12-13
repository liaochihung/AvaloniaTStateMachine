# Canvas 連線視覺與 WinForms 式設計體驗優化

類型：**新功能 / UX 優化**

## 為什麼做
1. 目前畫布使用固定 `SourcePosition="Bottom"` / `TargetPosition="Top"` 的 `StepConnection`，缺乏避障與平滑曲線，導致跨欄與回跳連線穿過節點、在底部產生 U 型小鉤、進線重疊；同時 Port 名稱標籤掛在節點底緣下方，與目標節點或相鄰 Port 重疊，且 `Link` 圓形過小（48×48）使目標名稱被迫折行。
2. 目前 `Design` 模式的「節點工具箱」僅為點擊自動累加座標的按鈕，且新建的 `Step` / `Decision` / `SubMachine` 沒有預設 Output Port，無法像 WinForms 一樣直接從元件面板拖放到畫布指定位置並立刻拉線連接。

## 要改什麼
1. **連線渲染與標籤顯示（`StateMachine.Avalonia`）**
   - 將 [StateMachineTheme.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Themes/StateMachineTheme.axaml) 中的 `ConnectionTemplate` 改為平滑貝茲 `nodifyc:Connection`（垂直進出方向、適當 `Spacing` 與外框描邊 `OutlineBrush`），消除正交階梯線穿刺節點與迴圈 U 型小鉤。
   - 在 `TransitionViewModel` 新增唯讀呈現屬性 `ConnectionLabel`（當來源為多出口 / Decision / 非預設 `"Next"` 時顯示名稱，否則為 `null`），並綁定至 `Connection.Text`，同時移除 [StateMachineCanvas.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineCanvas.axaml) 中 Port 圓點下方會撞到節點的標籤區塊。
   - 將 `Link` 節點尺寸（`NodeLayout.SizeOf(NodeKind.Link)`）與圖形從 `48×48` 圓形調整為寬度足夠的膠囊形（例如 `116×36`），讓 `Initialize` 等目標名稱單行完整顯示。
2. **WinForms 式工具箱拖放與預設出口（`StateMachine.Avalonia`）**
   - 在 `GraphDocumentViewModel.AddNode` 為新建節點補上預設 Output Port：`Step` / `SubMachine` 預建 `"Next"`，`Decision` 預建 `"True"` 與 `"False"`（保留 `Start` 預建 `"Next"`、`Stop`/`Link` 無出口）。
   - 在 `StateMachineWorkspaceView` 的「節點工具箱」按鈕支援 `DragDrop.DoDragDropAsync`（攜帶 `NodeKind`），並保留原本點擊快速新增行為。
   - 在 `StateMachineCanvas` 開啟 `AllowDrop`，僅於 `Design` 模式接受節點拖放，透過 `Editor.GetLocationInsideEditor(e)` 換算畫布座標後呼叫 `GraphDocument.AddNode(kind, point)`。

## 狀態與不變量
- **States**：`EditorMode`（`Monitor` / `Design`）。
- **Invariants**：
  - `Monitor` 模式下禁止畫布 Drop 新增節點，僅 `Design` 模式允許拖放與拉線。
  - 所有既有 `AddNode` / `AddTransition` / `ToDefinition` / `Undo` / `Redo` 行為不變；`"Next"` 預設出口在 `ToDefinition()` 與 `TransitionViewModel.PortName` 仍維持相容（`Next` 視為預設轉移）。
  - `StateMachine.Avalonia` 對外公開 API 不得洩漏任何 `Nodify.*` 或 `Dock.*` 型別（須通過 `NodifyLeakScanner`）。

## 影響範圍
- `src/StateMachine.Avalonia/ViewModels/TransitionViewModel.cs`
- `src/StateMachine.Avalonia/ViewModels/NodeLayout.cs`
- `src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineCanvas.axaml`
- `src/StateMachine.Avalonia/Controls/StateMachineCanvas.cs`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`
- `src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.cs`
- `src/StateMachine.Avalonia/Themes/StateMachineTheme.axaml`
- `tests/StateMachine.Avalonia.Tests/GraphDocumentEditingTests.cs`
- `tests/StateMachine.Avalonia.Tests/WorkspaceViewSmokeTests.cs`
