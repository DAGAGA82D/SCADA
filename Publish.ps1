# 產生 Windows x64 自含式展示包：四個程式、啟動腳本與操作手冊，另附 SHA-256 校驗檔。
param([string]$Version = '1.2.1', [string]$OutputDirectory = (Join-Path $PSScriptRoot 'output\release'))
$ErrorActionPreference = 'Stop'
$package = Join-Path $OutputDirectory 'SCADA-win-x64'
$zip = "$package.zip"
# 不覆寫既有成品，避免新舊檔案混在同一包。
if ((Test-Path $package) -or (Test-Path $zip)) { throw "$OutputDirectory 已有展示包，請先移走或指定其他資料夾。" }
New-Item -ItemType Directory -Force $package | Out-Null
foreach ($name in 'Plant.Simulator', 'Scada.Server', 'Plant.Station', 'Scada.Hmi') {
    dotnet publish "$PSScriptRoot\src\$name\$name.csproj" -c Release -r win-x64 --self-contained true `
        -p:DebugType=none "-p:Version=$Version" -o "$package\$name" --nologo
    if ($LASTEXITCODE -ne 0) { throw "$name 發佈失敗" }
}
Copy-Item "$PSScriptRoot\docs\啟動中控室.cmd", "$PSScriptRoot\docs\Start.ps1", "$PSScriptRoot\docs\LauncherJob.cs", "$PSScriptRoot\docs\DEMO.md" $package
# 帳號檔與資料庫不得進入展示包。
$private = Get-ChildItem $package -Recurse -File | Where-Object { $_.Name -like 'accounts*.txt' -or $_.Name -like '*.db*' }
if ($private) { throw "展示包含有不該發佈的檔案：$($private.Name -join ', ')" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($package, $zip)
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  SCADA-win-x64.zip`n")
Write-Output "已產生 $zip"
