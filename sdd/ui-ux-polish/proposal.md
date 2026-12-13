# Proposal: `ui-ux-polish`

- **類型**：重構 / 新功能（UI/UX 全面優化）
- **建議分支**：`feat/ui-ux-polish`
- **階段**：依據 `ui-ux-pro-max` 審查報告完成 P0 + P1 + P2 UI/UX 全面升級

---

## 為什麼做

依據 `ui-ux-pro-max`（Avalonia 12 Stack、Dark Mode OLED 高密度工業控制介面規範與 WCAG AA 無障礙準則）對現有 UI 進行審查後，發現以下明確影響可用性、無障礙與效能的缺陷：
1. **主題撕裂**：`App.axaml` 採 `Default`（跟隨系統），但 Workspace 與 MainWindow 寫死深色背景與淺色文字，OS 為 Light Mode 時文字與內建控制項會破版不可讀。
2. **對比度與純顏色依賴**：歷程時間戳 `#5C6B7A` 對比度僅 ~3.2:1（低於 4.5:1）；`Running`（`#34C77B`）與 `Completed`（`#35D07F`）幾近同色；畫布節點與樹狀圖僅靠顏色表態，無文字徽章輔助；診斷未區分 `Error` 與 `Warning` 且不可點擊跳轉。
3. **工具列與操作回饋不足**：控制按鈕缺乏 `CanExecute` 停用態；遙測數值無標籤、無等寬字體且缺少 `OverrunCount` 顯示；單行工具列在窄螢幕下會裁切；急停缺乏全寬警示橫幅。
4. **效能與無障礙缺口**：`RecentTransitions`（最多 256 筆）使用非虛擬化 `ItemsControl`；Inspector 不分 `NodeKind` 顯示所有欄位且無 Empty State；缺少鍵盤微調與常用快捷鍵、缺少 `AutomationProperties`。

---

## 要改什麼

### 1. P0：OLED Dark 主題 Token 與狀態配色區分
- `AvaloniaTStateMachine/App.axaml` 鎖定 `RequestedThemeVariant="Dark"`。
- [StateMachineTheme.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Themes/StateMachineTheme.axaml) 建立 `ThemeDictionaries`（Dark / Light 語意資源：`SmSurface*`、`SmBorder*`、`SmText*`、`SmStatus*`、`SmMonoFontFamily`）與可重用樣式。
- [MachineTreeItemViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/ViewModels/MachineTreeItemViewModel.cs) 區分 `RunningBrush`（`#22C55E` 綠）與 `CompletedBrush`（`#38BDF8` 青藍），並提供 `StateBadgeText`（`RUN` / `PAUSE` / `DONE` / `FAULT` / `ABORT` / `IDLE`）。

