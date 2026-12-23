# Dot-sourced only for a fresh, muted test instance. Never attach to the user's panel.
if (!$Editors -or $Library -or $Preview) {throw 'Use Test-Panel.ps1 -Editors <area>'}
$groupsFile=Join-Path $test 'Config/PermissionGroups.local.json'
$settingsFile=Join-Path $test 'Config/Manager.local.json'
$packs=Join-Path $test 'Results/bin/CuaMux.Panel/release/Languages'
function Initialize-EditorLab {
    if ($Editors -eq 'Languages') {
        $sample=Join-Path $packs 'fr-CA'
        Assert-Panel (!(Test-Path -LiteralPath $sample) -and !(Test-Path -LiteralPath "$sample.json")) 'Fixture language already supplied'
        [void][IO.Directory]::CreateDirectory($sample)
        [IO.File]::WriteAllText((Join-Path $packs 'zz-test.json'),'{"languageName":"Testing a deliberately long language name (region 2)"}')
        [IO.File]::WriteAllText((Join-Path $sample 'Menu.json'),'{"languageName":"Français (Canada)","settings":"Préférences"}')
        [IO.File]::WriteAllText((Join-Path $sample 'Tables.json'),'{"SessionList":"Sessions de fenêtre","ActorList":"","gridExit":"Ctrl+Shift+Tab · Quitter ce tableau sans modifier la sélection"}')
    }
    if ($Editors -in 'Grants','Groups') {
        $doc=Get-Content -Raw -LiteralPath $groupsFile | ConvertFrom-Json
        $doc.profiles+=@(
            @{id='solo';name='Read only';members=@('inspect')},
            @{id='lab';name='Test operator';members=@('observe','control','inspect')})
        [IO.File]::WriteAllText($groupsFile,($doc|ConvertTo-Json -Depth 8))
    }
}

function Test-EditorLab([int]$ProcessId) {
    $null=Get-TestPanel $ProcessId
    $labId=$ready.id
    $a=@{Owner='second';Context='notes'}
    $key='desktop.cacheMiB'
    Assert-Panel ($ready.simulated -and !$ready.brokerOnline -and $ready.sessions -eq 2 -and
        $labId -and $ready.instance -eq $initial.instance) 'Expected a private mock Manager'
    Write-Check "START Editors=$Editors panel=$ProcessId dpi=$([PanelFixture]::Dpi((Get-TestMain $ProcessId),$ProcessId))"
    switch ($Editors) {
        Languages {Test-LabLanguages $ProcessId}
        Settings {Test-LabEditorSettings}
        Grants {Test-LabGrantEdits}
        Groups {Test-LabGroupEditor}
        BatchKeyboard {Test-LabBatchKeyboard}
        DialogDpi {Test-LabDialogDpi}
        GrantReading {Test-LabGrantReading}
        GrantKeyboard {Test-LabGrantReading -Manual}
        Matrix {
            . (Join-Path $PSScriptRoot 'Panel.Matrix.ps1')
            Test-LabMatrix
        }
    }
}

function Show-LabPage([string]$Page) {
    Invoke-TestControl $ProcessId $Page
    $null=Wait-Panel {$args[0].gui.page -ceq $Page -and $args[0].gui.pid -eq $ProcessId}
}

function Close-LabDialog($Dialog) {
    $h=$Dialog.Current.NativeWindowHandle
    Assert-Panel ($h -eq [PanelFixture]::GetLastActivePopup((Get-TestMain $ProcessId))) 'Different modal before cancel'
    [PanelFixture]::Dismiss($h,$ProcessId,$true)
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($h)} 6
}

function Get-LabLines($Dialog,[string]$ControlId) {
    $list=Get-LabElement $Dialog $ControlId
    $items=$list.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.Condition]::TrueCondition)
    $items | ForEach-Object {$_.Current.Name}
}

function Get-LabOption($Node) {
    # WinForms DropDownList can omit UIA SelectionPattern. Read the selected caption directly.
    return [PanelFixture]::ControlText($Node.Current.NativeWindowHandle,$ProcessId)
}

