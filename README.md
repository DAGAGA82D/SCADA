# 100 MW 燃氣機組 · SCADA 中控室

[操作手冊與系統架構](docs/DEMO.md) ｜ [Windows x64 展示包](output/SCADA-win-x64.zip) ｜ [三分鐘影片](output/SCADA-Demo.mp4)

## M4 至 M6

- 即時監看、站別明細、警報確認與擱置、歷史曲線及 CSV 匯出。
- 五個控制設定值與兩台給水泵，送出前核對、伺服器權限及資料品質檢查、模擬控制器檢查與回讀。
- 四種本機角色、帳號鎖定、工程師帳號管理與警報定值、SQLite 稽核。首次啟動後請保管並移走 `%LOCALAPPDATA%\ScadaDemo\accounts.txt` 的初始密碼。勿公開此檔。
- 展示包和影片位於本機 output，Git 會忽略此目錄。影片為實機視窗擷取搭配繁中字幕，沒有旁白。安裝包只含本機教學模擬程式，不供實廠使用。

## 從原始碼啟動

在 Windows 的專案根目錄開啟 PowerShell。需要 .NET 10 SDK，首次建置會還原 NuGet 套件。

```powershell
.\Start-M3.ps1 -WithStation
```

此指令會啟動模擬器、SCADA 伺服器、教官站和監控總覽。省略 `-WithStation` 可只開總覽視窗。關閉總覽會結束此次示範啟動的程序。若 M2 已在執行，請先關閉，避免兩個模擬器搶用相同連接埠。

## 一分鐘示範

1. 總覽應顯示「併網運轉」、約 100 MW、三站有效。用 Alt+Tab 切換到教官站。
2. 選擇 10 × 和 T04，切回總覽。給水流量下降、水位降低，接著機組跳機，首出原因顯示「汽鼓水位過低」。
3. 在教官站按「重置至滿載」，總覽恢復運轉。趨勢保留本次視窗開啟後最多 30 分鐘的資料，斷線處會留白。倍速只改變機組模擬時間，總覽按實際時間每秒更新。

## 資料流與查詢

模擬器在 127.0.0.1:15020 提供 Modbus TCP。SCADA 每秒讀取 41 個點位與 4 個擴充值，透過 SignalR 的 /live 推送至WPF 總覽。資料庫使用 UTC，畫面顯示台灣時間。伺服器只監聽 127.0.0.1:15030，訪客唯讀，僅用於本機展示。

