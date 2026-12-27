# Run only in the staged, muted, synthetic test instance of Test-PanelQtLive.
if (!$Editors -or !$ready.simulated -or $ready.brokerOnline -or $ready.sessions -ne 2 -or
    $ready.instance -ne $initial.instance -or $ready.emergencyStop.hookReady) {throw 'Not a private mock desktop'}
$local=Join-Path $test 'Config/Manager.local.json'
$groupsFile=Join-Path $test 'Config/PermissionGroups.local.json'

function Invoke-EditorControl([ValidateSet('Nav.settings','Nav.sessions','Nav.permissions','ConfirmAction','CancelAction',
    'Reset.general','ApplySettings','SaveSettings','RefreshSettings','ProfilesTab','GroupsTab','previewGroups','batchPending',
    'newGroup','renameGroup','deleteGroup','expandSettings','grant','unassign','approve','deny','revoke','stopAssist')][string]$Key) {
    $node=Find-QtControl $ProcessId $Key
    if ($Key -eq 'ConfirmAction') {
        Assert-Panel ($node.Current.Name -notmatch '解除|recover' -and $ready.simulated) 'Unexpected confirmation'
    }
    $node.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 160
}
function Set-EditorValue([string]$Key,[string]$Value) {
    $control=Find-QtControl $ProcessId $Key
    $inputValue=$control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $inputValue.SetValue($Value)
    Start-Sleep -Milliseconds 100
}
function Get-EditorValue([string]$Key) {
    (Find-QtControl $ProcessId $Key).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Select-EditorItem([string]$Name) {
    $node=@(Get-QtElements $ProcessId | Where-Object {$_.Current.Name -ceq $Name -and $_.Current.IsEnabled}) | Select-Object -First 1
    if (!$node) {throw "Missing item $Name"}
    $pattern=$null
    if ($node.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { $pattern.Invoke() }
    elseif ($node.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)) { $pattern.Select() }
    else {throw "Item $Name has no selection/invoke pattern"}
    Start-Sleep -Milliseconds 180
}
function Test-QtSettings {
    $original=[IO.File]::ReadAllText($local)
    $null=Find-QtControl $ProcessId Nav.settings 'Settings'
    Invoke-EditorControl Reset.general
    Invoke-EditorControl ApplySettings
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {$args[0].gui.language -eq 'zh' -and $args[0].gui.theme -eq 'system'}
    $null=Find-QtControl $ProcessId Nav.settings '设置'
    Assert-Panel ([IO.File]::ReadAllText($local) -ceq $original) 'Appearance apply wrote settings'
    Write-Check 'PASS English/dark to Chinese/system, relabeled in place while stored values remained unchanged'
    Set-EditorValue Setting.idleSeconds 405
    Invoke-EditorControl ApplySettings
    Invoke-EditorControl CancelAction
    Assert-Panel ((& $cu status -Owner lab).idleSeconds -eq 300) 'Cancel changed runtime'
    Invoke-EditorControl ApplySettings
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {$args[0].idleSeconds -eq 405}
    Assert-Panel ([IO.File]::ReadAllText($local) -ceq $original) 'Apply wrote a file'
    Write-Check 'PASS cancelled settings and applied 405 seconds to the running Manager only'
    Set-EditorValue Setting.idleSeconds 345
    Invoke-EditorControl SaveSettings
    Invoke-EditorControl ConfirmAction
    $after=Wait-Panel {([IO.File]::ReadAllText($local)|ConvertFrom-Json).idleSeconds -eq 345}
    Assert-Panel ($after.idleSeconds -eq 405) 'Save changed current value'
    Write-Check 'PASS persistent value 345 saved independently'
    Set-EditorValue Setting.idleSeconds 375
    Invoke-EditorControl Nav.sessions
    $null=Wait-Panel {$args[0].gui.page -eq 'sessions'}
    Invoke-EditorControl Nav.settings
    $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
    Assert-Panel ((Get-EditorValue Setting.idleSeconds) -ceq '375') 'Navigation lost draft'
    $external=Get-Content -Raw -LiteralPath $local | ConvertFrom-Json -AsHashtable
    $external.idleSeconds=380
    [IO.File]::WriteAllText($local,($external|ConvertTo-Json -Depth 16))
    Invoke-EditorControl SaveSettings
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(Find-QtControl $ProcessId ChangeSummary).Current.Name -match '外部更改'}
    Assert-Panel ((Get-EditorValue Setting.idleSeconds) -ceq '375' -and
        ([IO.File]::ReadAllText($local)|ConvertFrom-Json).idleSeconds -eq 380) 'External edit overwritten or draft lost'
    Invoke-EditorControl RefreshSettings
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(Get-EditorValue Setting.idleSeconds) -ceq '380'}
    Write-Check 'PASS external edit rejected stale save, kept draft 375 across page switches, explicit refresh read 380'
    $null=& $cu stop -Now -Owner lab
    Assert-Panel ($child.WaitForExit(6000)) 'Previous panel did not exit'
    $next=& $cu start -Owner lab -Gui off
    Assert-Panel ($next.instance -ne $initial.instance -and $next.simulated -and $next.idleSeconds -eq 380) 'Restart did not load new config'
    Write-Check 'PASS restarted isolated Manager and verified 380'
}

