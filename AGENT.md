# 電廠中控室 SCADA 模擬系統

用 C# 模擬一座虛構的 100 MW 燃氣機組與它的中控室，不需要實體設備。目的是求職作品集，作者是 C# 初學者。

## 目前狀態

- **階段**：M1 至 M6 已完成跨階段複審，[v1.1.0](docs/releases/v1.1.0.md) 已於 2026-12-24 發佈。使用方式見[操作手冊](docs/DEMO.md)。
- **審查**：2026-12-23 的發現與處理結果見[修正紀錄](docs/plan/review-log.md)。
- **下一步**：依 [M6](docs/plan/M6.md) 完成乾淨環境驗收與示範影片，再補各階段的口頭解說與[正式簽核](docs/plan/roadmap.md#尚未簽核)。
- **環境**：Visual Studio 2026 與 .NET 10 SDK 已安裝。

## 怎麼讀這份文件

資訊分三層，**只讀當下工作需要的檔案，不要一次全部載入**。

1. **本檔**：狀態、不可違反的規則、去哪裡找。每次都讀。
2. **`docs/design/`、`docs/plan/`**：某個主題怎麼設計、某個階段怎麼做。做到才讀。
3. **`docs/reference/`**：點位、定值等對照表。需要確切數值時才查。

| 你要做的事 | 先讀 | 需要數值時再查 |
| --- | --- | --- |
| 準備發佈或升級 | [版本說明](docs/releases/v1.1.0.md)、[M6](docs/plan/M6.md) | [安裝與發佈](docs/setup.md) |
| 開始或繼續目前階段 | [M6](docs/plan/M6.md) | [驗收測試](docs/reference/acceptance-tests.md) |
| 決定程式放哪個區塊 | [功能區塊](docs/design/modules.md) | |
| 審查寫好的程式 | [Code Review 流程](docs/plan/code-review.md) | |
| 查審查發現與修正結果 | [修正紀錄](docs/plan/review-log.md) | |
| 看整體進度與簽核 | [路線圖](docs/plan/roadmap.md) | |
| 判斷功能該不該做 | [範圍](docs/design/scope.md) | |
| 寫機組模型 | [模擬對象](docs/design/plant-model.md) | [點位表](docs/reference/tags.md) |
| 寫自動控制 | [控制迴路](docs/design/control.md) | [點位表](docs/reference/tags.md) |
| 寫跳機保護 | [控制迴路](docs/design/control.md) | [保護因果表](docs/reference/trip-matrix.md) |
| 新增專案、套件或通訊 | [系統架構](docs/design/architecture.md) | [點位表](docs/reference/tags.md) |
| 做 WPF 畫面 | [畫面設計](docs/design/hmi.md) | [點位表](docs/reference/tags.md) |
| 做警報 | [警報行為](docs/design/alarms.md) | [警報表](docs/reference/alarm-table.md) |
| 做指令、登入、稽核 | [指令與權限](docs/design/commands-security.md) | [點位表](docs/reference/tags.md) |
| 環境有問題 | [安裝手冊](docs/setup.md) | |
| 寫履歷或準備面試 | [履歷與面試](docs/resume.md) | |

## 不可違反的規則

1. **保護邏輯只放在模擬器的虛擬 PLC**，SCADA 當機時仍須能跳機。
2. **所有寫入都經過命令區**，SCADA 與控制器各自檢查一次範圍。
3. **控制器只綁定 `127.0.0.1`**，不連接任何真實設備。
4. **數值以 `docs/reference/` 為準**。要改定值時先改文件，再改程式。
5. **專案一律用 `net10.0` 或 `net10.0-windows`**，因為本機預設的 SDK 是 11。

## 工作方式

- 一次只做計畫中的一個步驟，順序固定：寫程式 → 測試 → [Code Review](docs/plan/code-review.md) → 修正 → 說明結果。
- 一次只改一個功能區塊；需要同時改兩個以上時，先說明原因。
- 沒通過審查的步驟不算完成，不得勾選，也不得進入下一步。
- 用繁體中文溝通；第一次出現的 C# 或電廠概念，用一兩句話解釋。
- 程式碼以好懂為先，作者必須能在面試時講解每一段。
- 測試沒過就如實說明，不要放寬驗收標準來過關。
- Git 提交與上傳，由使用者要求時才做。

## 維護這份文件

- 本檔保持在 80 行以內；細節寫到下層，這裡只放連結。
- 階段或步驟完成時，更新「目前狀態」、[路線圖](docs/plan/roadmap.md)與該階段計畫的勾選框。
- 進入新階段時才寫它的計畫檔，並把上表「目前階段」改指向它。階段結束後把仍有用的內容併入設計文件或審查紀錄，再刪除計畫檔。
- `docs/` 是唯一依據；claude.ai 上的產品設計手冊與安裝手冊是 2026-12-24 同步的副本。

## Agent skills

使用 [mattpocock/skills](https://github.com/mattpocock/skills) 外掛；與上面的規則衝突時，以本檔為準。

- **Issue tracker**：規格與工作單放在公開的 GitHub Issues（`DAGAGA82D/SCADA`），見 [issue-tracker](docs/agents/issue-tracker.md)。
- **Triage labels**：使用五個預設標籤，見 [triage-labels](docs/agents/triage-labels.md)。
- **Domain docs**：single-context，見 [domain](docs/agents/domain.md)。
