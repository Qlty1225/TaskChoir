#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$PackageSource = "",
    [string]$RuntimeVersion = "10.0.16"
)
$ErrorActionPreference = "Stop"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    if ($RuntimeVersion -notmatch '^10\.0\.\d+$') { throw "Expected a stable .NET 10 patch version" }
    $version = ([xml](Get-Content -LiteralPath "TaskChoir/TaskChoir.csproj" -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid application version" }
    $manifestVersion = ([xml](Get-Content -LiteralPath "TaskChoir/app.manifest" -Raw)).assembly.assemblyIdentity.version
    if ($manifestVersion -ne "$version.0") { throw "Application manifest version mismatch" }
    $options = @()
    if ($PackageSource) { $options += @("--source", $PackageSource) }
    $name = "TaskChoir-$version-win-x64"
    $out = Join-Path $root "artifacts"
    $temp = Join-Path $out ("build-" + [guid]::NewGuid().ToString('N'))
    $publish = Join-Path $temp "publish"
    $bundle = Join-Path $temp "TaskChoir"
    New-Item -ItemType Directory -Path $bundle -Force | Out-Null
    $flags = @("-r","win-x64","-p:RuntimeFrameworkVersion=$RuntimeVersion","-p:SelfContained=true",
        "-p:PublishSingleFile=true","-p:IncludeNativeLibrariesForSelfExtract=true","-p:EnableCompressionInSingleFile=true")
    dotnet restore TaskChoir.Tests/TaskChoir.Tests.csproj @options
    if ($LASTEXITCODE) { throw "Test restore failed" }
    dotnet run --project TaskChoir.Tests/TaskChoir.Tests.csproj -c Release --no-restore
    if ($LASTEXITCODE) { throw "Test suite failed" }
    dotnet restore TaskChoir/TaskChoir.csproj @flags @options
    if ($LASTEXITCODE) { throw "Runtime restore failed" }
    dotnet publish TaskChoir/TaskChoir.csproj -c Release -o $publish --no-restore @flags
    if ($LASTEXITCODE) { throw "Publish failed" }
    Copy-Item -LiteralPath (Join-Path $publish "TaskChoir.exe") -Destination $bundle
    $assets = Get-Content -LiteralPath "TaskChoir/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    function Copy-RuntimeLicense([string]$module,[string]$leaf,[string]$dest) {
        foreach($directory in $assets.packageFolders.Keys) {
            $file = Join-Path $directory "$module/$RuntimeVersion/$leaf"
            if (Test-Path -LiteralPath $file) {
                Copy-Item -LiteralPath $file -Destination (Join-Path $bundle $dest)
                return
            }
        }
        throw "Missing notice for $module"
    }
    Copy-RuntimeLicense "microsoft.netcore.app.runtime.win-x64" "LICENSE.TXT" "LICENSE-dotnet.txt"
    Copy-RuntimeLicense "microsoft.netcore.app.runtime.win-x64" "THIRD-PARTY-NOTICES.TXT" "THIRD-PARTY-NOTICES.txt"
    Copy-RuntimeLicense "microsoft.windowsdesktop.app.runtime.win-x64" "LICENSE" "LICENSE-windowsdesktop.txt"
    Copy-Item -LiteralPath "README.md","README.en.md","README.zh-CN.md","CHANGELOG.md","CONTRIBUTING.md","SECURITY.md","LICENSE" -Destination $bundle
    foreach($dir in "examples","docs") {
        $target = Join-Path $bundle $dir
        New-Item -ItemType Directory -Path $target | Out-Null
        $items = if($dir -eq "examples") { @("code-audit.choir.json","feature-relay.choir.json","bug-fix.choir.json","bug-fix.zh.choir.json") }
                 else { @("connections.md","workspace.png","workspace.zh.png","offline.png","offline.zh.png","providers.png","providers.zh.png","mark.png") }
        foreach($item in $items){Copy-Item -LiteralPath (Join-Path $root "$dir/$item") -Destination $target}
    }
    $zip = Join-Path $out "$name.zip"
    $buildArchive = Join-Path $temp "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$buildArchive,[IO.Compression.CompressionLevel]::Optimal,$true)
    $check = Join-Path $temp "unpacked"
    [IO.Compression.ZipFile]::ExtractToDirectory($buildArchive,$check)
    $exe = Join-Path $check "TaskChoir/TaskChoir.exe"
    if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -ne "$version.0") {
        throw "Packaged executable version mismatch"
    }
    $process = Start-Process -FilePath $exe -ArgumentList "--verify" -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(60000)) {
        Stop-Process -InputObject $process
        throw "Packaged self-check timed out"
    }
    if ($process.ExitCode -ne 0) {throw "Packaged self-check failed ($($process.ExitCode))"}
    Copy-Item -LiteralPath $buildArchive -Destination $zip -Force
    Copy-Item -LiteralPath $exe -Destination (Join-Path $root "TaskChoir.exe") -Force
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $name.zip" -Encoding ascii
    Write-Output "Verified $zip"
    Write-Output $hash
}
finally { Pop-Location }