function Test-QtGroups {
    $grid=Find-QtControl $ProcessId GroupTable
    $shape=$grid.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    Assert-Panel ($shape.Current.RowCount -eq 12 -and $shape.Current.ColumnCount -eq 26) 'Wrong size of summary'
    $names=foreach ($r in 0..11) {foreach ($c in 8..25) {$shape.GetItem($r,$c).Current.Name}}
    $partial=@($names|Where-Object {$_ -match '[0-9]+/[0-9]+'})
    Assert-Panel ($partial.Count -gt 0) 'No partial membership exposed'
    Write-Check "PASS grid 12 x 26 including disabled and pending rows, fractions=$($partial.Count)"
    if ($Editors -eq 'Reading') {
        $grid.SetFocus()
        Write-Check "READY panel=$ProcessId use arrows, Ctrl+Enter, Tab and Shift+Tab. Close test panel to finish."
        $null=Wait-Panel {!$args[0].gui.visible} 360
        Write-Check 'PASS reading window hidden, mock desktop only. Record the human result separately.'
        return
    }
    Invoke-EditorControl expandSettings
    Assert-Panel ($shape.Current.ColumnCount -eq 256) 'Incomplete details'
    Invoke-EditorControl expandSettings
    Set-EditorValue GroupSearch gui.theme
    Assert-Panel ($shape.Current.ColumnCount -eq 3) 'Filter widened selection'
    Write-Check 'PASS 256 leaf permissions and three matching gui.theme'
    Set-EditorValue GroupSearch ''
    Invoke-EditorControl batchPending
    $select=Find-QtControl $ProcessId SelectAll
    $select.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-EditorControl ConfirmAction
    Invoke-EditorControl previewGroups
    $choice=Find-QtControl $ProcessId ('Expand.'+$who.id)
    Assert-Panel ($choice.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'Off') 'Preselected expansion'
    $delta=(Find-QtControl $ProcessId GroupChanges).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    Assert-Panel ($delta -match 'read.idleSeconds' -and $delta -notmatch 'read.gui.theme') 'Incorrect document delta'
    $preview=(Find-QtControl $ProcessId ('Impact.'+$who.id)).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    Assert-Panel ($preview -match 'read.idleSeconds' -and $preview -notmatch 'apply.idleSeconds') 'Inaccurate projection'
    Invoke-EditorControl CancelAction
    Assert-Panel (!(Test-Path -LiteralPath $groupsFile)) 'Preview changed file'
    Assert-Panel ((& $cu settings read -Owner second -Context notes -Setting gui.theme).permitted -notcontains 'read.idleSeconds') 'Cancelled preview granted a new right'
    Invoke-EditorControl previewGroups
    $choice=Find-QtControl $ProcessId ('Expand.'+$who.id)
    $choice.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {Test-Path -LiteralPath $groupsFile}
    $doc=[IO.File]::ReadAllText($groupsFile)|ConvertFrom-Json -Depth 12
    $model=[IO.File]::ReadAllText((Join-Path $root 'Results/PanelQt/Matrix.json'))|ConvertFrom-Json -AsHashtable -Depth 20
    Assert-Panel ($doc.revision -eq 2 -and $doc.groups.Count -eq 10) 'Unexpected revision after save'
    foreach ($g in $model.batch.groups) {
        $row=$doc.groups|Where-Object id -CEQ $g.id
        Assert-Panel (($row.members -join ',') -ceq ($g.members -join ',')) "Different membership in $($g.id)"
    }
    $read=& $cu settings read -Owner second -Context notes -Setting idleSeconds
    $after=& $cu status -Owner second -Context notes
    Assert-Panel ($read.fields[0].current -eq '300' -and $read.permitted -notcontains 'apply.idleSeconds' -and
        $after.accessUntil -le $before.accessUntil -and $after.assignmentVersion -gt $before.assignmentVersion) 'Expansion did not match projection or extended lease'
    Write-Check 'PASS opt-in preview matched actual read rights, no write scope and no lease extension'
    Write-Check 'PASS selected all pending leaves, preview cancellation no write, commit matches managed IDs in all groups'
    # Reuse the existing synthetic helper. Navigation is separate from modifying a setting.
    $guide=& $cu assist settings -Owner second -Context notes -Setting logsDirectory
    Assert-Panel ($guide.requested -and $guide.setting -eq 'logsDirectory') 'Guide not accepted'
    $null=Find-QtControl $ProcessId Setting.logsDirectory
    $null=Find-QtControl $ProcessId Open.logsDirectory
    $null=Find-QtControl $ProcessId Browse.screenshotsDirectory
    Invoke-EditorControl Nav.permissions
    $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
    $shape=(Find-QtControl $ProcessId ActorList).GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $matchesById=@(0..($shape.Current.RowCount-1) | Where-Object {$shape.GetItem($_,4).Current.Name -ceq $who.id})
    Assert-Panel ($matchesById.Count -eq 1) 'Guide caller missing'
    $shape.GetItem($matchesById[0],0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-EditorControl stopAssist
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).assignmentVersion -gt $after.assignmentVersion}
    $read=& $cu settings read -Owner second -Context notes -Setting idleSeconds
    $logs=Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -Recurse -File -Filter '*.jsonl'
    $events=@($logs|Get-Content|ConvertFrom-Json|Where-Object {$_.Action -eq 'PanelStopAssist' -and $_.Outcome -eq 'OK'})
    Assert-Panel ($events.Count -eq 1 -and $read.fields[0].current -eq '300' -and $read.permitted -notcontains 'apply.idleSeconds') 'Unexpected scope after stopAssist'
    Write-Check 'PASS guided storage controls, scoped stopAssist audit and unaffected read-only permission'
}

