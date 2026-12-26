#requires -Version 7.4
[CmdletBinding()]
param([switch] $NoRestore, [switch] $StartWidget)

# Keep a single local install path. User preferences are managed by AppStorage.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$outputs = Split-Path -Parent $repo
$work = Join-Path (Split-Path -Parent $outputs) 'work'
$target = Join-Path $outputs 'TaskbarQuota-Custom'
$exe = Join-Path $target 'TaskbarQuotaCustom.exe'
$archive = Join-Path $outputs 'TaskbarQuota-Custom-x64.zip'
$dotnet = Join-Path $work 'sdk\dotnet.exe'
if (Test-Path -LiteralPath $dotnet) {
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:DOTNET_CLI_HOME = Join-Path $work 'cli'
    $env:NUGET_PACKAGES = Join-Path $work 'packages'
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
} else {
    $dotnet = (Get-Command dotnet.exe -CommandType Application).Source
}

Push-Location -LiteralPath $repo
try {
    $options = @('-c','Release','-p:Platform=x64','-r','win-x64')
    if ($NoRestore) { $options += '--no-restore' }
    & $dotnet test tests/TaskbarQuota.Tests/TaskbarQuota.Tests.csproj @options --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE) { throw 'Tests failed. The installed build was left untouched.' }

    [IO.Directory]::CreateDirectory($work) | Out-Null
    $stage = Join-Path $work 'TaskbarQuota-Custom'
    & $dotnet publish src/TaskbarQuota.App/TaskbarQuota.App.csproj --no-restore -c Release -p:Platform=x64 -r win-x64 --self-contained true -o $stage
    if ($LASTEXITCODE) { throw 'Publish failed. The installed build was left untouched.' }
    Copy-Item -LiteralPath 'docs\Remote-ko.md' -Destination (Join-Path $stage 'README-ko.md') -Force
    Copy-Item -LiteralPath 'LICENSE' -Destination $stage -Force
    $tested = 'tests\TaskbarQuota.Tests\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\TaskbarQuotaCustom.dll'
    if ((Get-FileHash -LiteralPath $tested).Hash -ne (Get-FileHash -LiteralPath (Join-Path $stage 'TaskbarQuotaCustom.dll')).Hash) {
        throw 'Published DLL differs from the tested build.'
    }

    $running = @(Get-Process -Name TaskbarQuotaCustom -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $exe -and $_.SessionId -eq (Get-Process -Id $PID).SessionId })
    if ($running.Count) {
        Write-Host 'Waiting for TaskbarQuota Custom to exit. Use Quit in the tray menu.'
        $running | Wait-Process
        $StartWidget = $true
    }
    [IO.Directory]::CreateDirectory($target) | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $stage -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $target -Recurse -Force
    }
    # Build the ZIP from the publish staging area so it won't contain personal files.
    $tempZip = Join-Path $work 'TaskbarQuota-Custom-x64.tmp.zip'
    $stream = [IO.File]::Open($tempZip, [IO.FileMode]::Create)
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($stage, $stream, [IO.Compression.CompressionLevel]::Fastest, $true)
    } finally { $stream.Dispose() }
    Copy-Item -LiteralPath $tempZip -Destination $archive -Force
    if ($StartWidget) {
        $proc = Start-Process -FilePath $exe -WorkingDirectory $target -ArgumentList '--startup-widget' -WindowStyle Hidden -PassThru
        if ($proc.WaitForExit(5000)) { throw 'Widget exited early. Check for another running instance.' }
        Write-Host "Widget PID $($proc.Id)"
    }
    Write-Host $exe
    Write-Host $archive
} finally {
    Pop-Location
}
