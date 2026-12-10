# Lists processes left from an E2E install root: image or command line under <root>\echokrautts or
# <root>\EchokrautLocalInstaller, plus all their descendants (the interpreters run from uv's python folder).
# Exit 0 = none, 1 = some found (listed). Read-only.
param([Parameter(Mandatory = $true)][string]$InstallRoot)

$root = $InstallRoot.TrimEnd('\')
$folders = @("$root\echokrautts\", "$root\EchokrautLocalInstaller\")
$all = @(Get-CimInstance Win32_Process)
$owned = @($all | Where-Object {
    $p = $_
    $folders | Where-Object { ($p.ExecutablePath -and $p.ExecutablePath.StartsWith($_, 'OrdinalIgnoreCase')) -or
                              ($p.CommandLine -and $p.CommandLine.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0) }
})
$ids = New-Object 'System.Collections.Generic.HashSet[int]'
$queue = New-Object 'System.Collections.Generic.Queue[object]'
$owned | ForEach-Object { $queue.Enqueue($_) }
while ($queue.Count -gt 0) {
    $p = $queue.Dequeue()
    if (-not $ids.Add([int]$p.ProcessId)) { continue }
    $all | Where-Object { $_.ParentProcessId -eq $p.ProcessId -and $_.CreationDate -ge $p.CreationDate } | ForEach-Object { $queue.Enqueue($_) }
}
$left = @($all | Where-Object { $ids.Contains([int]$_.ProcessId) } | Where-Object { $_.ProcessId -ne $PID })
if ($left.Count -eq 0) { "OK   no process left from $InstallRoot"; exit 0 }
$left | ForEach-Object { "LEFT pid=$($_.ProcessId) parent=$($_.ParentProcessId) start=$($_.CreationDate) $($_.ExecutablePath)" }
exit 1
