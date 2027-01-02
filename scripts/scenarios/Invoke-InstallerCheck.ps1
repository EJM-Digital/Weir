<#
.SYNOPSIS
    Proves a Weir build's installer on a clean Windows VM on this PC before it is tagged, and records the result as the `golden-path`
    commit status the release gate reads (docs/release.md, "Proof before tagging").

.DESCRIPTION
    GitHub's own jobs run every scenario of the suite, on the same code; the release gates require them. This is the one thing they do not
    do: take the exact installer that carries the release's version and use it on a Windows machine that is not a build machine. It runs the
    suite's own scenarios (Run-WeirScenarios.ps1, unchanged) in two rounds:

      Update   Weir is removed from the VM, the previous release (-PreviousInstallerPath) is installed and used, and the build under
               test is installed over it while it runs. The account, the workflow and every Activity entry have to survive, and a film
               is cleaned afterwards.
      Fresh    Weir and its data are removed again and the build under test is installed alone: the install, the first visit and account,
               a film, Process again, pause and resume, a deleted file that was waiting, and the update buttons.

    The VM is used up by this. Every run uninstalls Weir there and deletes its data, so the VM has to say it is for that: a file named
    C:\weir-installer-check-vm.txt inside it, made by hand once. Without that file nothing is touched. The VM needs Windows 10 or 11 or
    Windows Server with Microsoft Edge, internet access (Weir asks for posters and looks at GitHub), and an administrator signed in to the desktop. Run this from an elevated PowerShell on the Hyper-V host.

    Every scenario passed: the status is set to success. Anything failed or cut short: failure. -NoStatus keeps the record and sets nothing.

.PARAMETER VmName
    The Hyper-V VM on this PC.

.PARAMETER CredentialFile
    The VM administrator's credential, saved by the same Windows user with `Get-Credential | Export-Clixml <file>`. Never committed.

.PARAMETER InstallerPath
    The build under test: Weir-win-Setup.exe from the manual CI run given the release it will become.

.PARAMETER PreviousInstallerPath
    The Weir-win-Setup.exe of the newest published release, which the build under test is installed over.

.PARAMETER Version
    The version under test, for example 1.0.1. The installed build must report it.

.PARAMETER CommitSha
    The full 40-character SHA that build was made from and that the tag will point at. The status is set on it.

