# Isolated, simulated test. Guided mode locates dialogs only. The user grants and revokes.
if (!$CheckReading -or $Library -or !$initial.simulated) {throw 'Use Test-Panel.ps1 -CheckReading'}

function Test-PanelReading([int]$ProcessId) {
    $main=Get-TestMain $ProcessId
    $owner=@{Owner='lab';Context='main'}
    $peer=@{Owner='second';Context='notes'}
    $one=& $cu status @owner
    $two=& $cu status @peer
    Assert-Panel ($one.access -eq 'None' -and $two.access -eq 'None' -and
        $one.assignmentVersion -eq 0 -and $two.assignmentVersion -eq 0 -and
        $one.name -eq $two.name -and $one.id -ne $two.id) 'Unexpected initial identities or automatic grants'
    $check='desktop.cacheMiB'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @peer -Setting $check}
    if ($GuideReading) {
        $labId=$one.id
        Write-Check 'READY start Narrator, guided dialog navigation, user confirms'
        $null=Wait-Panel {[bool](Get-Process -Name Narrator -ErrorAction SilentlyContinue)} 160
        Start-Sleep -Seconds 4
        Invoke-TestControl $ProcessId permissions
    } else {
        Write-Check "READY first=$($one.id.Substring(0,8)) second=$($two.id.Substring(0,8)) no automatic grants; start Narrator, Alt+2, choose second by ID"
    }
    $null=Wait-Panel {$args[0].gui.pid -eq $ProcessId -and $args[0].gui.page -eq 'permissions'} 300
    $table=Get-TestControl $ProcessId ActorList
    $hint=Get-TestControl $ProcessId GrantHint
    Assert-Panel ($table.Current.Name -and $table.Current.Name -ne 'ActorList' -and $hint.Current.Name.Contains('Ctrl+Shift+Tab')) 'No accessible name or keyboard hint'
    Write-Check "OBSERVED list=$($table.Current.Name) hint=$($hint.Current.Name)"
    function Wait-ReadingDialog([string]$Expected) {
        $deadline=[Environment]::TickCount64+300000
        do {
            $handle=[PanelFixture]::GetLastActivePopup($main)
            if($handle -ne $main -and $handle -ne [IntPtr]::Zero) {
                [PanelFixture]::Check($handle,$ProcessId)
                $modal=[System.Windows.Automation.AutomationElement]::FromHandle($handle)
                if($modal.Current.AutomationId -eq $Expected) { return $modal }
            }
            Start-Sleep -Milliseconds 140
        } while ([Environment]::TickCount64 -lt $deadline)
        throw "Timeout waiting for $Expected"
    }
    function Write-ReadingStatus($Window) {
        $cancel=Get-LabElement $Window Cancel
        $confirm=Get-LabElement $Window Confirm
        $reader=[bool](Get-Process -Name Narrator -ErrorAction SilentlyContinue)
        Write-Check "OBSERVED dialog=$($Window.Current.Name) cancelFocus=$($cancel.Current.HasKeyboardFocus) confirm=$($confirm.Current.Name) narrator=$reader"
    }
    function Open-ReadingDialog([string]$Button,[string]$Id) {
        $table.SetFocus()
        $target=Select-LabActor $peer
        Assert-Panel ($target.id -eq $two.id) 'Wrong simulated subject'
        $buttonNode=Get-TestControl $ProcessId $Button
        $buttonNode.SetFocus()
        Start-Sleep -Milliseconds 700
        $null=Open-LabDialog $Button $Id
    }
    if ($GuideReading) {Open-ReadingDialog grant grantDialog}
    do {
        $form=Wait-ReadingDialog 'grantDialog'
        $actor=Get-LabElement $form ActorName
        if($actor.Current.Name.EndsWith($two.id)) { break }
        Write-Check 'WRONG_TARGET cancel via Escape and select second by short ID'
        $w=$form.Current.NativeWindowHandle
        $null=Wait-Panel {![PanelFixture]::IsWindowVisible($w)} 120
    } while ($true)
    Write-ReadingStatus $form
    foreach ($key in 'profileChoice','GrantTable','chooseGroups') {
        $item=Get-LabElement $form $key
        Assert-Panel ($item.Current.Name -and !$item.Current.IsOffscreen) "Missing $key"
    }
    Write-Check 'READY correct target, listen to Audit, then confirm that profile'
    $null=Wait-Panel {(& $cu status @peer).assignmentVersion -gt 0} 300
    $now=& $cu status @peer
    $fields=& $cu settings read @peer
    Assert-Panel ($now.id -eq $two.id -and $now.assignmentVersion -eq 1 -and
        $now.access -match 'Read' -and $now.access -match 'Gui' -and $now.access -notmatch 'Runtime|Stop|Resume|Sessions|Review' -and
        $fields.fields.Count -eq 1 -and $fields.fields[0].key -eq $check -and
        (& $cu status @owner).assignmentVersion -eq 0) 'Unexpected target, rights or accessible setting'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @owner -Setting $check}
    Write-Check 'PASS second granted only Audit, read allowed, first remains denied'
    if ($GuideReading) {
        Start-Sleep -Seconds 2
        Open-ReadingDialog unassign unassignDialog
    } else {Write-Check 'READY use keyboard to revoke on the same row'}
    $revoke=Wait-ReadingDialog 'unassignDialog'
    Write-ReadingStatus $revoke
    Write-Check 'READY listen to revocation prompt and confirm'
    $null=Wait-Panel {(& $cu status @peer).assignmentVersion -gt $now.assignmentVersion} 240
    $end=& $cu status @peer
    Write-Check "OBSERVED access=$($end.access) expiry=$($end.accessUntil) versions=$($two.assignmentVersion) -> $($now.assignmentVersion) -> $($end.assignmentVersion)"
    Assert-Panel ($end.id -eq $two.id -and $end.assignmentVersion -gt $now.assignmentVersion -and
        $end.access -eq 'None' -and $end.accessUntil -eq 0 -and
        (& $cu status @owner).assignmentVersion -eq 0) 'Invalid final rights'
    $null=Assert-LabError 'SETTING_DENIED' {& $cu settings read @peer -Setting $check}
    $null=Assert-LabError 'GUI_DENIED' {& $cu gui view @peer}
    Write-Check 'PASS assigned then revoked by user, field and GUI denied again'
    Write-Check 'READY stop Narrator if started for this test; report hearing separately'
    $limit=[Environment]::TickCount64+90000
    while ((Get-Process -Name Narrator -ErrorAction SilentlyContinue) -and [Environment]::TickCount64 -lt $limit) {
        Start-Sleep -Milliseconds 500
    }
}
