#requires -Version 7.2
# Pure transitions. This test never registers a hotkey or generates keyboard input.
$ErrorActionPreference='Stop'
if(!('StopChord' -as [type])){Add-Type -Path "$PSScriptRoot/../native/StopChord.cs"}
function Assert-ChordEvent($state,[int]$key,[int]$flags,[bool]$expectedStop,[bool]$expectedConsume) {
    $trigger=$false
    $consumed=$state.Handle($key,$flags,[ref]$trigger)
    if($trigger -ne $expectedStop -or $consumed -ne $expectedConsume){throw "Unexpected transition ($key, $flags)"}
}
foreach($consume in $true,$false){
    $held=[StopChord]::new(121,0,$consume,$true)
    Assert-ChordEvent $held 121 0 $false $false
    Assert-ChordEvent $held 121 128 $false $false
    Assert-ChordEvent $held 121 0 $true $consume
    $single=[StopChord]::new(121,0,$consume)
    Assert-ChordEvent $single 121 16 $false $false
    Assert-ChordEvent $single 121 144 $false $false
    Assert-ChordEvent $single 121 0 $true $consume
    Assert-ChordEvent $single 121 128 $false $consume
    $chord=[StopChord]::new(121,3,$consume) # Ctrl + Alt + F10
    foreach($flags in 0x10,0x12,0x02){
        foreach($key in 162,164,121){Assert-ChordEvent $chord $key $flags $false $false}
        # Injected modifiers cannot arm a physical trigger.
        Assert-ChordEvent $chord 121 0 $false $false
        Assert-ChordEvent $chord 121 128 $false $false
        foreach($key in 121,164,162){Assert-ChordEvent $chord $key ($flags -bor 128) $false $false}
    }
    # Left and right Ctrl are held independently. Releasing one keeps the other active.
    foreach($key in 162,163,164){Assert-ChordEvent $chord $key 0 $false $false}
    Assert-ChordEvent $chord 162 128 $false $false
    Assert-ChordEvent $chord 121 16 $false $false
    Assert-ChordEvent $chord 121 144 $false $false
    Assert-ChordEvent $chord 121 0 $true $consume
    Assert-ChordEvent $chord 121 144 $false $false
    Assert-ChordEvent $chord 121 0 $false $consume
    Assert-ChordEvent $chord 121 128 $false $consume
    Assert-ChordEvent $chord 121 0 $true $consume
    Assert-ChordEvent $chord 121 128 $false $consume
    # An extra modifier makes this a different chord.
    foreach($key in 160,121){Assert-ChordEvent $chord $key 0 $false $false}
}
'PASS injected keys and modifiers, repeats, mixed physical input, consume and pass-through'
