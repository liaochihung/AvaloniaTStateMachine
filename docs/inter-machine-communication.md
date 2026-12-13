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
        Bus["Event Bus / Actor<br/>(Proto.Actor / Akka.NET)"]
        Alarm["Alarm / Log / MES / Recipe"]
        Bus --> Alarm
    end

    subgraph Control["底層 Deterministic Control Plane（單一 Scan Thread）"]
        A["Station A"]
        B["Station B"]
        InterlockA["ConveyorInterlock<br/>(A 寫入 / B 唯讀)"]
        InterlockB["RobotInterlock<br/>(B 寫入 / A 唯讀)"]
        Handshake["StationHandshake&lt;TReq, TRes&gt;<br/>(Requester / Responder 介面隔離)"]
        Slot["AsyncResultSlot&lt;T&gt;<br/>(無鎖 CAS + SequenceId 防呆)"]

        A -- "寫入" --> InterlockA
        B -. "唯讀" .-> InterlockA
        B -- "寫入" --> InterlockB
        A -. "唯讀" .-> InterlockB
        A -- "TryRequest / TryTakeResult" --> Handshake
        B -- "TryAccept / Complete / Fail" --> Handshake
        A -- "Arm(seq) / TryConsume(seq)" --> Slot
    end

    Worker["背景非同步周邊<br/>(視覺 / 條碼 / 量測 / API)"]
    A -- "派發工作(seq)" --> Worker
    Worker -- "Publish(seq, result)" --> Slot
    Control -- "非阻塞 Bounded Channel<br/>(不可變事件)" --> Bus
    Supervisory -- "Command Queue (OnBeforeScan)<br/>/ TriggerInterrupt (E-Stop)" --> Control
```

---

### 模式一：Single-Writer Interlock（單一 Scan 週期內即時互鎖）

適用於同一個 `ScanCoordinator`（單一確定性 Scan Thread）內，週期級（毫秒級）的機構防撞、軸清場、感測器到位等即時狀態檢查。

> **即時性與安全邊界**：`ScanCoordinator` 採軟體 Scan Loop（預設以 `Thread.Sleep` 控制週期），屬於軟即時確定性排程；硬體級緊急防撞與人員安全仍必須由硬體安全迴路／安全 PLC 兜底。

**設計要點**：每個狀態物件**只屬於單一站別**，由擁有者注入具體可寫型別，其他站別僅注入**唯讀介面**，避免把多站的可寫屬性塞進同一個類別而破壞編譯期防呆。

```csharp
// 各站只對外暴露「唯讀」狀態契約（採 Fail-Safe 正面許可命名，預設 false = 不安全／禁止動作）
public interface IConveyorStatus
{
    bool IsInPosition { get; }
}

public interface IRobotStatus
{
    bool IsArmClear { get; }
}

// 各自獨立的實例化互鎖物件（非 static），確保單一寫入權在編譯期就受型別系統約束
public sealed class ConveyorInterlock : IConveyorStatus
{
    public bool IsInPosition { get; set; }
}

public sealed class RobotInterlock : IRobotStatus
{
    public bool IsArmClear { get; set; }
}

