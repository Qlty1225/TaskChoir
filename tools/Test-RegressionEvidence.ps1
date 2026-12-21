#Requires -Version 7.0
# Offline cross-check. Never compile, import or execute content from the report.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Path, [string]$Version)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Get-TextHash([string]$Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
}
$record = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json
$source = 'public class Price { public static int Total(int amount) { return amount + 6; } }'
if ($record.Schema -ne 1 -or !$record.Simulated -or $record.ProviderCalls -ne 0 -or
    $record.Original -cne $source -or $record.Attempts.Count -ne 4 -or
    $record.ProgramDigest -cnotmatch '^[0-9A-F]{64}$' -or $record.Contract -cnotmatch '^[0-9a-f]{64}$' -or
    ($Version -and $record.Application -cne $Version)) {throw 'Unexpected regression evidence'}
$fixture = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $PSScriptRoot '../TaskChoir.Tests/VerifierChecks.cs')
$match = [regex]::Match($fixture,'(?s)const string CheckProgram = """\r?\n(.*?)\r?\n        """;')
if (!$match.Success -or ($record.ProgramSource -replace '\r\n',"`n") -cne
    (($match.Groups[1].Value -replace '(?m)^        ', '') -replace '\r\n',"`n")) {throw 'Unexpected verifier source'}
$observed = [Collections.Generic.HashSet[int]]::new()
for ($i = 0; $i -lt 4; $i++) {
    $row = $record.Attempts[$i]
    if ($row.Contract -cne $record.Contract -or $row.Verifier -le 0 -or !$observed.Add($row.Verifier) -or
        $row.Millis -lt 0 -or $row.Code -ne @(1,0,1,0)[$i] -or $row.Round -ne @(0,1,1,2)[$i]) {throw "Unexpected execution at $i"}
    $answer = $source
    if ($i -eq 0) {
        if ($null -ne $row.Worker -or $null -ne $row.Agent -or $null -ne $row.Proposed) {throw 'The baseline has a worker'}
    } else {
        if ($row.Agent -cne @('','price-a','price-b','price-b')[$i] -or $row.Worker -le 0 -or !$observed.Add($row.Worker) -or
            $row.Budget -ne 20000 -or $row.Prompt -cnotmatch '^[a-f0-9]{64}$' -or
            $row.AnswerDigest -cne (Get-TextHash $row.Proposed).ToLowerInvariant()) {throw "Wrong worker, digest or budget at $i"}
        $proposal = $row.Proposed | ConvertFrom-Json
        $edit = $proposal.edits[0]
        $literal = if ($i -eq 2) {'amount > 100 ? amount : amount + 6'} else {'amount >= 100 ? amount : amount + 6'}
        if ($proposal.edits.Count -ne 1 -or $edit.path -cne 'Calculation.cs' -or
            $edit.old -cne 'amount + 6' -or $edit.new -cne $literal) {throw "Unrecognized edit at $i"}
        $answer = $source.Replace($edit.old, $literal)
    }
    $inputDigest = Get-TextHash $answer
    $snapshot = (Get-TextHash ("Calculation.cs" + [char]9 + $inputDigest + [char]9 + '1')).ToLowerInvariant()
    if ($row.Hash -cne $snapshot) {throw "Unexpected file digest at $i"}
    $lines = @('APPCONTAINER')
    foreach ($amount in 0,20,99,100,101,120,225) {
        $expected = $amount + 6 * [int]($amount -lt 100)
        $actual = if ($i -eq 0 -or ($i -eq 2 -and $amount -eq 100)) { $amount + 6 } else { $expected }
        $lines += "CASE $amount $expected $actual"
    }
    $log = ($lines -join [Environment]::NewLine) + [Environment]::NewLine
    if ($row.Log -cne $log -or $row.OutputHash -cne (Get-TextHash $log)) {throw "Mismatched regression output at $i"}
}
if ($record.Attempts[1].Prompt -cne $record.Attempts[2].Prompt -or
    $record.Attempts[2].Prompt -ceq $record.Attempts[3].Prompt) {throw 'Unexpected initial or revised prompt digest'}
Write-Output 'Verified 4 snapshots, 3 worker receipts, 4 isolated runs and 28 regression cases.'