function Test-LabLanguages([int]$ProcessId) {
    $zh=Get-Content -LiteralPath (Join-Path $packs 'Zh.json') -Raw | ConvertFrom-Json -AsHashtable
    $en=Get-Content -LiteralPath (Join-Path $packs 'En.json') -Raw | ConvertFrom-Json -AsHashtable
    function Check-Names($Session,$Request,$Actor,[string]$Hint) {
        Show-LabPage sessions
        $s=(Get-TestControl $ProcessId SessionList).Current.Name
        Show-LabPage permissions
        $r=(Get-TestControl $ProcessId RequestList).Current
        $c=(Get-TestControl $ProcessId ActorList).Current
        $label=(Get-TestControl $ProcessId GrantHint).Current
        Write-Check "UIA session=$($s) request=$($r.Name) actor=$($c.Name) hint=$($label.Name)"
        Assert-Panel ($s -ceq $Session -and $r.Name -ceq $Request -and $c.Name -ceq $Actor -and
            $label.Name.StartsWith($Hint) -and !$label.IsOffscreen -and $c.IsKeyboardFocusable) 'Missing table names or shortcut'
    }
    Check-Names $zh.SessionList $zh.RequestList $zh.ActorList $zh.gridExit
    Invoke-TestControl $ProcessId appearance
    Invoke-TestControl $ProcessId language 1
    $null=Wait-Panel {$args[0].gui.language -eq 'en'}
    Check-Names $en.SessionList $en.RequestList $en.ActorList $en.gridExit
    Write-Check 'PASS all three table names and exit hints in both built-in languages'
    Invoke-TestControl $ProcessId language 2
    $null=Wait-Panel {$args[0].gui.language -eq 'fr-ca'}
    $option=Get-LabOption (Get-TestControl $ProcessId language)
    Write-Check "SELECTED language=$option"
    Assert-Panel ($option -ceq 'Français (Canada)' -and (Get-TestControl $ProcessId settings).Current.Name -ceq 'Préférences') 'Wrong language menu'
    $combo=(Get-TestControl $ProcessId language).Current
    $list=[PanelFixture]::DropDown($combo.NativeWindowHandle,$ProcessId,$true)
    try {
        $rect=[int[]]::new(4)
        Assert-Panel ([PanelFixture]::GetWindowRect($list,$rect) -and $rect[2]-$rect[0] -gt $combo.BoundingRectangle.Width) 'Language list too narrow'
        Save-TestFrame $ProcessId LanguageMenu $list
        Write-Check "PASS adaptive language menu $($rect[2]-$rect[0]) px, field $($combo.BoundingRectangle.Width) px"
    } finally {[void][PanelFixture]::DropDown($combo.NativeWindowHandle,$ProcessId,$false)}
    Check-Names 'Sessions de fenêtre' $en.RequestList $en.ActorList 'Ctrl+Shift+Tab'
    Show-LabPage settings
    Invoke-TestControl $ProcessId 'group.general'
    Invoke-TestControl $ProcessId setting.gui.language 2
    $null=Wait-Panel {(Get-TestControl $ProcessId saveSettings).Current.IsEnabled}
    $option=Get-LabOption (Get-TestControl $ProcessId setting.gui.language)
    Assert-Panel ($option -ceq 'Français (Canada)') 'Settings language list disagrees'
    Invoke-TestControl $ProcessId saveSettings
    $null=Wait-Panel {(Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json).gui.language -ceq 'fr-ca'}
    Save-TestFrame $ProcessId LanguageSettings
    Write-Check 'PASS split pack, menu label, English fallback for absent and empty values, and saved language code'

    # Omit an English key in this private output directory only and verify a fresh process.
    $en.Remove('RequestList')
    [IO.File]::WriteAllText((Join-Path $packs 'En.json'),($en|ConvertTo-Json -Depth 5))
    Show-LabPage runtime
    Invoke-TestControl $ProcessId restartPanel
    $new=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -ne $ProcessId}
    Assert-Panel ($new.instance -eq $initial.instance -and $new.gui.language -eq 'fr-ca') 'Lost preference on panel restart'
    $ProcessId=$new.gui.pid
    [PanelFixture]::Size((Get-TestMain $ProcessId),$ProcessId,940,690)
    Check-Names 'Sessions de fenêtre' 'RequestList' $en.ActorList 'Ctrl+Shift+Tab'
    Save-TestFrame $ProcessId LanguageNarrow
    Write-Check 'PASS new panel retains the chosen pack and displays the field name when English is absent'
}

