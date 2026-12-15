# Demo Screenshots (`demo-screenshots`)

## 類型
新功能（文件與示範截圖）

## 為什麼做
為專案 `README.md` 與 `README.en.md` 補齊 `samples/PizzaOrder.Demo` 與 `samples/WaferDicing.Demo` 的實際執行畫面截圖，並統一存放於 `docs/screenshots/` 資料夾，讓讀者能直接檢視 Monitor／Designer 與工業 HMI 介面。

## 要改什麼
- 擷取 `samples/PizzaOrder.Demo` 桌面應用畫面並儲存至 `docs/screenshots/`：
  - `docs/screenshots/pizza-order-monitor.png`（Monitor 模式，盡可能於運行中顯示狀態轉移與遙測資訊）
  - `docs/screenshots/pizza-order-designer.png`（Designer 模式，若切換成功）
- 擷取 `samples/WaferDicing.Demo` 桌面應用畫面並儲存至 `docs/screenshots/`：
  - `docs/screenshots/wafer-dicing-monitor.png`（Clean-Room HMI 初始／Monitor 畫面，顯示 Cassette N-Slot 狀態列、互鎖指示與狀態機流程）
  - `docs/screenshots/wafer-dicing-running.png`（Homed + Load Recipe + Running 運行中畫面，顯示活躍節點與晶圓處理狀態）
  - `docs/screenshots/wafer-dicing-designer.png`（Designer 模式）
- **實作指引與邊界**：
  - 使用 `xvfb-run -a -s "-screen 0 1600x960x24"` 以無頭虛擬螢幕啟動 Avalonia 桌面應用，避免干擾使用者桌面。
  - 視窗啟動並完成渲染後，可使用 `xdotool` 點擊畫面按鈕（如 Start / Home / Load Recipe / Designer 切換）後以 ImageMagick `import -window root <out.png>` 擷取 PNG。
  - **禁止修改任何 C# / AXAML 應用程式原始碼**；若過程中有建立任何暫存腳本，完成後必須刪除。
  - 每次擷取完成後立即結束背景 demo 程序，並驗證輸出 PNG 為非空白有效圖片。

## 影響範圍
- 新增：`docs/screenshots/*.png`
- 不動任何 `src/`、`samples/`、`tests/` 程式碼
