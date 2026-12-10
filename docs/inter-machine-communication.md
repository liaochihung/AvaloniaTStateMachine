# 跨狀態機通訊架構指南（Inter-Machine Communication）

本文件說明在現代 C# / .NET PC-based 自動化控制系統中，多個獨立並跑的狀態機（站別）之間如何進行**確定性、可測試、防誤寫**的通訊與互鎖，以取代傳統 PLC 的 Global Variable 與舊式 C# 常見的 `static class` 全域共享模式。

---

## 1. 為什麼不建議在 C# 中使用 `static class` 模擬 PLC Global Variable？

在 PLC 單機單例環境中，Global Variable 是常見寫法；但在 C# PC-based 自動化控制系統中，使用 `static class GlobalVars` 會帶來四個長期痛點：

1. **缺乏單一寫入者（Single-Writer）約束**：任何站別或 UI 都能改寫同一個 `static bool`，機台卡住或誤動作時難以追查是哪個模組在何時修改了狀態。
2. **無法多實例重用與單元測試**：同一台設備若包含對稱的多組站別（例如 `HeadA` / `HeadB`），或需要在單元測試中平行隔離驗證，`static` 狀態會彼此污染。
3. **跨執行緒隱形競態**：背景周邊執行緒（視覺、條碼、通訊）或 UI 執行緒直接讀寫 `static` 欄位時，容易出現撕裂讀寫與難以重現的偶發 Bug。
4. **相依關係隱性化**：從狀態機建構子看不出它與哪些機構站互鎖，無法清楚盤點系統依賴。

---

## 2. 推薦架構：建構子注入（DI）＋ 三層通訊原語

核心原則是**以建構子注入的實例化物件取代 `static class`**，再依通訊緊密程度與即時性要求，選用以下三種明確原語：

```mermaid
flowchart TB
    subgraph Supervisory["上層 Supervisory Plane（低頻 / 弱耦合）"]
        Bus["Event Bus / Actor (Proto.Actor / Akka.NET)"]
        Alarm["Alarm / Log / MES / Recipe"]
        Bus --> Alarm
    end

    subgraph Control["底層 Deterministic Control Plane（單一 Scan Thread）"]
        A["Station A"]
        B["Station B"]
        Interlock["Single-Writer Interlock\n(唯讀介面 vs 寫入權)"]
        Handshake["StationHandshake&lt;TReq, TRes&gt;\n(Idle → Requested → Busy → Completed)"]
        Slot["AsyncResultSlot&lt;T&gt;\n(無鎖 + SequenceId 防呆)"]

        A <--> Interlock
        B <--> Interlock
        A -- "Request / TryTakeResult" --> Handshake
        B -- "TryAccept / Complete" --> Handshake
        A -- "Arm / TryConsume" --> Slot
    end

    Worker["背景非同步周邊\n(視覺 / 條碼 / 量測 / API)"]
    Worker -- "Publish(seq, result)" --> Slot
    Control -- "發送不可變事件" --> Bus
```

---

### 模式一：Single-Writer Interlock（1ms 即時防撞／到位互鎖）

適用於同一個 `ScanCoordinator`（單一確定性 Scan Thread）內，毫秒級的機構防撞、軸清場、感測器到位等即時狀態檢查。

**設計要點**：每個狀態欄位**只有擁有該機構的站別能寫入**，其他站別僅透過**唯讀介面**讀取。

```csharp
// 站別只對外暴露「唯讀」狀態契約
public interface IConveyorStatus
{
    bool IsInPosition { get; }
}

public interface IRobotStatus
{
    bool IsArmClear { get; }
}

// 實例化互鎖物件（非 static），由組裝層建立並分別注入所需介面
public sealed class CellInterlocks : IConveyorStatus, IRobotStatus
{
    public bool IsInPosition { get; set; } // 僅傳給 ConveyorStation 寫入
    public bool IsArmClear { get; set; }   // 僅傳給 RobotStation 寫入
}
```

