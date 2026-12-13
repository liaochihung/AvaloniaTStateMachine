# 改善與新功能建議路線圖（Improvement Roadmap）

> 更新日期：2026-12-13
> 狀態：CI（`.github/workflows/ci.yml`）、`README.md`、第一步基底整備與第二步 HMI + `StateMachine.Supervisory` 參考樣板已完成；後續依架構價值與實戰需求推進 SDD 流程。

---

## 核心定位：HMI + 內嵌即時流程監控（Modern `ProvSampleProject` 模式）

本專案不只是獨立的流程圖繪製工具，更適合作為 **PC-based 自動化設備的 Runtime HMI 殼層＋即時流程監控核心**：操作員平時使用生產主頁與警報中心，異常卡點時工程師可立即切到流程頁查看各站當前節點、計時與子狀態機狀態。

延續 `StateMachine.Core` / `StateMachine.Supervisory` / `StateMachine.Avalonia` 的深模組邊界，實作 HMI 時必須守住以下四條架構紅線：

1. **HMI 殼層與 `StateMachine.Avalonia` 分離**：`StateMachine.Avalonia` 保持純粹的圖表監控／編輯元件庫，不混入權限、Recipe、軸控或 IO 表；分頁切換與設備畫面由上層 HMI App 組合。
2. **Runtime HMI 鎖定在 `Monitor` 模式**：`.sm.json` 透過 Source Generator 於編譯期生成 `<Name>MachineBase`，執行期應鎖定唯讀 `Monitor`（僅於 `Maintenance` 模式開放 `StepOnce`），避免現場誤觸或誤以為拖拉改圖會改變執行邏輯。
3. **可見性感知的快照輪詢**：當流程監控分頁隱藏時，應暫停畫布對 `RuntimeSnapshotPoller` 的 UI 更新，避免背景配置節點圖物件誘發 GC 停頓而影響 Scan Thread 確定性。
4. **保留未來拆進程的 IPC 邊界**：UI 層僅透過 `SupervisoryHost` 與不可變 `Snapshot` 互動，保留日後將 `Core + Supervisory` 獨立為背景服務、HMI 改走本機 IPC/gRPC 的退路。

---

## 第一步 — 基底整備（✅ 已完成）

- **`Directory.Build.props`**：集中管理 `Nullable`、`Deterministic`、`TreatWarningsAsErrors` 與共用套件版本（`Avalonia`、`Dock`、`CommunityToolkit.Mvvm`、`Nodify.Avalonia`、`Proto.Actor`、`Roslyn`、`xunit` 等），避開 `netstandard2.0` 的 `StateMachine.Generators`，並同步納入 CI NuGet 快取鍵值。
- **`.sm.json` JSON Schema（`schemas/sm-schema.json`）**：提供 Draft 2020-12 Schema 供 VS / Rider 即時驗證與補全，已掛載至 `AvaloniaTStateMachine/Machines/*.sm.json`，並於 `StateMachine.Core.Tests` 加入 Schema 契約與 `$schema` 相容性測試。

---

## 第二步 — 核心重頭戲（✅ 已完成）

### 示範 App 升級為「HMI + `StateMachine.Supervisory` 參考樣板」
`AvaloniaTStateMachine` 已透過 `sdd/hmi-supervisory-shell/` 完整接通 `SupervisoryHost`：

- **頂部整機主控列**：顯示整機狀態（`Standby` / `Running` / `Paused` / `Completed` / `Faulted` / `EmergencyStopped`）、模式切換（`Auto` / `Manual` / `Maintenance`）與全機 E-Stop。
- **分頁式 HMI 骨架**：
  - **生產主頁**：Pizza Shop 互動控制與產線總覽。
  - **流程監控頁**：內嵌唯讀 `Monitor` 模式的 `StateMachineWorkspaceView`（支援雙層與並跑站即時追蹤）。
  - **警報中心**：整合 `AlarmRecord` 清單（Active / History）與 Acknowledge / Clear 操作。
- **工程品質補強**：
  - 隱藏分頁時自動暫停畫布輪詢更新。
  - 一鍵匯出診斷 JSON（整合當前 `SupervisorySnapshot`、各站 `TransitionRingBuffer` 與 `AlarmHistory`）。

---

## 第三步 — 依序推進（A → B → C）

### 階段 A — `hmi-ui-polish`（✅ 已完成）
- **HMI 選中態與語意狀態回饋**：模式按鈕（`Auto` / `Manual` / `Maintenance`）與分頁按鈕高亮當前項目；系統狀態與警報徽章依嚴重度呈現語意色。
- **卡片式 `Production` 儀表總覽**：頂部 KPI 卡片 + 左右雙欄（站別即時狀態／一鍵開啟流程監控 + 操作員模擬控制）。
- **`FaultPolicy` 跨站故障聯動示範**：新增 `InjectKitchenFault` 觸發廚房站 Fault，直觀呈現 `SupervisoryHost` 自動切入 `Faulted`、級聯 `Abort` 訂單站並升起阻擋警報。

