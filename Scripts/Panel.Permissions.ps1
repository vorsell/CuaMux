# Dot-sourced by Test-Panel.ps1 only. Only synthetic copies have these roles.
if (!$CheckShutdown -and !$CheckPermissions -and !$Editors -and !$CheckReading) { throw 'Use an isolated Test-Panel.ps1 mode' }

function Assert-LabError([string]$Expected,[scriptblock]$Action) {
    try { $null=& $Action }
    catch {
        if ($_.Exception.Message -cne $Expected) { throw }
        return $_.Exception.Data['detail']
    }
    throw "Expected rejection $Expected"
}

function Test-ShutdownQueue {
    $a=@{Owner='lab';Context='main'}
    $b=@{Owner='second';Context='notes'}
    $status=& $cu status @a
    Assert-Panel ($status.simulated -and !$status.gui.running -and !$status.brokerOnline) 'Need headless simulation'
    $null=Assert-LabError 'CONTROL_REQUIRED' {& $cu stop @b}
    $null=& $cu pause @a -Pending hold
    $self=& $cu click @a -Queue
    $other=& $cu click @b -Queue
    $null=Assert-LabError 'TASK_NOT_FOUND' {& $cu history @b -Id $self.taskId}
    $null=Assert-LabError 'CONTROL_REQUIRED' {& $cu clearQueue @b -All}
    $null=Assert-LabError 'CONTROL_REQUIRED' {& $cu history @b -All}
    Assert-Panel ((& $cu history @a -All).total -eq 2) 'Both jobs must still exist'
    Write-Check 'PASS distinct owners cannot inspect or clear peer tasks or stop the Manager'
    $plan=(& $cu stop @a -RejectNewTasks).shutdownPlan
    Assert-Panel ($plan.planId -and !$plan.includeSelf -and $plan.waitForOthers -and !$plan.acceptNewTasks -and $plan.blockers -contains 'tasks') 'Wrong stop flags'
    $detail=Assert-LabError 'SHUTDOWN_PENDING' {& $cu click @b -Queue}
    Assert-Panel ($detail.planId -eq $plan.planId -and $detail.reason -and (& $cu status @a).queued -eq 2) 'Wrong refusal, or extra work'
    $after=& $cu stop @a -Cancel
    Assert-Panel (!$after.shutdownPlan -and $after.paused -and $after.queued -eq 2) 'Cancel cleared independent pause'
    $added=& $cu click @b -Queue
    Assert-Panel ($added.taskId -and (& $cu status @a).queued -eq 3) 'Cancel did not reopen admission'
    Write-Check 'PASS -RejectNewTasks reports plan ID and reason, no admission, cancellation preserves independent pause'
    $null=& $cu stop @a -IncludeSelf
    $cleared=& $cu clearQueue @b -Mine
    $watch=& $cu status @a
    Assert-Panel ($cleared.cancelled -eq 2 -and $watch.queued -eq 1 -and $watch.shutdownPlan.includeSelf -and
        $watch.shutdownPlan.blockers -contains 'tasks' -and $watch.shutdownPlan.acceptNewTasks) 'Own task missing from blockers'
    $null=& $cu stop @a -Cancel
    $null=Assert-LabError 'CANCELLED' {& $cu task @b -Id $other.taskId}
    $null=Assert-LabError 'CANCELLED' {& $cu task @b -Id $added.taskId}
    Write-Check 'PASS -IncludeSelf retains caller job after peer clears its own queue, both cancelled receipts readable'
    $null=& $cu click @b -Queue
    $plan=(& $cu stop @a).shutdownPlan
    Assert-Panel ($plan.acceptNewTasks -and !$plan.includeSelf -and $plan.waitForOthers) 'Stop options leaked'
    $null=& $cu click @b -Queue
    Assert-Panel ((& $cu status @a).queued -eq 3) 'Default plan did not admit peer work'
    $null=& $cu clearQueue @b -Mine
    $null=Wait-Panel {!$args[0].online} 8
    Write-Check 'PASS default stop admitted another peer task, exited with only caller work left'
}