- [即時資料](http://127.0.0.1:15030/api/latest) 的 quality 為 0 表示正常、1 表示失效、2 表示超出量程。三秒沒有新樣本時 API 回傳 503。
- [有效功率歷史](http://127.0.0.1:15030/api/history/JT-301?minutes=30&limit=2000) 可替換為其他[點位](docs/reference/tags.md)，支援 1–1440 分鐘、1–10000 筆，依時間遞增。
- SQLite 位於 `%LOCALAPPDATA%\ScadaDemo\history.db`，數值變化超過量程 0.2%、品質改變或距前筆達 60 秒時寫入。寫入失敗會記錄錯誤，未提供補寫功能。

## 測試

```powershell
dotnet build
dotnet test --no-build
.\tests\Test-M3.ps1
.\tests\Test-Scenarios.ps1
.\tests\Test-Operator.ps1
```

三個腳本均需 Windows 桌面，先關閉現有示範並逐一執行。依序驗證總覽與歷史、故障與斷線、登入與指令稽核。詳細範圍見 [M3 計畫](docs/plan/M3-monitoring.md)。

## M2 獨立模擬器與教官站

在 Windows 專案根目錄執行下列 PowerShell 指令。需要 .NET 10 SDK，首次建置會還原 NuGet 套件。

```powershell
.\Start-M2.ps1
```

此示範腳本會啟動模擬器和教官站，關閉教官站後會結束該腳本啟動的模擬器。若要測試控制器獨立運轉，在兩個終端機分別執行以下指令。關閉教官站後，模擬器仍運轉，按 Ctrl+C 才會停止。

```powershell
dotnet run --project src/Plant.Simulator -- --live
dotnet run --project src/Plant.Station
```

## 示範跳機

1. 確認顯示併網運轉 100 MW，選 10 × 和 T04。兩台給水泵全停，汽鼓水位開始下降。
2. 水位低於或等於 −250 mm 持續 3 個模擬秒後，控制器切斷燃料、關汽門、開斷路器。首出原因指第一個引起停機的條件，會保留到重置。
3. 按「重置至滿載」再試其他情境。T03 測試備用泵，T05 卡住傳送器 A 並短暫停水，T06 提高冷凝器壓力，T07 模擬斷路器意外開啟。觀察短暫偏差或轉速峰值建議用 1 ×。
4. 測試手動跳機時先勾選掀蓋，再按任一跳脫鍵。通訊失效時停用指令，舊數值加刪除線。

[保護表](docs/reference/trip-matrix.md) · [命令與點位](docs/reference/tags.md) · [M2 計畫](docs/plan/M2-virtual-plc.md)

僅限本機教學。三站共用 127.0.0.1 的 TCP 15020，無身分驗證，本機其他程式也能操作模擬器。操作站以 FluentModbus 連線，伺服器自行實作 FC02、FC04 和限命令區的 FC16。B、C 水位共用同一量測值。油壓、燃氣壓力、振動與部分電氣量使用額定值或簡化估算。重置會建立新的滿載模型，不模擬重新併網。

## M1 離線 CSV
在專案根目錄使用 .NET 10 SDK，或用 Visual Studio 開啟 SCADA.slnx。主控台以快轉方式計算，不需網路連線或實體控制器。

```powershell
dotnet build
dotnet test
dotnet run --project src/Plant.Simulator
```

重新執行會覆寫工作目錄下的 output/T01.csv 與 output/T02.csv。用 Excel 開啟後，以 seconds 為橫軸，將 MW 和 ramp_MW 畫在同一張折線圖，就能比較實際負載與限速目標。

| 檔案 | 情境 | 含起點的資料筆數 |
|---|---|---:|
| T01.csv | 滿載運轉 30 分鐘 | 1801 |
| T02.csv | 每分鐘降 3 MW，10 分鐘降至 70 MW，再觀察 60 秒 | 661 |

每 0.1 秒計算和驗收一次，每秒輸出一筆。因此主控台顯示的最大偏差可能比 CSV 大。level_mm 與 steam_MPa 為含雜訊的量測值。target_MW 是最終目標，ramp_MW 是當下限速目標。

## 讀程式的順序

1. [主控台](src/Plant.Simulator/Program.cs) 選擇情境並匯出結果。
2. [Simulation](src/Plant.Core/Model/Simulation.cs) 加入可重現的擾動。
3. [UnitModel](src/Plant.Core/Control/UnitModel.cs) 用 PI 控制器把目前偏差及過去累積的偏差換成調節量。前饋則根據已知需求預先調整。
4. [鍋爐](src/Plant.Core/Model/Boiler.cs) 與 [汽機](src/Plant.Core/Model/Turbine.cs) 計算下一步的物理狀態。
5. [驗收測試](tests/Plant.Core.Tests/AcceptanceTests.cs) 每步檢查水位、汽壓、功率和已建模的警報相關數值。

## 模型限制與調校

額定值與時間常數依 [M1 計畫](docs/plan/M1-plant-model.md) 和 [點位表](docs/reference/tags.md)。以下為教學模型假設，未經實機校準。

- 隨機種子 101。熱值擾動輸入 ±2%，以 5 秒一階延遲平滑。水位雜訊 ±1 mm，汽壓雜訊 ±0.005 MPa。
- 以滿載為基準，蒸汽流量隨汽門開度和相對汽壓平方根變化。汽泡膨脹按熱量不平衡比例換算，係數 150 mm、延遲 4 秒。
- 溫度模型使用 15 秒延遲，熱量不平衡及噴水的係數分別為 60 與 −40 °C。爐壓按風量差換算，每單位 2000 Pa，延遲 2 秒。含氧依空燃比簡化估算，延遲 3 秒。
- 給水、燃氣和送風各用 1 秒延遲。PI 增益在 UnitModel 集中設定，以穩態、擾動恢復與升降載測試調校。負載積分增益由 0.1 提至 0.2，改善反向升載的追蹤誤差。
