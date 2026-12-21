# C# 開發環境安裝手冊

> **何時讀**：換新電腦、環境壞掉，或 SDK 版本有疑問時。

## 需要的工具

開發電廠 SCADA 專案需要三個工具：.NET SDK、Visual Studio 與 Git，全部免費供個人使用。

| 工具 | 版本 | 用途 |
| --- | --- | --- |
| .NET SDK | 10.0.405 | 把 C# 程式碼編譯成可執行的程式 |
| Visual Studio Community 2026 | 18.13.2 | 寫程式、設計 WPF 畫面、逐行除錯 |
| Git | 2.56.1 | 記錄每次修改，之後上傳 GitHub |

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

## 常見問題

### 為什麼 `dotnet --version` 顯示 11，不是 10？

Visual Studio 會一併安裝 .NET 11 SDK，而系統預設使用最新版。這是正常狀況，不需要移除。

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