function Test-LabEditorSettings {
    $before=[IO.File]::ReadAllText($settingsFile)
    Show-LabPage settings
    (Get-Editor $ProcessId idleSeconds).SetValue('0')
    Assert-Panel (!(Get-TestControl $ProcessId applySettings).Current.IsEnabled) 'Accepted an invalid lifetime'
    Invoke-TestControl $ProcessId tab.approvals
    Invoke-TestControl $ProcessId group.elevation
    $limit='elevation.grant.maxSeconds'
    (Get-Editor $ProcessId $limit).SetValue('60')
    Assert-Panel ((Get-TestControl $ProcessId tab.approvals).Current.Name.Contains('最长授权时长') -and
        !(Get-TestControl $ProcessId saveSettings).Current.IsEnabled) 'Failed to detect grant duration conflict'
    Invoke-TestControl $ProcessId group.elevation
    foreach ($pair in @(@('general','idleSeconds','0'),@('approvals',$limit,'60'))) {
        Invoke-TestControl $ProcessId ('tab.'+$pair[0])
        $id='setting.'+$pair[1]
        $null=Wait-Panel {(Get-TestControl $ProcessId $id).Current.HasKeyboardFocus} 5
        $node=(Get-TestControl $ProcessId $id).Current
        $box=(Get-TestControl $ProcessId SettingsGroups).Current.BoundingRectangle
        Assert-Panel (!$node.IsOffscreen -and $node.BoundingRectangle.Top -ge $box.Top -and
            $node.BoundingRectangle.Bottom -le $box.Bottom -and (Get-Editor $ProcessId $pair[1]).Current.Value -ceq $pair[2]) "Not visible: $id"
    }
    Save-TestFrame $ProcessId Validation
    Write-Check 'PASS two invalid drafts, tab errors, reopened group, focused editor in viewport'
    (Get-Editor $ProcessId $limit).SetValue('86400')
    Invoke-TestControl $ProcessId group.elevation
    Invoke-TestControl $ProcessId group.review
    $dialog=Open-LabDialog setting.operationRules editRulesDialog
    $table=Get-LabElement $dialog RuleTable
    Assert-Panel ((Get-LabCellValue (Get-LabCell $table 0 0)).EndsWith('windows')) 'Wrong action row'
    $cell=Get-LabCell $table 0 1
    $raw=$cell.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $raw.SetValue('人工审核')
    Assert-Panel ((Get-LabCellValue $cell) -ceq '人工审核') 'UIA caption did not select the matching ID'
    $raw.SetValue('invalid-mode')
    Assert-Panel ((Get-LabCellValue $cell) -ceq '人工审核') 'Bad label replaced a valid mode'
    $raw.SetValue('继承')
    Assert-Panel ((Get-LabCellValue $cell) -ceq '继承') 'Unable to return to inherited policy'
    Write-Check 'PASS accessible value accepts localized caption and rejects unknown mode without a prompt'
    # Choose the localized item again using the normal in-place editor.
    $grid=$table.Current.NativeWindowHandle
    $table.SetFocus()
    [PanelFixture]::Navigation($grid,$ProcessId,9)
    $null=Wait-Panel {[PanelFixture]::ActiveEditor($grid,$ProcessId) -ne 0} 5
    $editor=[PanelFixture]::ActiveEditor($grid,$ProcessId)
    Assert-Panel ([PanelFixture]::ControlText($editor,$ProcessId) -ceq '继承') 'Wrong rule editor'
    foreach ($step in 1..4) {[PanelFixture]::Navigation($editor,$ProcessId,40)}
    $null=Wait-Panel {[PanelFixture]::ControlText($editor,$ProcessId) -ceq '人工审核'} 5
    [PanelFixture]::Navigation($editor,$ProcessId,9)
    $null=Wait-Panel {(Get-LabCellValue $cell) -ceq '人工审核'} 5
    Write-Check "RULE selected=$(Get-LabCellValue $cell)"
    Assert-Panel ((Get-LabCellValue $cell) -ceq '人工审核') 'Rule selection failed'
    Submit-LabDialog $dialog
    function Open-RulePreview([string]$Button,[string]$BeforeMode) {
        $dialog=Open-LabDialog $Button rulePreviewDialog
        $effect=(Get-LabElement $dialog RuleEffect).Current.Name
        $rows=@(Get-LabLines $dialog RuleImpact)
        Write-Check "PREVIEW $Button $effect $($rows -join ', ')"
        Assert-Panel ($rows.Count -eq 1 -and $rows[0].Contains('windows') -and
            $rows[0].Contains("$BeforeMode → 人工审核") -and (Get-LabElement $dialog Cancel).Current.HasKeyboardFocus) 'Wrong approval diff or unsafe focus'
        return $dialog
    }
    $dialog=Open-RulePreview applySettings '继承'
    Save-TestFrame $ProcessId RulePreview $dialog.Current.NativeWindowHandle
    Close-LabDialog $dialog
    Assert-Panel ((Get-TestControl $ProcessId applySettings).Current.IsEnabled -and
        [IO.File]::ReadAllText($settingsFile) -ceq $before) 'Cancelled rule edit took effect'
    $dialog=Open-RulePreview applySettings '继承'
    Submit-LabDialog $dialog
    $null=Wait-Panel {!(Get-TestControl $ProcessId applySettings).Current.IsEnabled -and
        (Get-TestControl $ProcessId saveSettings).Current.IsEnabled}
    Assert-Panel ([IO.File]::ReadAllText($settingsFile) -ceq $before) 'Rule Apply saved a draft'
    $dialog=Open-RulePreview saveSettings '继承'
    Assert-Panel ((Get-LabElement $dialog RuleEffect).Current.Name.Contains('本次运行不变')) 'Wrong save effect'
    Submit-LabDialog $dialog
    $null=Wait-Panel {(Get-Content -Raw -LiteralPath $settingsFile | ConvertFrom-Json).operationRules.windows -eq 'dialog'}
    Invoke-TestControl $ProcessId tab.general
    Assert-Panel ((Get-Editor $ProcessId idleSeconds).Current.Value -eq '0' -and
        (Get-Content -Raw -LiteralPath $settingsFile | ConvertFrom-Json).idleSeconds -eq 300) 'Cross-tab edit leaked'
    Write-Check 'PASS one-rule before/after, cancel, runtime-only apply and separate save, untouched draft on another page'
}

