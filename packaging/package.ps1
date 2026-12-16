<#
.SYNOPSIS
    生成便携发行包：Release 构建 → 收集运行时文件 → 压缩为 ZIP。

.DESCRIPTION
    .NET Framework 4.8 不支持单文件发布，且 TiaV17Archive.Host.dll 由子 AppDomain
    按程序集名加载（多版本隔离），因此发行包是"免安装文件夹"：
    解压后双击 TiaV17Archive.Tray.exe 即可运行，整目录拷走即完成部署。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\packaging\package.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputRoot = 'dist'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot 'TiaV17Archive.sln'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet -or -not (Test-Path $dotnet)) {
    throw '未找到 dotnet。请安装 .NET SDK 8+，或把 dotnet.exe 放到 %LOCALAPPDATA%\Microsoft\dotnet\。'
}

Write-Host "构建 $Configuration ..." -ForegroundColor Cyan
& $dotnet build $solution -c $Configuration --nologo -v m
if ($LASTEXITCODE -ne 0) {
    throw "构建失败，退出码 $LASTEXITCODE。"
}

$trayDir = Join-Path $repoRoot "src\TiaV17Archive.Tray\bin\$Configuration\net48"
$consoleDir = Join-Path $repoRoot "src\TiaV17Archive.Console\bin\$Configuration\net48"
foreach ($dir in @($trayDir, $consoleDir)) {
    if (-not (Test-Path $dir)) { throw "找不到构建输出：$dir" }
}

$trayExe = Join-Path $trayDir 'TiaV17Archive.Tray.exe'
$version = [System.Reflection.AssemblyName]::GetAssemblyName($trayExe).Version
$versionText = '{0}.{1}.{2}' -f $version.Major, $version.Minor, $version.Build

$packageName = "TiaV17Archive-$versionText-win-x64"
$stageDir = Join-Path $repoRoot (Join-Path $OutputRoot $packageName)
$zipPath = Join-Path $repoRoot (Join-Path $OutputRoot ($packageName + '.zip'))

if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

Write-Host "收集文件 → $stageDir" -ForegroundColor Cyan
$patterns = @('*.exe', '*.exe.config', '*.dll', '*.pdb')
$copied = @{}
foreach ($dir in @($trayDir, $consoleDir)) {
    foreach ($pattern in $patterns) {
        Get-ChildItem -Path $dir -Filter $pattern -File | ForEach-Object {
            if (-not $copied.ContainsKey($_.Name)) {
                Copy-Item $_.FullName -Destination $stageDir -Force
                $copied[$_.Name] = $true
            }
        }
    }
}

$usage = @'
TIA Portal 工程自动归档工具 v__VERSION__（win-x64）
====================================================

【运行】
  双击 TiaV17Archive.Tray.exe，常驻托盘；右键托盘图标使用菜单：
    立即备份 / 定时备份设置… / 倒计时设置… / 归档目录设置… / 查看修改记录 /
    打开备份目录 / 查看日志 / Openness 状态自检… / 开机自动启动 / 退出

【首次部署】
  1)（必做）把运行账户加入本地组 Siemens TIA Openness：
     方式 A：托盘右键「Openness 状态自检…」→ 点「加入 Openness 组（需管理员）」，
             在 UAC 提示中允许（可用管理员账户授权）。
     方式 B：管理员命令提示符：
       net localgroup "Siemens TIA Openness" "本机\用户名" /add
     加入后必须注销并重新登录，再启动 TIA 与托盘程序；TIA 与托盘必须由
     同一账户、同一权限级别启动，否则 Attach 会被 DENIED（日志里会写明）。
     已加组但不想注销：托盘「Openness 状态自检…」→「免注销刷新权限…」，
     按提示输入一次 Windows 密码，由新登录会话启动 TIA 与托盘即可。
  2)（可选，管理员执行一次）
       TiaV17Archive.Console.exe --register-openness
     然后输入 YES。作用是把本目录写入所有已安装 TIA 版本的 Openness 白名单，
     只消除授权弹窗，不能替代第 1 步。

【部署注意事项】
  1. 必须整个文件夹一起拷贝，TiaV17Archive.Host.dll 与 Core.dll 不能缺。
  2. 不要只拷贝 exe；运行期会生成本目录下的 archive-state.json 与
     archive-targets.json（状态与归档规则），首次运行自动创建。
  3. 目标机器需要 .NET Framework 4.8 运行时（Windows 10 1809+ 已内置）。
  4. 托盘菜单「开机自动启动」勾选后写当前用户 Run 键，无需管理员。

【命令行诊断】
  TiaV17Archive.Console.exe --versions        列出本机已安装的 Openness 版本
  TiaV17Archive.Console.exe --self-check      检查组件/安全组/白名单（推荐先跑）
  TiaV17Archive.Console.exe --probe-attach    只连接并读取工程状态，不归档不保存
  TiaV17Archive.Console.exe                   立即执行一轮归档

【默认行为】
  - 不保存、不关闭用户的工程与 TIA；工程有未保存修改时跳过并提示。
  - 归档前有倒计时：自动/扫描轮次默认 30 秒，立即备份/补备默认 15 秒（可在设置中修改），可取消或立即开始。
  - 默认每天 00:00 自动备份一轮（可在设置中修改）。
  - 只对前台 TIA 中打开的工程自动归档；工程关闭后自动跳过并从补备提醒中移除，不再报错弹窗。
  - 归档目录规则支持在「归档目录设置」中导入/导出 archive-targets.json。
  - 扫描周期默认 30 分钟，可在「定时备份设置」中修改，保存后立即生效。
  - 工程持续未保存超过 5 分钟会弹气泡提醒（默认开启，可在设置中关闭或调整阈值）。
  - 归档与日志默认在 D:\TIA_AutoBackup 与程序目录 logs\ 下，可在设置中修改。
  - 未完成备份队列保存在 %ProgramData%\TiaV17Archive\pending-backups.json，换班/重启后仍会提醒。
  - 每个工程至少保留最近一次成功归档；旧包按 RetentionDay 清理（可用 CleanupDryRun 预演）。
  - 支持 \\server\share 形式的 UNC 备份目录；读不到剩余空间时默认继续并记录 WARN。
  - 归档进行中退出会提示“等待完成 / 强制退出 / 取消”；强制退出后下次启动会提示检查不完整包。
'@
$usage = $usage.Replace('__VERSION__', $versionText)
$usagePath = Join-Path $stageDir '使用说明.txt'
[System.IO.File]::WriteAllText($usagePath, $usage, (New-Object System.Text.UTF8Encoding($true)))

Write-Host '压缩 ZIP ...' -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    (Resolve-Path $stageDir).Path, $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal, $true)

$zipInfo = Get-Item $zipPath
Write-Host ''
Write-Host "完成：$($zipInfo.FullName)" -ForegroundColor Green
Write-Host ('      版本 {0}，{1} 个文件，{2:N0} KB' -f $versionText, $copied.Count, ($zipInfo.Length / 1KB))