function New-LabGroups {
    # Each custom group covers just one delegated setting or action. Keep the lab controller intact.
    $doc=@{schema=1;revision=1;disabled=@()
        groups=@(
            @{id='inspect';name='Read';members=@('read.desktop.cacheMiB')},
            @{id='tune';name='Apply';members=@('apply.desktop.cacheMiB')},
            @{id='maintain';name='Save';members=@('save.desktop.cacheMiB')},
            @{id='observe';name='Observe';members=@('Gui','Read')},
            @{id='assist';name='Assist';members=@('Assist')},
            @{id='control';name='Lab only';members=@('Sessions','Runtime','Stop','Resume')})
        profiles=@(
            @{id='audit';name='Audit';members=@('inspect','observe')},
            @{id='editor';name='Editor';members=@('inspect','tune','maintain','assist')})}
    [IO.File]::WriteAllText((Join-Path $test 'Config/PermissionGroups.local.json'),($doc|ConvertTo-Json -Depth 8))
}

function Get-LabElement($Window,[string]$Id) {
    $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $element=$Window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
    Assert-Panel ($element -and $element.Current.ProcessId -eq $ProcessId) "Missing $Id on lab modal"
    return $element
}

function Get-LabCell($Table,[int]$Row,[int]$Column) {
    $grid=$Table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $cell=$grid.GetItem($Row,$Column)
    Assert-Panel ($cell -and $cell.Current.ProcessId -eq $ProcessId) "No lab cell at $Row,$Column"
    return $cell
}

function Get-LabCellValue($Cell) {
    return $Cell.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}

function Select-LabCell($Table,[int]$Row,[int]$Column,[string]$Expected) {
    $null=Get-TestPanel $ProcessId
    $cell=Get-LabCell $Table $Row $Column
    $value=Get-LabCellValue $cell
    Assert-Panel ($value -ceq $Expected) "Unexpected cell at $Row,$Column ($value)"
    $bounds=$cell.Current.BoundingRectangle
    Assert-Panel (!$cell.Current.IsOffscreen -and $bounds.Width -gt 0 -and $bounds.Height -gt 0) "Offscreen cell $Row,$Column"
    [PanelFixture]::ClickCell($Table.Current.NativeWindowHandle,$ProcessId,($bounds.X+$bounds.Width/2),($bounds.Y+$bounds.Height/2))
}

function Assert-LabPrompt($Window) {
    # Pure layout rows in WinForms can inherit the preceding label as their name.
    $keys=switch($Window.Current.AutomationId) {
        'grantDialog'    { 'TrustHint','Conflict' }
        'unassignDialog' { 'Question' }
        default          { return }
    }
    $tree=[System.Windows.Automation.TreeScope]::Descendants
    foreach ($key in $keys) {
        $label=Get-LabElement $Window $key
        $name=$label.Current.Name
        Assert-Panel (![string]::IsNullOrWhiteSpace($name)) "Missing prompt: $key"
        $query=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name)
        $matchesInDialog=$Window.FindAll($tree,$query)
        Assert-Panel ($matchesInDialog.Count -eq 1) "Repeated accessible description: $key x$($matchesInDialog.Count)"
    }
    foreach ($key in 'Confirm','Cancel') {
        $button=Get-LabElement $Window $key
        Assert-Panel (![string]::IsNullOrWhiteSpace($button.Current.Name)) "Unnamed button: $key"
    }
    Write-Check "PASS UIA $($Window.Current.AutomationId) one name per prompt ($($keys -join ', ')), both buttons named"
}

