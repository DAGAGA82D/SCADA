# 系統架構

> **何時讀**：新增專案、選套件，或處理程序之間的通訊時。

系統分成模擬器與 SCADA 伺服器兩個獨立程序，兩者之間只用 Modbus TCP 溝通。日後換成真實 PLC 時，只需更換模擬器這一端與點位設定。

```mermaid
flowchart TB
  OPS["操作員站<br/>監看與下指令"]
  ALM["警報與趨勢站<br/>處理警報、查歷史"]
  EWS["工程師站<br/>維護點位與定值"]
  subgraph DIRECT["獨立操作站"]
    PANEL["緊急操作盤<br/>三個跳脫按鈕"]
    INST["教官站<br/>故障注入與重置"]
  end
  subgraph SCADA["SCADA 伺服器"]
    API["API、登入驗證與即時推送"]
    ACQ["採集服務<br/>換算與品質"]
    ENG["警報引擎<br/>判斷與抑制"]
    CMD["指令服務<br/>檢查與回讀"]
    DB["資料庫<br/>歷史與稽核"]
  end
  subgraph SIM["模擬器：獨立程序，自動控制與保護都在這裡"]
    PLC1["控制器 1<br/>鍋爐控制與 MFT"]
    PLC2["控制器 2<br/>汽機保護與轉速"]
    PLC3["控制器 3<br/>負載與發電機保護"]
    MODEL["機組動態模型：每 0.1 秒計算一次"]
  end
  OPS & ALM & EWS <-->|HTTP、SignalR| API
  SCADA <-->|Modbus TCP，每秒採集一次| SIM
  DIRECT ==>|直接連線| SIM
  PLC1 & PLC2 & PLC3 <--> MODEL
```

粗線是獨立操作站到模擬器的直接連線，SCADA 伺服器停機時仍可使用。

各程序內部的分工見[功能區塊](modules.md)。

## 技術選型

| 部分 | 採用 | 原因 |
| --- | --- | --- |
| 語言與平台 | C#、.NET 10 | 工控上位機職缺常見，長期支援版本 |
| 通訊 | Modbus TCP（FluentModbus） | 同時提供伺服器端與用戶端 |
| SCADA 伺服器 | ASP.NET Core、SignalR | 提供 API 與即時推送 |
| 中控畫面 | WPF，MVVM 架構 | 適合流程圖與設備狀態變化 |
| 趨勢圖 | ScottPlot | 可直接嵌入 WPF |
| 資料庫 | SQLite，之後可換 SQL Server | 免安裝，單機展示已足夠 |
| 測試 | xUnit | 故障情境可自動重複執行 |

## 資料規則

- **採集週期**：全部點位每 1 秒讀取一次。
- **資料品質**：每筆資料附帶「正常」、「失效」或「超出量程」，畫面不得把失效值顯示成正常值。
- **歷史儲存**：變化超過量程的 0.2% 才寫入，另外每 60 秒至少寫入一筆。
- **時間**：資料庫統一存 UTC，畫面顯示台灣時間。
