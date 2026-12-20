param([ValidateSet('ARM64','x64')][string]$Platform = 'ARM64', [ValidateSet('Debug','Release')][string]$Configuration = 'Debug', [switch]$Package, [switch]$Rebuild, [switch]$Store)
$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'
$projectRoot = Split-Path $PSScriptRoot -Parent
if ($Store) {
    if (!$Package -or $Configuration -ne 'Release') { throw 'Use -Store with -Package and -Configuration Release.' }
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $projectRoot 'Vidi Studio Windows/Package.appxmanifest') -Raw
    if ($manifest.Package.Identity.Publisher -eq 'CN=personal' -or
        $manifest.SelectSingleNode("//*[local-name()='Capability' and @Name='unvirtualizedResources']") -or
        $manifest.SelectSingleNode("//*[local-name()='RegistryWriteVirtualization' or local-name()='FileSystemWriteVirtualization']")) {
        throw 'Prepare the Store identity and virtualization defaults in the staged manifest with script/set-store-manifest.ps1.'
    }
}
# Piper is bundled with the app; fetch and verify the runtime before MSBuild evaluates content.
& (Join-Path $PSScriptRoot 'fetch-piper.ps1')
if ($LASTEXITCODE -ne 0) { throw 'The bundled Piper speech engine could not be prepared.' }
# Prefer the environment prepared by setup-windows.ps1 over Windows Store
# execution aliases, which can exist on PATH without a runnable Python install.
$buildPython = Join-Path $projectRoot '.venv-windows\Scripts\python.exe'
if (!(Test-Path -LiteralPath $buildPython)) {
    $pythonCommand = Get-Command python, python3 -ErrorAction SilentlyContinue | Select-Object -First 1
    $buildPython = if ($pythonCommand) { $pythonCommand.Source } else { $null }
}
if ($Configuration -eq 'Release') {
    if (!$buildPython) { throw 'Python is required to verify the publisher configuration.' }
    & $buildPython (Join-Path $PSScriptRoot 'youtube_release.py')
    if ($LASTEXITCODE -ne 0) { throw 'Missing or invalid publisher YouTube configuration.' }
}
if ($buildPython) {
    & $buildPython (Join-Path $PSScriptRoot 'sync_version.py') --sync
    if ($LASTEXITCODE -ne 0) { throw 'Desktop version synchronization failed.' }
    $workspaceRoot = if ($env:VIDISTUDIO_DESKTOP_WORKSPACE) { $env:VIDISTUDIO_DESKTOP_WORKSPACE } else { Split-Path $projectRoot -Parent }
    $browserPackager = Join-Path $workspaceRoot 'VidiStudio Mac/script/package_browser_extension.py'
    if (Test-Path -LiteralPath $browserPackager) {
        & $buildPython $browserPackager --windows-payload (Join-Path $projectRoot 'Vidi Studio Windows/Assets/BrowserExtension.zip')
        if ($LASTEXITCODE -ne 0) { throw 'Local browser extension packaging failed.' }
        if ($Package) {
            & $buildPython $browserPackager --output (Join-Path $projectRoot 'dist/browser-extensions')
            if ($LASTEXITCODE -ne 0) { throw 'Browser extension packaging failed.' }
        }
    }
    & $buildPython (Join-Path $PSScriptRoot 'check_menu_parity.py') --allow-missing
    if ($LASTEXITCODE -ne 0) { throw 'Desktop menu parity check failed.' }
    & $buildPython (Join-Path $PSScriptRoot 'check_desktop_ui_parity.py') --workspace $workspaceRoot --allow-missing
    if ($LASTEXITCODE -ne 0) { throw 'Desktop UI layout parity check failed.' }
    & $buildPython -m unittest discover -s (Join-Path $projectRoot 'tests') -p test_desktop_ui_parity.py
    if ($LASTEXITCODE -ne 0) { throw 'Desktop UI layout regression tests failed.' }
    & $buildPython (Join-Path $PSScriptRoot 'check_xaml_references.py')
    if ($LASTEXITCODE -ne 0) { throw 'Inspector XAML/source reference check failed.' }
}
# The app prefers a frozen engine under runtime\engine (copied to engine-bin). A frozen build
# older than the engine sources silently runs outdated logic, for example a pre-VIDISTUDIO_API_KEY
# key handoff, so rebuild it before the app can copy and run it.
$engineDir = Join-Path $projectRoot 'engine'
$frozenEngine = Join-Path $projectRoot 'runtime\engine\vidistudio-engine.exe'
$engineBundler = Join-Path $PSScriptRoot 'bundle-windows-engine.ps1'
if (Test-Path -LiteralPath $frozenEngine) {
    $frozenTime = (Get-Item -LiteralPath $frozenEngine).LastWriteTimeUtc
    $engineInputs = @(Get-ChildItem -LiteralPath $engineDir -Filter *.py -File) + (Get-Item -LiteralPath $engineBundler)
    $stale = $engineInputs | Where-Object { $_.LastWriteTimeUtc -gt $frozenTime }
    if ($stale) {
        $venvPython = Join-Path $projectRoot '.venv-windows\Scripts\python.exe'
        if (Test-Path -LiteralPath $venvPython) {
            Write-Host 'Rebuilding the frozen engine because its inputs changed...'
            & $engineBundler -Python $venvPython
            if ($LASTEXITCODE -ne 0) { throw 'The frozen engine rebuild failed.' }
        }
        else {
            throw 'runtime\engine is older than the engine sources and .venv-windows is missing. Run script\setup-windows.ps1 -FreezeEngine, or delete the runtime\engine folder to run the bundled source engine.'
        }
    }
}
if ($buildPython) {
    & $buildPython (Join-Path $PSScriptRoot 'prepare_license_notices.py')
    if ($LASTEXITCODE -ne 0) { throw 'Bundled component notice preparation failed.' }
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Install Visual Studio with WinUI application development tools.' }
# The modern File Explorer context menu uses a native C++ COM surrogate. Resolve
# the VC targets from the selected Visual Studio installation so scripted builds
# work with VS 2022 (v170), newer Visual Studio releases (v180), and the toolset
# installed with that release. Do not hard-code v143.
$msbuildRoot = Split-Path (Split-Path (Split-Path $msbuild -Parent) -Parent) -Parent
$vcRoot = Join-Path $msbuildRoot 'Microsoft\VC'
$vcTargets = $null
if (Test-Path -LiteralPath $vcRoot) {
    $vcTargets = Get-ChildItem -LiteralPath $vcRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^v\d+$' } |
        Sort-Object { [int]$_.Name.Substring(1) } -Descending |
        Select-Object -First 1
}
$vcTargetsArgs = @()
if ($vcTargets) {
    # VC targets import $(VCTargetsPath)Platforms\... without a separator, so the
    # property must keep its trailing backslash. MSBuild's command-line parser
    # consumes one backslash before the closing quote, so pass two.
    $vcTargetsPath = $vcTargets.FullName.TrimEnd('\') + '\\'
    $vcTargetsArgs += "/p:VCTargetsPath=$vcTargetsPath"
}
# Use the requested CPU during both restore and build, even on a different host.
$targetRuntime = 'win-' + $Platform.ToLowerInvariant()
$packageOptions = @()
if ($Package) {
    $mode = if ($Store) { 'StoreUpload' } else { 'SideloadOnly' }
    $packageOptions = @('/p:GenerateAppxPackageOnBuild=true', '/p:AppxBundle=Never', "/p:UapAppxPackageBuildMode=$mode")
    if ($Store) { $packageOptions += '/p:VidiStoreRelease=true' }
}
$target = if ($Rebuild) { '/t:Rebuild' } else { '/t:Build' }
if ($Rebuild) {
    foreach ($cache in @((Join-Path $env:LOCALAPPDATA 'Temp\XamlCompiler'), (Join-Path $env:TEMP 'XamlCompiler'))) {
        if ($cache -and (Test-Path $cache)) { Remove-Item $cache -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
if ($buildPython) { $packageOptions += "/p:VidiBuildPython=$buildPython" }
& $msbuild (Join-Path $projectRoot 'Vidi Studio Windows\Vidi Studio Windows.csproj') /restore $target /p:Configuration=$Configuration /p:Platform=$Platform /p:RuntimeIdentifier=$targetRuntime /p:AppxPackageSigningEnabled=false /verbosity:minimal @packageOptions @vcTargetsArgs
if ($LASTEXITCODE -ne 0) { throw 'Windows build failed.' }
if ($Package -and $Configuration -eq 'Release') {
    $version = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Vidi Studio Windows\Package.appxmanifest') -Raw)).Package.Identity.Version
    $extension = if ($Store) { 'msixupload' } else { 'msix' }
    $output = Join-Path $projectRoot 'Vidi Studio Windows\AppPackages'
    $artifact = Get-ChildItem -LiteralPath $output -Recurse -File -Filter "*_$($version)_$($Platform).$extension" |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (!$artifact) { throw "No $Platform $version $extension package found for verification." }
    & $buildPython (Join-Path $PSScriptRoot 'youtube_release.py') --verify $artifact.FullName
    if ($LASTEXITCODE -ne 0) { throw "YouTube verification failed inside $($artifact.Name)." }
}
