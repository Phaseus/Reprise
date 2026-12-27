param([string]$Profile = "$PSScriptRoot/../Config/Omega Strikers/OmegaStrikers.Community.json")

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Package-Release.ps1" -Target Windows -Profile $Profile