### 2. P0 + P1：響應式工具列、等寬遙測膠囊、急停橫幅與 `CanExecute`
- [StateMachineWorkspaceViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/ViewModels/StateMachineWorkspaceViewModel.cs) 新增 `OverrunCount`、`OverrunCountText`、`HasOverruns`、`IsInterruptActive`、`InterruptBannerMessage`，以及 6 個控制命令的 `CanExecute`（`CanStart`、`CanPause`、`CanResume`、`CanSingleStep`、`CanReset`、`CanTriggerEStop`）。
- [StateMachineWorkspaceView.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.axaml) 改用 `WrapPanel` 工具列、向量 `PathIcon`、帶標籤的等寬遙測膠囊（`LAST` / `AVG` / `MAX` / `TICKS` / `OVR`），以及全寬 `E-STOP` / `SafetyGuard` 警示橫幅（附快速 `Reset` 按鈕）。
- [MainWindow.axaml](file:///home/jack/projects/AvaloniaTStateMachine/AvaloniaTStateMachine/Views/MainWindow.axaml) 底部狀態列改用 `WrapPanel` 與主題 Token／等寬數字。

### 3. P1：非顏色依賴徽章與可點擊分級診斷
- [NodeViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/ViewModels/NodeViewModel.cs) 與 [StateMachineCanvas.axaml](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineCanvas.axaml) 新增節點左上角狀態徽章（`ACTIVE` / `PAUSED` / `FAULT` / `ABORT`）。
- [Converters.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Converters/Converters.cs) 新增診斷嚴重度色彩與文字轉換器（`ERR` 紅 / `WARN` 琥珀）。
- [GraphDocumentViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs) 新增 `SelectNodeById`，並於 Workspace 新增 `SelectDiagnosticCommand` 讓點擊診斷項目可直接跳轉選取異常節點。

### 4. P2：情境式 Inspector、虛擬化歷程與鍵盤無障礙
- [GraphDocumentViewModel.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/ViewModels/GraphDocumentViewModel.cs) 新增 `HasSelectedNode`、`SelectedNodeSupportsTimeout`、`SelectedNodeIsStop`、`SelectedNodeIsSubMachine`、`SelectedNodeIsLink`、`HasInvalidSelectedTimeout` 與鍵盤微調 `NudgeSelectedNode(dx, dy)`（納入 Undo）。
- Design Inspector 加入 Empty State、依 `NodeKind` 條件顯示欄位、內聯 Timeout 驗證提示、`AutomationProperties` 與向量圖示工具箱。
- Monitor Inspector 將 `RecentTransitions` 改為虛擬化 `ListBox`（搭配高對比 `#94A3B8` 時間戳與等寬欄位）。
- [StateMachineWorkspaceView.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineWorkspaceView.cs) 與 [StateMachineCanvas.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Avalonia/Controls/StateMachineCanvas.cs) 加入鍵盤快捷鍵（`Ctrl+Z`、`Ctrl+Y`/`Ctrl+Shift+Z`、`Ctrl+S`、`F10`）與方向鍵微調節點位置。

---

## 狀態與不變量

- **States**：控制鈕依 `_coordinator` 掛載、站別 `MachineRunState` 與 `ActiveInterrupt` 切換 `CanExecute`；Inspector 依 `SelectedNode?.Kind` 切換欄位可見性。
- **Invariants**：
  1. **既有外觀與測試相容不變量**：`NodeViewModel.HighlightBrush` 色碼與 `StateMachineWorkspaceViewModel` 遙測字串格式維持不變。
  2. **零第三方 UI 型別洩漏不變量**：`NodifyLeakScanner`（零 `Nodify.*` / `Dock.*` 公開洩漏）持續通過。
  3. **對比度與非顏色依賴不變量**：所有文字對比度符合 Dark OLED WCAG AA（>= 4.5:1），每個運作狀態皆有文字／徽章輔助。
  4. **列表虛擬化不變量**：`RecentTransitions` 使用虛擬化 `ListBox`，不以非虛擬化 `ItemsControl` 包在外部 `ScrollViewer` 中。

---

## 影響範圍

- `AvaloniaTStateMachine/App.axaml`、`AvaloniaTStateMachine/Views/MainWindow.axaml`
- `src/StateMachine.Avalonia/Themes/StateMachineTheme.axaml`
- `src/StateMachine.Avalonia/Converters/Converters.cs`
- `src/StateMachine.Avalonia/ViewModels/`（`MachineTreeItemViewModel.cs`、`NodeViewModel.cs`、`GraphDocumentViewModel.cs`、`StateMachineWorkspaceViewModel.cs`）
- `src/StateMachine.Avalonia/Controls/`（`StateMachineCanvas.axaml`、`StateMachineCanvas.cs`、`StateMachineWorkspaceView.axaml`、`StateMachineWorkspaceView.cs`）
- `tests/StateMachine.Avalonia.Tests/`（`RuntimeSnapshotPollerTests.cs`、`WorkspaceViewModelTests.cs`、`GraphDocumentEditingTests.cs`、`WorkspaceViewSmokeTests.cs`）