function Test-LabGrantEdits {
    Show-LabPage permissions
    $first=Grant-LabProfile $a
    $read=& $cu settings read @a -Setting $key
    Assert-Panel ($read.permitted -notcontains "apply.$key") 'Unexpected grant'
    function Edit-LabGrant([int]$Index) {
        $before=& $cu status @a
        $dialog=Open-LabDialog grant adjustGrantDialog
        Assert-Panel ((Get-LabElement $dialog ActorName).Current.Name.EndsWith($first.id)) 'Wrong edit target'
        $table=Get-LabElement $dialog GrantTable
        $cell=(Get-LabCell $table 0 3).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        Assert-Panel ($cell.Current.IsReadOnly) 'Retained deadline editable'
        [PanelFixture]::Select((Get-LabElement $dialog profileChoice).Current.NativeWindowHandle,$Index,$ProcessId)
        if ($Index -eq 1) {Save-TestFrame $ProcessId Adjust $dialog.Current.NativeWindowHandle}
        Submit-LabDialog $dialog
        $next=& $cu status @a
        Assert-Panel ($next.id -ceq $first.id -and $next.assignmentVersion -eq $before.assignmentVersion+1) 'Non-atomic adjustment'
        return $next
    }
    $added=Edit-LabGrant 1
    $read=& $cu settings read @a -Setting $key
    Assert-Panel ($read.permitted -contains "apply.$key" -and $read.permitted -contains "save.$key") 'Newly selected rights missing'
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @a}
    $detail=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting 'desktop.library'}
    Assert-Panel (!($detail | ConvertTo-Json -Depth 8 | Select-String -SimpleMatch -Pattern '"current"','"saved"','"default"')) 'Rejected read disclosed a setting'
    $null=& $cu assist settings @a -Setting $key
    $null=Wait-Panel {$args[0].gui.page -eq 'settings' -and (Get-TestControl $ProcessId "setting.$key").Current.HasKeyboardFocus}
    (Get-Editor $ProcessId $key).SetValue('81')
    Show-LabPage permissions
    $last=Edit-LabGrant 2
    Assert-Panel ($last.accessUntil -eq $first.accessUntil -and $last.accessUntil -gt 0) 'Retained grant was extended'
    $null=Assert-LabError 'ASSIST_DENIED' {& $cu assist settings @a -Setting $key}
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings apply @a -Version $read.version -Changes @{$key=82}}
    Assert-Panel ((& $cu settings read @a -Setting $key).fields[0].current -eq '64') 'User draft applied'
    Show-LabPage settings
    Assert-Panel ((Get-Editor $ProcessId $key).Current.Value -eq '81') 'User draft lost on takeover'
    Write-Check "PASS grant $($first.assignmentVersion) -> $($added.assignmentVersion) -> $($last.assignmentVersion), exact old deadline, assistant lost access, user draft preserved"
    Show-LabPage permissions
    $dialog=Open-LabDialog unassign unassignDialog
    Assert-Panel ((Get-LabElement $dialog Cancel).Current.HasKeyboardFocus) 'Unsafe revoke focus'
    Submit-LabDialog $dialog
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting $key}
    Assert-Panel ((& $cu status @a).accessUntil -eq 0) 'Residual grant'
    Write-Check 'PASS full revocation from the test panel'
}

