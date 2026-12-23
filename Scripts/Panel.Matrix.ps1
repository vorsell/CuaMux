# Dot-sourced by Test-Panel.ps1 -Editors Matrix [-Save]. The fixture uses
# simulated clients and the shipping WinForms panel. No global keyboard or mouse.
if ($Editors -ne 'Matrix' -or $Library -or $Preview) {throw 'Use Test-Panel.ps1 -Editors Matrix'}

function Test-LabMatrix {
    $null=Get-TestPanel $ProcessId
    $before=[IO.File]::ReadAllText($settingsFile)
    Assert-Panel ($ready.simulated -and !$ready.brokerOnline -and !(Test-Path -LiteralPath $groupsFile)) 'Expected fresh defaults'
    Show-LabPage settings
    $main=Get-TestMain $ProcessId
    $zh=Get-Content -Raw -LiteralPath (Join-Path $packs 'Zh.json') | ConvertFrom-Json -AsHashtable
    Invoke-TestControl $ProcessId group.general
    Invoke-TestControl $ProcessId setting.gui.theme 2
    Invoke-TestControl $ProcessId appearance
    Invoke-TestControl $ProcessId theme 0
    $null=Wait-Panel {$args[0].gui.theme -eq 'system'}
    Invoke-TestControl $ProcessId language 1
    $null=Wait-Panel {$args[0].gui.language -eq 'en'}
    Assert-Panel ((Get-LabOption (Get-TestControl $ProcessId setting.gui.theme)) -ceq 'Dark' -and
        (Get-TestControl $ProcessId saveSettings).Current.IsEnabled -and
        (Get-TestControl $ProcessId applySettings).Current.IsEnabled) 'Lost draft or false external change on sidebar update'
    Save-TestFrame $ProcessId LocalDraft
    Invoke-TestControl $ProcessId language 0
    $null=Wait-Panel {$args[0].gui.language -eq 'zh'}
    Assert-Panel ((Get-LabOption (Get-TestControl $ProcessId setting.gui.theme)) -ceq $zh.dark -and
        (Get-TestControl $ProcessId SettingsSummary).Current.Name -ne $zh.settingsConflict) 'Sidebar change conflicted with draft'
    Write-Check 'PASS sidebar theme and language changes kept a separate draft without a conflict'

    function Assert-SettingsComposition([bool]$Expected) {
        $viewport=(Get-TestControl $ProcessId SettingsGroups).Current.NativeWindowHandle
        Assert-Panel ([PanelFixture]::Composited($viewport,$ProcessId) -eq $Expected) "Wrong settings composition, expected $Expected"
    }
    Assert-SettingsComposition $true
    Invoke-TestControl $ProcessId tab.groups
    $profile=Get-TestControl $ProcessId GroupTable
    Assert-SettingsComposition $false
    $profileGrid=$profile.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    Assert-Panel ($profileGrid.Current.RowCount -eq 4 -and $profileGrid.Current.ColumnCount -eq 11) 'Profiles are not rows'
    Save-TestFrame $ProcessId Profiles
    $timer=[Diagnostics.Stopwatch]::StartNew()
    Invoke-TestControl $ProcessId GroupsTab
    $null=Get-TestControl $ProcessId GroupView
    Write-Check "TIME groups tab to UIA ready=$($timer.ElapsedMilliseconds)ms"
    $timer.Restart()
    $table=Get-TestControl $ProcessId GroupTable
    $handle=$table.Current.NativeWindowHandle
    $grid=$table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $search=(Get-TestControl $ProcessId GroupSearch).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pending=(Get-TestControl $ProcessId pendingOnly).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $hide=(Get-TestControl $ProcessId hideEmpty).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $details=(Get-TestControl $ProcessId GroupView).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    function Assert-MatrixSize([int]$Count) {
        $limit=[DateTime]::UtcNow.AddSeconds(10)
        do {
            $actual=$grid.Current.ColumnCount
            if ($actual -eq $Count -and $grid.Current.RowCount -eq 12) {return}
            Start-Sleep -Milliseconds 50
        } while ([DateTime]::UtcNow -lt $limit)
        throw "Expected 12 x $Count, got $($grid.Current.RowCount) x $actual"
    }
    function Get-MatrixValue([int]$Row,[int]$Column) {Get-LabCellValue (Get-LabCell $table $Row $Column)}
    function Get-MatrixRect([int]$Row,[int]$Column) {(Get-LabCell $table $Row $Column).Current.BoundingRectangle}
    function Invoke-CategoryHeader {
        $box=Get-MatrixRect 0 9
        $bounds=$table.Current.BoundingRectangle
        $x=[int]($box.X+$box.Width/2)
        Assert-Panel ($box.Width -gt 10 -and $x -gt $bounds.X -and $x -lt $bounds.Right-16) 'Category not visible'
        [PanelFixture]::ClickCell($handle,$ProcessId,$x,[int](($box.Top+$bounds.Top)/2))
    }
    Assert-MatrixSize 27
    Assert-Panel ((Get-MatrixValue 1 9) -eq '7/16' -and (Get-MatrixValue 11 9) -eq '9/16') 'Incorrect partial grants'
    Write-Check "TIME grid, named controls and cell reads=$($timer.ElapsedMilliseconds)ms"
    $elapsed=[Diagnostics.Stopwatch]::StartNew()
    $cpu=(Get-TestPanel $ProcessId).TotalProcessorTime
    Start-Sleep -Milliseconds 1500
    $used=(Get-TestPanel $ProcessId).TotalProcessorTime-$cpu
    Write-Check "TIME without queries, panel CPU=$([int]$used.TotalMilliseconds)ms elapsed=$($elapsed.ElapsedMilliseconds)ms"
    $timer.Restart()
    Invoke-TestControl $ProcessId foldRail
    $null=Get-TestControl $ProcessId expandRail
    Assert-Panel ((Get-TestControl $ProcessId GroupTable).Current.NativeWindowHandle -eq $handle) 'Folding rebuilt matrix'
    Save-TestFrame $ProcessId Compact
    Invoke-TestControl $ProcessId expandRail
    $null=Get-TestControl $ProcessId foldRail
    Assert-Panel ((Get-TestControl $ProcessId GroupTable).Current.NativeWindowHandle -eq $handle) 'Expanding rebuilt matrix'
    Write-Check "TIME fold + expand including UIA lookup and optional capture=$($timer.ElapsedMilliseconds)ms"
    Write-Check 'PASS 4 profiles x 10 groups, 12 rows x 26 permission columns, table HWND preserved across folding'

    [PanelFixture]::Size($main,$ProcessId,1300,990)
    Start-Sleep -Milliseconds 250
    $hide.Toggle()
    $null=Wait-Panel {$hide.Current.ToggleState -eq 'Off'}
    Save-TestFrame $ProcessId Marks
    $hide.Toggle()
    $null=Wait-Panel {$hide.Current.ToggleState -eq 'On'}
    Select-LabCell $table 1 0 $zh.'preset.inspect'
    Assert-Panel ((Get-MatrixValue 1 9) -ceq '7/16') 'Selecting a row modified its grants'
    Save-TestFrame $ProcessId Fraction
    Select-LabCell $table 0 0 $zh.'preset.observe'
    $fixed=(Get-MatrixRect 0 0).Left
    $start=(Get-MatrixRect 0 9).Left
    [PanelFixture]::Wheel($handle,$ProcessId,-120)
    $end=(Get-MatrixRect 0 9).Left
    Assert-Panel ($end -lt $start -and (Get-MatrixRect 0 0).Left -eq $fixed) "Horizontal wheel or frozen name failed ($start to $end)"
    [PanelFixture]::Wheel($handle,$ProcessId,120)
    Invoke-CategoryHeader
    Assert-MatrixSize 71
    Save-TestFrame $ProcessId Expanded
    Invoke-CategoryHeader
    Assert-MatrixSize 27
    Write-Check "PASS wheel horizontal $start to $end, frozen first column, header expansion and collapse, hide/show marks"
    [PanelFixture]::Size($main,$ProcessId,940,690)
    Start-Sleep -Milliseconds 250
    # Expanding an off-centre category scrolls to it. Column 2 is now outside
    # the viewport. Use the frozen name for Y and a visible category for X.
    Save-TestFrame $ProcessId BeforeScroll
    $top=Get-MatrixRect 4 0
    $left=(Get-MatrixRect 4 9).Left
    [PanelFixture]::Wheel($handle,$ProcessId,-120)
    Start-Sleep -Milliseconds 160
    $after=Get-MatrixRect 4 0
    $newLeft=(Get-MatrixRect 4 9).Left
    Save-TestFrame $ProcessId Narrow
    Assert-Panel ($top.Height -gt 0 -and $after.Top -lt $top.Top -and $left -eq $newLeft) "Vertical wheel y=$($top.Top) to $($after.Top), x=$left to $newLeft"
    [PanelFixture]::Wheel($handle,$ProcessId,120)
    Write-Check "PASS narrow panel vertical wheel $($top.Top) to $($after.Top) without horizontal drift"

    $search.SetValue('gui.startup')
    Assert-MatrixSize 3
    $search.SetValue('desktop.library')
    Assert-MatrixSize 2
    $search.SetValue('gui.theme')
    Assert-MatrixSize 4
    $pending.Toggle()
    Assert-MatrixSize 1
    $search.SetValue('startupSeconds')
    Assert-MatrixSize 3
    Select-LabCell $table 1 1 '—'
    Assert-MatrixSize 2
    $pending.Toggle()
    Assert-MatrixSize 3
    Assert-Panel ((Get-MatrixValue 1 1) -ceq '✓' -and (Get-MatrixValue 1 2) -ceq '—') 'Filtered change touched another action'
    Save-TestFrame $ProcessId Filtered
    $search.SetValue('gui.theme')
    Assert-Panel ((Get-MatrixValue 1 1) -ceq '✓') 'Filtered edit affected a hidden field'
    $search.SetValue('startupSeconds')
    Select-LabCell $table 1 1 '✓'
    Assert-Panel ((Get-MatrixValue 1 1) -ceq '—' -and (Get-MatrixValue 10 1) -ceq '✓') 'Clearing a grant did not disable the item'
    $search.SetValue('')
    Assert-MatrixSize 27
    Write-Check 'PASS protected read, restart-only save, search, pending filter, isolated grant and disable'

    $timer=[Diagnostics.Stopwatch]::StartNew()
    $details.Invoke()
    Assert-MatrixSize 257
    $expand=$timer.ElapsedMilliseconds
    $timer.Restart()
    $null=Get-MatrixValue 1 9
    $cellTime=$timer.ElapsedMilliseconds
    $timer.Restart()
    Save-TestFrame $ProcessId Full
    $frame=$timer.ElapsedMilliseconds
    $timer.Restart()
    $details.Invoke()
    Assert-MatrixSize 27
    Write-Check "PASS timed full grid expand+UIA=${expand}ms cachedCell=${cellTime}ms optionalCapture=${frame}ms collapse=$($timer.ElapsedMilliseconds)ms"
    Assert-SettingsComposition $false
    Invoke-TestControl $ProcessId tab.general
    $null=Get-TestControl $ProcessId group.general
    Assert-SettingsComposition $true
    Assert-Panel ((Get-LabOption (Get-TestControl $ProcessId setting.gui.theme)) -ceq $zh.dark) 'Lost general draft'
    Invoke-TestControl $ProcessId tab.groups
    $null=Get-TestControl $ProcessId GroupView
    Assert-SettingsComposition $false
    Write-Check 'PASS composition limited to foldable settings across tab changes, draft preserved'
    Assert-Panel ([IO.File]::ReadAllText($settingsFile) -ceq $before -and !(Test-Path -LiteralPath $groupsFile)) 'Draft modified the fixture files'
    Write-Check 'PASS no persisted changes'
}
