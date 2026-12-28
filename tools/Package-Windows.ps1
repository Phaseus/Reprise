param([string]$Profile, [string]$Version, [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Package-Release.ps1" -Target Windows @PSBoundParameters