function Test-LabGroupEditor {
    $original=[IO.File]::ReadAllText($groupsFile)
    Show-LabPage permissions
    $first=Grant-LabProfile $a
    Show-LabPage settings
    Invoke-TestControl $ProcessId tab.groups
    Invoke-TestControl $ProcessId initialProfile 5
    Assert-Panel ((Get-LabOption (Get-TestControl $ProcessId initialProfile)) -ceq 'Test operator') 'Wrong initial profile'
    Invoke-TestControl $ProcessId GroupsTab
    $dialog=Open-LabDialog deleteGroup deleteGroupDialog
    $links=@(Get-LabLines $dialog RemovalImpact) -join ' / '
    Write-Check "REMOVAL $links"
    Assert-Panel ($links.Contains('Audit') -and $links.Contains('Editor') -and
        $links.Contains($first.id.Substring(0,8)) -and (Get-LabElement $dialog Cancel).Current.HasKeyboardFocus) 'Deletion impact incomplete'
    Close-LabDialog $dialog
    $dialog=Open-LabDialog recommendations recommendationsDialog
    $pick=Get-LabElement $dialog suggest.inspect
    [PanelFixture]::Select($pick.Current.NativeWindowHandle,4,$ProcessId)
    Assert-Panel ((Get-LabOption $pick) -ceq 'Observe') 'Recommendation did not use custom group'
    Submit-LabDialog $dialog
    $beforeTable=(Get-TestControl $ProcessId GroupTable).Current.NativeWindowHandle
    $dialog=Open-LabDialog batchPending batchPendingDialog
    $table=Get-LabElement $dialog PendingTable
    $grid=$table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $count=$grid.Current.RowCount
    Assert-Panel ($count -gt 50 -and !(Get-LabElement $dialog Confirm).Current.IsEnabled) 'Expected more than fifty unselected items'
    # Wait for the dialog's Shown handler to finish focusing Cancel before navigating.
    $cancel=Get-LabElement $dialog Cancel
    $null=Wait-Panel {$cancel.Current.HasKeyboardFocus} 5
    $all=Get-LabElement $dialog selectAll
    # Confirm is disabled. Real tab order must reach Select all, without a UIA focus jump.
    [PanelFixture]::Navigation($cancel.Current.NativeWindowHandle,$ProcessId,9)
    $null=Wait-Panel {$all.Current.HasKeyboardFocus} 5
    Assert-Panel ([PanelFixture]::FocusWithin($all.Current.NativeWindowHandle,$ProcessId)) 'Select all lacks native focus'
    [PanelFixture]::Navigation($all.Current.NativeWindowHandle,$ProcessId,32)
    $null=Wait-Panel {(Get-LabElement $dialog Confirm).Current.IsEnabled} 5
    $sample=Get-LabCellValue (Get-LabCell $table 1 2)
    $recipients=Get-LabCellValue (Get-LabCell $table 1 3)
    Write-Check "BATCH rows=$count first recommendation=$sample recipients=$recipients"
    Assert-Panel ($sample -ceq 'Observe' -and $recipients -eq '1') 'Recommended change impact incorrect'
    Save-TestFrame $ProcessId Batch $dialog.Current.NativeWindowHandle
    $watch=[Diagnostics.Stopwatch]::StartNew()
    Submit-LabDialog $dialog
    $hidden=$watch.ElapsedMilliseconds
    # WinForms can still be releasing the old UIA providers after hiding a
    # modal. Do not submit the next action until the parent has the new draft.
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($beforeTable)} 120
    $summary=(Get-TestControl $ProcessId GroupDescription).Current.Name
    Write-Check "BATCH hidden after ${hidden}ms, refreshed after $($watch.ElapsedMilliseconds)ms summary=$summary"
    Assert-Panel ($summary -match '待分配\s+(\d+)' -and [int]$Matches[1] -lt $count) 'Batch did not reach parent'
    Save-TestFrame $ProcessId Assigned
    $dialog=Open-LabDialog saveSettings previewGroupsDialog
    $opt=Get-LabElement $dialog ('expand.'+$first.id)
    Assert-Panel ($opt.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'Off') 'Expansion preselected'
    $lines=@(Get-LabLines $dialog GroupImpact)
    Assert-Panel ($lines.Count -gt 50 -and ($lines -match 'Test operator') -and ($lines -match '0 → 2')) 'Incomplete migration or assignment preview'
    Save-TestFrame $ProcessId GroupPreview $dialog.Current.NativeWindowHandle
    Close-LabDialog $dialog
    Assert-Panel ([IO.File]::ReadAllText($groupsFile) -ceq $original) 'Cancelled group preview modified the file'
    Write-Check "PASS deletion links, Tab from Cancel and Space on Select all, $count pending, $($lines.Count) preview rows, no automatic expansion"

    # Deny creation of staging files only in the disposable Config directory.
    # No inherited rules or user directories are changed. Restore before retrying.
    $dir=Get-Item -LiteralPath (Split-Path $groupsFile -Parent)
    Assert-Panel ($dir.FullName -eq [IO.Path]::GetFullPath((Join-Path $test 'Config')) -and
        $dir.Parent.Name -match '^[0-9a-f]{32}$' -and $dir.Parent.Parent.FullName -eq
        [IO.Path]::GetFullPath((Join-Path $root 'Results/DesktopTests')) -and
        !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Not a private Config directory'
    $current=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule=[Security.AccessControl.FileSystemAccessRule]::new($current,'CreateFiles','Deny')
    $acl=Get-Acl -LiteralPath $dir.FullName
    Assert-Panel (!@($acl.Access | Where-Object {!$_.IsInherited -and $_.AccessControlType -eq 'Deny'}).Count) 'Unexpected existing test ACL'
    $feedback=Get-TestControl $ProcessId Feedback
    $acl.AddAccessRule($rule)
    try {
        Set-Acl -LiteralPath $dir.FullName -AclObject $acl
        $dialog=Open-LabDialog saveSettings previewGroupsDialog
        Submit-LabDialog $dialog
        $null=Wait-Panel {$feedback.Current.Name -like '操作失败*'} 90
        Write-Check "REJECTED $($feedback.Current.Name)"
        Assert-Panel ([IO.File]::ReadAllText($groupsFile) -ceq $original -and
            (Get-TestControl $ProcessId saveSettings).Current.IsEnabled -and
            (& $cu status @a).assignmentVersion -eq $first.assignmentVersion) 'Failed write lost the draft, altered disk or changed permissions'
    } finally {
        $acl=Get-Acl -LiteralPath $dir.FullName
        $acl.RemoveAccessRuleSpecific($rule)
        Set-Acl -LiteralPath $dir.FullName -AclObject $acl
    }
    $dialog=Open-LabDialog saveSettings previewGroupsDialog
    Submit-LabDialog $dialog
    $null=Wait-Panel {(Get-Content -LiteralPath $groupsFile -Raw|ConvertFrom-Json).revision -eq 2} 90
    $doc=Get-Content -LiteralPath $groupsFile -Raw|ConvertFrom-Json
    Assert-Panel ($doc.initialProfile -ceq 'lab' -and $doc.catalogVersion -eq 2 -and
        ($doc.groups | Where-Object id -eq observe).members -contains 'read.gui.language' -and
        $doc.suggestions[0].group -ceq 'observe' -and !(Get-ChildItem -LiteralPath $dir.FullName -Filter '*.tmp')) 'Incorrect committed groups'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @a -Setting 'gui.language'}
    Assert-Panel ((& $cu settings read @a -Setting $key).fields[0].current -eq '64') 'Existing scope lost'
    Write-Check 'PASS no directory write -> no change, draft retained, permission restored, retry commits one revision and no extra grants'

    $old=Get-TestPanel $ProcessId
    $null=& $cu stop -Owner lab -Now
    $null=Wait-Panel {!$args[0].online}
    Assert-Panel ($old.WaitForExit(15000)) 'Old panel still running'
    $null=& $cu start -Owner lab -Gui window -Name 'Reload test'
    $new=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
    Assert-Panel ($new.simulated -and !$new.brokerOnline -and $new.instance -ne $initial.instance -and
        $new.gui.pid -ne $ProcessId -and $new.sessions -eq 0 -and $new.access -match 'Runtime') 'Not a fresh Manager'
    $ProcessId=$new.gui.pid
    $null=Get-TestPanel $ProcessId
    $read=& $cu settings read -Owner lab -Setting gui.language
    Assert-Panel ($read.fields[0].current -ceq 'zh') 'Custom initial profile not active'
    Show-LabPage settings
    Invoke-TestControl $ProcessId tab.groups
    Assert-Panel ((Get-LabOption (Get-TestControl $ProcessId initialProfile)) -ceq 'Test operator' -and
        !(Get-TestControl $ProcessId saveSettings).Current.IsEnabled) 'Committed selection lost on restart'
    Write-Check 'PASS new process loads the new catalog once and applies the custom startup profile'
}

