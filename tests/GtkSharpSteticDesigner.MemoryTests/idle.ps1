# Leaves the window with an open solution alone and measures it, 30 minutes if not told otherwise: .\idle.ps1 -Minutes 480
param([int]$Minutes = 30, [string]$Results = (Join-Path $PSScriptRoot 'bin\results'))
$env:STETIC_MEMORY_IDLE_MINUTES = $Minutes
$env:STETIC_MEMORY_RESULTS = $Results
try {
	dotnet test $PSScriptRoot -c Release --filter 'FullyQualifiedName~B8Idle' --logger 'console;verbosity=detailed'
	Write-Host "Samples: $Results"
} finally {
	Remove-Item Env:STETIC_MEMORY_IDLE_MINUTES, Env:STETIC_MEMORY_RESULTS
}
