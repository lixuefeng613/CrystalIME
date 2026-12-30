$ErrorActionPreference = "Stop"

$projectRoot = $PSScriptRoot
$cscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$srcDir = Join-Path $projectRoot "src"
$binDir = Join-Path $projectRoot "bin"
$outExe = Join-Path $binDir "CrystalIME.exe"

if (-not (Test-Path $cscPath)) {
    Write-Error "未找到 C# 编译器: $cscPath"
    exit 1
}

if (-not (Test-Path $srcDir)) {
    Write-Error "未找到源码目录: $srcDir"
    exit 1
}

if (-not (Test-Path $binDir)) {
    New-Item -ItemType Directory -Path $binDir -Force | Out-Null
}

$sourceFiles = Get-ChildItem -Path $srcDir -Filter "*.cs" | Sort-Object Name | ForEach-Object { $_.FullName }
if (-not $sourceFiles -or $sourceFiles.Count -eq 0) {
    Write-Error "源码目录下未找到 .cs 文件: $srcDir"
    exit 1
}

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:x64",
    "/utf8output",
    "/r:System.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/out:$outExe"
) + $sourceFiles

Write-Host "正在编译 CrystalIME ($($sourceFiles.Count) 个源文件)..."
& $cscPath @argsList
$exitCode = $LASTEXITCODE

if ($exitCode -ne 0) {
    Write-Error "编译失败，退出码: $exitCode"
    exit $exitCode
}

$fileInfo = Get-Item $outExe
Write-Host ("编译成功: {0} ({1:N1} KB)" -f $fileInfo.FullName, ($fileInfo.Length / 1KB))
exit 0