# A human uses Tab, Space and Esc. Observe the simulated dialog only, never inject keys.
function Test-LabBatchKeyboard {
    $before=[IO.File]::ReadAllText($groupsFile)
    Show-LabPage settings
    Invoke-TestControl $ProcessId tab.groups
    Invoke-TestControl $ProcessId GroupsTab
    $summary=(Get-TestControl $ProcessId GroupDescription).Current.Name
    $wasEnabled=(Get-TestControl $ProcessId saveSettings).Current.IsEnabled
    $dialog=Open-LabDialog batchPending batchPendingDialog
    $window=$dialog.Current.NativeWindowHandle
    $cancel=Get-LabElement $dialog Cancel
    $all=Get-LabElement $dialog selectAll
    $confirm=Get-LabElement $dialog Confirm
    $grid=(Get-LabElement $dialog PendingTable).GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    $count=$grid.Current.RowCount
    $toggle=[System.Windows.Automation.TogglePattern]::Pattern
    $allState=$all.GetCurrentPattern($toggle)
    Assert-Panel ($count -gt 50 -and !$confirm.Current.IsEnabled -and $allState.Current.ToggleState -eq 'Off') 'Initial batch selection is not empty'
    $null=Wait-Panel {$cancel.Current.HasKeyboardFocus} 8
    Write-Check "READY batch rows=$count cancel focused. Tab to Select all, Space once, wait for verification."
    $deadline=[Environment]::TickCount64+180000
    $focused=$false
    do {
        Assert-Panel ([PanelFixture]::IsWindowVisible($window)) 'Batch dialog closed before selection'
        if (!$focused -and $all.Current.HasKeyboardFocus -and [PanelFixture]::FocusWithin($all.Current.NativeWindowHandle,$ProcessId)) {
            $focused=$true
            Write-Check 'OBSERVED Select all has native and UIA focus'
        }
        if ($focused -and $allState.Current.ToggleState -eq 'On' -and $confirm.Current.IsEnabled) {break}
        if ([Environment]::TickCount64 -ge $deadline) {throw 'Timeout waiting for keyboard selection'}
        Start-Sleep -Milliseconds 100
    } while ($true)
    $selected=0
    for($i=0;$i -lt $count;$i++){
        if($grid.GetItem($i,0).GetCurrentPattern($toggle).Current.ToggleState -eq 'On'){$selected++}
    }
    Assert-Panel ($selected -eq $count) "Select all checked $selected/$count"
    Write-Check "PASS selected $selected/$count, confirm enabled. READY press Escape without submitting."
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($window)} 160
    $null=Wait-Panel {[PanelFixture]::IsWindowEnabled((Get-TestMain $ProcessId))} 12
    Assert-Panel ((Get-TestControl $ProcessId GroupDescription).Current.Name -ceq $summary -and
        (Get-TestControl $ProcessId saveSettings).Current.IsEnabled -eq $wasEnabled -and
        [IO.File]::ReadAllText($groupsFile) -ceq $before) 'Dismissal changed batch draft or file'
    Write-Check 'PASS dismissed, original summary, unchanged save state, unchanged group configuration'
}

