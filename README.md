# 100 MW 燃氣機組 · SCADA 中控室

[操作手冊](docs/DEMO.md) ｜ [系統架構](docs/design/architecture.md) ｜ [v1.1.0 版本說明](docs/releases/v1.1.0.md) ｜ [取得 Windows x64 展示包](#執行-windows-展示包)

這套 C# 教學系統在本機模擬一部 100 MW 燃氣機組。WPF 中控室以設備流程圖顯示鍋爐、汽機和發電機，點選設備可查看各站的即時讀值。教官站可注入模擬故障，讓使用者追查警報與停機原因。系統不連接實廠設備。

## 版本與升級

本頁說明 v1.1.0 候選版。下載時請核對 [Releases](https://github.com/DAGAGA82D/SCADA/releases) 的版本標籤。v1.0.0 沒有工程師一次性復原碼。升級前先正常停止所有程式，備份資料目錄，再依[升級步驟](docs/DEMO.md#從-v100-升級)執行。

## 執行 Windows 展示包

1. 從本專案 GitHub 頁面的 Releases 下載同一版本的 `SCADA-win-x64.zip` 與 `SCADA-win-x64.zip.sha256`，依[版本說明](docs/releases/v1.1.0.md)核對檔案。也可用 .NET 10 SDK 在專案根目錄執行 `powershell -ExecutionPolicy Bypass -File .\Publish.ps1` 自行產生，成品在 `output\release`。
2. 在 Windows x64 桌面將 ZIP 完整解壓至可寫入的資料夾，保留四個程式目錄。展示包內含 .NET 10 執行環境。
3. 在含有 `Start.ps1` 的解壓目錄開啟 PowerShell，執行 `powershell -ExecutionPolicy Bypass -File .\Start.ps1`。請確認腳本來源可信並遵循本機執行政策。若仍無法使用腳本，請依[分開啟動說明](docs/DEMO.md#分開啟動)操作。
4. 確認「併網運轉」及「資料有效站數 3 / 3」。按 Alt+Tab 切換教官站，關閉總覽即可結束示範。

Git 會忽略 `output` 目錄，因此展示包和舊版示範影片都不在原始碼庫中，展示包也不含影片。也可以直接使用下方的原始碼啟動方式。

## 中控室功能

- 即時監看、站別明細、警報確認與擱置、歷史曲線及 CSV 匯出。
- 五個控制設定值與兩台給水泵，送出前核對、伺服器權限及資料品質檢查、模擬控制器檢查與回讀。
- 四種本機角色、帳號鎖定、工程師帳號管理與警報定值、SQLite 稽核。首次啟動後請保管並移走 `%LOCALAPPDATA%\ScadaDemo\accounts.txt` 的初始密碼。此檔只允許目前的 Windows 使用者、SYSTEM 與系統管理員讀取，仍勿公開。
- 工程師變更自己的密碼須重新驗證，保存並再次輸入新密碼後才生效。首次登入請先[建立復原碼](docs/DEMO.md#工程師密碼與復原碼)。
- 三站共 11 個數位輸入（DI），可監看接點、查詢動作與復歸時間。工程師可指定哪些接點變化列入 `DI_Alarm`。
- 電力日報、月報、年報提供估算淨電量、期內累計值、有效秒數及涵蓋率，可列印或匯出 Excel（.xlsx）。

## WPF 畫面預覽

以下兩張畫面使用本機模擬測試資料。左圖為工程師選取警報接點，右圖為查詢接點動作與復歸紀錄。點圖可放大查看。

| 警報觸發選擇 | 接點紀錄 |
|---|---|
| [![工程師選取 DI 警報接點](docs/images/WPF-Triggers.png)](docs/images/WPF-Triggers.png) | [![依時間與群組查詢接點事件](docs/images/WPF-DiEvents.png)](docs/images/WPF-DiEvents.png) |

## 從原始碼啟動

在 Windows 的專案根目錄開啟 PowerShell。需要 .NET 10 SDK，首次建置會還原 NuGet 套件。

```powershell
powershell -ExecutionPolicy Bypass -File .\Start-M3.ps1 -WithStation
```

此指令會啟動模擬器、SCADA 伺服器、教官站和監控總覽。省略 `-WithStation` 可只開總覽視窗。關閉總覽會結束此次示範啟動的程序，伺服器會先存完尚未寫入的資料，最多等 5 秒。若 M2 已在執行，請先關閉，避免兩個模擬器搶用相同連接埠。

## 一分鐘示範

1. 總覽應顯示「併網運轉」、約 100 MW、三站有效。用 Alt+Tab 切換到教官站。
2. 選擇 10 × 和 T04，切回中控室的「即時總覽」。給水流量下降、水位降低，接著機組跳機，首出原因顯示「汽鼓水位過低」。
3. 在教官站按「重置至滿載」，總覽恢復運轉。「即時總覽」保留本次視窗開啟後最多 30 分鐘的曲線，斷線處會留白。倍速只改變機組模擬時間，總覽按實際時間每秒更新。

## 試看接點紀錄與報表

1. 開啟「接點狀態」。黃底表示該接點的輸入值為 1，例如風機運轉。點選接點可查看單點歷史趨勢。「通訊狀態」可核對各站資料品質。
2. 如要測試警報分類，先以 Engineer 登入「警報觸發選擇」，選鍋爐站並按「確定」，勾選 XS-101 主燃料跳脫，按「儲存觸發選擇」。設定只影響後續接點事件的分類，PLC 跳機條件維持固定。
3. 重新執行 T04，等到跳機畫面更新，再按「重置至滿載」。在「接點紀錄」選擇臺灣時間的起訖範圍，按「查詢」。可選全部接點、單站或 `DI_Alarm`，最多顯示最新一萬筆。首次採集及通訊恢復時先建立狀態基準，兩次採集之間的短暫動作可能漏記。
4. 在「電力報表」選日期，按「日報」、「月報」或「年報」。電量依 JT-301 淨功率與實際經過時間估算，兩筆紀錄之間沿用前一筆功率，只計前一筆有效且間隔不超過 63 秒的區段。未來和缺測時段不補值，請搭配全期涵蓋率判讀。此數值僅供模擬分析。

## 資料流與查詢

模擬器在 127.0.0.1:15020 提供 Modbus TCP。SCADA 每秒讀取 41 個點位與 4 個擴充值，透過 SignalR 的 `/live` 推送至 WPF 總覽。資料庫使用 UTC，畫面顯示臺灣時間。伺服器只監聽 127.0.0.1:15030，訪客唯讀，僅用於本機展示。

- [即時資料](http://127.0.0.1:15030/api/latest) 的 quality 為 0 表示正常、1 表示失效、2 表示超出量程。三秒沒有新樣本時 API 回傳 503。
- [有效功率歷史](http://127.0.0.1:15030/api/history/JT-301?minutes=30&limit=2000) 可替換為其他[點位](docs/reference/tags.md)，支援 1–1440 分鐘、1–10000 筆，依時間遞增。
- 預設資料目錄為 `%LOCALAPPDATA%\ScadaDemo`。`history.db` 在數值變化超過量程 0.2%、品質改變或距前筆達 60 秒時寫入。`di.db` 另存接點變化。寫入失敗會記錄錯誤，未提供補寫功能。請勿公開資料庫或帳號檔案。

## 測試

```powershell
dotnet build
dotnet test --no-build
.\tests\Test-M3.ps1
.\tests\Test-Scenarios.ps1
.\tests\Test-Operator.ps1
.\tests\Test-Buttons.ps1
.\tests\Test-Launchers.ps1
```

四支畫面測試分別驗證總覽與歷史、故障與斷線、登入與指令稽核、功能鍵。請使用 Windows PowerShell 5.1，先關閉現有示範並逐一執行。最後一支啟動測試會另外打包、解壓及檢查兩種啟動方式能否正常關閉。

PR 的 `build-test` 執行建置與單元測試。改過畫面時，另在 Actions 選 CI → Run workflow，指定該分支。手動執行才會跑四支畫面測試，M3 工作也會跑啟動測試。詳見[驗證紀錄](docs/plan/review-log.md)。

## M2 獨立模擬器與教官站

在 Windows 專案根目錄執行下列 PowerShell 指令。需要 .NET 10 SDK，首次建置會還原 NuGet 套件。

```powershell
powershell -ExecutionPolicy Bypass -File .\Start-M2.ps1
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
