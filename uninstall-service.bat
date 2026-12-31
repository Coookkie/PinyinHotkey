@echo off
setlocal
cd /d "%~dp0"
set "SELF=%~f0"
set "PINYINHOTKEY_MODE=UninstallService"
set "EXTRA=%~1"
powershell -NoProfile -ExecutionPolicy Bypass -Command "if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { if ($env:EXTRA) { Start-Process -FilePath $env:SELF -ArgumentList $env:EXTRA -Verb RunAs } else { Start-Process -FilePath $env:SELF -Verb RunAs }; exit 99 }"
if "%errorlevel%"=="99" exit /b 0
if not "%errorlevel%"=="0" (
    echo.
    echo Administrator permission was not granted. Run this file again and choose Yes.
    pause
    exit /b 1
)
echo Uninstalling PinyinHotkey service...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t=[IO.File]::ReadAllText($env:SELF,[Text.Encoding]::UTF8);$m='###'+'PINYINHOTKEY_PS'+'###';$i=$t.IndexOf($m);if($i -eq -1){throw 'embedded script not found'};try{Invoke-Expression ($t.Substring($i+$m.Length))}catch{Write-Error $_;exit 1}"
set "RC=%errorlevel%"
echo.
if "%RC%"=="0" (
    echo Done. PinyinHotkey service has been uninstalled.
) else (
    echo Uninstall failed. Exit code: %RC%.
)
if /i "%~1"=="--quiet" exit /b %RC%
pause
exit /b %RC%
###PINYINHOTKEY_PS###
$Mode = $env:PINYINHOTKEY_MODE
$scriptDir = Split-Path -Parent $env:SELF
if (-not $Mode) { throw 'PINYINHOTKEY_MODE is not set.' }
if (-not $scriptDir) { throw 'SELF is not set.' }
if ($Mode -notin @('Service', 'UninstallService')) { throw 'Unsupported mode.' }
$ErrorActionPreference = 'Stop'
$serviceName = 'PinyinHotkey_Service'
$desktopTaskName = 'PinyinHotkey-Service-Desktop'
$taskManagerTaskName = 'PinyinHotkey-Service-TaskManager'
$sourceExe = Join-Path $scriptDir 'PinyinHotkey.exe'
$trayDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PinyinHotkey-Tray'
$trayExe = Join-Path $trayDirectory 'PinyinHotkey.exe'
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'PinyinHotkey.lnk'
$serviceDirectory = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'PinyinHotkey-Service'
$serviceExe = Join-Path $serviceDirectory 'PinyinHotkey.exe'
$serviceCommand = '"' + $serviceExe + '" --service'

if ($Mode -in 'Tray','Service' -and -not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw '请在完整的发行目录中运行安装脚本。'
}

function Assert-ApplicationStopped {
    $session = (Get-Process -Id $PID).SessionId
    $active = Get-Process -Name PinyinHotkey -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq $session }
    if ($active) {
        throw '请先退出当前桌面上的 PinyinHotkey。'
    }
}

function Remove-InstalledFiles([string] $Executable, [string] $Directory) {
    if (Test-Path -LiteralPath $Executable -PathType Leaf) {
        Remove-Item -LiteralPath $Executable
    }
    if ((Test-Path -LiteralPath $Directory) -and -not (Get-ChildItem -LiteralPath $Directory -Force)) {
        Remove-Item -LiteralPath $Directory
    }
}

function New-SessionTask([string] $TaskName, [string] $Argument, [int] $RunLevel) {
    $definition = $scheduler.NewTask(0)
    $definition.Principal.UserId = $userSid
    $definition.Principal.LogonType = 3  # TASK_LOGON_INTERACTIVE_TOKEN
    $definition.Principal.RunLevel = $RunLevel
    $definition.Settings.ExecutionTimeLimit = 'PT0S'
    $definition.Settings.DisallowStartIfOnBatteries = $false
    $definition.Settings.StopIfGoingOnBatteries = $false
    $definition.Settings.MultipleInstances = 2  # TASK_INSTANCES_IGNORE_NEW

    $trigger = $definition.Triggers.Create(9)  # TASK_TRIGGER_LOGON
    $trigger.UserId = $userSid
    $trigger.Delay = 'PT5S'
    $action = $definition.Actions.Create(0)
    $action.Path = $serviceExe
    $action.Arguments = $Argument
    $action.WorkingDirectory = $serviceDirectory

    # Only SYSTEM and an elevated administrator may change these task definitions.
    # TASK_CREATE | TASK_DONT_ADD_PRINCIPAL_ACE
    $null = $taskFolder.RegisterTaskDefinition($TaskName, $definition, 18, $userSid,
        $null, 3, 'O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)')
}

function Remove-SessionTask([string] $TaskName) {
    if (Get-ScheduledTask -TaskPath '\' -TaskName $TaskName -ErrorAction SilentlyContinue) {
        $taskFolder.DeleteTask($TaskName, 0)
    }
}

