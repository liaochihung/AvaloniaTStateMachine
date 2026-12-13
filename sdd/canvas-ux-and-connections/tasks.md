# Tasks — Canvas 連線視覺與 WinForms 式設計體驗優化

- [x] **Task 1：連線改為平滑貝茲曲線並將出口標籤移至連線中段**
  - 範圍：`TransitionViewModel.cs`、`StateMachineTheme.axaml`、`StateMachineCanvas.axaml`
  - 實作：於 `TransitionViewModel` 計算 `ConnectionLabel`（多出口／Decision／非 `Next` 時顯示名稱）；`StateMachineTheme.axaml` 將 `StepConnection` 改為 `nodifyc:Connection`（`SourceOrientation="Vertical"`、`TargetOrientation="Vertical"`、綁定 `Text="{Binding ConnectionLabel}"` 與 `TextBackground`）；移除 `StateMachineCanvas.axaml` 中 Port 圓點下方的標籤 `Border`。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~SmokeTests|FullyQualifiedName~NodifyLeakScanner"`

- [x] **Task 2：修正 `Link` 節點膠囊尺寸避免目標名稱折行**
  - 範圍：`NodeLayout.cs`、`StateMachineCanvas.axaml`
  - 實作：將 `NodeLayout.SizeOf(NodeKind.Link)` 調整為 `116×36`，並將 `StateMachineCanvas.axaml` 的 `LinkCircle` 改為對應膠囊外框（`Border` `CornerRadius="18"`），讓 `Initialize` 等名稱單行置中顯示。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~SmokeTests"`

- [x] **Task 3：新建 `Step` / `SubMachine` / `Decision` 節點自動帶有預設 Output Port**
  - 範圍：`GraphDocumentViewModel.cs`、`GraphDocumentEditingTests.cs`
  - 實作：`AddNode` 為 `Step` / `SubMachine` 預建 `"Next"` Output Port，為 `Decision` 預建 `"True"` 與 `"False"` Output Ports，並確保拖曳拉線至 `"Next"` 時正常建立轉移與通過既有/新增單元測試。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj --filter "FullyQualifiedName~GraphDocumentEditingTests"`

- [x] **Task 4：節點工具箱支援拖放（Drag & Drop）至畫布指定座標**
  - 範圍：`StateMachineWorkspaceView.axaml`、`StateMachineWorkspaceView.cs`、`StateMachineCanvas.axaml`、`StateMachineCanvas.cs`、`WorkspaceViewSmokeTests.cs`
  - 實作：工具箱項目在滑鼠拖曳達門檻時觸發 `DragDrop.DoDragDropAsync` 傳遞 `NodeKind`（保留原本點擊快速新增）；`StateMachineCanvas` 的 `Editor` 開啟 `AllowDrop`，於 `Design` 模式接收 Drop 並以 `Editor.GetLocationInsideEditor(e)` 座標呼叫 `GraphDocument.AddNode(kind, point)`；補上煙霧/行為測試驗證 `Design` 與 `Monitor` 模式下 Drop 行為。
  - 驗收指令：`/usr/lib/dotnet/dotnet test tests/StateMachine.Avalonia.Tests/StateMachine.Avalonia.Tests.csproj`

## 驗收條件
1. 情境：開啟 Pizza Shop 示範應用檢視 `PizzaOrder`，連線為平滑曲線無穿刺 U 型小鉤，出口標籤（`True` / `False` / `Timeout` / `InvalidAddress` / `Shutdown`）清晰顯示於連線上不壓到節點；底部 `Link` 節點完整顯示 `Initialize` 不折行。
2. 情境：切換至 `Design` 模式，從左側工具箱拖曳 `Step` 或 `Decision` 放到畫布指定空白處，新節點落在放下位置且立即帶有可拖線的 Output Port 圓點（`Next` 或 `True`/`False`），可直接用滑鼠拉線連至下一節點。
3. 情境：切換至 `Monitor` 模式時，拖放到畫布不會新增節點。

## 驗證閘門
- `/usr/lib/dotnet/dotnet build AvaloniaTStateMachine.slnx --configuration Release`（exit code 0）
- `/usr/lib/dotnet/dotnet test AvaloniaTStateMachine.slnx --configuration Release --no-build`（exit code 0）