# Only for the GrantTable of our two synthetic actors. Qt exposes cells through
# UIA but its persistent editors aren't children of the accessibility table.
function Set-ShortQtDuration([int]$ProcessId,$Grid,[int]$Row) {
    $null=Get-QtPanel $ProcessId
    $target=Find-QtControl $ProcessId GrantTable
    $dialog=Find-QtControl $ProcessId ReviewDialog '分配权限…'
    Assert-Panel ($ready.simulated -and $target.Current.Name -eq '授权范围与时限') 'Expected a simulated grant dialog'
    if (!('QtGrantKey' -as [type])) {
        Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class QtGrantKey {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    public static IntPtr Window(int pid,string title) {
        var h=IntPtr.Zero;
        while((h=FindWindowEx(IntPtr.Zero,h,null,title))!=IntPtr.Zero) {
            GetWindowThreadProcessId(h,out var owner);
            if (owner==pid) return h;
        }
        throw new InvalidOperationException("Staged grant dialog not present");
    }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr key,IntPtr flags);
    public static void Press(IntPtr hwnd,int pid,int key) {
        if (key!=0x27 && key!=0x71 && key!=0x34) throw new ArgumentException("Unsupported test key");
        GetWindowThreadProcessId(hwnd,out var owner);
        if(owner!=pid || !PostMessage(hwnd,0x100,(IntPtr)key,(IntPtr)1) ||
            !PostMessage(hwnd,0x101,(IntPtr)key,(IntPtr)unchecked((int)0xc0000001)))
            throw new InvalidOperationException("Staged grant dialog not present");
    }
}
'@
    }
    $hwnd=[QtGrantKey]::Window($ProcessId,$dialog.Current.Name)
    $target.SetFocus()
    for ($col=0;$col -le 3;$col++) {
        if ($col) { [QtGrantKey]::Press($hwnd,$ProcessId,0x27) }
        Start-Sleep -Milliseconds 130
        $focus=[Windows.Automation.AutomationElement]::FocusedElement
        Assert-Panel ($focus.Current.ProcessId -eq $ProcessId -and $focus.Current.AutomationId -match 'GrantTable$') "Unexpected focus at column $col"
        $item=$focus.GetCurrentPattern([Windows.Automation.GridItemPattern]::Pattern)
        Assert-Panel ($item.Current.Row -eq $Row -and $item.Current.Column -eq $col) "Wrong grant cell at $col"
    }
    Assert-Panel ($Grid.GetItem($Row,3).Current.Name -ceq '1800') 'Arrows changed the duration'
    if ($Editors -eq 'Display') {
        . (Join-Path $PSScriptRoot 'Panel.QtDisplay.ps1')
        Test-QtDialogDisplay $ProcessId $hwnd $Row
    }
    [QtGrantKey]::Press($hwnd,$ProcessId,0x71)
    Start-Sleep -Milliseconds 150
    [QtGrantKey]::Press($hwnd,$ProcessId,0x34)
    Start-Sleep -Milliseconds 150
    $updated=$Grid.GetItem($Row,3).Current.Name
    Assert-Panel ($updated -ceq '4') "Expected 4 seconds, observed $updated"
}

