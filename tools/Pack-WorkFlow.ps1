<#
.SYNOPSIS
    把 DP.WorkFlow 的库打成 NuGet 包（引擎、节点、编辑界面、视觉节点与视觉验证案例），输出到 artifacts/packages。
.DESCRIPTION
    CI 在 main 上测试全过后用它打包并推到自建包源（版本 1.1.0-preview.<运行号>；打 v* 标签发正式版）。
    DP.Foundation 等宿主从包源引用这些包。ModernUI.* 不在这里打（它们有自己的版本线，已在包源上）。
#>
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$Version = '1.1.0-local',
    [string]$Output = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/packages'),
    [string[]]$MSBuildArguments = @()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$projects = @(
    'src/Workflow/Kernel/DP.WorkFlow.Abstractions/DP.WorkFlow.Abstractions.csproj',
    'src/Workflow/Kernel/DP.WorkFlow.Core/DP.WorkFlow.Core.csproj',
    'src/Workflow/Kernel/DP.WorkFlow.Runtime/DP.WorkFlow.Runtime.csproj',
    'src/Workflow/Persistence/DP.WorkFlow.Persistence.Json/DP.WorkFlow.Persistence.Json.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Standard/DP.WorkFlow.Nodes.Standard.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Composite/DP.WorkFlow.Nodes.Composite.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Process/DP.WorkFlow.Nodes.Process.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Vision/DP.WorkFlow.Nodes.Vision.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Vision.Barcode/DP.WorkFlow.Nodes.Vision.Barcode.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Vision.Geometry/DP.WorkFlow.Nodes.Vision.Geometry.csproj',
    'src/Workflow/Nodes/DP.WorkFlow.Nodes.Vision.Ocr/DP.WorkFlow.Nodes.Vision.Ocr.csproj',
    'src/Platform/Scripting/ScriptEngine/ScriptEngine.csproj',
    'src/Platform/Scripting/ScriptEngine.WinForms/ScriptEngine.WinForms.csproj',
    'src/Platform/Scripting/ScriptEngine.Wpf/ScriptEngine.Wpf.csproj',
    'src/Workflow/Studio/DP.WorkFlow.UI.Shared/DP.WorkFlow.UI.Shared.csproj',
    'src/Workflow/Studio/DP.WorkFlow.UI.WinForms/DP.WorkFlow.UI.WinForms.csproj',
    'src/Workflow/Studio/DP.WorkFlow.UI.Wpf/DP.WorkFlow.UI.Wpf.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Process.UI.WinForms/DP.WorkFlow.Process.UI.WinForms.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Process.UI.Wpf/DP.WorkFlow.Process.UI.Wpf.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Vision.UI/DP.WorkFlow.Vision.UI.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Vision.UI.WinForms/DP.WorkFlow.Vision.UI.WinForms.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Vision.UI.Wpf/DP.WorkFlow.Vision.UI.Wpf.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Vision.Cases/DP.WorkFlow.Vision.Cases.csproj',
    'src/Workflow/Studio/DP.WorkFlow.Vision.Cases.Wpf/DP.WorkFlow.Vision.Cases.Wpf.csproj'
)
foreach ($project in $projects) {
    & dotnet pack (Join-Path $root $project) -c $Configuration -o $Output --nologo "-p:Version=$Version" @MSBuildArguments
    if ($LASTEXITCODE -ne 0) { throw "Pack failed: $project" }
}
Write-Host "PACK_OK $Version $($projects.Count)"
