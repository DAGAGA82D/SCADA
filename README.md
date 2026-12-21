# 100 MW 燃氣機組模擬器 · M1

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
- M1 的斷路器固定合閘，轉速恆為 3600 rpm。汽機模型沒有摩擦損失，單獨測試解聯時轉速不會自行下降。兩者留到 M2，見[路線圖](docs/plan/roadmap.md)。
- M1 只檢查已模擬的製程變數。未模擬輔機油壓、振動等完整警報點位，沒有跳機保護、通訊、警報引擎或圖形介面。僅供離線教學。