// 組裝層依角色分別注入：
// var conveyorInterlock = new ConveyorInterlock();
// var robotInterlock = new RobotInterlock();
// var conveyor = new ConveyorStation(conveyorInterlock, robotInterlock); // (ConveyorInterlock, IRobotStatus)
// var robot    = new RobotStation(robotInterlock, conveyorInterlock);    // (RobotInterlock, IConveyorStatus)
```

- **優點**：
  - 在單一 Scan Thread 內站別互讀直接存取屬性，**零效能開銷、無需 `lock`**，寫法與 PLC Global Variable 一樣直覺。
  - **真正編譯期防呆**：`RobotStation` 僅拿到 `IConveyorStatus`，誤改輸送帶狀態會在編譯期直接報錯。
  - **支援多實例與測試**：對稱雙工位可各自建立獨立互鎖實例，單元測試完全隔離。
- **實務紀律**：
  - **執行緒邊界**：無 `lock` 直接讀寫僅限**同一 Scan Thread 內的站別**；UI 或監控畫面若要顯示互鎖狀態，應透過不可變快照（如 `ScanCoordinator.CurrentSnapshot`）或 `Volatile.Read` 讀取，避免記憶體可見性問題。
  - **Fail-Safe 命名**：布林互鎖建議採正面許可語意（如 `IsArmClear`、`IsInPosition`），讓預設值 `false` 天然代表禁止動作，防止未初始化時誤判為安全。
  - **Scan 順序確定性**：`ScanCoordinator` 依站別註冊順序逐一 `Tick()`，註冊先後會決定下游站於「同一個週期」或「下一個週期」看到上游站的狀態變化。

---

### 模式二：`StationHandshake<TReq, TRes>`（1-to-1 站對站觸發交接）

> **實作狀態**：此原語已內建於 `StateMachine.Core`（[StationHandshake.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/StationHandshake.cs)），並於 `AvaloniaTStateMachine` 的 `PizzaShop` 範例中完整示範。

適用於「站 A 請求站 B 執行單一動作（如步進、送料、烘烤、測試），並等待站 B 回報完成或失敗」的 **1-to-1** 交接場景。若有多個來源站共用單一資源（**Many-to-1**，例如雙工位共用一支機械手臂），應改用內建的 `ResourceArbiter<TReq, TRes>`（見模式二之二），而非單一 Handshake。

傳統 PLC 常以兩個布林旗標（`bReq` / `bAck`）手動互改，最常因忘記清零、重複觸發、逾時重試吃到舊完成訊號，或雙方清旗標時序錯亂而卡機。將握手封裝為帶序號（`RequestId`）與角色介面隔離的單一原語即可根治：

```text
Idle ──(A: TryRequest → reqId)──▶ Requested ──(B: TryAccept → reqId, cmd)──▶ Busy
  ▲                                                                            │
  │                                                         (B: Complete/Fail with reqId)
  │                                                                            ▼
  └────────────(A: TryTakeResult(reqId) 自動歸回 Idle)────────────── Completed / Faulted
```

> **逾時與取消防呆**：若站 A 等待逾時或單站中止，可呼叫 `Cancel(reqId)`（或交由整機 `Reset()`）結束本次請求；由於 `Complete(reqId, res)` / `Fail(reqId, err)` 皆須比對 `reqId`，站 B 遲到的舊完成結果會被自動忽略，不會污染站 A 的下一次請求。

```csharp
public enum HandshakeState : byte { Idle = 0, Requested, Busy, Completed, Faulted }

public readonly record struct HandshakeOutcome<TRes>(bool IsSuccess, TRes? Result, string? Error);

// 請求方介面（只注入給站 A）
public interface IHandshakeRequester<in TReq, TRes>
{
    HandshakeState State { get; }
    bool TryRequest(TReq command, out long requestId);
    bool TryTakeResult(long expectedRequestId, out HandshakeOutcome<TRes> outcome);
    bool Cancel(long expectedRequestId);
}

// 執行方介面（只注入給站 B）
public interface IHandshakeResponder<TReq, in TRes>
{
    HandshakeState State { get; }
    bool TryAccept(out long requestId, [MaybeNullWhen(false)] out TReq command);
    bool Complete(long requestId, TRes result);
    bool Fail(long requestId, string error);
}