- **優點**：
  - 在單一 Scan Thread 內直接讀屬性，**零效能開銷、無需 `lock`**，寫法與 PLC Global Variable 一樣直覺。
  - **編譯期防呆**：`RobotStation` 僅拿到 `IConveyorStatus`，誤改輸送帶狀態會在編譯期直接報錯。
  - **支援多實例與測試**：對稱雙工位可各自建立獨立 `CellInterlocks` 實例，單元測試完全隔離。

---

### 模式二：`StationHandshake<TReq, TRes>`（站對站觸發交接）

適用於「站 A 請求站 B 執行一個動作（如步進、送料、烘烤、測試），並等待站 B 回報完成」的交接場景。

傳統 PLC 常以兩個布林旗標（`bReq` / `bAck`）手動互改，最常因忘記清零、重複觸發或雙方清旗標時序錯亂而卡機。將握手封裝為單一狀態機原語即可根治：

```text
Idle ──(A: Request)──▶ Requested ──(B: TryAccept)──▶ Busy ──(B: Complete)──▶ Completed ──(A: TryTakeResult)──▶ Idle
```

- **站 A（請求方）**：呼叫 `handshake.Request(cmd)` 發起請求；於等待步驟輪詢 `if (handshake.TryTakeResult(out var res))`（取出結果時自動歸回 `Idle`）。
- **站 B（執行方）**：於待機步驟輪詢 `if (handshake.TryAccept(out var cmd))` 進入工作；完成後呼叫 `handshake.Complete(res)`。
- **重置與安全紀律**：在整機 `Reset` 或 `E-Stop` 復機時，由協調層統一呼叫所有 Handshake 的 `Reset()`，杜絕殘留請求導致復機後誤動作。
- **可觀測性**：UI 監控面板可直接列出所有 Handshake 當前狀態（`Idle` / `Requested` / `Busy` / `Completed`），現場卡機時一眼看出「哪一站正在等哪一站」。

---

### 模式三：背景周邊與跨子系統通訊

1. **背景非同步周邊 → `AsyncResultSlot<T>`（已內建於 `StateMachine.Core`）**
   - 適用於任何跑在獨立背景執行緒的周邊作業（影像辨識、條碼掃描、雷射測高、秤重、扭力曲線、外部 API）。
   - 透過 `Arm(seq)` → 背景 `Publish(seq, value)` → 主迴圈 `TryConsume(seq, out value)`，以無鎖 CAS 與 `SequenceId` 防呆確保不阻塞 Scan Loop，且遲到的舊序號結果會被自動丟棄。
2. **低頻弱耦合系統整合 → Event Bus / Actor Supervisory Plane**
   - 適用於警報彙整、產能統計、歷史 Log、MES / SECS-GEM 上報、三色燈與整機模式協調（例如 ISA-88 / PackML）。
   - 底層狀態機僅發送不可變事件，由上層 Event Bus 或 Actor（如 Proto.Actor / Akka.NET）非同步處理與隔離故障，避免周邊通訊異常拖慢控制迴圈。

---

## 3. 選型速查表

| 需求場景 | 避免寫法 | 建議原語 |
| :--- | :--- | :--- |
| 防撞、軸清場、感測器到位互鎖 | `static bool Safe` | **DI 實例化 Interlock + Single-Writer 唯讀介面** |
| 站 A 觸發站 B 執行並等待完成 | 兩支 `static bool Req / Done` | **`StationHandshake<TReq, TRes>`** |
| 背景非同步周邊結果交接（相機/條碼/儀器） | 共享欄位 + `lock` | **`AsyncResultSlot<T>`**（`StateMachine.Core` 已內建） |
| 警報、Log、產能報表、MES、多機群控 | `ShareMemory` / `SendMessage` | **Event Bus 或上層 Actor（Proto.Actor / Akka.NET）** |
