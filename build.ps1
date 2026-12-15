param(
    [string]$Version,
    [switch]$SmokeTest
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Push-Location $PSScriptRoot
try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        [xml]$props = Get-Content -LiteralPath Directory.Build.props
        $Version = ($props.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
    }
    if ($Version -notmatch '^\d+\.\d+(\.\d+){0,2}$') { throw 'Specify a numeric version such as 0.7 without a suffix.' }
    $publishDir = "artifacts/MagicJoystick-v$Version"
    $zipPath = "$publishDir.zip"

    dotnet restore MagicJoystick.slnx --disable-parallel --nologo -m:1
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet build MagicJoystick.slnx -c Release --no-restore --nologo -m:1 "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet run --project tests/MagicJoystick.Tests -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    dotnet run --project tools/MagicJoystick.Diagnostics -c Release --no-build --no-restore -- --verify-retry artifacts/diagnostics/node-retry.json
    if ($LASTEXITCODE -ne 0) { throw 'UIA retry/isolation tests failed.' }
    dotnet run --project tools/MagicJoystick.Diagnostics -c Release --no-build --no-restore -- --verify-cache-policy artifacts/diagnostics/cache-policy.json
    if ($LASTEXITCODE -ne 0) { throw 'Cache policy tests failed.' }

    $previousTiering = $env:DOTNET_TieredCompilation
    try {
        $env:DOTNET_TieredCompilation = '0'
        dotnet run --project tools/MagicJoystick.Diagnostics -c Release --no-build --no-restore -- --benchmark |
            Tee-Object -FilePath "artifacts/diagnostics/benchmark-v$Version.txt"
        if ($LASTEXITCODE -ne 0) { throw 'Performance checks failed.' }
    }
    finally { $env:DOTNET_TieredCompilation = $previousTiering }

    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    dotnet publish src/MagicJoystick.App -c Release --no-restore --self-contained false -o $publishDir --nologo -m:1 "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    Copy-Item -Path README*.md -Destination $publishDir -Force
    Copy-Item -LiteralPath docs -Destination $publishDir -Recurse -Force
    if ($SmokeTest) {
        $exePath = Join-Path $PSScriptRoot "$publishDir/MagicJoystick.exe"
        $app = Start-Process -FilePath $exePath -ArgumentList '--smoke-test' -PassThru -WindowStyle Hidden
        if (-not $app.WaitForExit(65000)) { $app.Kill(); throw 'Smoke test timed out.' }
        if ($app.ExitCode -ne 0) { throw "Smoke test failed. See $publishDir/smoke-test.json." }
        Get-Content (Join-Path $publishDir 'smoke-test.json')
        New-Item -ItemType Directory -Path artifacts/validation -Force | Out-Null
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-test.json') -Destination artifacts/validation/smoke-test.json -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-test.png') -Destination artifacts/validation/smoke-test.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-tutorial.png') -Destination artifacts/validation/smoke-tutorial.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-settings.png') -Destination artifacts/validation/smoke-settings.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-app-settings.png') -Destination artifacts/validation/smoke-app-settings.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-help.png') -Destination artifacts/validation/smoke-help.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-conflict.png') -Destination artifacts/validation/smoke-conflict.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-whitelist.png') -Destination artifacts/validation/smoke-whitelist.png -Force
        Move-Item -LiteralPath (Join-Path $publishDir 'smoke-trace.log') -Destination artifacts/validation/smoke-trace.log -Force
        Get-ChildItem -Path $publishDir -Filter 'smoke-*' -File | Move-Item -Destination artifacts/validation -Force
    }
    Compress-Archive -Path $publishDir -DestinationPath $zipPath -Force
    Write-Host "Ready: $publishDir/MagicJoystick.exe ($zipPath)"
}
finally { Pop-Location }