function Open-LabDialog([string]$Button,[string]$DialogId) {
    $main=Get-TestMain $ProcessId
    $buttonNode=Get-TestControl $ProcessId $Button
    Assert-Panel ($buttonNode.Current.IsEnabled -and !$buttonNode.Current.IsOffscreen) "Unavailable $Button"
    $watch=[Diagnostics.Stopwatch]::StartNew()
    [PanelFixture]::OpenQuestion($buttonNode.Current.NativeWindowHandle,$ProcessId)
    # The save preview can contain hundreds of changes. Time its appearance independently
    # of the client process startup and the UIA traversal of the preview list.
    $previewing=$DialogId -ceq 'previewGroupsDialog'
    $limit=if ($previewing) {30000} else {6000}
    do {
        $dialog=[PanelFixture]::OwnedModal($main,$ProcessId)
        if ($dialog -ne [IntPtr]::Zero) {break}
        if ($watch.ElapsedMilliseconds -ge $limit) {
            $enabled=[PanelFixture]::IsWindowEnabled($main)
            Save-TestFrame $ProcessId NoDialog $main
            throw "No owned $DialogId after $limit ms, main enabled=$enabled"
        }
        Start-Sleep -Milliseconds 50
    } while ($true)
    if ($previewing) {
        $active=([PanelFixture]::GetLastActivePopup($main) -eq $dialog)
        Write-Check "SAVE preview visible after $($watch.ElapsedMilliseconds)ms lastActive=$active"
    }
    [PanelFixture]::Check($dialog,$ProcessId)
    $window=[System.Windows.Automation.AutomationElement]::FromHandle($dialog)
    Assert-Panel ($window.Current.AutomationId -ceq $DialogId) "Unexpected dialog for $Button"
    Assert-LabPrompt $window
    return $window
}

function Submit-LabDialog($Window) {
    $handle=$Window.Current.NativeWindowHandle
    $status=& $cu status -Owner lab
    $allow=switch ($Editors) {
        'Settings' { 'editRulesDialog','rulePreviewDialog' }
        'Grants' { 'grantDialog','adjustGrantDialog','unassignDialog' }
        'Groups' { 'grantDialog','batchPendingDialog','previewGroupsDialog','recommendationsDialog' }
        default { if ($CheckPermissions) { 'grantDialog','unassignDialog','previewGroupsDialog' } }
    }
    $null=Get-TestPanel $ProcessId
    Assert-Panel ($status.simulated -and !$status.brokerOnline) 'Not an isolated simulated Manager'
    Assert-Panel ($status.gui.pid -eq $ProcessId) 'Manager reported a different panel'
    $dialogId=$Window.Current.AutomationId
    Assert-Panel ($dialogId -cin $allow) "Unapproved test dialog in $Editors ($dialogId)"
    $owned=[PanelFixture]::OwnedModal((Get-TestMain $ProcessId),$ProcessId)
    if ($owned -ne [IntPtr]::Zero -and $owned -ne [IntPtr]$handle) {
        $other=[System.Windows.Automation.AutomationElement]::FromHandle($owned)
        Write-Check "DIALOG mismatch expected=$dialogId found=$($other.Current.AutomationId) class=$($other.Current.ClassName) visible=$([PanelFixture]::IsWindowVisible($handle)) enabled=$([PanelFixture]::IsWindowEnabled($handle))"
    }
    Assert-Panel ($owned -ne [IntPtr]::Zero -and $owned -eq [IntPtr]$handle) "Unexpected owned modal for $dialogId (expected=$handle actual=$owned)"
    $button=Get-LabElement $Window Confirm
    Assert-Panel ($button.Current.IsEnabled -and !$button.Current.IsOffscreen) 'Lab confirmation disabled'
    [PanelFixture]::OpenQuestion($button.Current.NativeWindowHandle,$ProcessId)
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($handle)} 6
}

function Select-LabActor($Who) {
    $table=Get-TestControl $ProcessId ActorList
    $state=& $cu status @Who
    Assert-Panel ($state.id -and $state.id -ne $labId) 'Wrong lab role'
    $target=$state.name+'  ·  '+$state.id.Substring(0,8)
    $grid=$table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    for($i=0;$i -lt $grid.Current.RowCount;$i++) {
        if ((Get-LabCellValue (Get-LabCell $table $i 0)) -ceq $target) {
            Select-LabCell $table $i 0 $target
            return $state
        }
    }
    throw 'Missing test actor'
}

