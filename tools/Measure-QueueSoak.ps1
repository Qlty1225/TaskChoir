#Requires -Version 7.0
# Read one --soak-minutes log, never combine runs or change live files.
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][string]$Log,
    [ValidateRange(1,1440)][int]$MinimumMinutes = 1,
    [switch]$AllowPartial
)
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$lines = @(Get-Content -LiteralPath $Log -Encoding utf8 | Where-Object { $_.Trim() })
$starts = @($lines | Where-Object { $_ -match '^Start ' })
if ($starts.Count -ne 1 -or $starts[0] -notmatch '^Start (\S+) · TaskChoir (\S+) · (\d+) minutes · bytes per process · no forced GC$') {
    throw "Expected one queue soak header."
}
$started = [DateTimeOffset]::Parse($Matches[1], [cultureinfo]::InvariantCulture)
$version = $Matches[2]
$minutes = [int]$Matches[3]
if ($minutes -lt $MinimumMinutes) { throw "This run requested only $minutes minutes." }
$rows = @($lines | Where-Object { $_.StartsWith('{') } | ConvertFrom-Json)
if (!$rows.Count) { throw "No samples." }
$lastSeconds = 0.0
$longestGap = 0.0
$hostFields = 'Working','Private','Managed','Handles'
$clientFields = 'CliWorking','AcpWorking','CliPrivate','AcpPrivate'
for ($i = 0; $i -lt $rows.Count; $i++) {
    $row = $rows[$i]
    if ($row.Cycle -ne $i + 1 -or $row.Sessions -ne 2 * ($i + 1) -or $row.Receipts -ne 3 * ($i + 1) -or
        $row.Seconds -le $lastSeconds -or ![double]::IsFinite($row.Seconds)) {
        throw "Cycle, elapsed time or delivery mismatch at sample $($i + 1)."
    }
    foreach ($key in $hostFields + $clientFields) {
        $v = $row.$key
        if ($null -eq $v -and $clientFields -contains $key) { continue }
        if ($v -isnot [long] -and $v -isnot [int] -or $v -le 0) { throw "Invalid sample $($i + 1) for $key." }
    }
    if (($null -eq $row.CliWorking) -ne ($null -eq $row.CliPrivate) -or
        ($null -eq $row.AcpWorking) -ne ($null -eq $row.AcpPrivate)) { throw "Incomplete client sample." }
    $longestGap = [math]::Max($longestGap, $row.Seconds - $lastSeconds)
    $lastSeconds = $row.Seconds
}
$ends = @($lines | Where-Object { $_ -match '^End ' })
$elapsed = $null
$finished = $null
$completed = $false
if ($ends.Count -eq 1 -and $ends[0] -match '^End (\S+) · (\d+) cycles · ([\d.,]+) seconds$') {
    $finished = [DateTimeOffset]::Parse($Matches[1], [cultureinfo]::InvariantCulture)
    $elapsed = [double]::Parse($Matches[3].Replace(',', '.'), [cultureinfo]::InvariantCulture)
    if ([int]$Matches[2] -ne $rows.Count -or $elapsed + 0.05 -lt $lastSeconds -or $elapsed + 0.05 -lt $minutes * 60) {
        throw "Invalid duration or end count."
    }
    # Version 1.2.0 logged both process samples but did not print a separate
    # client PASS line. Require actual paired readings even for that version.
    $both = @($rows | Where-Object { $null -ne $_.CliWorking -and $null -ne $_.AcpWorking }).Count
    $completed = $both -gt 0 -and ($lines -contains "PASS   all sessions reopened from metadata, exactly one receipt per intended submission") -and
        ($version -eq '1.2.0' -or $lines -contains "PASS   measured the local host and both client processes separately") -and
        ($lines[-1] -eq "PASS   completed requested wall-clock coverage")
}
elseif ($ends.Count -gt 0) { throw "Unexpected end marker." }
if (!$completed -and !$AllowPartial) { throw "Run lacks final delivery, process sample or completion checks." }
function Get-SampleMedian([double[]]$Values) {
    if (!$Values.Count) { return $null }
    [array]::Sort($Values)
    $middle = [int][math]::Floor($Values.Count / 2)
    if ($Values.Count % 2) { return $Values[$middle] }
    return ($Values[$middle - 1] + $Values[$middle]) / 2
}
function Get-SampleBlock([object[]]$Group) {
    $summary = [ordered]@{
        Count = $Group.Count
        FirstSeconds = [math]::Round($Group[0].Seconds, 1)
        LastSeconds = [math]::Round($Group[-1].Seconds, 1)
    }
    foreach ($key in $hostFields + $clientFields) {
        $unit = if ($key -eq 'Handles') { 1 } else { 1MB }
        $values = @(foreach ($r in $Group) { if ($null -ne $r.$key) { $r.$key / $unit } })
        $median = Get-SampleMedian $values
        $summary[$key] = if ($null -ne $median) { [math]::Round($median, 3) } else { $null }
    }
    [pscustomobject]$summary
}
$q = [int][math]::Floor($rows.Count / 4)
$quarters = if ($q -gt 0) {
    $second = Get-SampleBlock $rows[$q..(2*$q-1)]
    $last = Get-SampleBlock $rows[($rows.Count-$q)..($rows.Count-1)]
    $deltas = [ordered]@{}
    foreach ($key in $hostFields) { $deltas[$key] = [math]::Round($last.$key - $second.$key, 3) }
    [ordered]@{ Second = $second; Last = $last; Difference = $deltas }
}
# Group by elapsed time. The test samples more frequently in hour one.
$width = if ($minutes -le 60) { 600 } else { 3600 }
$blocks = @($rows | Group-Object { [math]::Floor($_.Seconds / $width) } | ForEach-Object {
    $block = Get-SampleBlock $_.Group
    $block | Add-Member -NotePropertyName Interval -NotePropertyValue ([int]$_.Name + 1)
    $block
} | Sort-Object Interval)
# Descriptive pairwise median slope across complete hours after warmup.
# Do not infer an acceptance threshold or a leak verdict from short runs.
$slopes = $null
$whole = @($blocks | Where-Object { $width -eq 3600 -and $_.Interval -gt 1 -and $completed -and $_.Interval * $width -le $elapsed })
if ($whole.Count -ge 3) {
    $slopes = [ordered]@{}
    foreach ($key in $hostFields) {
        $pairs = @(for ($j = 1; $j -lt $whole.Count; $j++) {
            for ($i = 0; $i -lt $j; $i++) {
                ($whole[$j].$key - $whole[$i].$key) / ($whole[$j].Interval - $whole[$i].Interval)
            }
        })
        $slopes[$key] = [math]::Round((Get-SampleMedian $pairs), 3)
    }
}
[pscustomobject][ordered]@{
    Version = $version
    Completed = $completed
    RequestedMinutes = $minutes
    Start = $started.ToString("o")
    End = if ($finished) { $finished.ToString("o") } else { $null }
    ElapsedSeconds = $elapsed
    LongestSampleGapSeconds = [math]::Round($longestGap, 1)
    Sessions = $rows[-1].Sessions
    Receipts = $rows[-1].Receipts
    MissingCLI = @($rows | Where-Object { $null -eq $_.CliWorking }).Count
    MissingACP = @($rows | Where-Object { $null -eq $_.AcpWorking }).Count
    Units = "MiB for memory, counts for handles. Medians exclude missing client samples."
    Overall = Get-SampleBlock $rows
    BySampleQuarter = $quarters
    IntervalSeconds = $width
    Intervals = $blocks
    MedianSlopePerHourAfterFirst = $slopes
}
