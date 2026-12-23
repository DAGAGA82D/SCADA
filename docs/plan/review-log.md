# 審查修正紀錄

> **何時讀**：想知道審查發現了什麼、怎麼修、還剩什麼時。

## 2026-12-23　審查對象 main a7dba50

「重現」表示修正前有測試或實際操作證明問題存在。編號 R 是本次審查，括號內是前次審查（438fdc3）的必修編號。

### 必須修正

| 編號 | 問題 | 修正 | 證明 |
| --- | --- | --- | --- |
| R1（2） | 指令漏填數值被當成 0，會停掉給水泵 | `CommandRequest.Value` 改為 `double?`，漏填回傳 400 並留下稽核 | 重現。`MissingValueIsRejectedAndAuditedButExplicitZeroIsSent` |
| R2（1） | 警報資料庫被鎖住時，跳機不在警報清單，API 仍顯示正常 | 先更新清單，紀錄排隊補寫。超過 3 秒沒有判斷警報時 API 回傳 503 | 重現。`TripIsListedWhileJournalIsLockedAndPersistedAfterwards`、`ListIsNotCurrentUnlessEvaluatedWithinThreeSeconds` |
| R3 | 穩定運轉後跳機，電量報表少算約一半（764 對 1,514 kWh） | 兩筆紀錄之間沿用前一筆功率，不再用斜線連接 | 重現。`SteadyPowerBeforeTripIsFullyCounted` |
| R4（4） | 警報確認或擱置已生效，卻可能查不到操作者 | 先寫「準備執行」再改變警報，寫不進去就不執行 | 重現。`AlarmActionAlwaysLeavesOperatorRecord` |
| R5（3） | 指令等待稽核期間，登入或讀值可能已失效仍照樣送出 | 送出前再查一次登入、取消、品質與連鎖。紀錄保留開始時的角色 | 讀值失效已重現，`CommandIsNotSentWhenReadingsExpireWhileWaitingForAudit`。登入失效與取消沒有專屬測試 |
| R6（6） | 等待結果時可切換點位，結果可能被誤認為別台設備的 | 等待期間鎖住表單，結果前面標示點位與要求值 | 未重現，依程式碼判斷。`Test-Buttons.ps1` 檢查結果標示，未檢查鎖定 |
| R7（7） | 電氣站失聯時，教官站仍顯示併網並可按斷路器跳脫 | 顯示「斷路器狀態未知」並停用該鍵 | 未另外重現，依程式碼判斷。`Test-Buttons.ps1` 的 T09 項目 |

### 應該修正

| 編號 | 問題 | 修正 | 證明 |
| --- | --- | --- | --- |
| R8 | 只刪除 `operations.db`、留下 `accounts.txt` 時，伺服器無法啟動 | 舊密碼檔改名保留，再產生新檔 | 重現。`NewDatabaseKeepsOldPasswordFileAside` |
| R9 | 其他操作進行中切到稽核頁，會看到空白頁 | 留在原頁，提示「請等待目前的操作完成」 | 依程式碼判斷，沒有專屬測試 |
| R10 | 中控畫面沒有單元測試 | 新增 `Scada.Hmi.Tests`，測總覽狀態判斷與 Excel 匯出 | 6 項測試 |
| R11 | 登出時若稽核寫入失敗，伺服器仍保留登入 | 無論稽核是否成功都撤銷登入 | 依程式碼判斷，沒有專屬測試 |

### 因規格改變而調整的測試

電量計算改為沿用前一筆功率（R3），原本驗證斜線內插的 `LinearRampAcrossTaiwanMidnightIsSplitWithoutDoubleCounting` 不再適用，改為 `StoredValueIsHeldAcrossTaiwanMidnightWithoutDoubleCounting`。跨午夜、跨月與累計的檢查項目都保留。

### 修正後的測試結果

單元測試 150 項（核心 87、模擬器 25、伺服器 32、中控畫面 6）在 Debug 與 Release 都通過，建置 0 警告。功能鍵測試 74 項與 `Test-Operator`、`Test-Scenarios`、`Test-M3` 都通過。以上都在本機執行，GitHub Actions 尚未執行過。

### 尚未處理

- 前次必修 5：工程師重設自己的密碼後，若沒看到新密碼就關閉視窗，便沒有帳號能再重設。需要先決定復原方式。
- 前次「應修正」清單中，沒有列在上表的項目，例如大量資料時的趨勢圖效能。
- M5 要求的 `/security-review`，以及各階段的口頭解說。

### 同時新增

- 功能鍵測試 `tests/Test-Buttons.ps1`、展示包測試 `tests/Test-Package.ps1`。
- 發佈腳本 `Publish.ps1` 與 GitHub Actions 流程，說明見[安裝手冊](../setup.md#自動檢查與發佈cicd)。