function Grant-LabProfile($Who,[int]$Profile=0,[int]$Duration=0) {
    $state=Select-LabActor $Who
    $dialog=Open-LabDialog grant grantDialog
    $label=Get-LabElement $dialog ActorName
    Assert-Panel ($label.Current.Name.EndsWith($state.id)) 'Mismatched grant subject'
    $table=Get-LabElement $dialog GrantTable
    if ($Profile) {
        $select=Get-LabElement $dialog profileChoice
        [PanelFixture]::Select($select.Current.NativeWindowHandle,$Profile,$ProcessId)
    }
    if ($Duration) {
        # Keep the checked rows but detach the profile. The payload has an explicit null profile.
        $custom=Get-LabElement $dialog chooseGroups
        $custom.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $cell=Get-LabCell $table 0 3
        $cell.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue([string]$Duration)
        Assert-Panel ((Get-LabCellValue $cell) -eq [string]$Duration) 'Duration editor did not commit'
    }
    Submit-LabDialog $dialog
    $after=& $cu status @Who
    Assert-Panel ($after.assignmentVersion -gt $state.assignmentVersion -and $after.id -eq $state.id) 'No grant receipt'
    return $after
}

function Revoke-LabProfile($Who) {
    $main=Get-TestMain $ProcessId
    $hkl=@([PanelFixture]::Layout($main,$ProcessId))
    $before=Select-LabActor $Who
    $hkl+=[PanelFixture]::Layout($main,$ProcessId)
    $dialog=Open-LabDialog unassign unassignDialog
    $hkl+=[PanelFixture]::Layout($dialog.Current.NativeWindowHandle,$ProcessId)
    Submit-LabDialog $dialog
    $hkl+=[PanelFixture]::Layout($main,$ProcessId)
    $after=& $cu status @Who
    $hkl+=[PanelFixture]::Layout($main,$ProcessId)
    Write-Check "OBSERVED panel HKL before, selected, modal, dismissed, reply: $($hkl -join ' -> ')"
    Write-Check "OBSERVED revoke access=$($after.access) until=$($after.accessUntil) version=$($before.assignmentVersion)->$($after.assignmentVersion)"
    Assert-Panel ($after.assignmentVersion -gt $before.assignmentVersion -and $after.access -eq 'None' -and
        $after.accessUntil -eq 0 -and $after.id -eq $before.id) 'No revocation receipt'
}

function Test-LabPermissions([int]$ProcessId) {
    $a=@{Owner='second';Context='notes'}
    $b=@{Owner='third';Context='peer'}
    $key='desktop.cacheMiB'
    $settingsFile=Join-Path $test 'Config/Manager.local.json'
    $initialFile=[IO.File]::ReadAllText($settingsFile)
    $groupsFile=Join-Path $test 'Config/PermissionGroups.local.json'
    $labId=(& $cu status -Owner lab).id
    $peer=& $cu start @b -Name '第三个对话'
    Assert-Panel ($peer.simulated -and !$peer.brokerOnline -and $peer.access -eq 'None') 'Expected unprivileged peer'
    Invoke-TestControl $ProcessId permissions
    $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting $key}
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @a}
    $first=Grant-LabProfile $a
    $read=& $cu settings read @a
    Assert-Panel ($read.fields.Count -eq 1 -and $read.fields[0].key -eq $key -and
        $read.fields[0].current -eq '64' -and (& $cu gui view @a).actor -eq $first.id) 'Bad read grant'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @b -Setting $key}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting 'desktop.library'}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings apply @a -Version $read.version -Changes @{$key=72}}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings save @a -Version $read.version -Changes @{$key=72}}
    $null=Assert-LabError 'CONTROL_REQUIRED' {& $cu pause @a}
    $null=Assert-LabError 'ASSIST_DENIED' {& $cu assist settings @a}
    Write-Check 'PASS GUI granted the selected actor one readable field, no runtime/save/apply/assist rights or peer inheritance'
    $other=Grant-LabProfile $b
    Assert-Panel ($other.id -ne $first.id -and (& $cu gui view @b).actor -eq $other.id) 'Wrong peer'
    Write-Check 'PASS both simulated actors hold the same read profile with separate identities'
    Test-ProfileChanges
    Test-SettingsDelegation
    Test-RevokedJobs
    Test-GrantExpiry
}

