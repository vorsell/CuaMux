# Test-Panel.ps1 -Editors Timing (cancel only) or TimingBatch / TimingBatchPlain (draft only).
# Target only the fixture's temporary, muted panel.
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference='Stop'
if ($Editors -notin 'Timing','TimingBatch','TimingBatchPlain' -or $Library -or !$ready.simulated -or $ready.brokerOnline -or
    $ready.instance -ne $initial.instance -or $ready.gui.pid -ne $ProcessId) {throw 'Expected an isolated mock panel'}
$proc=Get-TestPanel $ProcessId
$main=[PanelFixture]::MainFrame($ProcessId)
$strings=Get-Content -Raw -LiteralPath (Join-Path $packs 'Zh.json') | ConvertFrom-Json -AsHashtable
$original=[IO.File]::ReadAllText($groupsFile)
$csv=Join-Path $test 'PanelTiming.csv'
# Keep the baseline free of UI Automation calls, including the usual Get-TestMain.
if (!('PanelMeter' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class PanelMeter {
    delegate bool Visitor(IntPtr h,IntPtr state);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr h,Visitor visit,IntPtr state);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int length);
    [DllImport("user32")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out int id);
    [DllImport("user32")] static extern int GetWindowLongW(IntPtr h,int key);
    [DllImport("user32")] static extern int SetWindowLongW(IntPtr h,int key,int style);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern IntPtr SendMessageTimeoutW(IntPtr h,int m,IntPtr w,IntPtr l,int flags,int ms,out IntPtr value);
    public static bool Owned(IntPtr h,int pid)=>GetWindowThreadProcessId(h,out int id)!=0 && id==pid;
    public static string ClassOf(IntPtr h) {
        var name=new StringBuilder(128);
        GetClassName(h,name,128);
        return name.ToString();
    }
    public static IntPtr[] Buttons(IntPtr root) {
        var list=new List<IntPtr>();
        EnumChildWindows(root,(h,_)=>{
            if(IsWindowVisible(h) && ClassOf(h).Contains(".Button.",StringComparison.OrdinalIgnoreCase)) list.Add(h);
            return true;
        },IntPtr.Zero);
        return list.ToArray();
    }
    public static bool Ping(IntPtr h)=>SendMessageTimeoutW(h,0,IntPtr.Zero,IntPtr.Zero,3,120,out _)!=IntPtr.Zero;
    const int Composite=0x02000000;
    public static IntPtr FindViewport(IntPtr button,IntPtr root,int pid) {
        for(var h=GetParent(button); h!=root && Owned(h,pid); h=GetParent(h))
            if((GetWindowLongW(h,-20)&Composite)!=0) return h;
        return IntPtr.Zero;
    }
    public static void Compose(IntPtr h,int pid,bool enabled) {
        if(!Owned(h,pid)) throw new InvalidOperationException("Viewport replaced");
        int style=GetWindowLongW(h,-20);
        int next=enabled ? style|Composite : style&~Composite;
        if(style==0 || SetWindowLongW(h,-20,next)!=style || GetWindowLongW(h,-20)!=next)
            throw new InvalidOperationException("Cannot verify viewport style");
    }
}
'@
}
function Find-LabButton([string]$Key,[IntPtr]$Window=$main,[IntPtr]$Except=0) {
    $expected=$strings[$Key]
    if($Key -eq 'tab.groups') {$expected+='  0'} # fresh draft, unchanged count
    $until=[datetime]::UtcNow.AddSeconds(5)
    do {
        $hits=@(foreach($h in [PanelMeter]::Buttons($Window)) {
            if($h -eq $Except) {continue}
            try { $text=[PanelFixture]::ControlText($h,$ProcessId) }
            catch {if(![PanelMeter]::Owned($h,$ProcessId)){continue}; throw}
            if($text -ceq $expected -and [PanelMeter]::Owned($h,$ProcessId)) {$h}
        })
        if($hits.Count -eq 1) {return $hits[0]}
        if($hits.Count -gt 1) {throw "Ambiguous button $Key"}
        Start-Sleep -Milliseconds 60
    } while([datetime]::UtcNow -lt $until)
    throw "Missing button $Key ($($strings[$Key]))"
}
function Invoke-LabButton([IntPtr]$Button) {
    Assert-Panel ([PanelFixture]::IsWindowEnabled($Button)) 'Disabled fixture button'
    [PanelFixture]::OpenQuestion($Button,$ProcessId)
}
function Measure-LabIdle([string]$Phase) {
    Start-Sleep -Milliseconds 600
    $proc.Refresh()
    $before=$proc.TotalProcessorTime
    $passive=[Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Milliseconds 1200
    $proc.Refresh()
    $quiet=[math]::Round(100*($proc.TotalProcessorTime-$before).TotalMilliseconds/$passive.Elapsed.TotalMilliseconds,1)
    $proc.Refresh()
    $cpu=$proc.TotalProcessorTime
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $samples=foreach($n in 1..32) {
        Start-Sleep -Milliseconds 48
        [PanelFixture]::Check($main,$ProcessId)
        $start=$watch.Elapsed
        $ok=[PanelMeter]::Ping($main)
        $ms=($watch.Elapsed-$start).TotalMilliseconds
        $proc.Refresh()
        [pscustomobject]@{Phase=$Phase;Sample=$n;ElapsedMs=[math]::Round($watch.Elapsed.TotalMilliseconds,2)
            CpuMs=($proc.TotalProcessorTime-$cpu).TotalMilliseconds;PingMs=[math]::Round($ms,3);Replied=$ok
            PrivateMiB=[math]::Round($proc.PrivateMemorySize64/1MB,1)}
    }
    $samples | Export-Csv -LiteralPath $csv -Append
    $last=$samples[-1]
    $load=[math]::Round(100*$last.CpuMs/$last.ElapsedMs,1)
    $sorted=@($samples.PingMs | Sort-Object)
    $lost=@($samples.Where({!$_.Replied})).Count
    Write-Check "IDLE $Phase passive=$quiet% cpuOneCore=$load% p95=$($sorted[30])ms max=$($sorted[-1])ms missing=$lost/32 private=$($last.PrivateMiB)MiB"
}
function Measure-LabDismiss([string]$Phase,[bool]$ReadGrid,[switch]$Draft) {
    if ($Draft) {
        $oldGrid=(Get-TestControl $ProcessId GroupTable).Current.NativeWindowHandle
        [PanelFixture]::Check($oldGrid,$ProcessId)
    }
    Invoke-LabButton (Find-LabButton batchPending)
    $limit=[datetime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 50
        $dialog=[PanelFixture]::OwnedModal($main,$ProcessId)
    } while($dialog -eq [IntPtr]::Zero -and [datetime]::UtcNow -lt $limit)
    Assert-Panel ($dialog -ne [IntPtr]::Zero -and [PanelFixture]::ControlText($dialog,$ProcessId) -ceq $strings.batchPending) 'Missing batch dialog'
    $action=Find-LabButton cancel $dialog
    $kind='CANCEL'
    if($ReadGrid) {
        $rootNode=[System.Windows.Automation.AutomationElement]::FromHandle($dialog)
        $grid=Get-LabElement $rootNode PendingTable
        $shape=$grid.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern).Current
        $itemCount=[int]$shape.RowCount # GridPattern.Current reads live data even when stored
        $null=Get-LabCellValue (Get-LabCell $grid 1 2)
        Write-Check "UIA $Phase rows=$itemCount cols=$($shape.ColumnCount)"
    }
    if($Draft) {
        $kind='DRAFT'
        $action=Find-LabButton confirm $dialog
        Assert-Panel ($itemCount -gt 50 -and ![PanelFixture]::IsWindowEnabled($action)) 'Unexpected initial selection'
        $all=Get-LabElement $rootNode selectAll
        $all.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        $limit=[datetime]::UtcNow.AddSeconds(5)
        while(![PanelFixture]::IsWindowEnabled($action) -and [datetime]::UtcNow -lt $limit) {Start-Sleep -Milliseconds 50}
    }
    Start-Sleep -Milliseconds 300
    $proc.Refresh()
    $cpu=$proc.TotalProcessorTime
    $timer=[Diagnostics.Stopwatch]::StartNew()
    Invoke-LabButton $action
    while([PanelFixture]::IsWindowVisible($dialog) -and $timer.Elapsed.TotalSeconds -lt 15) {Start-Sleep -Milliseconds 10}
    $hidden=$timer.ElapsedMilliseconds
    while([PanelMeter]::Owned($dialog,$ProcessId) -and $timer.Elapsed.TotalSeconds -lt 100) {Start-Sleep -Milliseconds 10}
    $elapsed=$timer.ElapsedMilliseconds
    $proc.Refresh()
    Write-Check "$kind $Phase hiddenMs=$hidden destroyedMs=$elapsed cpuMs=$(($proc.TotalProcessorTime-$cpu).TotalMilliseconds)"
    Assert-Panel (![PanelMeter]::Owned($dialog,$ProcessId) -and [PanelFixture]::IsWindowEnabled($main)) 'Modal still alive'
    [PanelFixture]::Check($main,$ProcessId)
    if($Draft) {
        while([PanelFixture]::IsWindowVisible($oldGrid) -and $timer.Elapsed.TotalSeconds -lt 120) {Start-Sleep -Milliseconds 10}
        $rebuild=$timer.ElapsedMilliseconds
        Assert-Panel (![PanelFixture]::IsWindowVisible($oldGrid)) 'Parent did not replace the old table'
        $hint=(Get-TestControl $ProcessId GroupDescription).Current.Name
        Assert-Panel ($hint -match '待分配\s+(\d+)') "Missing pending count: $hint"
        $pending=[int]$Matches[1]
        Assert-Panel ($pending -lt $itemCount) "No draft change from $itemCount to $pending"
        Write-Check "DRAFT $Phase oldGridGoneMs=$rebuild verifiedWithUIAMs=$($timer.ElapsedMilliseconds) pending=$pending"
    }
}
$batch=$Editors -ne 'Timing'
Write-Check "$Editors pid=$ProcessId dpi=$([PanelFixture]::Dpi($main,$ProcessId))"
if(!$batch) {Write-Check "samples=$csv"}
if(!$batch) {Measure-LabIdle 'sessions'}
Invoke-LabButton (Find-LabButton settings)
$tab=Find-LabButton tab.groups
if(!$batch) {Measure-LabIdle 'settings'}
Invoke-LabButton $tab
$groups=Find-LabButton GroupsTab $main $tab
if(!$batch) {Measure-LabIdle 'profiles'}
Invoke-LabButton $groups
$expand=Find-LabButton expandSettings
if($batch) {
    $plain=$Editors -eq 'TimingBatchPlain'
    $viewport=[PanelMeter]::FindViewport($expand,$main,$ProcessId)
    Write-Check "DRAFT originalComposite=$($viewport -ne [IntPtr]::Zero) disableForTest=$plain"
    if($plain) {Assert-Panel ($viewport -ne [IntPtr]::Zero) 'No composited parent to switch off'}
    try {
        if($plain) {[PanelMeter]::Compose($viewport,$ProcessId,$false)}
        Start-Sleep -Milliseconds 900
        Measure-LabDismiss $Editors $true -Draft
    } finally {if($plain) {[PanelMeter]::Compose($viewport,$ProcessId,$true)}}
    Assert-Panel ([IO.File]::ReadAllText($groupsFile) -ceq $original) 'Unexpected write to group fixture'
    Write-Check 'PASS draft measured, group file unchanged'
    return
}
Measure-LabIdle 'groups'
Invoke-LabButton $expand
$collapse=Find-LabButton collapseSettings
Measure-LabIdle 'expanded'
Invoke-LabButton $collapse
$expand=Find-LabButton expandSettings
Measure-LabDismiss 'baseline' $false
$viewport=[PanelMeter]::FindViewport($expand,$main,$ProcessId)
# A/B/A only on the synthetic scrolling container. Never change a live user's window.
if($viewport -eq [IntPtr]::Zero) {Write-Check 'SKIP composite comparison: no composited viewport'}
if($viewport -ne [IntPtr]::Zero) {
    try {
        [PanelMeter]::Compose($viewport,$ProcessId,$false)
        Measure-LabIdle 'plain'
        Invoke-LabButton $expand
        $collapse=Find-LabButton collapseSettings
        Measure-LabIdle 'plainExpanded'
        Invoke-LabButton $collapse
        $expand=Find-LabButton expandSettings
        Measure-LabDismiss 'plain' $false
    } finally { [PanelMeter]::Compose($viewport,$ProcessId,$true) }
    Measure-LabIdle 'restored'
}
function Measure-LabLookup([string]$Phase) {
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $table=Get-TestControl $ProcessId GroupTable
    $shape=$table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern).Current
    Write-Check "UIA $Phase lookupMs=$($watch.ElapsedMilliseconds) rows=$($shape.RowCount) cols=$($shape.ColumnCount)"
}
Measure-LabLookup 'initial'
Measure-LabIdle 'afterUIA'
if($viewport -ne [IntPtr]::Zero) {
    try {
        [PanelMeter]::Compose($viewport,$ProcessId,$false)
        Measure-LabLookup 'plain'
        Measure-LabIdle 'plainUIA'
        Measure-LabDismiss 'plainUIA' $true
    } finally { [PanelMeter]::Compose($viewport,$ProcessId,$true) }
}
Measure-LabLookup 'final'
Measure-LabDismiss 'afterUIA' $true
Assert-Panel ([IO.File]::ReadAllText($groupsFile) -ceq $original) 'Unexpected write to group fixture'
Write-Check 'PASS panel timing probe, cancellation only, group file unchanged'
