# 功能鍵測試：逐一按下教官站與中控室的每個功能鍵，並核對按下後的結果。
# 先 dotnet build，再以 Windows PowerShell 5.1 執行。測試期間請勿操作滑鼠與鍵盤。
param([string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.IO.Compression.FileSystem
if (Get-Process -Name Plant.Simulator,Scada.Server,Scada.Hmi,Plant.Station -ErrorAction SilentlyContinue) {
    throw '請先關閉執行中的示範程式。'
}
$root = Split-Path $PSScriptRoot -Parent
$base = 'http://127.0.0.1:15030/api'
$oldDirectory = $env:HistoryDirectory
$folder = Join-Path $env:TEMP ('scada-buttons-' + [guid]::NewGuid())
$env:HistoryDirectory = $folder
$sim = $server = $station = $hmi = $null
$script:passed = 0
$script:failed = @()

# MessageBox 與存檔視窗是 Windows 原生控制項，PowerShell 的 UIA 無法直接按，改送視窗訊息。
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NativeDialog {
    delegate bool Callback(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback c, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, Callback c, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessage")] static extern IntPtr GetText(IntPtr h, uint m, IntPtr n, StringBuilder s);
    public static string Text(IntPtr h) { var s = new StringBuilder(1024); GetText(h, 0x000D, (IntPtr)1024, s); return s.ToString(); } // WM_GETTEXT
    static string Class(IntPtr h) { var s = new StringBuilder(64); GetClassName(h, s, 64); return s.ToString(); }
    // 在指定程序的對話框（類別 #32770）中，依控制項編號與類別找子視窗。
    public static IntPtr Find(int process, int id, string type) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            int pid; GetWindowThreadProcessId(h, out pid);
            if (pid != process || !IsWindowVisible(h) || Class(h) != "#32770") return true;
            EnumChildWindows(h, (c, k) => {
                if (GetDlgCtrlID(c) != id || Class(c) != type) return true;
                found = c; return false;
            }, IntPtr.Zero);
            return found == IntPtr.Zero;
        }, IntPtr.Zero);
        return found;
    }
}
'@

$AE = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$byName = $AE::NameProperty
$byId = $AE::AutomationIdProperty

