#Requires -Version 7.0
# Independently check the synthetic order experiment without importing
# TaskChoir, executing any submitted content or contacting an external service.
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][string]$Path,
    [string]$Version
)
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$proof = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json
if ($proof.Schema -ne 1 -or $proof.Exercise -cne 'TC-VERSION-ORDER-1' -or $proof.Simulated -ne $true -or
    $proof.ProviderCalls -ne 0 -or $null -ne $proof.ProviderCost -or ($Version -and $proof.Application -cne $Version)) {
    throw "Unexpected order experiment or runtime."
}
function Get-AnswerDigest([string]$Answer) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($Answer)
    return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}
if ($proof.Units -ne 3 -or $proof.UnitPrice -ne 40 -or $proof.OldShipping -ne 6 -or $proof.NewShipping -ne 0 -or
    $proof.Before -cnotmatch '^[a-f0-9]{64}$' -or $proof.Before -cne $proof.After -or $proof.Steps.Count -ne 3) {
    throw "The test inputs or parent file digest changed."
}
$subtotal = $proof.Units * $proof.UnitPrice
$member = 'goods','post','total'
$seen = [System.Collections.Generic.HashSet[string]]::new()
foreach ($group in 'Parent','Revised','Control') {
    $rows = $proof.$group
    $shipping = if ($group -eq 'Parent') { $proof.OldShipping } else { $proof.NewShipping }
    $expected = "商品小计 $subtotal 元", "运费 $shipping 元", "应付 $($subtotal + $shipping) 元"
    if ($rows.Count -ne 3) { throw "Missing answers in $group." }
    for ($i = 0; $i -lt 3; $i++) {
        $row = $rows[$i]
        $wanted = if ($group -eq 'Revised' -and $i -eq 0) { 0 } else { 1 }
        if ($row.Index -ne $i -or $row.AgentId -cne $member[$i] -or $row.Answer -cne $expected[$i] -or
            $row.Digest -cne (Get-AnswerDigest $expected[$i]) -or $row.Calls.Count -ne $wanted) {
            throw "Result or call count mismatch in $group at position $i."
        }
        foreach ($call in $row.Calls) {
            if ($call.AnswerDigest -cne $row.Digest -or $call.PromptDigest -cnotmatch '^[a-f0-9]{64}$' -or
                $call.Id -cnotmatch '^[a-f0-9]{32}$' -or !$seen.Add($call.Id)) {
                throw "Invalid or repeated receipt in $group."
            }
        }
    }
}
for ($i = 0; $i -lt 3; $i++) {
    $step = $proof.Steps[$i]
    $reference = $proof.Control[$i]
    $changed = $proof.Revised[$i]
    $original = $proof.Parent[$i]
    $origin = $original.Calls[0]
    $executed = if ($i -eq 0) { $origin } else { $changed.Calls[0] }
    $required = if ($i -eq 2) { '0,1' } else { '' }
    $literal = if ($i -eq 2) { $original.Answer } else { $reference.Answer }
    $test = if ($i -eq 2) { 'Avoid' } else { 'Require' }
    if ($step.Cause -cne @('Reuse','Role','Dependency')[$i] -or ($step.Used -join ',') -cne $required -or
        $step.CallId -cne $origin.Id -or $step.OldAnswer -cne $original.Digest -or
        $changed.Digest -cne $reference.Digest -or $changed.Role -cne $reference.Role -or
        $executed.PromptDigest -cne $reference.Calls[0].PromptDigest -or
        $step.Test -cne $test -or $step.Literal -cne $literal -or
        $changed.Answer.Contains($literal, [StringComparison]::Ordinal) -ne ($test -eq 'Require')) {
        throw "Role, dependency, prompt, output or assertion does not match at position $i."
    }
}
$a = $proof.Audit
if (!$a.EvidenceComplete -or $a.Passed -ne 3 -or $a.Receipts -ne 2 -or $a.Reused -ne 1 -or
    $a.Failed -ne 0 -or $a.Unchecked -ne 0 -or $a.Invalid -ne 0 -or $a.Pending -ne 0 -or
    $a.Recovered -ne 0 -or $a.NoTest -ne 0 -or $seen.Count -ne 8) {
    throw "Order experiment summary mismatch."
}
Write-Output "Verified 3 original, 2 incremental and 3 control calls. All totals, hashes, dependencies and text checks match."