// 單一 Scan Thread 內使用；協調層保留具體實例以供 Reset() 與監控快照讀取
public sealed class StationHandshake<TReq, TRes> :
    IHandshakeRequester<TReq, TRes>, IHandshakeResponder<TReq, TRes>
{
    private long _nextRequestId;
    private long _activeRequestId;
    private TReq? _command;
    private HandshakeOutcome<TRes> _outcome;
    private volatile HandshakeState _state = HandshakeState.Idle;

    public HandshakeState State => _state;

    public long ActiveRequestId => Volatile.Read(ref _activeRequestId);

    public bool TryRequest(TReq command, out long requestId)
    {
        if (_state != HandshakeState.Idle) { requestId = 0; return false; }
        requestId = ++_nextRequestId;
        Volatile.Write(ref _activeRequestId, requestId);
        _command = command;
        _outcome = default;
        _state = HandshakeState.Requested;
        return true;
    }

    public bool TryAccept(out long requestId, [MaybeNullWhen(false)] out TReq command)
    {
        if (_state != HandshakeState.Requested) { requestId = 0; command = default; return false; }
        requestId = _activeRequestId;
        command = _command!;
        _command = default;
        _state = HandshakeState.Busy;
        return true;
    }

    public bool Complete(long requestId, TRes result)
    {
        if (_state != HandshakeState.Busy || requestId != _activeRequestId) return false;
        _outcome = new(true, result, null);
        _state = HandshakeState.Completed;
        return true;
    }

    public bool Fail(long requestId, string error)
    {
        if (_state != HandshakeState.Busy || requestId != _activeRequestId) return false;
        _outcome = new(false, default, error);
        _state = HandshakeState.Faulted;
        return true;
    }

    public bool TryTakeResult(long expectedRequestId, out HandshakeOutcome<TRes> outcome)
    {
        if (_state is not (HandshakeState.Completed or HandshakeState.Faulted) || expectedRequestId != _activeRequestId)
        {
            outcome = default;
            return false;
        }
        outcome = _outcome;
        Reset();
        return true;
    }

    public bool Cancel(long expectedRequestId)
    {
        if (_state == HandshakeState.Idle || expectedRequestId != _activeRequestId) return false;
        Reset();
        return true;
    }

    public void Reset()
    {
        Volatile.Write(ref _activeRequestId, 0);
        _command = default;
        _outcome = default;
        _state = HandshakeState.Idle;
    }
}
```

- **角色隔離**：站 A 僅注入 `IHandshakeRequester<TReq, TRes>`、站 B 僅注入 `IHandshakeResponder<TReq, TRes>`，杜絕站 A 誤呼叫 `Complete` 或站 B 誤呼叫 `TryRequest`。
- **重置與安全紀律**：在整機 `Reset` 或 `E-Stop` 復機時，可透過 `ScanCoordinator.OnReset` 掛勾在 `ResetAll()` 的 `_cycleGate` 鎖定區間內（所有站別已重設為 `Idle`、尚未清除中斷與發布快照前）統一呼叫所有 Handshake 與 Interlock 的清理邏輯，避免與進行中的 Tick 競態並杜絕殘留請求導致復機後誤動作。
- **可觀測性**：UI 監控面板可透過協調層快照列出所有 Handshake 當前狀態（`Idle` / `Requested` / `Busy` / `Completed` / `Faulted`），現場卡機時一眼看出「哪一站正在等哪一站」。

---

### 模式二之二：`ResourceArbiter<TReq, TRes>`（Many-to-1 多站共用資源仲裁）

> **實作狀態**：此原語已內建於 `StateMachine.Core`（[ResourceArbiter.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/ResourceArbiter.cs)）。

適用於多個獨立站別共用單一受限資源（例如多工位共用一支機械手臂、共用相機量測頭或共用測試站）的 **Many-to-1** 場景：

- **角色與身份隔離**：組裝層透過 `arbiter.CreateRequester("BayA")` 為每個請求站建立專屬 `IResourceRequester<TReq, TRes>`（同名重複註冊即拋例外），資源站僅注入 `IResourceResponder<TReq, TRes>`。各站僅能查詢、領取或取消自己發出的 `requestId`，杜絕跨站誤領或互取消。
- **排程策略（`ArbitrationPolicy`）**：
  - `PriorityFifo`（預設）：高優先權（`priority`）優先取得資源，同優先權依嚴格 FIFO。
  - `FairRoundRobin`：高優先權仍優先，同最高優先權內依 `CreateRequester` 註冊順序輪流服務，防止高頻站別餓死其餘站別。
- **嚴格有界配額與管線重疊**：單站配額（`MaxPendingPerRequester`）與總容量（`Capacity`）同時計入 `Queued + Busy + UnconsumedResult`，避免忘記取回結果的站別耗盡資源；資源端呼叫 `Complete` / `Fail` 即解除 `IsBusy`，下一週期可立即接收他站請求。
- **全生命週期取消與可觀測性**：支援於 `Queued` / `Busy` / `Completed` / `Faulted` 任意階段 `Cancel(requestId)` 並免疫資源端遲到回報；UI 可透過 `CurrentSnapshot`（`Volatile.Read`）即時讀取 `ResourceArbiterSnapshot`。

```csharp
var arbiter = new ResourceArbiter<PickCmd, PickResult>(
    capacity: 8,
    maxPendingPerRequester: 1,
    policy: ArbitrationPolicy.FairRoundRobin);

