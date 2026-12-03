# 编译本仓库里的插件
#
# 用法（在仓库根目录）：
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Plugin AutoSprint
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Plugin all -Configuration Release
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Plugin,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$projects = Get-ChildItem -Path $root -Recurse -Filter '*.csproj' -File |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    Sort-Object Name

if (-not $projects) {
    throw "没有找到任何 .csproj：$root"
}

if ($Plugin -eq 'all') {
    $targets = $projects
}
else {
    $targets = @($projects | Where-Object { $_.BaseName -eq $Plugin })
}

if ($targets.Count -eq 0) {
    throw "找不到插件工程「$Plugin」。可用：$(($projects | ForEach-Object BaseName) -join ', ')"
}

foreach ($project in $targets) {
    Write-Host "==> $($project.BaseName) ($Configuration)" -ForegroundColor Cyan
    & dotnet build $project.FullName -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "编译失败：$($project.BaseName)（退出码 $LASTEXITCODE）"
    }
}

Write-Host ''
Write-Host '全部完成。' -ForegroundColor Green
Write-Host 'Debug 产物：<中文名>\<插件名>\bin\Debug\'
Write-Host 'Release 产物：<中文名>\<插件名>\bin\Release\<插件名>\latest.zip'
