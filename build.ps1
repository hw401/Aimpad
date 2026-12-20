param(
    [string]$Version,
    [switch]$SmokeTest,
    [switch]$Msix,
    [switch]$SkipPortable,
    [string]$PackageName,
    [string]$Publisher,
    [string]$PublisherDisplayName,
    [string]$CertificatePath,
    [string]$CertificatePassword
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
    $versionParts = @($Version.Split('.'))
    while ($versionParts.Count -lt 4) { $versionParts += '0' }
    $msixVersion = ($versionParts -join '.')

    $publishDir = "artifacts/Aimpad-v$Version"
    $zipPath = "$publishDir.zip"

    dotnet restore Aimpad.slnx --disable-parallel --nologo -m:1
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet build Aimpad.slnx -c Release --no-restore --nologo -m:1 "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet run --project tests/Aimpad.Tests -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    dotnet run --project tools/Aimpad.Diagnostics -c Release --no-build --no-restore -- --verify-retry artifacts/diagnostics/node-retry.json
    if ($LASTEXITCODE -ne 0) { throw 'UIA retry/isolation tests failed.' }
    dotnet run --project tools/Aimpad.Diagnostics -c Release --no-build --no-restore -- --verify-cache-policy artifacts/diagnostics/cache-policy.json
    if ($LASTEXITCODE -ne 0) { throw 'Cache policy tests failed.' }

    $previousTiering = $env:DOTNET_TieredCompilation
    try {
        $env:DOTNET_TieredCompilation = '0'
        dotnet run --project tools/Aimpad.Diagnostics -c Release --no-build --no-restore -- --benchmark |
            Tee-Object -FilePath "artifacts/diagnostics/benchmark-v$Version.txt"
        if ($LASTEXITCODE -ne 0) { throw 'Performance checks failed.' }
    }
    finally { $env:DOTNET_TieredCompilation = $previousTiering }

    if (-not $SkipPortable) {
        if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
        dotnet publish src/Aimpad.App -c Release --no-restore --self-contained false -o $publishDir --nologo -m:1 "-p:Version=$Version"
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
        Copy-Item -Path README*.md -Destination $publishDir -Force
        New-Item -ItemType Directory -Path "$publishDir/docs" -Force | Out-Null
        Copy-Item -LiteralPath docs/media -Destination "$publishDir/docs" -Recurse -Force
        if ($SmokeTest) {
            $exePath = Join-Path $PSScriptRoot "$publishDir/Aimpad.exe"
            $app = Start-Process -FilePath $exePath -ArgumentList '--smoke-test' -PassThru -WindowStyle Hidden
            if (-not $app.WaitForExit(65000)) { $app.Kill(); throw 'Smoke test timed out.' }
            if ($app.ExitCode -ne 0) { throw "Smoke test failed. See $publishDir/smoke-test.json." }
            Get-Content (Join-Path $publishDir 'smoke-test.json')
            New-Item -ItemType Directory -Path artifacts/validation -Force | Out-Null
            foreach ($file in 'test.json', 'test.png', 'tutorial.png', 'settings.png', 'input-settings.png', 'app-settings.png', 'help.png', 'conflict.png', 'filters.png', 'trace.log') {
                if (-not (Test-Path -LiteralPath (Join-Path $publishDir "smoke-$file") -PathType Leaf)) {
                    throw "Missing smoke test output: smoke-$file"
                }
            }
            Get-ChildItem -LiteralPath $publishDir -Filter 'smoke-*' -File | Move-Item -Destination artifacts/validation -Force
        }
        Compress-Archive -Path $publishDir -DestinationPath $zipPath -Force
        Write-Host "Ready: $publishDir/Aimpad.exe ($zipPath)"
    }

    if ($Msix) {
        $msixStageDir = Join-Path $PSScriptRoot "artifacts/msix/build-v$Version"
        $msixOutDir = Join-Path $PSScriptRoot 'artifacts/msix'
        $msixTarget = Join-Path $msixOutDir "Aimpad-v$Version-x64.msix"
        if (Test-Path -LiteralPath $msixStageDir) { Remove-Item -LiteralPath $msixStageDir -Recurse -Force }
        New-Item -ItemType Directory -Path $msixStageDir -Force | Out-Null

        # Restore with SelfContained=true so both Aimpad.App and Aimpad.UiaHost have win-x64 runtime packs.
        dotnet restore src/Aimpad.App/Aimpad.App.csproj --disable-parallel --nologo -m:1 `
            -p:WindowsPackageType=MSIX -p:SelfContained=true
        if ($LASTEXITCODE -ne 0) { throw 'MSIX restore failed.' }

        $msixArgs = @(
            'publish', 'src/Aimpad.App/Aimpad.App.csproj',
            '-c', 'Release',
            '--no-restore',
            '--nologo',
            '-m:1',
            "-p:Version=$Version",
            '-p:WindowsPackageType=MSIX',
            '-p:SelfContained=true',
            '-p:WindowsAppSDKSelfContained=true',
            '-p:PublishAppxPackage=true',
            '-p:AppxBundle=Never',
            "-p:AppxPackageDir=$msixStageDir\",
            "-p:MsixVersion=$msixVersion"
        )
        if (-not [string]::IsNullOrWhiteSpace($PackageName)) { $msixArgs += "-p:MsixPackageName=$PackageName" }
        if (-not [string]::IsNullOrWhiteSpace($Publisher)) { $msixArgs += "-p:MsixPublisher=$Publisher" }
        if (-not [string]::IsNullOrWhiteSpace($PublisherDisplayName)) { $msixArgs += "-p:MsixPublisherDisplayName=$PublisherDisplayName" }
        $signPackage = -not [string]::IsNullOrWhiteSpace($CertificatePath)
        if ($signPackage) {
            $resolvedCert = (Resolve-Path -LiteralPath $CertificatePath).Path
            $msixArgs += '-p:AppxPackageSigningEnabled=true'
            $msixArgs += "-p:PackageCertificateKeyFile=$resolvedCert"
            if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) {
                $msixArgs += "-p:PackageCertificatePassword=$CertificatePassword"
            }
        }
        else {
            $msixArgs += '-p:AppxPackageSigningEnabled=false'
        }

        & dotnet @msixArgs
        if ($LASTEXITCODE -ne 0) { throw 'MSIX packaging failed.' }

        $produced = Get-ChildItem -Path $msixStageDir -Recurse -Filter '*.msix' | Select-Object -First 1
        if ($null -eq $produced) { throw "MSIX package was not found under $msixStageDir." }
        # Verify the package produced by the SDK, including any manifest overrides.
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $package = [System.IO.Compression.ZipFile]::OpenRead($produced.FullName)
        try {
            $reader = [System.IO.StreamReader]::new($package.GetEntry('AppxManifest.xml').Open())
            try { [xml]$manifest = $reader.ReadToEnd() }
            finally { $reader.Dispose() }
            $identity = $manifest.Package.Identity
            if ($identity.Version -ne $msixVersion -or $identity.ProcessorArchitecture -ne 'x64') {
                throw "Unexpected package version or architecture: $($identity.Version) $($identity.ProcessorArchitecture)"
            }
            [xml]$source = Get-Content -LiteralPath 'src/Aimpad.App/Package.appxmanifest' -Raw
            if ([string]::IsNullOrWhiteSpace($PackageName)) { $PackageName = $source.Package.Identity.Name }
            if ([string]::IsNullOrWhiteSpace($Publisher)) { $Publisher = $source.Package.Identity.Publisher }
            if ([string]::IsNullOrWhiteSpace($PublisherDisplayName)) { $PublisherDisplayName = $source.Package.Properties.PublisherDisplayName }
            if ($identity.Name -cne $PackageName -or $identity.Publisher -cne $Publisher -or
                $manifest.Package.Properties.PublisherDisplayName -cne $PublisherDisplayName) {
                throw 'The packaged Store identity differs from the requested manifest.'
            }
            $files = $package.Entries.FullName
            if (($files -contains 'AppxSignature.p7x') -ne $signPackage) {
                throw 'MSIX signature does not match the requested signing mode.'
            }
            foreach ($file in 'Aimpad.exe', 'Aimpad.dll', 'Aimpad.UiaHost.exe', 'Aimpad.UiaHost.dll', 'Aimpad.Core.dll', 'Aimpad.Scanning.dll', 'coreclr.dll', 'Microsoft.UI.Xaml.dll', 'resources.pri') {
                if ($files -notcontains $file) { throw "Missing MSIX payload: $file" }
            }
        }
        finally { $package.Dispose() }
        Copy-Item -LiteralPath $produced.FullName -Destination $msixTarget -Force
        $hash = (Get-FileHash -LiteralPath $msixTarget -Algorithm SHA256).Hash
        "$hash  $(Split-Path -Leaf $msixTarget)" | Set-Content -LiteralPath "$msixTarget.sha256" -Encoding ASCII
        Write-Host "Ready MSIX: $msixTarget ($([Math]::Round($produced.Length / 1MB, 2)) MB)"
    }
}
finally { Pop-Location }
