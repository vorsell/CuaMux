# Import-Module ./scripts/cu.psm1
Set-Alias -Name cu -Value (Join-Path $PSScriptRoot 'cu.ps1')
Export-ModuleMember -Alias cu