if ($Mode -eq 'Tray' -or $Mode -eq 'UninstallTray') {
    Assert-ApplicationStopped
    $shell = New-Object -ComObject WScript.Shell
    if (Test-Path -LiteralPath $shortcutPath) {
        if ($shell.CreateShortcut($shortcutPath).TargetPath -ne $trayExe) {
            throw '开始菜单已有同名快捷方式，目标路径不同。'
        }
    }
    if ($Mode -eq 'UninstallTray') {
        if (Test-Path -LiteralPath $shortcutPath) { Remove-Item -LiteralPath $shortcutPath }
        Remove-InstalledFiles $trayExe $trayDirectory
        Write-Output '托盘版已卸载。'
        return
    }
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        throw '请先卸载服务版，再安装托盘版。'
    }
    $null = New-Item -Path $trayDirectory -ItemType Directory -Force
    Copy-Item -LiteralPath $sourceExe -Destination $trayExe
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $trayExe
    $shortcut.WorkingDirectory = $trayDirectory
    $shortcut.Save()
    Write-Output '托盘版已安装。可从开始菜单打开 PinyinHotkey。'
    return
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw '服务版安装或卸载须在当前管理员账户的提升权限 PowerShell 中运行。'
}
if (-not [Environment]::Is64BitProcess) {
    throw '请使用 64 位 PowerShell 安装或卸载服务版。'
}
$userSid = $identity.User.Value
$scheduler = New-Object -ComObject 'Schedule.Service'
$scheduler.Connect()
$taskFolder = $scheduler.GetFolder('\')

if ($Mode -eq 'UninstallService') {
    $registered = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName" -ErrorAction SilentlyContinue
    if ($registered -and $registered.ImagePath -ne $serviceCommand) {
        throw '同名服务的程序路径不同。'
    }
    if ($registered) { Stop-Service -Name $serviceName }
    foreach ($name in $desktopTaskName,$taskManagerTaskName) {
        $task = Get-ScheduledTask -TaskPath '\' -TaskName $name -ErrorAction SilentlyContinue
        if ($task -and @($task.Actions).Count -eq 1 -and $task.Actions.Execute -eq $serviceExe) {
            if ($task.State -in 'Ready','Running','Queued') {
                Stop-ScheduledTask -InputObject $task -ErrorAction SilentlyContinue
            }
            Remove-SessionTask $name
        }
    }
    if ($registered) {
        & "$env:SystemRoot\System32\sc.exe" delete $serviceName
        if ($LASTEXITCODE -ne 0) { throw 'Windows 服务删除失败。' }
    }
    if (Test-Path -LiteralPath $serviceDirectory) {
        $directory = Get-Item -LiteralPath $serviceDirectory -Force
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '安装目录是重解析点。' }
        Remove-InstalledFiles $serviceExe $serviceDirectory
    }
    Write-Output '服务版已卸载。'
    return
}

Assert-ApplicationStopped
if (Test-Path -LiteralPath $trayExe) {
    throw '请先卸载托盘版，再安装服务版。'
}
if ((Test-Path -LiteralPath $serviceDirectory) -or
    (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) -or
    (Get-ScheduledTask -TaskPath '\' -TaskName $desktopTaskName,$taskManagerTaskName -ErrorAction SilentlyContinue)) {
    throw '服务版路径、服务名或计划任务已存在。请先卸载已有服务版。'
}

$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FRFX;;;AU)')
$directoryCreated = $false
$serviceCreated = $false
$createdTasks = @()
try {
    $null = New-Item -Path $serviceDirectory -ItemType Directory
    $directoryCreated = $true
    Set-Acl -LiteralPath $serviceDirectory -AclObject $acl
    Copy-Item -LiteralPath $sourceExe -Destination $serviceExe

    New-SessionTask $desktopTaskName '--service-desktop' 0
    $createdTasks += $desktopTaskName
    New-SessionTask $taskManagerTaskName '--service-task-manager' 1
    $createdTasks += $taskManagerTaskName
    $null = New-Service -Name $serviceName -DisplayName $serviceName -BinaryPathName $serviceCommand -StartupType Automatic
    $serviceCreated = $true
    Start-Service -Name $serviceName
} catch {
    $installError = $_
    if ($serviceCreated) {
        Stop-Service -Name $serviceName -ErrorAction SilentlyContinue
        & "$env:SystemRoot\System32\sc.exe" delete $serviceName
    }
    foreach ($name in $createdTasks) {
        try { Remove-SessionTask $name } catch { Write-Warning $_.Exception.Message }
    }
    if ($directoryCreated) {
        try { Remove-InstalledFiles $serviceExe $serviceDirectory } catch { Write-Warning $_.Exception.Message }
    }
    throw $installError
}

Write-Output "服务版已安装。可在 Windows「服务」中启动或停止 $serviceName。"