function Get-Match($property, $value) { [System.Windows.Automation.PropertyCondition]::new($property, $value) }
function Find-One($parent, $property, $value) { $parent.FindFirst($Scope::Descendants, (Get-Match $property $value)) }
function Wait-Until([scriptblock]$check, $seconds = 6) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { $found = & $check; if ($found) { return $found } }
        catch [System.Net.WebException], [System.Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 60
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    throw '逾時'
}
# 參數名稱避開 $name、$case：腳本區塊會先看到這裡的變數，同名會蓋掉外層迴圈的值。
function Test-Key($testLabel, [scriptblock]$testAction) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try { $null = & $testAction; $script:passed++; Write-Output ("PASS {0}  {1:F1}s" -f $testLabel, $clock.Elapsed.TotalSeconds) }
    catch {
        $script:failed += $testLabel
        $lines = [regex]::Matches($_.ScriptStackTrace, '(?:line|第) ?(\d+)') | ForEach-Object { $_.Groups[1].Value }
        Write-Output "FAIL $testLabel  $($_.Exception.Message)（行 $($lines -join ' ← ')）"
    }
}
function Get-Window($proc) {
    Wait-Until { $proc.Refresh(); if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $AE::FromHandle($proc.MainWindowHandle) } }
}
function Invoke-Key($parent, $property, $value) {
    # 主視窗處理上一個操作時會停用登入鍵，並拒絕換頁。等它恢復再按，才不會測到「請等待」。
    if ($parent -eq $main) { $null = Wait-Until { Test-Enabled 'LoginButton' } }
    $button = Wait-Until { $b = Find-One $parent $property $value; if ($b -and $b.Current.IsEnabled) { $b } }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Get-NativeHandle($id, $type) {
    Wait-Until { $h = [NativeDialog]::Find($hmi.Id, $id, $type); if ($h -ne [IntPtr]::Zero) { $h } }
}
function Invoke-Native($id) {
    $button = Get-NativeHandle $id 'Button'
    $null = [NativeDialog]::PostMessage($button, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) # BM_CLICK
    $null = Wait-Until { [NativeDialog]::Find($hmi.Id, $id, 'Button') -eq [IntPtr]::Zero }
}
function Save-NativeFile($path) {
    $null = Get-NativeHandle 1 'Button'
    # 等視窗填好預設檔名再輸入，否則會被它蓋掉。
    $box = Get-NativeHandle 1001 'Edit'
    $null = Wait-Until { [NativeDialog]::Text($box) }
    # 逐字輸入。直接換掉整段文字時，部分 Windows 版本的存檔視窗仍會使用預設檔名。
    $null = [NativeDialog]::PostMessage($box, 0x00B1, [IntPtr]::Zero, [IntPtr](-1)) # EM_SETSEL：全選
    foreach ($char in $path.ToCharArray()) {
        $null = [NativeDialog]::PostMessage($box, 0x0102, [IntPtr][int]$char, [IntPtr]::Zero) # WM_CHAR
    }
    $null = Wait-Until { [NativeDialog]::Text($box) -eq $path }
    Invoke-Native 1
    try { $null = Wait-Until { Test-Path -LiteralPath $path } }
    catch {
        $other = Get-ChildItem ([Environment]::GetFolderPath('MyDocuments')), ([Environment]::GetFolderPath('Desktop')) -File -ErrorAction SilentlyContinue |
            Where-Object LastWriteTime -gt (Get-Date).AddSeconds(-30) | ForEach-Object FullName
        throw "檔案沒有存到 $path。最近寫入的檔案：$($other -join '、')"
    }
}
function Test-Present($id) { $null -ne (Find-One $main $byId $id) }
function Test-Enabled($id) { $e = Find-One $main $byId $id; $e -and $e.Current.IsEnabled }

# 子視窗可能掛在主視窗下，也可能是桌面的直接子視窗。
function Get-Dialog($title, $seconds = 5) {
    Wait-Until {
        $both = [System.Windows.Automation.AndCondition]::new((Get-Match $byName $title),
            (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Window)))
        $d = $main.FindFirst($Scope::Children, $both)
        # 從明細開啟的趨勢視窗掛在明細視窗下。
        if (!$d) { foreach ($child in $main.FindAll($Scope::Children, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Window)))) {
            if (!$d) { $d = $child.FindFirst($Scope::Children, $both) } } }
        if (!$d) {
            $own = [System.Windows.Automation.AndCondition]::new($both, (Get-Match $AE::ProcessIdProperty $hmi.Id))
            $d = $AE::RootElement.FindFirst($Scope::Children, $own)
        }
        $d
    } $seconds
}
function Close-Dialog($dialog) {
    $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
}
function Set-Field($parent, $id, $text) {
    $field = Wait-Until { $f = Find-One $parent $byId $id; if ($f -and $f.Current.IsEnabled) { $f } }
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text)
}
function Select-Element($element) {
    $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Select-ComboItem($id, $itemName, $parent = $main) {
    $combo = Wait-Until { $c = Find-One $parent $byId $id; if ($c -and $c.Current.IsEnabled) { $c } }
    $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Select-Element (Wait-Until { Find-One $combo $byName $itemName })
    $expand.Collapse()
}
# PowerShell 5.1 會把整個 JSON 陣列當成一個物件，經過管線才會逐筆展開。
function Get-Alarms { Invoke-RestMethod "$base/alarms" -TimeoutSec 2 | ForEach-Object { $_ } }
function Get-Tags {
    $tags = @{}
    foreach ($r in (Invoke-RestMethod "$base/latest" -TimeoutSec 2).readings) { $tags[$r.tag] = $r }
    $tags
}
function Wait-Tag($tag, $expected, $seconds = 6) {
    Wait-Until { (Get-Tags)[$tag].value -eq $expected } $seconds
}
function Get-Feedback { (Find-One $main $byId 'Feedback').Current.Name }

function Connect-Role($name) {
    Invoke-Key $main $byId 'LoginButton'
    Set-Field $main 'Username' $name
    Set-Field $main 'Password' $secrets[$name]
    Invoke-Key $main $byId 'SignIn'
    $null = Wait-Until { (Find-One $main $byId 'LoginButton').Current.Name -eq '登出' }
}
function Disconnect-Role {
    Invoke-Key $main $byId 'LoginButton'
    $null = Wait-Until { (Find-One $main $byId 'LoginButton').Current.Name -eq '登入' }
}
function Reset-Plant {
    Invoke-Key $panel $byName '重置至滿載'
    $null = Wait-Until { $t = Get-Tags; $t['FIRST_OUT'].value -eq 0 -and $t['XS-301'].value -eq 1 -and $t['BFP-101B'].value -eq 0 }
}

try {
    $bin = "bin\$Configuration"
    $sim = Start-Process "$root\src\Plant.Simulator\$bin\net10.0\Plant.Simulator.exe" '--live' -WindowStyle Hidden -PassThru
    $server = Start-Process "$root\src\Scada.Server\$bin\net10.0\Scada.Server.exe" -WorkingDirectory "$root\src\Scada.Server" -WindowStyle Hidden -PassThru
    $station = Start-Process "$root\src\Plant.Station\$bin\net10.0-windows\Plant.Station.exe" -PassThru
    $hmi = Start-Process "$root\src\Scada.Hmi\$bin\net10.0-windows\Scada.Hmi.exe" -PassThru
    $null = Wait-Until { (Get-Tags).Count -eq 45 } 20
    $panel = Get-Window $station
    $main = Get-Window $hmi
    $secrets = @{}
    Import-Csv "$folder\accounts.txt" -Header Name,Secret -Delimiter "`t" | ForEach-Object { $secrets[$_.Name] = $_.Secret }

    Write-Output '== 教官站 =='
    Test-Key '教官站 5 ×' { Invoke-Key $panel $byName '5 ×'; Wait-Tag 'SPEED' 5 }
    Test-Key '教官站 1 ×' { Invoke-Key $panel $byName '1 ×'; Wait-Tag 'SPEED' 1 }
    Test-Key '教官站 10 ×' { Invoke-Key $panel $byName '10 ×'; Wait-Tag 'SPEED' 10 }
    Test-Key '教官站 T03 備用泵接手且未跳機' {
        Invoke-Key $panel $byName 'T03　給水泵 A 跳脫'
        Wait-Until { $t = Get-Tags; $t['BFP-101A'].value -eq 0 -and $t['BFP-101B'].value -eq 1 -and $t['FIRST_OUT'].value -eq 0 }
    }
    Test-Key '教官站 重置至滿載' { Reset-Plant }
    # 每列為按鈕、預期首出代碼。跳機情境用 10 倍速縮短等待。
    foreach ($case in @(@('T04　兩台給水泵失效', 1), @('T06　冷凝器真空惡化', 10), @('T07　斷路器開啟', 16))) {
        Test-Key "教官站 $($case[0]) 首出 $($case[1])" {
            Invoke-Key $panel $byName '10 ×'; $null = Wait-Tag 'SPEED' 10
            Invoke-Key $panel $byName $case[0]
            Wait-Tag 'FIRST_OUT' $case[1] 12
        }
        Reset-Plant
    }
    Test-Key '教官站 T05 偏差警報且未跳機' {
        Invoke-Key $panel $byName '10 ×'; $null = Wait-Tag 'SPEED' 10
        Invoke-Key $panel $byName 'T05　水位傳送器卡住'
        Wait-Until { $t = Get-Tags; $t['DEVIATION'].value -eq 1 -and $t['FIRST_OUT'].value -eq 0 } 10
    }
    Reset-Plant
    Test-Key '教官站 緊急按鈕 未掀蓋時停用' {
        if ((Find-One $panel $byName '主燃料跳脫').Current.IsEnabled) { throw '未掀蓋卻可按' }
    }
    foreach ($case in @(@('主燃料跳脫', 14), @('汽機跳脫', 15), @('斷路器跳脫', 18))) {
        Test-Key "教官站 掀蓋後 $($case[0]) 首出 $($case[1])" {
            $cover = Wait-Until { $c = Find-One $panel $byId 'Cover'; if ($c.Current.IsEnabled) { $c } }
            $cover.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
            Invoke-Key $panel $byName $case[0]
            Wait-Tag 'FIRST_OUT' $case[1]
        }
        Reset-Plant
    }

    Test-Key '教官站 T09 電氣站失聯時顯示未知並停用斷路器鍵' {
        Invoke-Key $panel $byName 'T09　電氣站斷線 12 秒'
        $null = Wait-Until { (Find-One $panel $byId 'State').Current.Name -like '斷路器狀態未知*' }
        $cover = Find-One $panel $byId 'Cover'
        $toggle = $cover.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $toggle.Toggle()
        $null = Wait-Until { (Find-One $panel $byName '主燃料跳脫').Current.IsEnabled }
        if ((Find-One $panel $byName '斷路器跳脫').Current.IsEnabled) { throw '失聯時斷路器鍵仍可按' }
        $toggle.Toggle()
        $null = Wait-Until { (Get-Alarms | Where-Object tag -eq 'COMM_3') }
    }
    Reset-Plant

    Write-Output '== 訪客 =='
    Test-Key '訪客 機組操作、操作稽核停用' {
        if ((Test-Enabled 'ControlButton') -or (Test-Enabled 'AuditButton') -or (Test-Present 'AccountsButton')) { throw '權限按鈕可用' }
    }
    # 每列為選單名稱、該頁才會出現的元素。
    foreach ($case in @(@('即時總覽', '即時趨勢'), @('接點狀態', '送風機運轉'), @('事件／警報', '警報管理'),
        @('接點紀錄', '今天'), @('警報觸發選擇', '確定'), @('通訊狀態', '鍋爐即時點位'), @('系統總覽', '機組流程總覽'))) {
        Test-Key "選單 $($case[0])" { Invoke-Key $main $byName $case[0]; Wait-Until { Find-One $main $byName $case[1] } }
    }
    foreach ($case in @(@('鍋爐站', '鍋爐'), @('汽機站', '汽機'), @('電氣站', '電氣'))) {
        Test-Key "選單 $($case[0]) 開啟明細" {
            Invoke-Key $main $byName $case[0]
            $d = Get-Dialog "$($case[1])　/　即時點位"
            $null = Wait-Until { $d.FindFirst($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::DataItem))) }
            Close-Dialog $d
        }
    }
    Test-Key '總覽 三張設備圖開啟明細' {
        # 明細關閉後，等主視窗與總覽的三個設備按鈕都可操作，再驗證各站。
        Invoke-Key $main $byName '系統總覽'
        $pictures = Wait-Until {
            $items = $main.FindAll($Scope::Descendants, (Get-Match $AE::HelpTextProperty '開啟站別即時點位'))
            if ($items.Count -eq 3 -and !($items | Where-Object { !$_.Current.IsEnabled -or $_.Current.IsOffscreen })) {
                return ,$items
            }
        }
        if ($pictures.Count -ne 3) { throw "設備按鈕 $($pictures.Count) 個" }
        foreach ($i in 0..2) {
            $pictures[$i].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Close-Dialog (Get-Dialog "$(@('鍋爐','汽機','電氣')[$i])　/　即時點位")
        }
    }
    Test-Key '明細 選取點位看趨勢' {
        Invoke-Key $main $byName '電氣站'
        $d = Get-Dialog '電氣　/　即時點位'
        Select-Element (Wait-Until { $d.FindFirst($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::DataItem))) })
        Invoke-Key $d $byName '選取點位看趨勢'
        Close-Dialog (Get-Dialog '歷史趨勢　/　台灣時間')
        Close-Dialog $d
    }
    Invoke-Key $main $byName '通訊狀態'
    foreach ($name in '鍋爐', '汽機', '電氣') {
        Test-Key "通訊狀態 $name" { Invoke-Key $main $byName "${name}即時點位"; Close-Dialog (Get-Dialog "$name　/　即時點位") }
    }
    Invoke-Key $main $byName '接點狀態'
    foreach ($name in '主燃料跳脫（MFT）', '爐膛有火焰', '送風機運轉', '引風機運轉', '給水泵 A 運轉', '給水泵 B 運轉',
        '汽機跳脫', '主潤滑油泵運轉', '備用油泵運轉', '發電機斷路器合閘', '發電機保護動作') {
        Test-Key "接點 $name 開啟曲線" { Invoke-Key $main $byName $name; Close-Dialog (Get-Dialog '歷史趨勢　/　台灣時間') }
    }

    Invoke-Key $main $byName '接點紀錄'
    # 進入頁面時已自動查詢今天，因此先查昨天，再按「今天」，結果的日期改變才算按鍵有作用。
    $today = [DateTime]::UtcNow.AddHours(8).Date
    Test-Key '接點紀錄 查詢' {
        foreach ($id in 'StartDate', 'EndDate') {
            (Find-One $main $byId $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($today.AddDays(-1).ToShortDateString())
        }
        Invoke-Key $main $byName '查詢'
        Wait-Until { (Find-One $main $byId 'HistoryHint').Current.Name -match "$($today.AddDays(-1).ToString('yyyy-MM-dd')) 00:00:00.*\d+ 筆" }
    }
    Test-Key '接點紀錄 今天' {
        Invoke-Key $main $byName '今天'
        Wait-Until { (Find-One $main $byId 'HistoryHint').Current.Name -match "$($today.ToString('yyyy-MM-dd')) 00:00:00.*[1-9]\d* 筆" }
    }
    foreach ($group in '└ 01　鍋爐站', '└ 02　汽機站', '└ 03　電氣站', 'DI_Alarm', '全部接點') {
        Test-Key "接點紀錄 篩選 $group" {
            Select-Element (Find-One $main $byName $group)
            Invoke-Key $main $byName '查詢'
            Wait-Until { $h = (Find-One $main $byId 'HistoryHint').Current.Name; $h.StartsWith($group) -and $h -match '\d+ 筆' }
        }
    }

    Test-Key '歷史趨勢 查詢與匯出 CSV' {
        Invoke-Key $main $byName '歷史趨勢'
        $d = Get-Dialog '歷史趨勢　/　台灣時間'
        # 開窗時已自動查詢。先取消一個點位清掉結果，按查詢後結果重新出現才算有作用。
        $point = Wait-Until { $e = Find-One $d $byName 'LT-101　汽鼓水位'; if ($e -and $e.Current.IsEnabled) { $e } }
        $point.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).RemoveFromSelection()
        $null = Wait-Until { Find-One $d $byName '選項已變更，請按查詢更新趨勢' }
        Invoke-Key $d $byName '查詢'
        $null = Wait-Until {
            $texts = $d.FindAll($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text)))
            @($texts | Where-Object { $_.Current.Name -match '^[1-9]\d* 筆　每點最多' }).Count
        }
        Invoke-Key $d $byName '匯出 CSV'
        Save-NativeFile "$folder\t.csv"
        $null = Wait-Until { (Test-Path "$folder\t.csv") -and (Get-Content "$folder\t.csv" -Encoding UTF8).Count -gt 1 }
        Close-Dialog $d
    }
    Invoke-Key $main $byName '電力報表'
    $report = Get-Dialog '電力報表'
    # 開窗時已自動查詢日報，因此最後才按日報，確認按鍵真的切換了報表。
    foreach ($key in '月報', '年報', '日報', '查詢') {
        Test-Key "電力報表 $key" {
            $label = $key
            if ($key -eq '查詢') {
                # 換日期會清空結果，之後看到新日期的結果才代表查詢鍵有作用。
                $day = [DateTime]::UtcNow.AddHours(8).Date.AddDays(-1)
                $picker = $report.FindFirst($Scope::Descendants, (Get-Match $AE::ClassNameProperty 'DatePicker'))
                $picker.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($day.ToShortDateString())
                $null = Wait-Until { Find-One $report $byName '請選擇日期並查詢' }
                $label = "$($day.ToString('yyyy-MM-dd')) 日報"
            }
            Invoke-Key $report $byName $key
            Wait-Until {
                $texts = $report.FindAll($Scope::Children, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text)))
                @($texts | Where-Object { $_.Current.Name -match "$label　(估算淨電量|沒有有效區間)" }).Count
            }
        }
    }
    Test-Key '電力報表 匯出 Excel' {
        # 昨日沒有資料，匯出鍵會停用，先切回有資料的年報。
        Invoke-Key $report $byName '年報'
        Invoke-Key $report $byName '匯出 Excel'
        Save-NativeFile "$folder\r.xlsx"
        $null = Wait-Until { (Get-Item "$folder\r.xlsx" -ErrorAction SilentlyContinue).Length -gt 0 }
        $zip = Wait-Until { try { [IO.Compression.ZipFile]::OpenRead("$folder\r.xlsx") } catch { } }
        try { if (!$zip.GetEntry('xl/worksheets/sheet1.xml')) { throw '缺少工作表' } } finally { $zip.Dispose() }
    }
    Close-Dialog $report

    Write-Output '== 觀察員 =='
    Test-Key '觀察員 登入後操作鍵維持停用' {
        Connect-Role 'Observer'
        if ((Test-Enabled 'ControlButton') -or (Test-Enabled 'AuditButton') -or (Test-Present 'AccountsButton')) { throw '權限按鈕可用' }
    }
    Test-Key '登出' { Disconnect-Role }

    Write-Output '== 操作員 =='
    Test-Key '操作員 登入' { Connect-Role 'Operator'; if (!(Test-Enabled 'ControlButton') -or (Test-Enabled 'AuditButton')) { throw '權限不符' } }
    Test-Key '確認警報' {
        Invoke-Key $main $byName '事件／警報'
        $before = @(Get-Alarms).Count
        $grid = Wait-Until { Find-One $main $byId 'AlarmGrid' }
        Select-Element (Wait-Until { $grid.FindFirst($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::DataItem))) })
        if (Test-Enabled 'Shelve') { throw '操作員不應能擱置' }
        Invoke-Key $main $byId 'Ack'
        Invoke-Native 6
        Wait-Until { @(Get-Alarms).Count -lt $before }
    }
    Invoke-Key $main $byId 'ControlButton'
    foreach ($case in @(@('機組負載　JIC-301.SP', 'JIC-301.SP', '90'), @('汽鼓水位　LIC-101.SP', 'LIC-101.SP', '5'),
        @('主蒸汽壓力　PIC-102.SP', 'PIC-102.SP', '9.9'), @('主蒸汽溫度　TIC-102.SP', 'TIC-102.SP', '538'),
        @('煙氣含氧量　AIC-101.SP', 'AIC-101.SP', '3'), @('給水泵 B　BFP-101B', 'BFP-101B', '啟動'), @('給水泵 A　BFP-101A', 'BFP-101A', '停止'))) {
        Test-Key "機組操作 $($case[0]) → $($case[2])" {
            Select-ComboItem 'Target' $case[0]
            if ($case[1] -like 'BFP*') { Select-ComboItem 'Pump' $case[2]; $want = [int]($case[2] -eq '啟動') }
            else { Set-Field $main 'Desired' $case[2]; $want = [double]$case[2] }
            Invoke-Key $main $byId 'SendCommand'
            Invoke-Key (Get-Dialog '確認機組操作') $byId 'ConfirmSend'
            $null = Wait-Until { (Get-Feedback) -like "$($case[1]) → *成功*" }
            Wait-Tag $case[1] $want
        }
    }
    Test-Key '機組操作 取消鍵不送出' {
        Select-ComboItem 'Target' '機組負載　JIC-301.SP'
        Set-Field $main 'Desired' '50'
        Invoke-Key $main $byId 'SendCommand'
        Invoke-Key (Get-Dialog '確認機組操作') $byName '取消'
        Start-Sleep -Milliseconds 1200
        if ((Get-Tags)['JIC-301.SP'].value -ne 90) { throw '取消後仍變更' }
    }
    Disconnect-Role

    Write-Output '== 值班主管 =='
    Test-Key '值班主管 擱置警報' {
        Connect-Role 'Supervisor'
        Invoke-Key $main $byName '事件／警報'
        $grid = Wait-Until { Find-One $main $byId 'AlarmGrid' }
        Select-Element (Wait-Until { $grid.FindFirst($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::DataItem))) })
        Invoke-Key $main $byId 'Shelve'
        Invoke-Native 6
        Wait-Until { @(Get-Alarms | Where-Object shelvedUntil).Count -eq 1 }
    }
    Test-Key '操作稽核與重新整理' {
        Invoke-Key $main $byId 'AuditButton'
        $null = Wait-Until { Find-One $main $byName '200 控制器已接受，回讀一致' }
        # 先產生一筆新的拒絕紀錄，按重新整理後看得到才算有作用。
        if (Find-One $main $byName '查閱警報定值') { throw '測試前就有這筆紀錄' }
        $null = curl.exe -s "$base/limits"
        Invoke-Key $main $byName '重新整理'
        Wait-Until { Find-One $main $byName '查閱警報定值' }
    }
    Disconnect-Role

    Write-Output '== 工程師 =='
    Test-Key '工程師 登入' { Connect-Role 'Engineer'; if ((Test-Enabled 'ControlButton') -or !(Test-Enabled 'AuditButton') -or !(Test-Enabled 'AccountsButton')) { throw '權限不符' } }
    Invoke-Key $main $byName '警報觸發選擇'
    foreach ($case in @(@('01　鍋爐站', 1, 6), @('02　汽機站', 2, 3), @('03　電氣站', 3, 2))) {
        Test-Key "警報觸發選擇 $($case[0]) 確定、勾選、儲存" {
            Select-Element (Find-One $main $byName $case[0])
            Invoke-Key $main $byId 'ConfirmStation'
            $boxes = Wait-Until {
                $b = $main.FindAll($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::CheckBox)))
                if ($b.Count -eq $case[2] -and (Test-Enabled 'SaveDi')) { , $b }
            }
            $boxes[0].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
            Invoke-Key $main $byId 'SaveDi'
            Wait-Until { @(Invoke-RestMethod "$base/di/settings" | ForEach-Object { $_ } | Where-Object { $_.station -eq $case[1] -and $_.enabled }).Count -eq 1 }
        }
    }
    Test-Key '警報定值 填入預設值、確認修改' {
        Invoke-Key $main $byName '警報定值'
        $d = Get-Dialog '警報定值　/　工程師'
        $edit = Wait-Until { $e = $d.FindFirst($Scope::Descendants, (Get-Match $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Edit))); if ($e -and $e.Current.IsEnabled) { $e } }
        $text = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $null = Wait-Until { $text.Current.Value -eq '-100' }
        $text.SetValue('-120')
        Invoke-Key $d $byName '填入預設值'
        $null = Wait-Until { $text.Current.Value -eq '-100' }
        $text.SetValue('-120')
        Invoke-Key $d $byName '確認修改'
        Invoke-Native 6
        $null = Wait-Until { (Invoke-RestMethod "$base/latest").limits.'LT-101.L' -eq -120 }
        Close-Dialog $d
    }
    Test-Key '工程師 取消變更自己的密碼' {
        Invoke-Key $main $byId 'AccountsButton'
        $d = Get-Dialog '帳號管理　/　工程師'
        Select-ComboItem 'TargetAccount' 'Engineer' $d
        Set-Field $d 'ChangePassword' $secrets['Engineer']
        Invoke-Key $d $byName '產生新密碼'
        $null = Wait-Until { (Find-One $d $byName '按住查看').Current.IsEnabled }
        Set-Field $d 'ChangePassword' 'wrong'
        Invoke-Key $d $byName '確認變更並登出'
        $null = Wait-Until { Find-One $d $byName '新密碼不符，請重新輸入。' }
        Invoke-Key $d $byName '取消'
        $null = Wait-Until { Find-One $d $byName '已取消，原密碼仍有效。' }
        Close-Dialog $d
        $null = Wait-Until { Test-Enabled 'LoginButton' }
        Disconnect-Role
        Connect-Role 'Engineer'
    }
    Test-Key '工程師 取得新密碼後直接關窗仍能用原密碼登入' {
        Invoke-Key $main $byId 'AccountsButton'
        $d = Get-Dialog '帳號管理　/　工程師'
        Select-ComboItem 'TargetAccount' 'Engineer' $d
        Set-Field $d 'ChangePassword' $secrets['Engineer']
        Invoke-Key $d $byName '產生新密碼'
        $null = Wait-Until { (Find-One $d $byId 'RevealNewPassword').Current.IsEnabled }
        Close-Dialog $d
        $null = Wait-Until { Test-Enabled 'LoginButton' }
        Disconnect-Role
        Connect-Role 'Engineer'
    }
    Test-Key '工程師 建立復原碼時拒絕錯誤確認碼' {
        Invoke-Key $main $byId 'AccountsButton'
        $d = Get-Dialog '帳號管理　/　工程師'
        Select-ComboItem 'TargetAccount' 'Engineer' $d
        Invoke-Key $d $byId 'EnrollRecovery'
        $enroll = Get-Dialog '建立或換發復原碼'
        Set-Field $enroll 'RecoveryInput' $secrets['Engineer']
        Invoke-Key $enroll $byId 'RecoveryPrepare'
        $null = Wait-Until { (Find-One $enroll $byId 'RevealCode').Current.IsEnabled }
        Set-Field $enroll 'ConfirmCode' ('0' * 32)
        Invoke-Key $enroll $byId 'RecoveryConfirm'
        $null = Wait-Until { (Find-One $enroll $byId 'RecoveryFeedback').Current.Name -eq '輸入不符，請重新輸入。' }
        Close-Dialog $enroll
        $null = Wait-Until { $d.Current.IsEnabled }
        Close-Dialog $d
    }
    Test-Key '帳號管理 解除鎖定、重設密碼' {
        Invoke-Key $main $byId 'AccountsButton'
        $d = Get-Dialog '帳號管理　/　工程師'
        Invoke-Key $d $byName '僅解除鎖定'
        Invoke-Native 6
        $null = Wait-Until { Find-One $d $byName 'Observer 已解除鎖定，原密碼仍有效。' }
        Invoke-Key $d $byName '重設密碼並解鎖'
        Invoke-Native 6
        $null = Wait-Until { (Find-One $d $byName '按住查看').Current.IsEnabled }
        Close-Dialog $d
        $body = @{ username = 'Observer'; password = $secrets['Observer'] } | ConvertTo-Json
        $code = try { (Invoke-WebRequest "$base/login" -Method Post -Body $body -ContentType 'application/json' -UseBasicParsing).StatusCode }
                catch { [int]$_.Exception.Response.StatusCode }
        if ($code -ne 401) { throw "舊密碼回傳 $code" }
    }
    Disconnect-Role
    Test-Key '登入頁 工程師帳號復原拒絕無效復原碼' {
        Invoke-Key $main $byId 'LoginButton'
        Invoke-Key $main $byId 'RecoverEngineer'
        $recover = Get-Dialog '工程師帳號復原'
        Set-Field $recover 'RecoveryInput' ('0' * 32)
        Invoke-Key $recover $byId 'RecoveryPrepare'
        $null = Wait-Until { (Find-One $recover $byId 'RecoveryFeedback').Current.Name -eq '復原碼無效或尚未建立。' }
        Close-Dialog $recover
        $null = Wait-Until { Test-Enabled 'LoginButton' }
        if ((Find-One $main $byId 'LoginButton').Current.Name -ne '登入') { throw '復原失敗後不應取得登入狀態' }
    }
    if ($hmi.HasExited -or $station.HasExited -or $server.HasExited -or $sim.HasExited) { $script:failed += '程式意外結束' }
} finally {
    $env:HistoryDirectory = $oldDirectory
    $secrets = $null
    foreach ($proc in $hmi, $station, $server, $sim) {
        if ($proc -and !$proc.HasExited) { Stop-Process -InputObject $proc; $proc.WaitForExit() }
    }
    # 只刪除本次測試建立的暫存資料夾，內含隨機測試密碼。
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
Write-Output "通過 $script:passed，失敗 $($script:failed.Count)"
if ($script:failed.Count) { exit 1 }
