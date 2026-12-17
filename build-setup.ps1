$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$msbuild = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'

Get-Process -Name 'BravoHDACPLUI' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" } | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "[1/3] Building USB DAC Studio (Release|x64)..." -ForegroundColor Cyan
& $msbuild "$root\BravoHDModernCPL.csproj" /p:Configuration=Release /p:Platform=x64 /t:Rebuild /v:minimal
if ($LASTEXITCODE -ne 0) { throw "Main app build failed" }

$dist = "$root\dist"
if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist -Force | Out-Null }
Copy-Item "$root\bin\Release\BravoHDACPLUI.exe" "$dist\BravoHDACPLUI.exe" -Force

Write-Host "[2/3] Packing payload.zip from dist\..." -ForegroundColor Cyan
$payloadZip = "$root\Installer\payload.zip"
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open($payloadZip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem $dist -Recurse -File | Where-Object { $_.Name -ne 'README.txt' } | ForEach-Object {
        $rel = $_.FullName.Substring($dist.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $zip.Dispose()
}

Write-Host "[3/3] Compiling standalone WinUI 3 Installer..." -ForegroundColor Cyan
& $msbuild "$root\Installer\BravoHDInstaller.csproj" /p:Configuration=Release /p:Platform=x64 /t:Rebuild /v:minimal
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }

$setupExe = "$root\release\USB-DAC-Studio-Setup.exe"
$info = Get-Item $setupExe
Write-Host ("`nDone! Built: " + $info.FullName + " (" + [Math]::Round($info.Length / 1KB, 1) + " KB)") -ForegroundColor Green
