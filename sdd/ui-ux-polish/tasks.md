# Tasks: `ui-ux-polish`

## 實作任務

- [x] **1. P0：建立 OLED Dark 主題語意 Token、鎖定 Dark Variant 並區分樹狀狀態配色**
  - 將 `AvaloniaTStateMachine/App.axaml` 鎖定 `RequestedThemeVariant="Dark"`。
  - 於 `StateMachineTheme.axaml` 建立完整 `ThemeDictionaries`（Dark/Light 語意色彩、等寬字體與常用控制項樣式）。
  - 於 `MachineTreeItemViewModel.cs` 區分 `Running`（綠）與 `Completed`（青藍）並新增 `StateBadgeText`；補上測試。

- [x] **2. P0 + P1：響應式工具列、帶標籤等寬遙測膠囊、急停警示橫幅與控制命令 `CanExecute`**
  - 於 `StateMachineWorkspaceViewModel.cs` 補齊 `OverrunCount`、`IsInterruptActive`、`InterruptBannerMessage` 與 6 個控制命令的 `CanExecute`。
  - 翻新 `StateMachineWorkspaceView.axaml` 工具列（`WrapPanel` + 向量 `PathIcon` + `ToolTip` + 等寬膠囊）與全寬急停橫幅，並將 `MainWindow.axaml` 底部列改為 `WrapPanel` 與語意 Token；補上 `WorkspaceViewModelTests` 行為測試。

- [ ] **3. P1：非顏色依賴畫布／樹狀狀態徽章與可點擊分級診斷**
  - 於 `NodeViewModel.cs` 與 `StateMachineCanvas.axaml` 補上節點狀態文字徽章；於 `StateMachineWorkspaceView.axaml` 樹狀列顯示狀態膠囊並簡化動作按鈕。
  - 新增診斷嚴重度轉換器（`ERR` / `WARN`）與 `SelectDiagnosticCommand`（點擊診斷直接選取目標節點）；補上對應測試。

- [ ] **4. P2：情境式 Inspector、虛擬化 `RecentTransitions` 與鍵盤微調／快捷鍵**
  - 於 `GraphDocumentViewModel.cs` 補上 Empty State 與依 `NodeKind` 條件顯示輔助屬性、內聯 Timeout 驗證，以及鍵盤微調 `NudgeSelectedNode(dx, dy)`（納入 Undo）。
  - 更新 `StateMachineWorkspaceView.axaml`（Design 情境式表單 + `AutomationProperties`、Monitor 虛擬化 `ListBox` 歷程列表）與快捷鍵／畫布方向鍵微調；補上測試。

- [ ] **5. 全體檢視與 Headless UI 冒煙驗證**
  - 於 `WorkspaceViewSmokeTests.cs` 補齊主題 Token、情境式 Inspector、急停橫幅與虛擬化 `ListBox` 的 Headless 驗證並檢查 `NodifyLeakScanner` 零洩漏。
  - 確認全方案零警告建置與所有測試通過。

---

## 驗收條件

1. **情境：主題一致性與狀態可辨識度**
   - 無論宿主 OS 為淺色或深色模式，App 均以一致高對比 OLED Dark 渲染；`Running` 與 `Completed` 使用不同色相與文字徽章（`RUN` vs `DONE`），節點畫布亦具備非顏色依賴狀態徽章。
2. **情境：控制鈕 `CanExecute` 與急停警示**
   - 未掛載協調器或狀態不符時，`Start` / `Pause` / `Resume` / `Step` / `Reset` / `E-STOP` 自動停用；觸發 E-Stop 後出現顯眼警示橫幅與一鍵 `Reset` 按鈕。
3. **情境：可點擊分級診斷與情境式 Inspector**
   - `Error` 與 `Warning` 診斷以紅／琥珀徽章區分，點擊後立即選取對應節點；未選取節點顯示 Empty State，選取不同類型節點僅顯示該類型適用欄位，輸入非正數 Timeout 顯示內聯錯誤。
4. **情境：虛擬化歷程與鍵盤無障礙**
   - `RecentTransitions` 由虛擬化 `ListBox` 渲染；Design 模式下可用方向鍵微調節點並 `Ctrl+Z` / `Ctrl+Y` 復原重做。

---

## 驗證閘門

每完成一條任務打勾前，以下指令皆須實際執行並以 exit code `0` 通過：

```bash
/usr/bin/dotnet build AvaloniaTStateMachine.slnx --no-restore -warnaserror
/usr/bin/dotnet test AvaloniaTStateMachine.slnx --no-build --nologo -v minimal
```
