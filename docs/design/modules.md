# 功能區塊

> **何時讀**：要決定程式該放哪裡，或新增類別、專案時。

系統切成 12 個區塊，放在 6 個專案裡。每個區塊只負責一件事，可以單獨開發、測試與審查。

## 全貌

```mermaid
flowchart TB
  subgraph SIM["模擬器程序"]
    subgraph CORE["Plant.Core"]
      A1["A1 機組模型"]
      A2["A2 自動控制"]
      A3["A3 跳機保護"]
    end
    subgraph HOST["Plant.Simulator"]
      A4["A4 Modbus 伺服器"]
      A5["A5 故障注入"]
    end
  end
  subgraph SRV["SCADA 伺服器程序：Scada.Server"]
    B1["B1 資料採集"]
    B2["B2 警報引擎"]
    B3["B3 歷史與稽核"]
    B4["B4 指令服務"]
    B5["B5 登入、權限與推送"]
  end
  C1["C1 中控畫面<br/>Scada.Hmi"]
  C2["C2 獨立操作站<br/>Plant.Station"]
  C1 <-->|HTTP、SignalR| B5
  B1 -->|讀取| A4
  B4 -->|寫入命令區| A4
  C2 ==>|直接連線| HOST
```

第 6 個專案是 `Shared`，只放訊息格式，供 `Scada.Server` 與 `Scada.Hmi` 共用，本身沒有功能。

## 區塊清單

| 區塊 | 只負責 | 不負責 | 階段 |
| --- | --- | --- | --- |
| A1 機組模型 | 計算鍋爐、汽機、發電機的物理變化 | 決定閥門與泵該怎麼動 | M1 |
| A2 自動控制 | 六個控制迴路、備用泵自啟 | 跳機判斷 | M1、M2 |
| A3 跳機保護 | 跳機條件、連動、自保持、首出原因 | 顯示警報 | M2 |
| A4 Modbus 伺服器 | 點位轉成暫存器、檢查並執行命令 | 物理計算 | M2 |
| A5 故障注入 | 讓設備或感測器故障、重置機組 | 處理故障後果 | M2 |
| B1 資料採集 | 定時讀取、換算單位、標示品質 | 判斷好壞 | M3 |
| B2 警報引擎 | 警報狀態、死區、抑制、擱置 | 跳機 | M4 |
| B3 歷史與稽核 | 寫入與查詢資料庫 | 決定誰能查 | M3、M5 |
| B4 指令服務 | 範圍檢查、寫入、回讀比對 | 畫面確認視窗 | M5 |
| B5 登入、權限與推送 | API、身分、角色、即時推送 | 業務計算 | M3、M5 |
| C1 中控畫面 | 顯示資料、接受操作 | 任何安全判斷 | M3 到 M5 |
| C2 獨立操作站 | 緊急按鈕、教官操作 | 經過 SCADA | M2 |

## 接點與電力報表的實作位置

| 區塊 | 檔案與責任 |
| --- | --- |
| B1、B3 | `LiveWorker` 將採集快照交給 `Storage/DiJournal.cs` 比對接點變化。一般點位歷史仍由 `Storage/History.cs` 儲存。 |
| B3 | `Storage/EnergyReports.cs` 從功率歷史計算分期電量及涵蓋率，同檔的 `MapEnergyReports` 負責註冊查詢路由。 |
| B5 | `Operations/DiEndpoints.cs` 提供接點查詢及設定入口。`Operations/DiSettings.cs` 檢查工程師權限和站別點位，保存設定與稽核。 |
| C1 | `PlantView`、`CommunicationsView`、`ContactsView` 共用 `Overview`。站別明細和趨勢各自開窗。`DiMonitoring.cs` 處理設定及紀錄查詢，`ReportsWindow.cs` 負責報表與列印，`EnergyWorkbook.cs` 產生 Excel 活頁簿。 |

介面與計算規則見[系統架構](architecture.md)。操作入口見[操作手冊](../DEMO.md)。

## 依賴規則

- `Plant.Core` 不依賴任何其他專案，因此不需要網路與畫面就能測試。
- `Scada.Server` 與 `Scada.Hmi` 不得引用任何 `Plant.*` 專案，只能透過通訊取得資料。
- `Scada.Hmi` 只連 `Scada.Server`，不直接連 Modbus。
- `Plant.Station` 只連 `Plant.Simulator`，不經過 `Scada.Server`。
- `Shared` 不得放計算邏輯。

SCADA 端不能引用機組程式，是為了確保日後能換成真實 PLC。

## 需要細節時

<details>
<summary>資料夾配置</summary>

```text
SCADA
├─ src
│  ├─ Shared             訊息格式
│  ├─ Plant.Core
│  │  ├─ Model           A1
│  │  ├─ Control         A2
│  │  └─ Protection      A3
│  ├─ Plant.Simulator
│  │  ├─ Modbus          A4
│  │  └─ Faults          A5
│  ├─ Plant.Station      C2（WPF）
│  ├─ Scada.Server
│  │  ├─ Acquisition     B1
│  │  ├─ Alarms          B2
│  │  ├─ Storage         B3 歷史、接點、報表
│  │  ├─ Operations      B4 指令，B5 登入與權限，B3 稽核
│  │  └─ Access          B5 即時推送、來源檢查
│  └─ Scada.Hmi          C1（WPF）
└─ tests
   ├─ Plant.Core.Tests
   ├─ Plant.Simulator.Tests
   ├─ Scada.Server.Tests
   ├─ Scada.Hmi.Tests
   └─ Test-*.ps1         畫面、啟動腳本與展示包測試
```

</details>

<details>
<summary>各區塊如何單獨測試</summary>

| 區塊 | 測試方式 |
| --- | --- |
| A1、A2、A3 | 直接呼叫類別，用固定步長快轉時間 |
| A4、A5 | 啟動模擬器，用 Modbus 用戶端讀寫 |
| B1 | 連到假的 Modbus 伺服器，模擬斷線與異常值 |
| B2 | 餵入一串數值，檢查警報狀態變化 |
| B3 | 使用暫時的 SQLite 檔案 |
| B4、B5 | 呼叫 API，檢查結果碼、權限與稽核紀錄 |
| C1 | `Scada.Hmi.Tests` 測總覽狀態、趨勢、列印與匯出，`tests/Test-*.ps1` 操作真實視窗 |
| C2 | `Test-Scenarios.ps1`、`Test-Buttons.ps1` 操作教官站，畫面外觀以人工檢查 |

</details>
