# Tasks — Draw.io 手感圖表編輯與節點樣式

- [x] **Task 1：節點自訂顏色模型與畫布渲染（依 `NodeKind` 預設）**
  - 範圍：`src/StateMachine.Core/Models.cs`、`src/StateMachine.Avalonia/ViewModels/NodeViewModel.cs`、`src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`、`src/StateMachine.Avalonia/Controls/StateMachineCanvas.axaml`、`tests/StateMachine.Avalonia.Tests/GraphDocumentEditingTests.cs`
  - 實作：`NodeDefinition` 新增可選 `FillColor`、`BorderColor`、`TextColor`；`NodeViewModel` 新增對應可觀測屬性並於為 `null` 時回退至 `NodeKind` 預設畫刷（含 `NodeTextBrush` 供 `StateMachineCanvas.axaml` 綁定）；`GraphDocumentViewModel` 支援 `SetNodeColors` / `ResetNodeColors`（可 Undo/Redo）與 `.sm.json` 來回序列化，並補齊單元測試。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~GraphDocumentEditingTests"`

- [x] **Task 2：Design 模式 Inspector 節點色票選擇與重設預設**
  - 範圍：`src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`、`src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml`、`tests/StateMachine.Avalonia.Tests/WorkspaceViewSmokeTests.cs`
  - 實作：於 `GraphDocumentViewModel` 暴露選取節點的填滿／框線／文字色彩代理屬性與 `ResetSelectedNodeStyleCommand`；於 `StateMachineWorkspaceView.axaml` 屬性檢查器新增常用色票按鈕、Hex 輸入欄與「重設預設」按鈕，並補齊煙霧測試。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~WorkspaceViewSmokeTests"`

- [x] **Task 3：連線自訂 `Waypoints` 與線段拖曳調整 X/Y、雙擊插入轉折點**
  - 範圍：`src/StateMachine.Core/Models.cs`、`src/StateMachine.Avalonia/ViewModels/TransitionViewModel.cs`、`src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`、`src/StateMachine.Avalonia/Controls/RoutedStepConnection.cs`、`tests/StateMachine.Avalonia.Tests/GraphDocumentEditingTests.cs`
  - 實作：`StateMachine.Core` 新增 `RoutePoint(double X, double Y)` 並於 `TransitionDefinition` 加入可選 `Waypoints`；`RoutedStepConnection` 支援依 `Waypoints` 繪製正交圓角線，並於 `Design` 模式選取連線時支援拖曳水平／垂直中段調整 `Y`/`X`、雙擊線段插入新轉折點（透過 `GraphDocumentViewModel.SetTransitionWaypoints` 支援 Undo/Redo），補齊單元測試。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~GraphDocumentEditingTests"`

- [x] **Task 4：連線起／終點把手拖曳改接（Rewire）**
  - 範圍：`src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs`、`src/StateMachine.Avalonia/Controls/StateMachineCanvas.cs`、`tests/StateMachine.Avalonia.Tests/GraphDocumentEditingTests.cs`
  - 實作：`GraphDocumentViewModel` 新增 `RewireTransition`（可改接來源或目標節點／Port，維持 Undo/Redo、`IsConnected` 與診斷更新）；`StateMachineCanvas` 於 `Design` 模式選取連線時支援拖曳起點或終點至另一節點／Port 放開完成改接，並補齊測試。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj`

## 驗收條件
1. 情境：在 `Design` 模式選取任一節點，可變更填滿／框線／文字顏色並即時反映於畫布，按「重設預設」即恢復該 `NodeKind` 預設配色，儲存 `.sm.json` 後再載入仍保留自訂色彩。
2. 情境：在 `Design` 模式選取任一連線，拖曳其中段可上下調整 `Y` 或左右調整 `X`，雙擊線段可插入新轉折點並支援 Undo/Redo 與存檔。
3. 情境：在 `Design` 模式拖曳已選取連線的起點或終點至另一節點放開，連線改接至新目標且 `IsConnected` 與診斷即時更新；`Monitor` 模式下上述編輯手勢皆無效。

## 驗證閘門
- `/usr/lib/dotnet/dotnet build AvaloniaTStateMachine.slnx --configuration Release`（exit code 0）
- `/usr/lib/dotnet/dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build`（exit code 0）
