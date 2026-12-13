# Tasks: `resource-arbiter`

## 實作任務

- [x] **1. 實作 `ResourceArbiter<TReq, TRes>` 核心、角色隔離介面、`PriorityFifo` 排程與有界配額**
  - 建立 `src/StateMachine.Core/ResourceArbiter.cs`：定義 `ArbiterRequestState`、`ArbitrationPolicy`、`ResourceOutcome<TRes>`、`ResourceArbiterSnapshot`、`IResourceRequester<in TReq, TRes>`、`IResourceResponder<TReq, in TRes>` 與 `ResourceArbiter<TReq, TRes>`。
  - 實作 `CreateRequester(string requesterId)` 角色與身份隔離、嚴格有界總配額與單站配額、管線重疊（`Complete`/`Fail` 即釋放 `IsBusy`），以及 `PriorityFifo` 排程。
  - 於 `tests/StateMachine.Core.Tests/ResourceArbiterTests.cs` 撰寫對應行為測試。

- [x] **2. 實作 `FairRoundRobin` 公平輪詢、全生命週期 `Cancel`、遲到防呆與 `Reset()` 單調性**
  - 驗證並完善 `ArbitrationPolicy.FairRoundRobin` 在多站持續送單下的無飢餓輪詢與最高優先權規則。
  - 驗證並完善 `Cancel(expectedRequestId)` 於 `Queued` / `Busy` / `Completed` / `Faulted` 四種狀態的行為、`IsRequestActive(requestId)` 與遲到 `Complete`/`Fail` 免疫，以及 `Reset()` 後序號單調遞增與既有用戶端句柄復用。

- [x] **3. 補齊 `CurrentSnapshot` 即時快照與多站 `ScanCoordinator` 端對端整合測試**
  - 驗證 `ResourceArbiterSnapshot` 在每次轉換皆即時更新 `IsBusy`、`ActiveRequestId`、`ActiveRequesterId`、`QueuedCount`、`UnconsumedResultCount` 與 `Capacity`。
  - 新增 3 個請求站共用 1 個資源工作站的 `ScanCoordinator` 端對端整合測試，涵蓋高優先權插隊、故障結果回傳，以及 E-Stop 後 `ResetAll()` 乾淨復歸。

- [ ] **4. 更新 `docs/inter-machine-communication.md` 文件**
  - 補充 `StateMachine.Core` 已內建 `ResourceArbiter<TReq, TRes>` 的完整架構說明、API 範例與選型速查表。

---

## 驗收條件

1. **情境：多站共用單一資源與角色／配額隔離**
   - 3 個站別透過各自 `IResourceRequester` 送出請求，同優先權依 FIFO、高優先權依 `priority` 優先取得執行權；單站未領取結果前仍受 `MaxPendingPerRequester` 限制，不會因忘記領取而無限佔用總容量；站 A 無法查看、領取或取消站 B 的 `requestId`。
2. **情境：管線重疊與公平輪詢（`FairRoundRobin`）**
   - 資源方呼叫 `Complete` 或 `Fail` 後，`IsBusy` 立即歸零，下一週期可立刻 `TryAccept` 下一站請求（不需等待前一站呼叫 `TryTakeResult`）；在 `FairRoundRobin` 模式下，連續送單的高頻站別不會餓死其他同優先權站別。
3. **情境：執行中取消與遲到結果防呆**
   - 站別於 `Busy` 狀態呼叫 `Cancel(oldId)` 後，資源方立即恢復可接單（`IsRequestActive(oldId) == false`），資源方對 `oldId` 補呼叫 `Complete` / `Fail` 回傳 `false`，絕不污染後續新請求。
4. **情境：`ScanCoordinator` 多站整合與 `ResetAll` 復歸**
   - 在 `ScanCoordinator` 週期排程下，3 個站別與 1 個共用工作站可完成多輪派工、優先權插隊與失敗隔離；於工作執行中觸發 E-Stop 並經 `OnReset` 呼叫 `arbiter.Reset()` 後，所有站別可立即重新請求並保持序號單調遞增。

---

## 驗證閘門

每完成一條任務打勾前，以下指令皆須實際執行並以 exit code `0` 通過：

```bash
/usr/bin/dotnet build AvaloniaTStateMachine.slnx --no-restore -warnaserror
/usr/bin/dotnet test AvaloniaTStateMachine.slnx --no-build --nologo -v minimal
```