.EXAMPLE
    ./scripts/scenarios/Invoke-InstallerCheck.ps1 -VmName 'Weir installer test' -CredentialFile C:\vm\cred.xml `
      -InstallerPath .\weir-build\Weir-win-Setup.exe -PreviousInstallerPath .\previous\Weir-win-Setup.exe -Version 1.0.1 -CommitSha <sha>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $VmName,
    [Parameter(Mandatory)] [string] $CredentialFile,
    [Parameter(Mandatory)] [string] $InstallerPath,
    [Parameter(Mandatory)] [string] $PreviousInstallerPath,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')] [string] $Version,
    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-f]{40}$')] [string] $CommitSha,
    [string] $Repository,
    [string] $OutDirectory,
    [int] $PhaseTimeoutMinutes = 30,
    [switch] $NoStatus
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'repository.ps1')
if (-not $Repository) { $Repository = $WeirRepository }
. (Join-Path $PSScriptRoot 'Weir.Scenarios.Lib.ps1')
. (Join-Path $PSScriptRoot 'Weir.Scenarios.Catalog.ps1')

$shortSha = $CommitSha.Substring(0, 7)
$rounds = [ordered]@{
    Update = @($ScenarioCatalog | Where-Object Phase -eq 'Update' | ForEach-Object Id)
    Fresh  = @($ScenarioCatalog | Where-Object Phase -eq 'Fresh' | ForEach-Object Id)
}
$total = @($rounds.Values | ForEach-Object { $_ }).Count
foreach ($file in $InstallerPath, $PreviousInstallerPath, $CredentialFile) {
    if (-not (Test-Path -LiteralPath $file)) { throw "There is no file at $file." }
}
if (-not $OutDirectory) { $OutDirectory = Join-Path (Split-Path (Split-Path $PSScriptRoot)) "artifacts\installer-check-$Version-$shortSha" }
New-Item -ItemType Directory -Force -Path $OutDirectory | Out-Null
$credential = Import-Clixml -LiteralPath $CredentialFile

function Invoke-InVm([scriptblock] $Block, [object[]] $ArgumentList = @()) {
    Invoke-Command -VMName $VmName -Credential $credential -ScriptBlock $Block -ArgumentList $ArgumentList
}

function Wait-VmAnswers {
    $deadline = (Get-Date).AddMinutes(5)
    while ($true) {
        try { if ((Invoke-InVm { if (Get-Process explorer -ErrorAction SilentlyContinue) { 'ready' } }) -eq 'ready') { return } } catch { $last = $_.Exception.Message }
        if ((Get-Date) -gt $deadline) { throw "$VmName did not answer with a signed-in desktop within 5 minutes. $last" }
        Start-Sleep -Seconds 3
    }
}

# Uninstalls Weir in the VM and deletes its data, so that the next install is a first one.
function Clear-WeirInVm {
    Invoke-InVm {
        if (-not (Test-Path 'C:\weir-installer-check-vm.txt')) { throw 'This VM has no C:\weir-installer-check-vm.txt, so it is not known to be one Weir may be wiped from.' }
        $root = Join-Path $env:LOCALAPPDATA 'Weir'
        $ours = { Get-Process Weir, WeirServer -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) } | Sort-Object ProcessName }
        & $ours | Stop-Process -Force -ErrorAction SilentlyContinue
        $updater = Join-Path $root 'Update.exe'
        if (Test-Path $updater) { Start-Process $updater -ArgumentList '--uninstall', '--silent' -Wait }
        $deadline = (Get-Date).AddSeconds(60)
        foreach ($folder in $root, (Join-Path $env:ProgramData 'Weir'), 'C:\golden\weir') {
            while (Test-Path $folder) {
                & $ours | Stop-Process -Force -ErrorAction SilentlyContinue
                Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
                if ((Test-Path $folder) -and (Get-Date) -gt $deadline) { throw "$folder could not be removed." }
                if (Test-Path $folder) { Start-Sleep -Milliseconds 500 }
            }
        }
    }
}

# Runs a script in the signed-in desktop session of the VM, where the tray has a desktop, and returns its exit code.
function Invoke-OnVmDesktop([string] $Script) {
    Invoke-InVm {
        param($text)
        $run = 'C:\golden\weir\run'
        Remove-Item $run -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $run | Out-Null
        Set-Content 'C:\golden\weir\start.ps1' -Value $text -Encoding UTF8
        $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File C:\golden\weir\start.ps1'
        Register-ScheduledTask 'WeirInstallerCheck' -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask 'WeirInstallerCheck'
    } @($Script)
    $deadline = (Get-Date).AddMinutes($PhaseTimeoutMinutes)
    $shown = 0
    try {
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 3
            $state = Invoke-InVm {
                [pscustomobject]@{
                    Out  = @(Get-Content 'C:\golden\weir\run\runner.out' -ErrorAction SilentlyContinue)
                    Code = Get-Content 'C:\golden\weir\run\exitcode.txt' -Raw -ErrorAction SilentlyContinue
                }
            }
            $lines = @($state.Out)
            for (; $shown -lt $lines.Count; $shown++) { Write-Host "   $($lines[$shown])" }
            $code = Read-ExitCodeText $state.Code
            if ($null -ne $code) { return $code }
        }
        throw "It did not finish within $PhaseTimeoutMinutes minutes."
    }
    finally { Invoke-InVm { Unregister-ScheduledTask 'WeirInstallerCheck' -Confirm:$false -ErrorAction SilentlyContinue } }
}

function Invoke-Round([string] $Phase, [string[]] $Ids) {
    Write-Host "== ${Phase}: clearing Weir from $VmName" -ForegroundColor Cyan
    Clear-WeirInVm
    $session = New-PSSession -VMName $VmName -Credential $credential
    try {
        Invoke-Command -Session $session { New-Item -ItemType Directory -Force 'C:\golden\weir\scripts', 'C:\golden\weir\candidate', 'C:\golden\weir\previous' | Out-Null }
        Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' | Where-Object Name -notlike 'Invoke-*' | Copy-Item -ToSession $session -Destination 'C:\golden\weir\scripts'
        $needed = @{ candidate = $InstallerPath }
        if ($Phase -eq 'Update') { $needed.previous = $PreviousInstallerPath }
        foreach ($name in $needed.Keys) {
            $there = "C:\golden\weir\$name\Weir-win-Setup.exe"
            Copy-Item -LiteralPath $needed[$name] -ToSession $session -Destination $there
            $hash = Invoke-Command -Session $session { param($file) (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash } -ArgumentList $there
            if ($hash -ne (Get-FileHash -LiteralPath $needed[$name] -Algorithm SHA256).Hash) { throw "The $name installer did not arrive whole in the VM." }
        }
        if ($Phase -eq 'Update') {
            Write-Host "== ${Phase}: installing the previous release" -ForegroundColor Cyan
            $install = New-PhaseWrapperText -RunFolder 'C:\golden\weir\run' -RunnerPath 'C:\golden\weir\scripts\install-previous.ps1' -Arguments ' '
            Invoke-Command -Session $session {
                Set-Content 'C:\golden\weir\scripts\install-previous.ps1' -Encoding UTF8 -Value @'
$setup = Start-Process 'C:\golden\weir\previous\Weir-win-Setup.exe' -ArgumentList '--silent' -PassThru -Wait
if ($setup.ExitCode -ne 0) { exit $setup.ExitCode }
Start-Process (Join-Path $env:LOCALAPPDATA 'Weir\current\Weir.exe') -ArgumentList '--port', '9347', '--silent'
exit 0
'@
            }
            $code = Invoke-OnVmDesktop $install
            if ($code -ne 0) { throw "The previous release did not install (exit code $code)." }
        }
        $arguments = "-Phase $Phase -SetupPath 'C:\golden\weir\candidate\Weir-win-Setup.exe' -Version '$Version' -ShortSha '$shortSha' -Scenarios '$($Ids -join ',')'"
        Write-Host "== ${Phase}: $($Ids -join ', ')" -ForegroundColor Cyan
        $code = Invoke-OnVmDesktop (New-PhaseWrapperText -RunFolder 'C:\golden\weir\run' -RunnerPath 'C:\golden\weir\scripts\Run-WeirScenarios.ps1' -Arguments $arguments)
        Write-Host "== ${Phase}: finished with exit code $code" -ForegroundColor Cyan
    }
    finally {
        $local = Join-Path $OutDirectory $Phase.ToLowerInvariant()
        Remove-Item -LiteralPath $local -Recurse -Force -ErrorAction SilentlyContinue
        try { Copy-Item -FromSession $session -Path 'C:\golden\weir\run' -Destination $local -Recurse } catch { Write-Host "Its record could not be copied back: $($_.Exception.Message)" -ForegroundColor Yellow }
        Remove-PSSession $session -ErrorAction SilentlyContinue
    }
}

$problems = New-Object System.Collections.Generic.List[string]
$results = New-Object System.Collections.Generic.List[object]
$began = $false
if ((Get-VM -Name $VmName).State -ne 'Running') { Start-VM -Name $VmName }
Wait-VmAnswers
foreach ($phase in $rounds.Keys) {
    try { Invoke-Round $phase $rounds[$phase]; $began = $true }
    catch { $problems.Add("${phase}: $($_.Exception.Message)"); Write-Host "$phase was cut short: $($_.Exception.Message)" -ForegroundColor Red }
    $file = Join-Path $OutDirectory "$($phase.ToLowerInvariant())\results-$($phase.ToLowerInvariant()).json"
    $seen = if (Test-Path -LiteralPath $file) { @((Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).Results) } else { @() }
    foreach ($id in $rounds[$phase]) {
        $result = $seen | Where-Object Id -eq $id | Select-Object -First 1
        $results.Add([pscustomobject]@{ Id = $id; Status = $(if ($result) { $result.Status } else { 'not run' }) })
    }
}

$passed = @($results | Where-Object Status -eq 'passed').Count
$results | ForEach-Object { Write-Host ("{0,-30} {1}" -f $_.Id, $_.Status) -ForegroundColor $(if ($_.Status -eq 'passed') { 'Green' } else { 'Red' }) }
$allPassed = $problems.Count -eq 0 -and $passed -eq $total
$state = if ($allPassed) { 'success' } else { 'failure' }
$description = "Installer check $(if ($allPassed) { 'passed' } else { 'failed' }): $passed of $total, $Version+$shortSha"
Set-Content -LiteralPath (Join-Path $OutDirectory 'result.json') -Encoding UTF8 -Value ([pscustomobject]@{ Version = $Version; Commit = $CommitSha; InstallerSha256 = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash; Passed = $allPassed; Results = $results; Problems = $problems } | ConvertTo-Json -Depth 5)
Write-Host "$description. The record is in $OutDirectory."
if ($NoStatus) { Write-Host '-NoStatus: the golden-path status is not set.' }
elseif (-not $began) { Write-Host 'No scenario ran, so the golden-path status is left as it was.' -ForegroundColor Yellow }
else {
    & gh api "repos/$Repository/statuses/$CommitSha" -f state=$state -f context=golden-path -f "description=$description" -f "target_url=https://github.com/$Repository/commit/$CommitSha" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "gh could not set the golden-path status on $CommitSha." }
    Write-Host "golden-path on ${shortSha}: $state"
}
if ($allPassed) { exit 0 }
exit 1