function Test-ProfileChanges {
    Invoke-TestControl $ProcessId settings
    $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
    Invoke-TestControl $ProcessId tab.groups
    $table=Get-TestControl $ProcessId GroupTable
    Assert-Panel ((Get-LabCellValue (Get-LabCell $table 0 0)) -eq 'Audit') 'Wrong custom profile'
    # Profiles are rows. The name is followed by the Read, Apply and Save groups.
    Select-LabCell $table 0 2 '—'
    Assert-Panel ((Get-LabCellValue (Get-LabCell $table 0 2)) -eq '✓') 'Profile edit not reflected'
    $dialog=Open-LabDialog saveSettings previewGroupsDialog
    $one=Get-LabElement $dialog ('expand.'+$first.id)
    $two=Get-LabElement $dialog ('expand.'+$other.id)
    $chosen=$one.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $skipped=$two.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    Assert-Panel ($chosen.Current.ToggleState -eq 'Off' -and $skipped.Current.ToggleState -eq 'Off') 'Expansion preselected'
    $chosen.Toggle()
    Assert-Panel ($chosen.Current.ToggleState -eq 'On' -and $skipped.Current.ToggleState -eq 'Off') 'Selection not isolated'
    Submit-LabDialog $dialog
    $null=Wait-Panel {([IO.File]::ReadAllText($groupsFile)|ConvertFrom-Json).revision -eq 2}
    $read=& $cu settings read @a -Setting $key
    Assert-Panel ($read.permitted -contains "apply.$key" -and (& $cu status @a).accessUntil -le $first.accessUntil) 'Expansion missing or extended'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings apply @b -Version $read.version -Changes @{$key=73}}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings save @a -Version $read.version -Changes @{$key=73}}
    $null=& $cu settings apply @a -Version $read.version -Changes @{$key=72}
    $null=Assert-LabError 'CONFIG_CHANGED' {& $cu settings apply @a -Version $read.version -Changes @{$key=73}}
    $read=& $cu settings read @b -Setting $key
    Assert-Panel ($read.fields[0].current -eq '72' -and $read.fields[0].saved -eq '64' -and
        [IO.File]::ReadAllText($settingsFile) -ceq $initialFile) 'Apply wrote the file or failed'
    Write-Check 'PASS one of two actors selected for expansion, only that actor can apply, no save, no lease extension, stale version blocked'
    $table=Get-TestControl $ProcessId GroupTable
    Select-LabCell $table 0 2 '✓'
    $dialog=Open-LabDialog saveSettings previewGroupsDialog
    Assert-Panel (!(Get-LabElement $dialog ('expand.'+$first.id)).Current.IsEnabled) 'Reduction should not be optional'
    Submit-LabDialog $dialog
    $null=Wait-Panel {([IO.File]::ReadAllText($groupsFile)|ConvertFrom-Json).revision -eq 3}
    $read=& $cu settings read @a -Setting $key
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings apply @a -Version $read.version -Changes @{$key=73}}
    Assert-Panel ((& $cu settings read @b -Setting $key).fields[0].current -eq '72') 'Reduction changed runtime value'
    Write-Check 'PASS profile shrink applied immediately, both keep read access, group revision 1 -> 2 -> 3'
}

