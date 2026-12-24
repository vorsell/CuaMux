# Use PowerShell 7. No build, desktop, audio or network access required.
[CmdletBinding()]
param([string]$Path=(Join-Path $PSScriptRoot '../Source/CuaMux.Panel/Languages'))
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '../Source'
if (!('CuaMux.Panel.LanguageFiles' -as [type])) {
    Add-Type -LiteralPath @((Join-Path $source 'CuaMux.Contracts/LanguageId.cs'),
        (Join-Path $source 'CuaMux.Panel.Core/LanguageCatalog.cs'),
        (Join-Path $source 'CuaMux.Panel/LanguageFiles.cs')) -CompilerOptions '/nullable:enable'
}
$catalog=[CuaMux.Panel.LanguageFiles]::Load((Resolve-Path -LiteralPath $Path).Path)
foreach ($code in $catalog.Codes) {Write-Output "$code  $($catalog.Name($code))"}
foreach ($issue in $catalog.Issues) {Write-Output $issue}
if ($catalog.Issues.Count) {throw "Language check failed with $($catalog.Issues.Count) issue(s)"}
Write-Output "PASS $($catalog.Codes.Length) languages, matching keys and placeholders"