function Test-QtGrantLimits {
    $before=& $cu status -Owner second -Context notes
    $owner=& $cu status -Owner lab
    Assert-Panel ($owner.access -match 'Runtime' -and $owner.simulated -and $before.accessUntil -eq 0) 'Expected only the simulated lab owner to hold Runtime'
    Invoke-EditorControl grant
    $null=Find-QtControl $ProcessId ProfileChoice
    Select-EditorItem '后台管理者'
    Invoke-EditorControl ConfirmAction
    $failure=(Find-QtControl $ProcessId Feedback '权限冲突 · CONTROL_BUSY').Current.Name
    $null=Find-QtControl $ProcessId GrantStatus '对话权限 · 权限冲突，其他对话已占用该权限。此次未更改授权。'
    $after=& $cu status -Owner second -Context notes
    Assert-Panel ($failure -match 'CONTROL_BUSY' -and $after.accessUntil -eq 0 -and
        $after.assignmentVersion -eq $before.assignmentVersion -and (& $cu status -Owner lab).access -match 'Runtime') "Unexpected conflict result $failure"
    Write-Check 'PASS conflicting Runtime request refused without any partial grant or change to existing holder'

    Invoke-EditorControl grant
    $null=Find-QtControl $ProcessId ProfileChoice
    Select-EditorItem '观察者'
    $grid=(Find-QtControl $ProcessId GrantTable).GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    $rows=@(0..($grid.Current.RowCount-1) | Where-Object {$grid.GetItem($_,1).Current.Name -ceq '查看'})
    Assert-Panel ($rows.Count -eq 1) 'Observer row missing'
    $row=$rows[0]
    Set-ShortQtDuration $ProcessId $grid $row
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).access -match 'Read'} 3
    $granted=& $cu status -Owner second -Context notes
    Assert-Panel ($granted.access -notmatch 'Runtime|Sessions' -and $granted.accessUntil -gt 0) 'Excessive or missing temporary access'
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).accessUntil -eq 0} 10
    $expired=& $cu status -Owner second -Context notes
    Assert-Panel ($expired.assignmentVersion -gt $granted.assignmentVersion -and $expired.access -eq 'None') 'Expired rights still active'
    $null=Find-QtControl $ProcessId GrantStatus '对话权限 · 所选对话的授权已到期。'
    Write-Check 'PASS scoped key messages, 4-second Observe grant, expiry, UIA conflict and expiry notices and live rights'
}