var bayAReq = arbiter.CreateRequester("BayA");
var bayBReq = arbiter.CreateRequester("BayB");
IResourceResponder<PickCmd, PickResult> robotResponder = arbiter;
```

---

### 模式三：背景周邊與跨子系統通訊

1. **背景非同步周邊 → `AsyncResultSlot<T>`（已內建於 `StateMachine.Core`）**
   - 適用於任何跑在獨立背景執行緒的周邊作業（影像辨識、條碼掃描、雷射測高、秤重、扭力曲線、外部 API）。
   - 透過 `Arm(seq)` → 派發背景工作（顯式傳入 `seq`）→ 背景 `Publish(seq, value)` → 主迴圈 `TryConsume(seq, out value)`，以無鎖 CAS 與 `SequenceId` 防呆確保不阻塞 Scan Loop，且遲到的舊序號結果會被自動丟棄。
   - **兩條關鍵紀律**：
     - **先 `Arm(seq)` 再派發，且必須把 `seq` 當參數傳入背景任務**：背景執行緒絕不可回頭讀取 `slot.ArmedSequenceId` 來 `Publish`，否則主迴圈一旦進入下一個序號，舊任務會誤寫成新序號而破壞防呆。
     - **以結果型別包裝失敗／例外**：建議讓 `T` 為不可變結果型別（例如 `Result<TData, TError>`），確保背景作業發生例外或通訊錯誤時也能主動 `Publish` 失敗結果，讓主迴圈立即轉入異常處理，不必乾等 Step Timeout。

2. **上行：低頻弱耦合系統整合 → 非阻塞 Bounded Channel ＋ Event Bus / Actor Supervisory Plane**
   - 適用於警報彙整、產能統計、歷史 Log、MES / SECS-GEM 上報、三色燈與整機模式協調（例如 ISA-88 / PackML）。
   - **非阻塞邊界**：底層 Scan Thread **嚴禁使用同步 C# `event` 直接呼叫訂閱者，或執行阻塞／`await` 寫入**。應將不可變事件寫入有界非阻塞 `Channel<T>`（例如設定 `BoundedChannelFullMode.DropOldest` 或 `DropWrite` 搭配遺失計數器），再由上層背景 Consumer 轉送至 Event Bus 或 Actor（如 Proto.Actor / Akka.NET），確保周邊通訊異常或資料庫延遲絕不會反壓拖慢控制迴圈。

3. **下行：UI / Supervisory → Control Plane 控制指令**
   - **一般操作指令**（Start / Pause / 切換配方 / 手動觸發）：由 UI 或上層寫入無鎖 Command Queue（如 `ConcurrentQueue<TCommand>`），並於 `ScanCoordinator.OnBeforeScan` 統一由 Scan Thread 批次消費套用，維持控制層單一寫入執行緒的確定性。
   - **緊急安全中斷**（E-Stop / 安全光柵／門鎖）：走無鎖中斷入口（如 `ScanCoordinator.TriggerInterrupt`），確保不需等待指令佇列即可於下一個週期最開頭攔截並觸發全站 Abort。

---

## 3. 選型速查表

| 需求場景 | 避免寫法 | 建議原語 |
| :--- | :--- | :--- |
| 防撞、軸清場、感測器到位互鎖 | `static bool Safe` | **DI 各自實例化 Interlock + Single-Writer 唯讀介面（Fail-Safe 命名）** |
| 1-to-1 站 A 觸發站 B 執行並等待完成 | 兩支 `static bool Req / Done` | **`StationHandshake<TReq, TRes>`**（`StateMachine.Core` 已內建，Requester / Responder 介面隔離 + `RequestId`） |
| 多站共用單一資源（Many-to-1 派工） | 共享旗標輪詢搶資源 | **`ResourceArbiter<TReq, TRes>`**（`StateMachine.Core` 已內建，Requester 身份隔離 + `PriorityFifo` / `FairRoundRobin` + 有界配額） |
| 背景非同步周邊結果交接（相機／條碼／儀器） | 共享欄位 + `lock` | **`AsyncResultSlot<T>`**（`StateMachine.Core` 已內建，建議搭配 `Result<TData, TError>`） |
| 上行：警報、Log、產能報表、MES、多機群控 | 同步 `event` / `ShareMemory` / `SendMessage` | **非阻塞 Bounded `Channel<T>` → Event Bus 或 Actor（Proto.Actor / Akka.NET）** |
| 下行：UI 操作指令與緊急停止 | UI 執行緒直接改站別狀態 | **Command Queue（`OnBeforeScan` 消費）＋ 無鎖 `TriggerInterrupt`** |