# Observe only the fixture's dialog. A current cell may claim focus when Cancel owns it.
function Test-LabGrantReading([switch]$Manual) {
    Show-LabPage permissions
    $target=Select-LabActor $a
    Assert-Panel ($target.access -eq 'None') 'Expected an unprivileged target'
    $dialog=Open-LabDialog grant grantDialog
    $window=$dialog.Current.NativeWindowHandle
    $cancel=Get-LabElement $dialog Cancel
    $table=Get-LabElement $dialog GrantTable
    $handle=$table.Current.NativeWindowHandle
    $cells=foreach($i in 0..4) {Get-LabCell $table 0 $i}
    $null=Wait-Panel {$cancel.Current.HasKeyboardFocus -and [PanelFixture]::FocusWithin($cancel.Current.NativeWindowHandle,$ProcessId)} 10
    Write-Check "BASELINE nativeCancel=True cell0Focus=$($cells[0].Current.HasKeyboardFocus) nativeGrid=$([PanelFixture]::FocusWithin($handle,$ProcessId))"
    Save-TestFrame $ProcessId GrantReading $window
    $buttons=@{}
    foreach ($key in 'Cancel','Confirm','profileChoice','chooseGroups','copyScope') {
        $buttons[$key]=(Get-LabElement $dialog $key).Current.NativeWindowHandle
    }
    if ($Manual) {
        Write-Check 'READY use Shift+Tab from Cancel, arrow keys and escape. No focus set by script.'
    } else {
        Write-Check 'READY start Narrator. The script will focus the grant table once.'
        $null=Wait-Panel {[bool](Get-Process -Name Narrator -ErrorAction SilentlyContinue)} 180
        Start-Sleep -Seconds 3
        [PanelFixture]::Check($window,$ProcessId)
        Assert-Panel ([PanelFixture]::IsWindowVisible($window)) 'Dialog disappeared before focus'
        $table.SetFocus()
    }
    $end=[Environment]::TickCount64+240000
    $seen=[Collections.Generic.HashSet[int]]::new()
    $prev='start'
    while ([PanelFixture]::IsWindowVisible($window)) {
        if ([Environment]::TickCount64 -gt $end) {throw 'Timeout waiting for dismissal'}
        try {
            $state='outside grid'
            if ([PanelFixture]::FocusWithin($handle,$ProcessId)) {
                $state='in grid, other cell'
                for($col=0;$col -lt $cells.Count;$col++) {
                    if ($cells[$col].Current.HasKeyboardFocus) {
                        $state="in grid, row=1 col=$($col+1) name=$($cells[$col].Current.Name)"
                        if ([PanelFixture]::FocusWithin($handle,$ProcessId)) {[void]$seen.Add($col)}
                        break
                    }
                }
            } elseif ($Manual) {
                foreach ($key in $buttons.Keys) {
                    if ($buttons[$key] -and [PanelFixture]::FocusWithin($buttons[$key],$ProcessId)) {
                        $state="control=$key"
                        break
                    }
                }
            }
            if ($state -ne $prev) {Write-Check "FOCUS $state"; $prev=$state}
        } catch {
            if ([PanelFixture]::IsWindowVisible($window)){throw}
        }
        Start-Sleep -Milliseconds 130
    }
    $null=Wait-Panel {[PanelFixture]::IsWindowEnabled((Get-TestMain $ProcessId))} 10
    $after=& $cu status @a
    Assert-Panel ($target.id -eq $after.id -and $after.assignmentVersion -eq $target.assignmentVersion -and $after.access -eq 'None') 'Unexpected grant'
    Write-Check "PASS dismissed without grant. Observed first-row columns=$($seen.Count)/5. Verify actual speech separately."
}