function Test-QtPermissions {
    $who=& $cu status -Owner second -Context notes
    $list=Find-QtControl $ProcessId ActorList
    $shape=$list.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $row=@(0..($shape.Current.RowCount-1) | Where-Object {$shape.GetItem($_,4).Current.Name -ceq $who.id})
    Assert-Panel ($row.Count -eq 1) 'Second synthetic caller is not unique'
    $shape.GetItem($row[0],0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Test-QtGrantLimits
    Invoke-EditorControl grant
    $null=Find-QtControl $ProcessId ProfileChoice
    Select-EditorItem '观察者'
    $header=Find-QtControl $ProcessId GrantTable
    $table=$header.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $selected=@(0..($table.Current.RowCount-1)|Where-Object {
        $table.GetItem($_,0).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On'
    })
    Assert-Panel ($selected.Count -eq 1 -and $table.GetItem($selected[0],1).Current.Name -eq '查看') 'Profile did not select just Observe'
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).access -match 'Read'} 4
    Write-Check 'PASS granted viewer profile (Observe only) to simulated second caller'
    $old=& $cu status -Owner second -Context notes
    Invoke-EditorControl grant
    $null=Find-QtControl $ProcessId ProfileChoice
    Select-EditorItem '会话操作员'
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).access -match 'Sessions'} 5
    $changed=& $cu status -Owner second -Context notes
    Assert-Panel ($changed.assignmentVersion -gt $old.assignmentVersion -and $changed.access -match 'Read' -and
        $changed.access -notmatch 'Runtime') 'Unexpected adjustment'
    Write-Check 'PASS adjusted the same caller, retained Read and added Sessions without Runtime'
    Invoke-EditorControl unassign
    $body=Find-QtControl $ProcessId ReviewExplanation
    Assert-Panel ($body.Current.Name.Contains($who.id) -and !$body.Current.IsOffscreen -and
        $body.Current.BoundingRectangle.Height -gt 0) 'Missing or mismatched withdrawal explanation'
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).accessUntil -eq 0}
    $null=Find-QtControl $ProcessId GrantStatus '对话权限 · 所选对话的权限已收回。'
    Write-Check 'PASS revoked profile using stable actor ID, confirmed withdrawal in UIA'
    $req=& $cu request -Kind management -Owner second -Context notes
    $null=Wait-Panel {$args[0].gui.pending -eq 1}
    $tickets=Find-QtControl $ProcessId RequestList
    $items=$tickets.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    Assert-Panel ($items.Current.RowCount -eq 1) 'Expected one simulated management request'
    Assert-Panel ($items.Current.ColumnCount -eq 8 -and $items.GetItem(0,7).Current.Name -ceq $who.id -and
        $who.id -cne $req.requestId) 'Expected the requesting actor ID, not the request ID'
    Write-Check 'PASS full actor ID in the review grid differs from the actionable request ID'
    $items.GetItem(0,0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-EditorControl deny
    $null=Wait-Panel {$args[0].gui.pending -eq 0}
    Write-Check 'PASS rejected a simulated management request'
    $req=& $cu request -Kind management -Owner second -Context notes
    $null=Wait-Panel {$args[0].gui.pending -eq 1}
    $items.GetItem(0,0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-EditorControl approve
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {$args[0].gui.pending -eq 0 -and (& $cu status -Owner second -Context notes).accessUntil -gt 0} 5
    Invoke-EditorControl revoke
    Invoke-EditorControl ConfirmAction
    $null=Wait-Panel {(& $cu status -Owner second -Context notes).accessUntil -eq 0}
    Write-Check 'PASS approved then revoked an isolated management request'
    $req=& $cu request -Kind management -Owner second -Context notes
    $null=Wait-Panel {$args[0].gui.pending -eq 1}
    $items.GetItem(0,0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-EditorControl approve
    $null=Find-QtControl $ProcessId ConfirmAction
    $halt=& $cu emergency -Owner lab
    $stopped=Wait-Panel {$args[0].stopped -and $args[0].stop.stopConfirmed}
    $null=Find-QtControl $ProcessId Emergency '解除急停'
    $open=@(Get-QtElements $ProcessId | Where-Object {$_.Current.AutomationId -match '(^|\.)ConfirmAction$'})
    $log=Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -Recurse -File -Filter '*.jsonl'
    $approved=@($log | Get-Content | ConvertFrom-Json | Where-Object {$_.Action -eq 'PanelApprove' -and $_.Outcome -eq 'OK'})
    Assert-Panel ($open.Count -eq 0 -and $stopped.epoch -eq $halt.epoch -and $approved.Count -eq 1 -and
        (& $cu status -Owner second -Context notes).accessUntil -eq 0) 'An old approval survived emergency stop'
    Write-Check 'PASS new stop epoch dismissed the pending approval with no second approval or grant'
}

function Test-QtEditors([int]$ProcessId) {
    Write-Check "START $Editors"
    if ($Editors -in 'Desktop','Access') {
        . (Join-Path $PSScriptRoot 'Panel.QtGuided.ps1')
        Test-QtGuided $ProcessId
        return
    }
    if ($Editors -eq 'Groups') {
        Invoke-EditorControl Nav.permissions
        $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
        $who=& $cu status -Owner second -Context notes
        $list=Find-QtControl $ProcessId ActorList
        $shape=$list.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
        $row=@(0..($shape.Current.RowCount-1) | Where-Object {$shape.GetItem($_,4).Current.Name -ceq $who.id})
        Assert-Panel ($row.Count -eq 1) 'Ambiguous simulated identity'
        $shape.GetItem($row[0],0).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-EditorControl grant
        $null=Find-QtControl $ProcessId ProfileChoice
        Select-EditorItem '面板助手'
        Invoke-EditorControl ConfirmAction
        $null=Wait-Panel {(& $cu status -Owner second -Context notes).access -match 'Read'}
        $before=& $cu status -Owner second -Context notes
        $baseline=& $cu settings read -Owner second -Context notes -Setting gui.theme
        Assert-Panel ($baseline.permitted -notcontains 'read.idleSeconds') 'Extra grant already present'
    }
    if ($Editors -in 'Permissions','Display') {
        Invoke-EditorControl Nav.permissions
        $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
        Test-QtPermissions
        return
    }
    Invoke-EditorControl Nav.settings
    $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
    $null=Find-QtControl $ProcessId Setting.idleSeconds
    if ($Editors -eq 'Settings') { Test-QtSettings; return }
    Select-EditorItem '权限组'
    Invoke-EditorControl GroupsTab
    Test-QtGroups
}
