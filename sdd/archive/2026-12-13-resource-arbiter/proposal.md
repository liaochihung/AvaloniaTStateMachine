# Proposal: `resource-arbiter`

- **類型**：新功能
- **建議分支**：`feat/resource-arbiter`
- **階段**：擴充階段 — `StateMachine.Core` 內建 Many-to-1 資源仲裁器原語（`ResourceArbiter<TReq, TRes>`）

---

## 為什麼做

`StateMachine.Core` 現有的 [StationHandshake.cs](file:///home/jack/projects/AvaloniaTStateMachine/src/StateMachine.Core/StationHandshake.cs) 僅支援 **1-to-1** 站對站交接。但在實際多工位自動化設備中，經常有多個獨立站別同時共用單一稀缺資源（**Many-to-1**，例如雙工位共用一支機械手臂、多站共用相機量測頭或共用烘烤爐）。

正如 [跨狀態機通訊架構指南](file:///home/jack/projects/AvaloniaTStateMachine/docs/inter-machine-communication.md) 所指出，若缺乏專用的 Many-to-1 資源仲裁原語，開發者容易退回「共享旗標輪詢搶資源」而引發飢餓、互相覆蓋或錯收他人結果。因此於 `StateMachine.Core` 補齊 `ResourceArbiter<TReq, TRes>`，提供角色介面隔離、優先權／公平輪詢排程、有界配額與跨站結果隔離。

---

## 要改什麼

在 `StateMachine.Core` 新增 `ResourceArbiter<TReq, TRes>` 及其公開角色契約與不可變快照：

### 1. 對外公開邊界（`StateMachine.Core`）
- **狀態與策略列舉**：
  - `ArbiterRequestState`：`Unknown` / `Queued` / `Busy` / `Completed` / `Faulted`
  - `ArbitrationPolicy`：`PriorityFifo` / `FairRoundRobin`
- **結果與觀測快照**：
  - `ResourceOutcome<TRes>(bool IsSuccess, TRes? Result, string? Error)`
  - `ResourceArbiterSnapshot(bool IsBusy, long? ActiveRequestId, string? ActiveRequesterId, int QueuedCount, int UnconsumedResultCount, int Capacity)`
- **角色隔離介面**：
  - `IResourceRequester<in TReq, TRes>`（透過 `arbiter.CreateRequester(string requesterId)` 取得）：
    - `RequesterId`、`PendingCount`、`GetRequestState(long requestId)`
    - `TryRequest(TReq command, out long requestId, int priority = 0)`
    - `TryTakeResult(long expectedRequestId, out ResourceOutcome<TRes> outcome)`
    - `Cancel(long expectedRequestId)`
  - `IResourceResponder<TReq, in TRes>`（由 `ResourceArbiter<TReq, TRes>` 實作）：
    - `IsBusy`、`PendingCount`、`IsRequestActive(long requestId)`
    - `TryAccept(out long requestId, [MaybeNullWhen(false)] out string requesterId, [MaybeNullWhen(false)] out TReq command)`
    - `Complete(long requestId, TRes result)`
    - `Fail(long requestId, string error)`
- **核心協調實例 `ResourceArbiter<TReq, TRes>`**：
  - 建構參數：`capacity = DefaultCapacity (16)`、`maxPendingPerRequester = DefaultMaxPendingPerRequester (1)`、`policy = ArbitrationPolicy.PriorityFifo`。
  - `CreateRequester(string requesterId)`（防重複註冊同名 `requesterId`）。
  - `CurrentSnapshot`（透過 `Volatile.Read` 讀取不可變 `ResourceArbiterSnapshot`）。
  - `Reset()`（供 `ScanCoordinator.OnReset` 清理佇列、執行中請求與未取結果，並保留單調遞增序號與既有 Requester 控制代碼）。

### 2. 文件更新
- 更新 [inter-machine-communication.md](file:///home/jack/projects/AvaloniaTStateMachine/docs/inter-machine-communication.md)，補上 `ResourceArbiter<TReq, TRes>` 使用規範與選型速查表。

---

## 狀態與不變量

### States（合法狀態集合）
- 單一請求生命週期 `ArbiterRequestState`：`Queued` → `Busy` → `Completed` / `Faulted`（經 `TryTakeResult` 或 `Cancel` 後結束並移除，查詢回傳 `Unknown`）。
- 資源佔用狀態：`IsBusy == false`（無進行中請求）或 `IsBusy == true`（`ActiveRequestId != null`）。

### Commands / Events（觸發狀態轉換）
- **請求方**：`TryRequest(command, out requestId, priority)`、`TryTakeResult(expectedRequestId, out outcome)`、`Cancel(expectedRequestId)`。
- **執行方**：`TryAccept(out requestId, out requesterId, out command)`、`Complete(requestId, result)`、`Fail(requestId, error)`。
- **協調層**：`Reset()`。

### Illegal transitions（明確禁止的轉換）
- 總活躍數已達 `Capacity` 或該站別活躍數已達 `MaxPendingPerRequester` 時，嚴禁 `TryRequest` 寫入（回傳 `false`）。
- `IsBusy == true` 時嚴禁 `TryAccept` 接受第二筆請求（回傳 `false`）。
- 站 A 嚴禁透過自己的 `IResourceRequester` 讀取、領取或取消站 B 的 `requestId`（`GetRequestState` 回 `Unknown`，`TryTakeResult` / `Cancel` 回 `false`）。
- 對已取消或已結束之舊 `requestId` 呼叫 `Complete` / `Fail` 嚴禁生效（回傳 `false`）。
- 重複呼叫 `CreateRequester` 註冊同一個 `requesterId` 拋出 `ArgumentException`。

### Invariants（任何時候都必須成立的不變量）
1. **嚴格有界配額不變量**：對任一 `requesterId`，`Queued + Busy + UnconsumedResult <= MaxPendingPerRequester`；全仲裁器 `QueuedCount + (IsBusy ? 1 : 0) + UnconsumedResultCount <= Capacity`。
2. **執行方管線重疊不變量**：`Complete` / `Fail` 立即清除 `IsBusy` 並將結果移入待領區，無需等待請求方呼叫 `TryTakeResult` 即可於下個週期 `TryAccept` 下一筆請求。
3. **跨站隔離不變量**：請求方只能觀測、領取與取消自己所發出的 `requestId`。
4. **排程確定性不變量**：`PriorityFifo` 依高優先權優先、同優先權嚴格 FIFO；`FairRoundRobin` 於同最高優先權內依註冊順序輪流服務不飢餓。
5. **序號單調遞增不變量**：含 `Reset()` 在內，新發出之 `requestId` 永遠嚴格大於歷史所有序號，遲到結果永不污染新請求。
6. **快照一致與無鎖讀取不變量**：每次狀態變異皆原子發布不可變 `ResourceArbiterSnapshot`，UI 可透過 `Volatile.Read` 零鎖讀取。

### Idempotency（重複指令與邊界）
- 重複呼叫 `TryTakeResult(id)` 或 `Cancel(id)`：第二次回傳 `false`，無副作用。
- 重複呼叫 `Complete(id, ...)` / `Fail(id, ...)`：僅首次生效，後續回傳 `false`。
- 重複呼叫 `Reset()`：冪等安全，序號保持單調遞增，既有 `IResourceRequester` 仍可繼續使用。

### External boundaries（外部邊界）
- 建構參數越界（`capacity <= 0`、`maxPendingPerRequester <= 0`、`maxPendingPerRequester > capacity`）於建構期立即拋出 `ArgumentOutOfRangeException`。
- `CreateRequester(null/whitespace)` 或重複 `requesterId` 立即拋出 `ArgumentException`。

---

## 影響範圍

### 新增檔案
- `src/StateMachine.Core/ResourceArbiter.cs`
- `tests/StateMachine.Core.Tests/ResourceArbiterTests.cs`

### 修改既有檔案
- `docs/inter-machine-communication.md`
