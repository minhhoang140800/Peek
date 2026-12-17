# Peek: make Peek the default app for every type it registers (Peek.<ext> ProgIds).
# Uses PS-SFTA (MIT, see SFTA.ps1) once per call: the machine checks run once,
# then each extension gets its UserChoiceLatest (and legacy UserChoice) entry.
param([string]$Extensions)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SFTA.ps1')
$plan = Get-UclWritePlan
if ($plan.Action -eq 'refuse') { Write-Output ('refused=' + $plan.Reason); exit 3 }
$ucpd = Get-UcpdState
$ok = 0; $failed = @()
foreach ($e in ($Extensions -split ',' | Where-Object { $_ })) {
    $ext = '.' + $e; $progId = 'Peek.' + $e
    try {
        $root = Get-SftaAssocRoot -Extension $ext
        $written = $false
        if ($plan.Action -eq 'write') {
            $null = Write-UserChoiceLatest -Root $root -Extension $ext -ProgId $progId -SkipSelfCheck:($ok -gt 0) -UcpdActive $ucpd.Active
            $written = $true
        }
        try { $null = Write-LegacyUserChoice -Root $root -Extension $ext -ProgId $progId; $written = $true } catch { if (-not $written) { throw } }
        # Only Peek's own toast flag; SFTA's full scan of other handlers costs ~0.8 s per type.
        try { [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts', $progId + '_' + $ext, 0) } catch { }
        $ok++
    } catch { $failed += $e }
}
Update-RegistryChanges
Write-Output ('ok=' + $ok + ' failed=' + ($failed -join ','))
if ($ok -eq 0) { exit 2 }
