# build.ps1 —— 一键编译 examples 解决方案
# 用法：  ./build.ps1            （默认 Debug）
#         ./build.ps1 -c Release
#
# 说明：
#   - SFM_GAME_DIR 已在 examples/Directory.Build.props 里默认指向游戏目录（本文件上一级两级）。
#     如需覆盖，先设置环境变量： $env:SFM_GAME_DIR = "你的游戏目录"
#   - 使用 -m:1 单节点构建，规避当前 .NET SDK 并行 restore 时的 workload resolver 噪音问题
#     （MSBuild -t:Restore / -m:1 均可正常通过，并行 dotnet restore 会误报 MSB4276）。
#   - 产物位于各项目 bin\<Configuration>\netstandard2.1\ 或 net6.0\ 下，
#     复制到 游戏目录/BepInEx/plugins/ 即可（SFMOnlineTask 为 net6.0，其余为 netstandard2.1）。

param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$sln = Get-ChildItem -Path $root -Filter '*.sln' | Select-Object -First 1
if (-not $sln) { throw "my_mods 下找不到任何 .sln 解决方案" }
$sln = $sln.FullName

Write-Host "==> 编译 $sln ($Configuration) ..."
dotnet restore $sln -m:1
if ($LASTEXITCODE -ne 0) { throw "restore 失败" }

dotnet build $sln -m:1 -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "build 失败" }

Write-Host ""
Write-Host "==> 编译成功，产物："
Get-ChildItem -Path (Join-Path $root '*') -Recurse -Filter "*.dll" |
    Where-Object { $_.FullName -match "\\bin\\$Configuration\\(?:netstandard2\.1|net6\.0)\\(Example(?:HideSeek|Quiz)|SFMOnline(?:Task|Steal))\.dll$" } |
    ForEach-Object { Write-Host "    $($_.FullName)" }
