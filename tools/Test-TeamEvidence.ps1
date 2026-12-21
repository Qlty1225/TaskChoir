#Requires -Version 7.0
# Strict offline replay of the synthetic team-selection fixture. Never run
# commands from a report or open any of the paths embedded in it.
[CmdletBinding()]
param([Parameter(Mandatory, Position=0)][string]$Path, [string]$Version)
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
function Get-FixtureDigest([string]$Text, [switch]$Upper) {
    $hex = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
    if ($Upper) { return $hex }
    return $hex.ToLowerInvariant()
}
function Get-FileKey([string]$Invoice, [string]$Page) {
    $invoiceHash = Get-FixtureDigest -Text $Invoice -Upper
    $pageHash = Get-FixtureDigest -Text ([string][char]0xfeff + $Page) -Upper
    return Get-FixtureDigest -Text "data/order.json`t$invoiceHash`t1`npage.txt`t$pageHash`t1"
}
function Get-TeamHits([int[]]$Masks, [int]$Offset, [int]$Team) {
    $hits = 0
    for ($k = $Offset; $k -lt $Offset + 8; $k++) {
        if (($Masks[$k] -band $Team) -gt 0) { $hits++ }
    }
    return $hits
}
$entry = Get-Item -LiteralPath $Path
if ($entry.Length -gt 512KB) { throw "Unexpectedly large report" }
$report = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json
if ($report.Schema -ne 1 -or $report.Exercise -cne 'TC-TEAM-COVERAGE-1' -or $report.Simulated -isnot [bool] -or
    !$report.Simulated -or $report.ProviderCalls -ne 0 -or ($Version -and $report.Application -cne $Version) -or
    $report.Trials.Count -ne 16 -or $report.Earlier -ne 8 -or $report.Later -ne 8) { throw 'Invalid team evidence' }
$models = @('amber-8', 'violet-2', 'green-10')
$names = @('a','b','c')
$ids = [Collections.Generic.HashSet[string]]::new()
$seen = [Collections.Generic.HashSet[string]]::new()
$history = [Collections.Generic.List[string]]::new()
$previousEnd = 0L
$masks = [int[]]::new(16)
$instruction = $null
for ($i = 0; $i -lt 16; $i++) {
    $trial = $report.Trials[$i]
    $goal = "修复订单运费并更新页面 $i"
    $amount = 140 + 10 * $i
    $total = $amount + 6
    $baseInvoice = '{"items":[{"amount":' + $total + '}],"fee":6,"meta":{"a/b":true}}'
    $basePage = "总价 $total 元`r`n已含运费`r`n"
    $split = $trial.Prompt.LastIndexOf("`n")
    if ($split -lt 128) { throw 'Missing fixture instructions' }
    $prefix = $trial.Prompt.Substring(0, $split)
    if ($i -eq 0) { $instruction = $prefix }
    $payload = $trial.Prompt.Substring($split + 1) | ConvertFrom-Json
    $key = Get-FileKey -Invoice $baseInvoice -Page $basePage
    $prompt = Get-FixtureDigest -Text $trial.Prompt
    if ($prefix -cne $instruction -or $trial.Text -cne $goal -or $payload.brief -cne $goal -or
        $trial.Items.Count -ne 3 -or $trial.Rules.Count -ne 1 -or $trial.Rules[0].Test -cne 'Absent' -or
        $trial.Rules[0].Path -cne 'page.txt' -or $trial.Rules[0].Expected -cne '含运费' -or $trial.Rules[0].Pointer -cne '' -or
        $trial.Snapshot -cne $key -or !$seen.Add($key) -or $payload.files.Count -ne 2 -or
        $payload.files[0].path -cne 'data/order.json' -or $payload.files[1].path -cne 'page.txt' -or
        !$payload.files[0].editable -or !$payload.files[1].editable -or $payload.files[0].text -cne $baseInvoice -or
        $payload.files[1].text -cne $basePage -or $null -ne $payload.previous -or $payload.excerpted) { throw "Input mismatch at $i" }
    $latest = 0L
    for ($j = 0; $j -lt 3; $j++) {
        $row = $trial.Items[$j]
        if ($row.Id -cnotmatch '^[0-9a-f]{32}$' -or !$ids.Add($row.Id) -or $row.AgentId -cne $names[$j] -or
            $row.ModelVersion -cne 'v-1' -or $row.ReportedModel -cne $models[$j] -or $row.Started -le $previousEnd -or
            $row.Judged -lt $row.Started -or $row.Binding -cnotmatch '^[0-9a-f]{64}$' -or $row.PromptDigest -cne $prompt -or
            $row.AnswerDigest -cne (Get-FixtureDigest -Text $row.Answer)) { throw "Receipt mismatch at $i/$j" }
        $latest = [Math]::Max($latest, [long]$row.Judged)
        $edits = ($row.Answer | ConvertFrom-Json).edits
        if ($edits.Count -ne 3 -or $edits[0].path -cne 'data/order.json' -or $edits[1].path -cne 'data/order.json' -or
            $edits[0].old -cne "$total" -or $edits[0].new -cne "$amount" -or $edits[1].old -cne '"fee":6' -or
            $edits[1].new -cne '"fee":0' -or $edits[2].path -cne 'page.txt' -or $edits[2].old -cne $basePage -or
            $edits[2].new -cnotin @("总价 $amount 元`r`n已免运费`r`n","总价 $amount 元`r`n已含运费`r`n")) { throw "Unexpected edits at $i/$j" }
        $invoice = $baseInvoice.Replace($edits[0].old, $edits[0].new).Replace($edits[1].old, $edits[1].new)
        $page = $basePage.Replace($edits[2].old, $edits[2].new)
        $pass = !$page.Contains('含运费')
        if ($row.Checks -cne ([int]$pass).ToString() -or $row.Snapshot -cne (Get-FileKey -Invoice $invoice -Page $page)) {
            throw "Score mismatch at $i/$j"
        }
        if ($pass) { $masks[$i] = $masks[$i] -bor (1 -shl $j) }
    }
    $history.Add((Get-FixtureDigest -Text ($trial.Items.Binding -join "`n")))
    $previousEnd = $latest
}
$best = 3
$fit = Get-TeamHits -Masks $masks -Offset 0 -Team 3
$fixedFit = $fit
foreach ($pair in 5,6) {
    $candidate = Get-TeamHits -Masks $masks -Offset 0 -Team $pair
    if ($candidate -gt $fit) { $fit = $candidate; $best = $pair }
}
$later = Get-TeamHits -Masks $masks -Offset 8 -Team $best
$fixed = Get-TeamHits -Masks $masks -Offset 8 -Team 3
if ($report.HistoryKey -cne (Get-FixtureDigest -Text ($history -join "`n")) -or $best -ne 6 -or
    ($report.Chosen -join ',') -cne 'b,c' -or $fit -ne $report.TrainingHits -or $fixedFit -ne $report.TrainingFixed -or
    $later -ne $report.Hits -or $fixed -ne $report.Fixed -or $fixed -ne 5 -or $later -ne 8 -or $ids.Count -ne 48) {
    throw 'Incorrect team selection or holdout results'
}
Write-Output 'Verified 16 distinct snapshots, 48 first proposals, three two-member teams and held-out coverage 8/8 vs 5/8.'
