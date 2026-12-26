# C# 開發環境安裝手冊

> **何時讀**：換新電腦、環境壞掉，或 SDK 版本有疑問時。

## 需要的工具

只執行展示包請直接看[操作手冊](DEMO.md)。從原始碼建置需要 Windows 與 .NET 10 SDK。以下是本機開發工具版本，Visual Studio 可用於視覺化除錯。

| 工具 | 版本 | 用途 |
| --- | --- | --- |
| .NET SDK | 10.0.405 | 把 C# 程式碼編譯成可執行的程式 |
| Visual Studio Community 2026 | 18.13.2 | 寫程式、設計 WPF 畫面、逐行除錯 |
| Git | 2.56.1 | 管理分支與提交紀錄 |

SDK 與 Runtime 不同：Runtime 只能執行程式，SDK 才能開發程式。Visual Studio 與 VS Code 也是兩個不同的軟體，本專案的 WPF 畫面以 Visual Studio 為主。

## 安裝步驟

安裝需要 Windows 10 或 11、系統管理員權限，並建議預留 20 GB 以上的硬碟空間。在 PowerShell 依序執行以下指令，出現「使用者帳戶控制」視窗時按「是」。

### 步驟 1：安裝 .NET 10 SDK

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
```

### 步驟 2：安裝 Visual Studio

```powershell
winget install --id Microsoft.VisualStudio.Community --exact --source winget --override "--passive --wait --norestart --add Microsoft.VisualStudio.Workload.ManagedDesktop --add Microsoft.VisualStudio.Workload.NetWeb --includeRecommended --addProductLang zh-TW"
```

這會安裝兩個工作負載：

- **.NET 桌面開發**：製作 WPF 中控畫面。
- **ASP.NET 與網頁程式開發**：製作 SCADA 伺服器。

檔案很大，安裝期間不要關機。完成後從開始功能表開啟「Visual Studio」，登入 Microsoft 帳號；也可以先略過登入。

### 步驟 3：安裝並設定 Git

```powershell
winget install --id Git.Git --exact --source winget
git config --global user.name "你的名稱"
git config --global user.email "你的 Email"
```

名稱與 Email 會寫進每一筆提交紀錄，專案公開後任何人都看得到。不想公開 Email 時，可改用 GitHub 提供的 noreply 信箱。

## 驗證安裝

開啟新的 PowerShell 視窗，依序執行下列指令；結果相符就代表環境可用。

### 確認版本

```powershell
dotnet --list-sdks
git --version
```

SDK 清單中必須有 `10.0` 開頭的版本，例如 `10.0.405`；同時出現 `11.0.101` 是正常的。

### 執行第一個程式

```powershell
mkdir $HOME\CSharpTest
cd $HOME\CSharpTest
dotnet new console -f net10.0 -o Hello
dotnet run --project Hello
```

最後應顯示 `Hello, World!`。

### 執行第一個 WPF 視窗

```powershell
dotnet new wpf -f net10.0 -o HelloWpf
dotnet run --project HelloWpf
```

畫面應出現一個空白視窗，關閉視窗後程式就結束。測試完可以刪除 `CSharpTest` 資料夾。

## 展示版與測試資料

Windows x64 展示包 `SCADA-win-x64.zip` 隨附 .NET 執行環境，可從本專案 GitHub 頁面的 Releases 下載，或執行 `Publish.ps1` 在 `output\release` 產生。完整解壓到可寫入的本機資料夾，保留四個程式目錄，按[操作手冊](DEMO.md)點兩下「啟動中控室.cmd」，或執行 `powershell -ExecutionPolicy Bypass -File .\Start.ps1`。先關閉舊版，避免兩套示範同時使用本機連接埠 15020 和 15030。

預設資料夾是 `%LOCALAPPDATA%\ScadaDemo`。更換程式目錄或重啟伺服器仍會沿用該資料夾。教官站重置機組會改變模擬狀態，既有帳號、稽核與歷史資料仍保留。

| 檔案 | 用途 |
| --- | --- |
| `history.db` | 歷史趨勢與電力報表的來源。採 WAL 模式，備份前先正常停止伺服器 |
| `di.db` | 接點動作、復歸及事件當時的警報分類 |
| `alarms.db` | 警報狀態變更紀錄 |
| `operations.db` | 帳號、工程師復原碼雜湊、稽核、類比警報定值與各站 DI 警報觸發選擇 |
| `accounts.txt` | 首次建立帳號時產生的密碼。建立時只允許目前的 Windows 使用者、SYSTEM 與系統管理員存取。妥善保管後移走明文檔，重啟不會重新產生。若刪除 `operations.db`，會建立新帳號與新密碼檔，舊密碼檔改名為 `accounts-old-時間.txt`，內容已無效，可自行刪除。 |

要從空白資料開始驗收，可在解壓目錄另開 PowerShell 視窗，執行下列指令。每次執行會建立獨立資料夾。測試登入資料也在這個新資料夾，請勿將帳號檔或資料庫放入展示包。

```powershell
$env:HistoryDirectory = Join-Path $env:LOCALAPPDATA ("ScadaDemo-Test-" + [guid]::NewGuid().ToString("N"))
Write-Output $env:HistoryDirectory
powershell -ExecutionPolicy Bypass -File .\Start.ps1
```

若要驗證重啟後資料是否保留，在同一視窗只重跑 `powershell -ExecutionPolicy Bypass -File .\Start.ps1`。測試結束後關閉該 PowerShell 視窗，再從一般視窗啟動即可使用原資料。備份時先停止服務，再複製整個資料夾。

## 自動檢查與發佈（CI/CD）

CI（持續整合）是開啟或更新 PR、推送 main 或手動觸發時，由 GitHub 自動建置與測試。CD（持續交付）是推送版本標籤後，自動打包並建立下載頁。執行結果見 GitHub 頁面的 Actions。

| 檔案 | 何時執行 | 內容 |
| --- | --- | --- |
| `.github/workflows/ci.yml` | 推送 `main` 或開 PR | 檢查套件弱點、Release 建置、全部單元測試。手動觸發時加跑四支桌面 UI 測試，M3 另執行 Test-Launchers.ps1 |
| `.github/workflows/release.yml` | 推送 `v1.2.3` 格式的標籤 | 單元測試、產生展示包、冒煙測試、建立 GitHub Release 並附 SHA-256 |

`main` 已開啟分支保護：不能直接推送，要先開 PR，而且 `build-test` 通過後才能合併，管理者也一樣。

同樣的步驟可在本機執行。先關閉執行中的示範程式，UI 測試期間請勿操作滑鼠與鍵盤。

```powershell
dotnet build SCADA.slnx
dotnet test SCADA.slnx --no-build
powershell -ExecutionPolicy Bypass -File tests\Test-M3.ps1
powershell -ExecutionPolicy Bypass -File tests\Test-Operator.ps1
powershell -ExecutionPolicy Bypass -File tests\Test-Scenarios.ps1
powershell -ExecutionPolicy Bypass -File tests\Test-Buttons.ps1   # 逐一測試功能鍵
powershell -ExecutionPolicy Bypass -File tests\Test-Launchers.ps1
powershell -ExecutionPolicy Bypass -File Publish.ps1 -Version 1.2.0  # 展示包輸出到 output\release
powershell -ExecutionPolicy Bypass -File tests\Test-Package.ps1 output\release\SCADA-win-x64
```

自動產生的展示包不含示範影片，因為影片位於 Git 忽略的 `output`。

## 常見問題

### 為什麼 `dotnet --version` 顯示 11，不是 10？

請在專案根目錄執行 `dotnet --version`。這裡的 `global.json` 會選用已安裝的 .NET 10 SDK，最低 10.0.100，允許同一主版本與次版本的較新功能版本。可用 `dotnet --list-sdks` 核對。

本專案使用 .NET 10，因為它是長期支援版本。建立專案時指定版本即可：

- **指令**：加上 `-f net10.0`。
- **Visual Studio**：在「架構」選單選擇 .NET 10.0。

### 為什麼有兩種 WPF 專案範本？

請選「WPF 應用程式」，不要選名稱帶有「.NET Framework」的範本。後者是舊平台，無法使用 .NET 10。

### 安裝好像停住了

先檢查工作列有沒有閃爍的「使用者帳戶控制」視窗。它有時會被其他視窗蓋住，沒有按「是」就不會繼續。

### 找不到 `dotnet` 指令

關閉所有 PowerShell 視窗再重新開啟，讓新的路徑設定生效。

### 之後想增加或移除元件

從開始功能表開啟「Visual Studio Installer」，按「修改」。
