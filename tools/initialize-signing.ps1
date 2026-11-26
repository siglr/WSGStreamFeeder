param(
    [string]$KeyFile = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'WSG Stream Feeder\signing\release-key.dpapi'),
    [ValidateSet('Verify', 'Export', 'Import')][string]$Operation = 'Verify',
    [string]$BackupFile
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$signerDirectory = Join-Path $projectRoot 'build\signing'
$signer = Join-Path $signerDirectory 'ReleaseSigner.exe'
if ($Operation -ne 'Verify' -and [string]::IsNullOrWhiteSpace($BackupFile)) { throw 'Supply -BackupFile with an absolute private .wsgsf-key path.' }
if ($Operation -eq 'Verify' -and $BackupFile) { throw 'Use -BackupFile only for Export or Import.' }
& dotnet publish (Join-Path $PSScriptRoot 'ReleaseSigner.csproj') -c Release -r win-x64 --self-contained false -o $signerDirectory
if ($LASTEXITCODE -ne 0) { throw 'Unable to build release signer.' }
if ($Operation -eq 'Verify') {
    & $signer verify $KeyFile
} else {
    & $signer ($Operation.ToLowerInvariant()) $KeyFile $BackupFile
}
if ($LASTEXITCODE -ne 0) { throw 'Signing-key operation did not complete.' }