# Compare physical bounds before fitting the test window, then check a real modal per display.
function Test-LabDialogDpi {
    Add-Type -AssemblyName System.Windows.Forms
    $main=Get-TestMain $ProcessId
    $old=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
    try {
        $start=[Windows.Forms.Screen]::FromHandle($main)
        $other=[Windows.Forms.Screen]::AllScreens | Where-Object DeviceName -ne $start.DeviceName | Select-Object -First 1
        Assert-Panel ($null -ne $other) 'Need two monitors'
        $dpis=[Collections.Generic.HashSet[int]]::new()
        Show-LabPage permissions
        foreach ($monitor in $other,$start) {
            $area=$monitor.WorkingArea
            [PanelFixture]::MovePanel($main,$ProcessId,($area.Left+8),($area.Top+8))
            Start-Sleep -Milliseconds 870
            $dpi=[PanelFixture]::Dpi($main,$ProcessId)
            $rect=[int[]]::new(4)
            Assert-Panel ($dpi -gt 0 -and [PanelFixture]::GetWindowRect($main,$rect)) 'Missing panel bounds'
            $fits=$area.Contains([Drawing.Rectangle]::FromLTRB($rect[0],$rect[1],$rect[2],$rect[3]))
            Write-Check "PANEL dpi=$dpi rect=$($rect -join ',') workingArea=$area fits=$fits"
            [void]$dpis.Add($dpi)
            $w=[Math]::Min(1080,[int][Math]::Floor(($area.Width-16)*96/$dpi))
            $h=[Math]::Min(730,[int][Math]::Floor(($area.Height-16)*96/$dpi))
            Assert-Panel ($w -ge 940 -and $h -ge 690) 'Insufficient working area'
            [PanelFixture]::Size($main,$ProcessId,$w,$h)
            Start-Sleep -Milliseconds 300
            $target=Select-LabActor $a
            Assert-Panel ($target.access -eq 'None') 'Unexpected initial grant'
            $dialog=Open-LabDialog grant grantDialog
            $window=$dialog.Current.NativeWindowHandle
            $bounds=$dialog.Current.BoundingRectangle
            $actual=[PanelFixture]::Dpi($window,$ProcessId)
            $cancel=Get-LabElement $dialog Cancel
            $null=Wait-Panel {[PanelFixture]::FocusWithin($cancel.Current.NativeWindowHandle,$ProcessId)} 8
            Save-TestFrame $ProcessId "Modal$dpi" $window
            Assert-Panel ($actual -eq $dpi -and $bounds.Left -ge $area.Left -and $bounds.Top -ge $area.Top -and
                $bounds.Right -le $area.Right -and $bounds.Bottom -le $area.Bottom) "Modal dpi=$actual rect=$bounds not inside $area"
            foreach ($key in 'Cancel','Confirm','profileChoice','GrantTable','chooseGroups','copyScope','ActorName') {
                $node=Get-LabElement $dialog $key
                $info=$node.Current
                Assert-Panel ($info.Name -and !$info.IsOffscreen -and !$info.BoundingRectangle.IsEmpty -and
                    $bounds.Contains($info.BoundingRectangle)) "Clipped or unnamed $key at $dpi"
            }
            $grid=(Get-LabElement $dialog GrantTable).GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
            $rowH=$grid.GetItem(0,1).Current.BoundingRectangle.Height
            Write-Check "DIALOG dpi=$actual bounds=$bounds rowHeight=$rowH rows=$($grid.Current.RowCount)"
            Assert-Panel ($grid.Current.ColumnCount -eq 5 -and [Math]::Abs($rowH-35*$dpi/96) -le 2) 'Unexpected grant grid scale'
            Close-LabDialog $dialog
            $after=& $cu status @a
            Assert-Panel ($after.id -eq $target.id -and $after.assignmentVersion -eq $target.assignmentVersion -and
                $after.access -eq 'None' -and $after.gui.tray) 'Changed privileges or missing tray state'
            Write-Check "PASS grant modal at $dpi, controls, focus, no assignment, tray reported by Manager"
        }
        Assert-Panel ($dpis.Count -eq 2) 'Mixed DPI requires different monitor scales'
    } finally { [void][PanelFixture]::SetThreadDpiAwarenessContext($old) }
}
