# Tasks — Demo Screenshots

- [x] Task 1: Capture `PizzaOrder.Demo` screenshots into `docs/screenshots/` (`pizza-order-monitor.png`, `pizza-order-designer.png`)
  - 驗收指令：`file docs/screenshots/pizza-order-*.png && ls -lh docs/screenshots/pizza-order-*.png`（並確認影像尺寸與色彩分布正常、非全黑／全白空白）
- [x] Task 2: Capture `WaferDicing.Demo` screenshots into `docs/screenshots/` (`wafer-dicing-monitor.png`, `wafer-dicing-running.png`, `wafer-dicing-designer.png`)
  - 驗收指令：`file docs/screenshots/wafer-dicing-*.png && ls -lh docs/screenshots/wafer-dicing-*.png`（並確認影像尺寸與色彩分布正常、非全黑／全白空白）

## 驗收條件
- 情境 1：`docs/screenshots/pizza-order-monitor.png` 與 `docs/screenshots/pizza-order-designer.png` 存在、為有效 PNG（約 1600x960），且清晰呈現 `PizzaOrder.Demo` 視窗內容。
- 情境 2：`docs/screenshots/wafer-dicing-monitor.png`、`docs/screenshots/wafer-dicing-running.png` 與 `docs/screenshots/wafer-dicing-designer.png` 存在、為有效 PNG（約 1600x960），且清晰呈現 `WaferDicing.Demo` 視窗內容。
- 情境 3：`git status -s` 無任何應用程式原始碼修改或殘留暫存腳本。

## 驗證閘門
```bash
file docs/screenshots/*.png && ls -lh docs/screenshots/*.png
```