function Test-SettingsDelegation {
    Invoke-TestControl $ProcessId permissions
    $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
    Revoke-LabProfile $b
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @b -Setting $key}
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @b}
    $null=Grant-LabProfile $b 1
    $null=& $cu assist runtime @b
    $null=Wait-Panel {$args[0].gui.page -eq 'runtime' -and $args[0].gui.pid -eq $ProcessId}
    $null=& $cu assist settings @b -Setting $key
    $null=Wait-Panel {$args[0].gui.page -eq 'settings' -and $args[0].gui.pid -eq $ProcessId}
    $edit=Get-Editor $ProcessId $key
    $edit.SetValue('81')
    $null=Wait-Panel {(Get-TestControl $ProcessId saveSettings).Current.IsEnabled}
    $now=& $cu settings read @b -Setting $key
    $null=& $cu settings save @b -Version $now.version -Changes @{$key=80}
    $null=Wait-Panel {!(Get-TestControl $ProcessId saveSettings).Current.IsEnabled}
    $read=& $cu settings read @a -Setting $key
    Assert-Panel ($read.fields[0].current -eq '72' -and $read.fields[0].saved -eq '80' -and
        (Get-Editor $ProcessId $key).Current.Value -eq '81' -and
        !(Get-TestControl $ProcessId applySettings).Current.IsEnabled -and
        ([IO.File]::ReadAllText($settingsFile)|ConvertFrom-Json).desktop.cacheMiB -eq 80) 'Conflicting draft lost or saved'
    Write-Check 'PASS assisted navigation and conflicting GUI draft: runtime 72, file 80, panel draft 81, apply and save disabled'
    Invoke-TestControl $ProcessId permissions
    $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
    Revoke-LabProfile $b
    $null=Assert-LabError 'ASSIST_DENIED' {& $cu assist settings @b -Setting $key}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings save @b -Version $read.version -Changes @{$key=82}}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @b -Setting $key}
    Write-Check 'PASS explicit revocation blocks assist, save and read without touching the peer'
}

function Test-RevokedJobs {
    $who=Select-LabActor $a
    Assert-Panel ($who.id -eq $first.id) 'Unexpected actor before revoke'
    $dialog=Open-LabDialog unassign unassignDialog
    $job=& $cu run @a -Steps @(@{action='click'},@{action='wait';delayMs=8000},@{action='click'}) -Queue -TtlSeconds 30
    $null=Wait-Panel {(& $cu history @a -Id $job.taskId).submitted -eq 2} 4
    $queued=& $cu click @a -Queue
    Assert-Panel ((& $cu history @a -Id $queued.taskId).state -eq 'queued') 'Second job did not wait'
    Submit-LabDialog $dialog
    $null=Wait-Panel {(& $cu history @a -Id $job.taskId).state -eq 'finished'} 10
    $running=& $cu history @a -Id $job.taskId
    $waiting=& $cu history @a -Id $queued.taskId
    Write-Check "OBSERVED active=$($running.code) submitted=$($running.submitted)/$($running.total) queued=$($waiting.code) submitted=$($waiting.submitted)"
    Assert-Panel ($running.code -eq 'ACCESS_CHANGED' -and $running.submitted -eq 2 -and
        $running.steps[0].dispatch -eq 'sent' -and $waiting.code -eq 'ACCESS_CHANGED' -and
        $waiting.submitted -eq 0 -and $waiting.dispatch -eq 'notSent') 'Stale action submitted or wrong receipt'
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @a}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting $key}
    $fresh=& $cu click @a
    Assert-Panel ($fresh.steps[0].dispatch -eq 'sent') 'Underlying ordinary binding was lost'
    Write-Check 'PASS revoke during batch: no final click, no queued input, fresh ordinary task works'
}

function Test-GrantExpiry {
    $grant=Grant-LabProfile $a 0 5
    $read=& $cu settings read @a -Setting $key
    Assert-Panel ($read.fields[0].saved -eq '80') 'Short grant was not active'
    $null=Wait-Panel {(& $cu status @a).assignmentVersion -gt $grant.assignmentVersion} 10
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting $key}
    Assert-Panel ((& $cu gui view @a).actor -eq $first.id) 'Unexpired group lost'
    Revoke-LabProfile $a
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @a}
    Write-Check 'PASS custom grant: 5 second read permission expired independently, other group survived until manual revoke'
}
