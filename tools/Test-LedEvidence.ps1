#Requires -Version 7.0
# Interpret only this fixed offline scenario. Never execute code supplied by a report.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Path, [string]$Version, [string]$ExpectedTool)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Get-LedDigest([string]$Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
}
function Get-LedSnapshot([string]$Code,[string]$Terms,[int]$CodeWritable,[int]$TermsWritable) {
    $a = "Calculation.cs" + [char]9 + (Get-LedDigest $Code) + [char]9 + $CodeWritable
    $b = "terms.txt" + [char]9 + (Get-LedDigest $Terms) + [char]9 + $TermsWritable
    (Get-LedDigest ($a + [char]10 + $b)).ToLowerInvariant()
}
$record = Get-Content -Raw -Encoding utf8 -LiteralPath $Path | ConvertFrom-Json
$source = 'public class Price { public static int Total(int amount) { return amount + 6; } }'
$old = 'Flat delivery fee 6'
$offer = 'Free delivery from 100'
if ($record.LedSchema -ne 1 -or $record.Simulated -isnot [bool] -or !$record.Simulated -or $record.ProviderCalls -ne 0 -or
    $record.Cap -ne 7 -or $record.OriginalCode -cne $source -or $record.OldTerms -cne $old -or
    $record.Steps.Count -ne 5 -or $record.Runs.Count -ne 3 -or $record.Tool -cnotmatch '^[A-F0-9]{64}$' -or
    $record.Contract -cnotmatch '^[a-f0-9]{64}$' -or ($Version -and $record.Application -cne $Version) -or
    ($ExpectedTool -and $record.Tool -cne $ExpectedTool)) {throw 'Unexpected led project evidence'}
$seen = [Collections.Generic.HashSet[int]]::new()
$steps = $record.Steps
$names = @('Calculation.cs','terms.txt')
$tasks = @('Fix price','Update offer')
for ($i=0; $i -lt 5; $i++) {
    $step = $steps[$i]
    if ($step.Phase -cne @('Planning','Work','Work','Synthesis','Refinement')[$i] -or
        $step.Agent -cne @('bundle-lead','bundle-code','bundle-text','bundle-lead','bundle-lead')[$i] -or
        $step.Role -cne @('',$tasks[0],$tasks[1],'','')[$i] -or $step.Worker -le 0 -or !$seen.Add($step.Worker) -or
        $step.Budget -ne 20000 -or $step.PromptDigest -cne (Get-LedDigest $step.Prompt).ToLowerInvariant() -or
        $step.AnswerDigest -cne (Get-LedDigest $step.Reply).ToLowerInvariant() -or
        $step.Prompt -match 'CASE |APPCONTAINER|Verify\.exe') {throw "Wrong call evidence at $i"}
    $data = ($step.Prompt -split [char]10)[-1] | ConvertFrom-Json
    $reply = $step.Reply | ConvertFrom-Json
    $codeEdit = $i -ne 2
    $textEdit = $i -ne 1
    if ($data.brief -cne 'synthetic brief for coordinated delivery code and terms' -or $data.files.Count -ne 2 -or
        $data.files[0].path -cne $names[0] -or $data.files[1].path -cne $names[1] -or
        $data.files[0].text -cne $source -or $data.files[1].text -cne $old -or
        $data.files[0].editable -isnot [bool] -or $data.files[1].editable -isnot [bool] -or
        $data.files[0].editable -ne $codeEdit -or $data.files[1].editable -ne $textEdit) {throw "Wrong scope at $i"}
    if ($i -eq 0) {
        if ($null -ne $step.Snapshot -or $null -ne $step.Checks -or $reply.jobs.Count -ne 2 -or
            $data.candidates.Count -ne 2) {throw 'Bad plan'}
        foreach ($n in 0,1) {
            $job = $reply.jobs[$n]
            if ($job.slot -ne $n+1 -or $job.files.Count -ne 1 -or $job.files[0] -cne $names[$n] -or
                $job.task -cne $tasks[$n] -or $data.candidates[$n].slot -ne $n+1 -or
                $data.candidates[$n].name -cne $steps[$n+1].Agent) {throw 'Unexpected file ownership'}
        }
        continue
    }
    if ($data.excerpted -or $reply.edits.Count -ne ([int]$codeEdit + [int]$textEdit)) {throw "Unexpected patch at $i"}
    if ($i -lt 3 -and ($null -ne $data.previous -or $null -ne $data.issue -or $null -ne $data.failed -or
        !$step.Prompt.Contains($step.Role) -or $step.Prompt.Contains($tasks[2-$i]))) {throw 'Worker scope expanded'}
    if ($i -eq 3) {
        if ($data.contributions.Count -ne 2) {throw 'Missing contributions'}
        foreach ($n in 0,1) {
            $piece = $data.contributions[$n]
            if ($piece.files.Count -ne 1 -or $piece.files[0] -cne $names[$n] -or $piece.task -cne $tasks[$n] -or
                $piece.proposal -cne $steps[$n+1].Reply -or $piece.failed -ne 0 -or $piece.issue -cne 'None') {throw 'Bad integration handoff'}
        }
    }
    if ($i -eq 4 -and ($data.previous -cne $steps[3].Reply -or $data.issue -cne 'Regression' -or
        $data.failed -ne 1)) {throw 'Bad correction handoff'}
    $code = $source
    $terms = $old
    if ($codeEdit) {
        $literal = if ($i -eq 4) {'amount >= 100 ? amount : amount + 6'} else {'amount > 100 ? amount : amount + 6'}
        $edit = $reply.edits[0]
        if ($edit.path -cne $names[0] -or $edit.old -cne 'amount + 6' -or $edit.new -cne $literal) {throw "Price edit mismatch at $i"}
        $code = $source.Replace($edit.old,$edit.new)
    }
    if ($textEdit) {
        $edit = $reply.edits[-1]
        if ($edit.path -cne $names[1] -or $edit.old -cne $old -or $edit.new -cne $offer) {throw "Terms edit mismatch at $i"}
        $terms = $edit.new
    }
    $expected = Get-LedSnapshot $code $terms ([int]$codeEdit) ([int]$textEdit)
    if ($expected -cne $step.Snapshot -or $step.Checks -cne @('','1','1','11','11')[$i]) {throw "Wrong snapshot at $i"}
}
$hashes = @((Get-LedSnapshot $source $old 1 1),$steps[3].Snapshot,$steps[4].Snapshot)
for ($i=0; $i -lt 3; $i++) {
    $row = $record.Runs[$i]
    if ($row.Contract -cne $record.Contract -or $row.Snapshot -cne $hashes[$i] -or $row.Code -ne @(1,1,0)[$i] -or
        $row.Process -le 0 -or !$seen.Add($row.Process)) {throw "Wrong verification at $i"}
    $lines = @('APPCONTAINER')
    foreach ($amount in 0,20,99,100,101,120,225) {
        $expected = $amount + 6 * [int]($amount -lt 100)
        $actual = if ($i -eq 0 -or ($i -eq 1 -and $amount -eq 100)) { $amount+6 } else { $expected }
        $lines += "CASE $amount $expected $actual"
    }
    $lines += 'OFFER ' + @($old,$offer,$offer)[$i] + ' TOTAL ' + @(106,106,100)[$i]
    $log = ($lines -join [Environment]::NewLine) + [Environment]::NewLine
    if ($row.Log -cne $log -or $row.OutputHash -cne (Get-LedDigest $log)) {throw "Wrong cross-file result at $i"}
}
Write-Output 'Verified 5 led CLI calls, per-file ownership, 3 restricted runs and 24 checks.'