### 階段 B — 節點中斷點與離線模擬除錯
- 於現有 `Maintenance` + `StepOnce` 之上，擴充節點中斷點（抵達前自動暫停）與無硬體 Mock Handler 離線跑 `.sm.json`，強化工程師單站與多站除錯能力。

### 階段 C — 全自動晶圓切割機實戰範例（Wafer Dicing Saw）
以真實半導體全自動雙刀切割機驗證多站仲裁、雙倍鏡自動對焦對位、切中品質閉環與非同步周邊交握（領域規格見 [dicing-saw-切割機結構與對位流程.md](dicing-saw-切割機結構與對位流程.md)）：
- **Cassette Loader / Unloader**：進料、掃片（Slot Mapping）與切後回匣出料。
- **Wafer Transfer Robot（共享搬運機械手 → `ResourceArbiter`）**：負責 Cassette ↔ Saw Chuck Table ↔ Wafer Washing Station 之間的搬運資源仲裁。
- **Saw Chuck Table / 切割主站**：
  - 上片真空確認 → `SubMachine` 1x Auto Focus（主軸 Z 軸上下掃描）＋粗對位（含九宮格搜尋）→ `SubMachine` 8x Auto Focus＋細對位＋DD Motor（θ 軸旋轉補正；視覺結果透過 `AsyncResultSlot` 無鎖序號匯入）→ 測高（Height Measurement）→ CH1 高速電主軸（Spindle）單／雙刀切割（期間依切距週期插入上一刀 Kerf Check：崩邊檢測、轉速對照表調整與熱漂移死區補償）→ θ 轉 90° → CH2 切割 → 切後 Wafer Blow 吹淨；並以 `PreTickSafetyGuard` 監控 `Y1`/`Y2` 雙刀防撞安全間距與 Chuck 真空失壓。
- **Wafer Washing Station（獨立並跑清洗站）**：透過 `StationHandshake` 與 Robot 交接洗淨／甩乾流程後送回 Cassette。

---

## 第四步 — 視後續需求遞補

1. **編輯器多選與複製 / 貼上**：若視覺編輯器確定作為主要編圖工具，補齊 Rubber-band 多選、批次單次 `PushUndo` 與貼上重導向 transition。
2. **拓撲分層 Auto Layout**：為視覺編輯器提供真正的分層排版（DAG / Sugiyama 風格），不沿用 `StateMachineBuilder` 的簡易固定網格。
3. **整機專案檔（`.smproj.json`）**：當多台機台需要統一儲存檔案清單、相對路徑與 Dock 版面設定時導入。
4. **NuGet 打包**：待公開 API 穩定且確定對外發版時，再補各 `.csproj` 的套件中繼資料與 Roslyn Analyzer 消費端驗證測試。
5. **PackML 狀態模型 Preset**：僅在實際承接明確要求 ISA-88 / PackML 規範的機台專案時再實作。
6. **隨新功能順手拆分大型 ViewModel**：待實作多選／批次 Undo 或專案檔時，順手將 `StateMachineWorkspaceViewModel`（915 行）與 `GraphDocumentViewModel`（765 行）內的獨立 Concern（如 `UndoStack`）抽為內部 helper，不為拆行數而製造 pass-through 層。
7. **執行緒安全契約 XML Doc**：於 `StateMachineInstance` 與 `Abort` 例外隔離邊界補齊註解說明（可隨時順手完成）。

---

## 明確不建議／排除項目

| 項目 | 排除原因 |
|---|---|
| **`StateMachineDefinition` 查詢索引快取** | 執行期熱路徑在 `StateMachineInstance` 已有 Dictionary；在不可變 `record` 內塞快取索引屬於過早優化且破壞 `with` 簡潔性。 |
| **小型 `.sm.json` 非同步 IO** | 單一圖檔僅數 KB，改 async 反而引入讀寫中途遭編輯的競態狀態；等真有大型專案檔批次 IO 再處理。 |
| **自建 `StateMachine.Io` 通訊協議庫** | OPC UA / Modbus / MQTT 的斷線重連、憑證與廠牌怪癖維護成本極高；應維持核心與通訊層解耦，改提供整合範例文件即可。 |
| **`SubMachineRef` 跳轉 IDE 生成程式碼** | 屬於重新實作 IDE 導航功能，ROI 過低。 |
| **過早導入多語系（i18n）資源檔** | 目前診斷訊息以繁體中文為主，在出現明確國際使用者需求前屬過度抽象。 |
