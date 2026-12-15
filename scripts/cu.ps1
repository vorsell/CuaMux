#requires -Version 7.2
# PowerShell has no optional value for a named string parameter. Insert an
# empty argument for bare -Save or element -Text before normal binding.
# Splatting a single token distinguishes a switch from literal text like '-Save'.
function Test-OptionalSwitch { param([switch]$Save,[switch]$Text) $Save.IsPresent -or $Text.IsPresent }
$entry=Join-Path $PSScriptRoot 'Invoke-Tcm.ps1'
for($i=0;$i -lt $args.Count;$i++){
    if($args[$i] -isnot [string] -or ($args[$i] -ne '-Save' -and !($args[0] -eq 'element' -and $args[$i] -eq '-Text'))){continue}
    $token=@($args[$i])
    if(!(Test-OptionalSwitch @token)){continue}
    if($i+1 -eq $args.Count -or ($args[$i+1] -is [string] -and $args[$i+1] -match '^-[a-z]')){
        $forward=$args[0..$i]+@('')
        if($i+1 -lt $args.Count){$forward+=$args[($i+1)..($args.Count-1)]}
        $args=$forward
        $i++
    }
}
& $entry @args
