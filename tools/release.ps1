#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$PackageSource = "",
    [string]$RuntimeVersion = "10.0.16",
    [string]$OutputDirectory = "",
    [switch]$CheckCollaboration,
    [switch]$ReplaceRootExe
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
    $out = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory, $root) } else { Join-Path $root "artifacts" }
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
    if ($CheckCollaboration) {
        $trial = dotnet run --project TaskChoir.Tests/TaskChoir.Tests.csproj -c Release --no-build -- --check-collaboration
        if ($LASTEXITCODE) { throw "Collaboration check failed" }
        $proof = @($trial | Where-Object { $_.StartsWith('{"Schema":') })
        if ($proof.Count -ne 1) { throw "No unique validation report" }
        $trial | Where-Object { !$_.StartsWith('{"Schema":') } | Write-Output
        $parsed = $proof[0] | ConvertFrom-Json
        if (!$parsed.Simulated -or $parsed.ProviderCalls -ne 0 -or $parsed.Application -ne $version) {
            throw "Unexpected validation report"
        }
        $parsed | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out "$name.collaboration.json") -Encoding utf8
        $versions = dotnet run --project TaskChoir.Tests/TaskChoir.Tests.csproj -c Release --no-build -- --check-versions
        if ($LASTEXITCODE) { throw "Version checks failed" }
        $evidence = @($versions | Where-Object { $_.StartsWith('{"Schema":') })
        if ($evidence.Count -ne 1) { throw "No unique revision report" }
        $versionFile = Join-Path $temp "$name.versions.json"
        $evidence[0] | ConvertFrom-Json | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $versionFile -Encoding utf8
        & (Join-Path $root 'tools/Test-VersionEvidence.ps1') -Path $versionFile -Version $version
        Copy-Item -LiteralPath $versionFile -Destination $out -Force
        $versions[-1] | Write-Output
        $regression = dotnet run --project TaskChoir.Tests/TaskChoir.Tests.csproj -c Release --no-build -- --check-verifier
        if ($LASTEXITCODE) {
            $regression | Select-Object -Last 15 | Write-Output
            throw "Isolated regression failed"
        }
        $results = @($regression | Where-Object { $_.StartsWith('{"Schema":') })
        if ($results.Count -ne 1) { throw "No unique regression report" }
        $regressionFile = Join-Path $temp "$name.regression.json"
        $results[0] | ConvertFrom-Json | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $regressionFile -Encoding utf8
        & (Join-Path $root 'tools/Test-RegressionEvidence.ps1') -Path $regressionFile -Version $version
        $led = @($regression | Where-Object { $_.StartsWith('{"LedSchema":') })
        if ($led.Count -ne 1) { throw "No unique integrated regression report" }
        $ledFile = Join-Path $temp "$name.led.json"
        $led[0] | ConvertFrom-Json | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $ledFile -Encoding utf8
        $digest = ($results[0] | ConvertFrom-Json).ProgramDigest
        & (Join-Path $root 'tools/Test-LedEvidence.ps1') -Path $ledFile -Version $version -ExpectedTool $digest
        Copy-Item -LiteralPath $ledFile -Destination $out -Force
        Copy-Item -LiteralPath $regressionFile -Destination $out -Force
        $regression[-1] | Write-Output
        $teams = dotnet run --project TaskChoir.Tests/TaskChoir.Tests.csproj -c Release --no-build -- --check-teams
        if ($LASTEXITCODE) { throw "Project selection failed" }
        $selection = @($teams | Where-Object { $_.StartsWith('{"Schema":') })
        if ($selection.Count -ne 1) { throw "No unique team comparison report" }
        $teamFile = Join-Path $temp "$name.teams.json"
        $selection[0] | ConvertFrom-Json | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $teamFile -Encoding utf8
        & (Join-Path $root 'tools/Test-TeamEvidence.ps1') -Path $teamFile -Version $version
        Copy-Item -LiteralPath $teamFile -Destination $out -Force
        $teams[-1] | Write-Output
    }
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
                 else { @("connections.md","workspace.png","workspace.zh.png","offline.png","offline.zh.png","providers.png","providers.zh.png","mark.png",
                    "calls.zh.png","receipt.zh.png","native.zh.png","batch.zh.png","waiting.zh.png","queue.zh.png","trial.zh.png",
                    "excerpts.zh.png","excerpts.en.png","blind.zh.png","profile.zh.png","advice.zh.png","rules.zh.png",
                    "version.zh.png","version-audit.zh.png","coordinator.zh.png","coordinator.en.png","coordinator-default-zh.png",
                    "project-outcome-zh.png","project-proposal-zh.png","project-outcome-en.png","verifier-result-zh.png",
                    "file-version-scope-zh.png","file-version-audit-zh.png","recall-zh.png","arena-zh.png","arena-en.png",
                    "team-choice-zh.png","team-profile-zh.png","file-leader-setup-zh.png","file-leader-auto-zh.png",
                    "file-exercise-zh.png","file-exercise-en.png","history-action-zh.png",
                    "model-picker-zh.png","model-picker-en.png","draft-preview-zh.png","team-models-zh.png","reader-zh.png","organized-history-zh.png","display-settings-zh.png","preflight-zh.png","recovery-zh.png","queue-hold-zh.png","office-preview-zh.png","export-word-zh.png","voice-zh.png","desk-answer-zh.png","voice-permission-zh.png","navigate-zh.png","delegate-scope-zh.png",
                    "team-result-zh.png","workspace-goal-zh.png","team-live-zh.png","team-amend-zh.png","agent-artwork-zh.png") }
        foreach($item in $items){Copy-Item -LiteralPath (Join-Path $root "$dir/$item") -Destination $target}
    }
    $zip = Join-Path $out "$name.zip"
    $buildArchive = Join-Path $temp "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle,$buildArchive,[IO.Compression.CompressionLevel]::Optimal,$true)
    $check = Join-Path $temp "unpacked"
    [IO.Compression.ZipFile]::ExtractToDirectory($buildArchive,$check)
    # Check links against the actual bundle. An asset can exist in the source
    # tree and still be missing from the allowlist above.
    $unpacked = Join-Path $check "TaskChoir"
    $links = 0
    foreach ($doc in Get-ChildItem -LiteralPath $unpacked -Recurse -File -Filter '*.md') {
        $body = Get-Content -LiteralPath $doc.FullName -Raw -Encoding UTF8
        foreach ($match in [regex]::Matches($body,'(?:[\]]\(|(?:href|src)=")([^#)"]+?)(?:#.*?)?(?:[)"])')) {
            $link = $match.Groups[1].Value
            if ($link -match '^(?:https?|mailto):') { continue }
            $file = [IO.Path]::GetFullPath($link, $doc.DirectoryName)
            if (!$file.StartsWith($unpacked + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
                !(Test-Path -LiteralPath $file)) {
                throw "Missing or out-of-bundle link in $($doc.Name) to $link"
            }
            $links++
        }
    }
    Write-Output "Verified $links local document links"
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
    if ($ReplaceRootExe) {
        Copy-Item -LiteralPath $exe -Destination (Join-Path $root "TaskChoir.exe") -Force
    }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $name.zip" -Encoding ascii
    Write-Output "Verified $zip"
    Write-Output $hash
}
finally { Pop-Location }
