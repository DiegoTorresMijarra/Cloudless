# Installs, upgrades and uninstalls the MSI as a standard user (issues 0207 and 0213). Run as an administrator of a throwaway machine:
# it creates the local users dc-lucia and dc-pedro. Every code and server here is invented.
param(
    [Parameter(Mandatory)][string]$OldMsi,
    [Parameter(Mandatory)][string]$NewMsi,
    [Parameter(Mandatory)][string]$NewVersion,
    # A pre-release of $NewVersion, and the folder $NewMsi was built from.
    [Parameter(Mandatory)][string]$RcMsi,
    [Parameter(Mandatory)][string]$NewPublish,
    # A package built as a release is (without -TestBuild): only looked into, never installed.
    [Parameter(Mandatory)][string]$ReleaseMsi,
    [string]$Work = 'C:\dc-msi-test',
    [int]$Port = 18765
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$server = "http://127.0.0.1:$Port"
$codes = 'GOOD-0001', 'GOOD-0002', 'GOOD-0003', 'NOPE-0000'

function Hide-Codes([string]$text) {
    foreach ($code in $codes) { $text = $text.Replace($code, '****-****') }
    $text
}

function Fail([string]$message) { throw (Hide-Codes "FAIL: $message") }

$script:bad = 0
function Check([bool]$condition, [string]$message, [string]$detail = '') {
    if ($condition) { Write-Host "ok   $message"; return }
    # The rest still runs: one execution shows everything that is wrong.
    Write-Host (Hide-Codes "BAD  $message $detail")
    $script:bad++
}

function New-StandardUser([string]$name) {
    $plain = 'Aa1!' + [Guid]::NewGuid().ToString('N')
    Write-Host "::add-mask::$plain"
    $password = ConvertTo-SecureString $plain -AsPlainText -Force
    if (Get-LocalUser -Name $name -ErrorAction SilentlyContinue) { Set-LocalUser -Name $name -Password $password }
    else {
        New-LocalUser -Name $name -Password $password -AccountNeverExpires | Out-Null
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name
    }
    [pscredential]::new("$env:COMPUTERNAME\$name", $password)
}

# Runs a piece of PowerShell as that user, with its profile loaded, and returns what it printed and its exit code.
function Invoke-As([pscredential]$user, [string]$command) {
    $id = [Guid]::NewGuid().ToString('N')
    $script = Join-Path $Work "$id.ps1"
    $output = Join-Path $Work "$id.out"
    Set-Content -Path $script -Value "`$ErrorActionPreference = 'Stop'`n$command"
    $process = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList '-NoProfile', '-File', $script `
        -Credential $user -LoadUserProfile -UseNewEnvironment -WorkingDirectory $Work -PassThru `
        -RedirectStandardOutput $output -RedirectStandardError "$output.err"
    $null = $process.Handle
    if (-not $process.WaitForExit(300000)) { Fail "the step of $($user.UserName) did not end in 5 minutes" }
    $text = ((Get-Content $output, "$output.err" -Raw -ErrorAction SilentlyContinue) -join "`n")
    Remove-Item $script, $output, "$output.err" -ErrorAction SilentlyContinue
    [pscustomobject]@{ Code = $process.ExitCode; Output = $text }
}

function Invoke-Msi([pscredential]$user, [string]$arguments, [string]$name) {
    $log = Join-Path $Work "$name.log"
    $result = Invoke-As $user @"
# Not -Wait: it would also wait for the background process the installer starts.
`$p = Start-Process msiexec.exe -ArgumentList '$arguments /qn /norestart /l*v "$log"' -PassThru
`$null = `$p.Handle
`$p.WaitForExit()
exit `$p.ExitCode
"@
    Check (Test-Path $log) "$name wrote a log"
    $text = Get-Content $log -Raw
    foreach ($code in $codes) {
        if ($text.Contains($code)) { Fail "$name wrote a link code to the installer log" }
    }
    Write-Host "     $name ended with $($result.Code)"
    [pscustomobject]@{ Code = $result.Code; Log = $text }
}

function Show-Log($msi) {
    $lines = $msi.Log -split "`r?`n" | Where-Object { $_ -match 'DeviceCloud: |\bDc[A-Z]\w+|return value 3|Valor devuelto 3|Error \d{4}' -and $_ -notmatch 'Executing op|^Property' }
    Write-Host (Hide-Codes (($lines | Select-Object -Last 60) -join "`n"))
    # What led to the first action that failed.
    $all = $msi.Log -split "`r?`n"
    $failed = 0..($all.Count - 1) | Where-Object { $all[$_] -match 'return value 3|Valor devuelto 3' } | Select-Object -First 1
    if ($null -ne $failed) {
        Write-Host '--- before the first failure'
        Write-Host (Hide-Codes ($all[([Math]::Max(0, $failed - 45))..$failed] -join "`n"))
    }
}

function Get-Agent([string]$user) {
    @(Get-CimInstance Win32_Process -Filter "Name='devicecloud-agent.exe'" |
        Where-Object { (Invoke-CimMethod -InputObject $_ -MethodName GetOwner).User -eq $user -and $_.CommandLine -match 'run\s+--background' })
}

function Wait-Agent([string]$user, [bool]$running) {
    foreach ($i in 1..60) {
        if ((@(Get-Agent $user).Count -gt 0) -eq $running) { return $true }
        Start-Sleep -Milliseconds 500
    }
    $false
}

# Visible top-level windows of the agent and of the conhost that launched it. A runner has no interactive desktop, so
# finding none does not prove it for a real sign-in; finding one does disprove it.
function Get-VisibleWindows([int[]]$ids) {
    if (-not ('DcWindows' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class DcWindows
{
    delegate bool Callback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int max);
    public static List<string> Visible(int[] processes)
    {
        var found = new List<string>();
        EnumWindows((window, _) =>
        {
            uint process;
            GetWindowThreadProcessId(window, out process);
            if (Array.IndexOf(processes, (int)process) >= 0 && IsWindowVisible(window))
            {
                var name = new StringBuilder(256);
                GetClassName(window, name, name.Capacity);
                found.Add(process + " " + name);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
    }
    @([DcWindows]::Visible($ids))
}

# What Windows Installer shows to the user that runs it: how many products, and how the agent is assigned (0 to the user, 1 to the machine).
$products = @'

$installer = New-Object -ComObject WindowsInstaller.Installer
function Get-Installer([string]$name, [object[]]$arguments) { $installer.GetType().InvokeMember($name, 'GetProperty', $null, $installer, $arguments) }
$all = @(foreach ($code in (Get-Installer 'Products' $null)) { [string]$code })
$agent = @(foreach ($code in (Get-Installer 'RelatedProducts' @('{8D0F4B7E-3C61-4F0A-9A57-1E2B6C4D9A10}'))) { [string]$code })
"all=$($all.Count)"
"assigned=[$(@($agent | ForEach-Object { Get-Installer 'ProductInfo' ([object[]]@([string]$_, 'AssignmentType')) }) -join ',')]"
'@

# The first column of the rows of a query to the tables of a package.
function Read-Msi([string]$path, [string]$query) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    function Invoke-Com($on, [string]$name, [object[]]$arguments, [string]$how = 'InvokeMethod') { $on.GetType().InvokeMember($name, $how, $null, $on, $arguments) }
    $database = Invoke-Com $installer 'OpenDatabase' @($path, 0)
    $view = Invoke-Com $database 'OpenView' @($query)
    $null = Invoke-Com $view 'Execute' $null
    while ($null -ne ($record = Invoke-Com $view 'Fetch' $null)) { Invoke-Com $record 'StringData' @(1) 'GetProperty' }
    $null = Invoke-Com $view 'Close' $null
}

Write-Host '== package of a release'
$release = (Resolve-Path $ReleaseMsi).Path
$actions = @(Read-Msi $release 'SELECT `Action` FROM `CustomAction`')
$properties = @(Read-Msi $release 'SELECT `Property` FROM `Property`')
$tested = @(Read-Msi (Resolve-Path $NewMsi).Path 'SELECT `Action` FROM `CustomAction`')
Check ($actions -contains 'DcRestart') 'it restarts the agent when it fails' ($actions -join ',')
Check ($tested -contains 'DcTestFail') 'the test build has the action that makes it fail' ($tested -join ',')
Check ($actions -notcontains 'DcTestFail' -and $properties -notcontains 'DC_TESTFAIL') 'the release package does not' ($actions -join ',')
$sequence = @(Read-Msi $release 'SELECT `Action` FROM `InstallExecuteSequence` ORDER BY `Sequence`')
$order = @('InstallInitialize', 'RemoveExistingProducts', 'InstallFinalize' | ForEach-Object { [array]::IndexOf($sequence, $_) })
# Right after: Windows Installer refuses the upgrade (2613) if anything is between them.
Check ($order[0] -ge 0 -and $order[1] -eq $order[0] + 1 -and $order[1] -lt $order[2]) 'the old version is removed inside the transaction' "positions=$($order -join ',')"

New-Item -ItemType Directory -Force $Work | Out-Null
icacls $Work /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
Copy-Item $OldMsi (Join-Path $Work 'old.msi') -Force
Copy-Item $NewMsi (Join-Path $Work 'new.msi') -Force
$old = Join-Path $Work 'old.msi'
$new = Join-Path $Work 'new.msi'
Copy-Item $RcMsi (Join-Path $Work 'rc.msi') -Force
$rc = Join-Path $Work 'rc.msi'
$NewPublish = (Resolve-Path $NewPublish).Path

# The published files that are not installed, or are installed with other contents.
function Get-Differences([string]$publish, [string]$installed) {
    @(foreach ($file in Get-ChildItem $publish -Recurse -File) {
        $name = $file.FullName.Substring($publish.Length + 1)
        $there = Join-Path $installed $name
        if (-not (Test-Path $there)) { "missing $name" }
        elseif ((Get-FileHash $there).Hash -ne (Get-FileHash $file.FullName).Hash) { "different $name" }
    })
}

$lucia = New-StandardUser 'dc-lucia'
$pedro = New-StandardUser 'dc-pedro'

$requests = Join-Path $Work 'link-requests.txt'
$commandLines = Join-Path $Work 'command-lines.txt'
$jobs = @(
    Start-Job -FilePath (Join-Path $PSScriptRoot 'fake-server.ps1') -ArgumentList $Port, $requests
    Start-Job -ArgumentList $commandLines -ScriptBlock {
        param($file)
        $seen = @{}
        while ($true) {
            foreach ($p in Get-CimInstance Win32_Process) {
                if ($p.CommandLine -and $p.CommandLine -match 'devicecloud|GOOD-|NOPE-' -and -not $seen["$($p.ProcessId) $($p.CommandLine)"]) {
                    $seen["$($p.ProcessId) $($p.CommandLine)"] = $true
                    Add-Content -Path $file -Value "$($p.Name)`t$($p.CommandLine)"
                }
            }
            Start-Sleep -Milliseconds 100
        }
    }
)

try {
    Start-Sleep -Seconds 3

    Write-Host '== install'
    $msi = Invoke-Msi $lucia "/i `"$old`" SERVERURL=$server LINKCODE=GOOD-0001" 'install'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "install ended with $($msi.Code)" }
    $where = (Invoke-As $lucia '[Environment]::GetFolderPath("LocalApplicationData")').Output.Trim()
    $programs = Join-Path $where 'Programs\DeviceCloud Agent'
    $state = Join-Path $where 'DeviceCloud\Agent'
    $exe = Join-Path $programs 'devicecloud-agent.exe'
    Check (Test-Path $exe) 'the binaries are in %LOCALAPPDATA%\Programs of lucia'
    if (-not ((Test-Path $requests) -and (Get-Content $requests) -contains 'GOOD-0001')) { Show-Log $msi; Fail 'the server did not receive the code' }
    Write-Host 'ok   the server received the code'
    if (-not (Wait-Agent 'dc-lucia' $true)) { Show-Log $msi; Fail 'the background process is not running' }
    Write-Host 'ok   the background process is running'

    $lines = Get-Content $commandLines
    Check (@($lines | Where-Object { $_ -match '^devicecloud-agent\.exe\t.*\slink\s' }).Count -gt 0) 'the watcher saw the link process'
    Check (@($lines | Where-Object { $_ -notmatch '^(msiexec|pwsh)\.exe\t' -and $_ -match 'GOOD-|NOPE-' }).Count -eq 0) 'no other command line holds the code'
    # The agent is running and may be writing one of them right now.
    $holding = $null
    foreach ($i in 1..20) {
        try {
            $holding = @(Get-ChildItem $state -Recurse -File | Where-Object Name -ne 'agent.lock' | Select-String -SimpleMatch 'GOOD-0001' -ErrorAction Stop).Count
            break
        }
        catch { Start-Sleep -Milliseconds 250 }
    }
    Check ($holding -eq 0) 'no file of the agent holds the code'

    $user = Invoke-As $lucia (@'
$task = Get-ScheduledTask -TaskName 'DeviceCloud Agent' -ErrorAction SilentlyContinue
$run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'DeviceCloud Agent'
"startup=$(if ($task) { 'task' } elseif ($run) { 'run' } else { 'none' })"
"path=$([Environment]::GetEnvironmentVariable('Path', 'User'))"
'@ + $products)
    Check ($user.Output -match 'startup=(task|run)') "start at sign-in is registered ($([regex]::Match($user.Output, 'startup=\w+').Value))"
    Check ($user.Output -match [regex]::Escape("$programs")) 'the program folder is in the PATH of the user'
    # Windows Installer keeps the entry of the uninstall list of a per-user product under HKLM too: what counts is the assignment.
    Check ($user.Output -match 'assigned=\[0\]') 'it is installed for lucia only, not for the machine' $user.Output

    $agent = @(Get-Agent 'dc-lucia')[0]
    $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($agent.ParentProcessId)"
    $ids = @([int]$agent.ProcessId)
    if ($parent -and $parent.Name -eq 'conhost.exe') { $ids += [int]$parent.ProcessId }
    $ids += @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($agent.ProcessId) AND Name='conhost.exe'" | ForEach-Object { [int]$_.ProcessId })
    $windows = @(Get-VisibleWindows $ids)
    Write-Host "     visible windows of processes $($ids -join ', '): $($windows.Count) $($windows -join '; ')"
    Check ($windows.Count -eq 0) 'the background process shows no window (conhost --headless)'

    $other = Invoke-As $pedro (@"
try { Get-ChildItem -LiteralPath '$state' | Out-Null; 'read=yes' } catch { 'read=no' }
"run=`$((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'DeviceCloud Agent')"
"installed=`$(Test-Path (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\DeviceCloud Agent'))"
"@ + $products)
    Check ($other.Output -match 'read=no') 'pedro cannot read the agent folder of lucia' $other.Output
    Check ($other.Output -match 'run=\s*(\r|\n|$)' -and $other.Output -match 'installed=False' -and $other.Output -match 'all=[1-9]' -and $other.Output -match 'assigned=\[\]') 'pedro got no agent' $other.Output
    Check (@(Get-Agent 'dc-pedro').Count -eq 0) 'no agent process of pedro'

    Write-Host '== upgrade that fails'
    $files = @(Get-ChildItem $programs -Recurse -File | ForEach-Object { "$($_.FullName) $((Get-FileHash $_.FullName).Hash)" } | Sort-Object)
    $version = (Get-Item $exe).VersionInfo.ProductVersion
    $credential = @(Get-ChildItem $state -File | Where-Object { $_.Name -match 'credential' })
    Check ($credential.Count -gt 0) 'there is a saved credential'
    $before = @(Get-Agent 'dc-lucia')[0].ProcessId
    $msi = Invoke-Msi $lucia "/i `"$new`" DC_TESTFAIL=1" 'upgrade-fails'
    Check ($msi.Code -eq 1603) 'the upgrade fails' "code $($msi.Code)"
    Check ($msi.Log -match 'RemoveExistingProducts' -and $msi.Log -match 'fallo provocado') 'after removing the old version'
    $left = @(Get-ChildItem $programs -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { "$($_.FullName) $((Get-FileHash $_.FullName).Hash)" } | Sort-Object)
    Check (($left -join "`n") -eq ($files -join "`n")) 'the files of the old version are back' "files before=$($files.Count) after=$($left.Count)"
    $now = if (Test-Path $exe) { (Get-Item $exe).VersionInfo.ProductVersion } else { 'none' }
    Check ($now -eq $version) 'the old version is installed' "before=$version now=$now"
    $user = Invoke-As $lucia (@'
$task = Get-ScheduledTask -TaskName 'DeviceCloud Agent' -ErrorAction SilentlyContinue
$run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'DeviceCloud Agent'
"startup=$(if ($task) { 'task' } elseif ($run) { 'run' } else { 'none' })"
'@ + $products)
    Check ($user.Output -match 'assigned=\[0\]') 'one product is registered' $user.Output
    Check ($user.Output -match 'startup=(task|run)') 'start at sign-in stays registered' $user.Output
    # Its content may have changed: the agent that is running again renews it.
    Check ((Test-Path $credential[0].FullName) -and (Get-Item $credential[0].FullName).Length -gt 0) 'it stays linked'
    $running = Wait-Agent 'dc-lucia' $true
    $after = @(Get-Agent 'dc-lucia' | ForEach-Object ProcessId)
    Check ($running -and $after -notcontains $before) 'the agent is running again' "before=$before after=$($after -join ',')"
    if (-not $running -or $script:bad -gt 0) { Show-Log $msi }
    # The same package again: right away, and after the service of Windows Installer has ended.
    $code = @(Read-Msi $new "SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'ProductCode'")[0]
    function Show-Cache([string]$when) {
        Write-Host "     cache $when ($code):"
        Get-ChildItem "$env:SystemRoot\Installer" -Force -File | Where-Object CreationTime -gt (Get-Date).AddMinutes(-15) | ForEach-Object { Write-Host "       $($_.Name) $($_.Length) $($_.CreationTime.ToString('HH:mm:ss')) $((Get-Acl -LiteralPath $_.FullName -ErrorAction SilentlyContinue).Owner)" }
        Write-Host "       msiexec: $(@(Get-Process msiexec -ErrorAction SilentlyContinue | ForEach-Object Id) -join ',')"
    }
    Show-Cache 'after the failure'
    $again = Invoke-Msi $lucia "/i `"$new`"" 'retry-at-once'
    Show-Cache 'after the retry'
    if ($again.Code -ne 0) {
        Stop-Service msiserver -Force -ErrorAction Continue
        Start-Sleep -Seconds 2
        Show-Cache 'with the service stopped'
        $again = Invoke-Msi $lucia "/i `"$new`"" 'retry-after-service'
    }
    Write-Host "     DIAGNOSIS ends with $($again.Code)"
    Fail 'diagnosis only'

    Write-Host '== upgrade'
    $credential = @(Get-ChildItem $state -File | Where-Object { $_.Name -match 'credential' })
    Check ($credential.Count -gt 0) 'there is a saved credential'
    $before = @(Get-Agent 'dc-lucia')[0].ProcessId
    $msi = Invoke-Msi $lucia "/i `"$new`" PURGEDATA=1" 'upgrade'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "upgrade ended with $($msi.Code) (3010 would mean a pending restart)" }
    Check (Wait-Agent 'dc-lucia' $true) 'the background process is running again'
    Check (@(Get-Agent 'dc-lucia')[0].ProcessId -ne $before) 'it is a new process'
    Check ((Get-Item $exe).VersionInfo.ProductVersion.StartsWith($NewVersion)) "the installed version is $NewVersion"
    Check (Test-Path $credential[0].FullName) 'the credential is kept'
    Check (@(Get-Content $requests).Count -eq 1) 'it did not link again'

    Write-Host '== older version'
    $msi = Invoke-Msi $lucia "/i `"$old`"" 'downgrade'
    Check ($msi.Code -ne 0) 'installing an older version is refused'
    Check ($msi.Log -match 'versión más nueva|versi.n m.s nueva') 'and it says why'
    Check ((Get-Item $exe).VersionInfo.ProductVersion.StartsWith($NewVersion)) 'the newer version stays'

    Write-Host '== uninstall'
    $msi = Invoke-Msi $lucia "/x `"$new`"" 'uninstall'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "uninstall ended with $($msi.Code)" }
    Check (Wait-Agent 'dc-lucia' $false) 'the background process stopped'
    Check (-not (Test-Path $exe)) 'the binaries are gone'
    Check (Test-Path $credential[0].FullName) 'the credential and state are kept'
    $user = Invoke-As $lucia @'
"task=$([bool](Get-ScheduledTask -TaskName 'DeviceCloud Agent' -ErrorAction SilentlyContinue))"
"run=$([bool](Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'DeviceCloud Agent')"
"path=$([Environment]::GetEnvironmentVariable('Path', 'User'))"
'@
    Check ($user.Output -match 'task=False' -and $user.Output -match 'run=False') 'start at sign-in is removed' $user.Output
    Check ($user.Output -notmatch 'DeviceCloud Agent') 'the folder is out of the PATH'

    Write-Host '== invalid code'
    Remove-Item $state -Recurse -Force
    $msi = Invoke-Msi $lucia "/i `"$new`" SERVERURL=$server LINKCODE=NOPE-0000" 'invalid-code'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "a refused code must not fail the installation ($($msi.Code))" }
    Check (Test-Path $exe) 'installed all the same'
    Check ($msi.Log -match 'devicecloud-agent link') 'the log explains how to link later'
    Check (@(Get-ChildItem $state -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'credential' }).Count -eq 0) 'the device is not linked'
    $msi = Invoke-Msi $lucia "/x `"$new`"" 'uninstall-again'
    Check ($msi.Code -eq 0) 'and it uninstalls'

    Write-Host '== uninstall erasing the data'
    $msi = Invoke-Msi $lucia "/i `"$new`" SERVERURL=$server LINKCODE=GOOD-0003" 'purge-install'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "install ended with $($msi.Code)" }
    Check (Wait-Agent 'dc-lucia' $true) 'the background process is running'
    Check (@(Get-ChildItem $state -File | Where-Object { $_.Name -match 'credential' }).Count -gt 0) 'the device is linked'
    Set-Content "$requests.refuse-unlink" 'x'
    $msi = Invoke-Msi $lucia "/x `"$new`" PURGEDATA=1" 'purge-refused'
    Check ($msi.Code -ne 0) 'if unlink fails the uninstall fails' "code $($msi.Code)"
    Check ($msi.Log -match 'unlink --local-only') 'and the log says how to go on'
    Check (Test-Path $exe) 'the binaries are still there'
    Check (@(Get-ChildItem $state -File | Where-Object { $_.Name -match 'credential' }).Count -gt 0) 'the credential is kept'
    Check (Wait-Agent 'dc-lucia' $true) 'the background process is running again'
    Remove-Item "$requests.refuse-unlink"
    $msi = Invoke-Msi $lucia "/x `"$new`" PURGEDATA=1" 'purge'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "uninstall erasing the data ended with $($msi.Code)" }
    Check (Test-Path "$requests.unlinked") 'the server was told'
    Check (-not (Test-Path $exe)) 'the binaries are gone'
    $left = @(Get-ChildItem $state -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object Name)
    Check (@($left | Where-Object { $_ -match 'credential|state\.db|ca\.pem|restore-' }).Count -eq 0) 'the credential and the state are erased' ($left -join ', ')

    Write-Host '== upgrade from a pre-release to its release (same ProductVersion)'
    $msi = Invoke-Msi $lucia "/i `"$rc`" SERVERURL=$server LINKCODE=GOOD-0002" 'rc-install'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "install of the pre-release ended with $($msi.Code)" }
    Check (Wait-Agent 'dc-lucia' $true) 'the pre-release is running'
    $differences = @(Get-Differences $NewPublish $programs)
    Check ($differences.Count -gt 0) 'the pre-release has other files than the release' "differences=$($differences.Count)"
    $credential = @(Get-ChildItem $state -File | Where-Object { $_.Name -match 'credential' })
    Check ($credential.Count -gt 0) 'the pre-release is linked'
    $before = @(Get-Agent 'dc-lucia')[0].ProcessId
    $msi = Invoke-Msi $lucia "/i `"$new`"" 'rc-upgrade'
    if ($msi.Code -ne 0) { Show-Log $msi; Fail "upgrade from the pre-release ended with $($msi.Code)" }
    $user = Invoke-As $lucia (@'
$task = Get-ScheduledTask -TaskName 'DeviceCloud Agent' -ErrorAction SilentlyContinue
$run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'DeviceCloud Agent'
"startup=$(if ($task) { 'task' } elseif ($run) { 'run' } else { 'none' })"
& (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\DeviceCloud Agent\devicecloud-agent.exe') version
'@ + $products)
    Check ($user.Output -match 'assigned=\[0\]') 'one product is registered' $user.Output
    $said = [regex]::Match($user.Output, 'Versi[^:]*:\s*(\S+)').Groups[1].Value
    Check ($said -eq $NewVersion -or $said.StartsWith("$NewVersion+")) "devicecloud-agent version says $NewVersion" "it says '$said'"
    $differences = @(Get-Differences $NewPublish $programs)
    Check ($differences.Count -eq 0) 'every published file is installed, and is the new one' "$($differences.Count): $(($differences | Select-Object -First 10) -join ', ')"
    Check ((Test-Path $credential[0].FullName) -and (Get-Item $credential[0].FullName).Length -gt 0) 'the credential is kept'
    Check ($user.Output -match 'startup=(task|run)') 'start at sign-in stays registered' $user.Output
    Check (Wait-Agent 'dc-lucia' $true) 'the agent is running again'
    $after = @(Get-Agent 'dc-lucia' | ForEach-Object ProcessId)
    Check ($after.Count -gt 0 -and $after -notcontains $before) 'it is a new process' "before=$before after=$($after -join ',')"
    $msi = Invoke-Msi $lucia "/x `"$new`"" 'rc-uninstall'
    Check ($msi.Code -eq 0) 'and it uninstalls' "code $($msi.Code)"
    if ($script:bad -gt 0) { Fail "$script:bad checks did not pass" }
    Write-Host 'ALL CHECKS PASSED'
}
finally {
    $jobs | Stop-Job
    $jobs | Remove-Job -Force
    Get-CimInstance Win32_Process -Filter "Name='devicecloud-agent.exe'" |
        Where-Object { (Invoke-CimMethod -InputObject $_ -MethodName GetOwner).User -in 'dc-lucia', 'dc-pedro' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}
