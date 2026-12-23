# Run through Test-Desktop.ps1 -Mode Thumbnails. No foreground fallback or input retries.
if ($Mode -ne 'Thumbnails' -or !$online -or $started.simulated -or !$fixture -or $fixture.HasExited -or
    $fixture.MainModule.FileName -ne $exe -or $binding.details.pid -ne $fixture.Id -or
    !$start.primary -or $start.targets.Count -ne 9 -or $start.presses -or $start.releases) {
    throw 'Expected a fresh, private primary-screen target'
}
Add-Type -AssemblyName System.Drawing
$csv=Join-Path $test 'Thumbnails.csv'
Record-Check "Primary=$($start.width)x$($start.height) dpi=$($start.deviceDpi) pid=$($fixture.Id) mode=background activations=$($start.activations)"

function Read-TargetFrame([hashtable]$Options) {
    Assert-Check (!$fixture.HasExited -and $fixture.MainModule.FileName -eq $exe) 'Target exited'
    $pic=& $cu shot @Options -Session $binding.session
    $w=$pic.frame.window
    Assert-Check ($pic.frameActionable -and $pic.frameToWindow -and $pic.frame.id -and
        $pic.frame.dpi -eq $start.deviceDpi -and $w.x -eq $start.left -and $w.y -eq $start.top -and
        $w.width -eq $start.width -and $w.height -eq $start.height) "Changed or unusable frame ($($pic.frameActionableReason))"
    return $pic
}

# Measure the center of the turquoise square in the actual decoded image. A rough
# projection only narrows the search. Use the observed pixels to choose the click.
function Find-TargetPixel($Bitmap,[int]$X,[int]$Y,[int]$Radius) {
    function Find-SpanCenter([bool]$Horizontal) {
        $first=$null
        $last=$null
        for ($i=-$Radius;$i -le $Radius;$i++) {
            $p=if($Horizontal){$Bitmap.GetPixel(($X+$i),$Y)}else{$Bitmap.GetPixel($X,($Y+$i))}
            if ($p.G -gt 135 -and ($p.G-$p.R) -gt 80 -and ($p.B-$p.R) -gt 60) {
                if ($null -eq $first) {$first=$i}
                $last=$i
            }
        }
        if ($null -eq $first -or $first -le -$Radius -or $last -ge $Radius) {
            $color=$Bitmap.GetPixel($X,$Y).ToArgb().ToString('X8')
            throw "Missing or clipped marker near $X,$Y in $($Bitmap.Width)x$($Bitmap.Height) horizontal=$Horizontal radius=$Radius range=$first..$last center=$color"
        }
        return [int][math]::Floor(($first+$last+1)/2)
    }
    return @{x=$X+(Find-SpanCenter $true);y=$Y+(Find-SpanCenter $false)}
}

# Derive the physical capture origin from the central mark in the unscaled PNG.
# Never use the implementation's reported offset or scale to generate expected hits.
$native=Read-TargetFrame @{}
$rawW=$native.frame.width
$rawH=$native.frame.height
$stream=[IO.MemoryStream]::new([Convert]::FromBase64String($native.base64))
try {
    $bitmap=[Drawing.Bitmap]::new($stream)
    try {
        $middle=$start.targets[4]
        $dot=Find-TargetPixel $bitmap $middle.x $middle.y 32
        $ox=$middle.x-$dot.x
        $oy=$middle.y-$dot.y
    } finally { $bitmap.Dispose() }
} finally { $stream.Dispose() }
Assert-Check ($ox -ge 0 -and $oy -ge 0 -and $ox+$rawW -le $start.width -and
    $oy+$rawH -le $start.height -and $rawW -ge 960 -and $rawH -ge 540) 'Invalid native calibration or display too small'
Record-Check "Calibrated image=$($rawW)x$rawH windowOffset=$ox,$oy"
$left=[math]::Floor($rawW/11)+3
$top=[math]::Floor($rawH/12)+1
$crop=[int[]]@($left,$top,($rawW-$left-[math]::Floor($rawW/16)),($rawH-$top-[math]::Floor($rawH/15)))
$cases=[ordered]@{
    Native=@{}
    FullPng=@{MaxDimension=640}
    FullJpeg=@{MaxDimension=900;Format='jpeg';Quality=85}
    CropPng=@{MaxDimension=401;Region=$crop}
    CropJpeg=@{MaxDimension=503;Region=$crop;Format='jpeg';Quality=85}
}
$n=0
foreach($name in $cases.Keys) {
    $options=$cases[$name]
    $region=if($options.Region){$options.Region}else{0,0,$rawW,$rawH}
    $x0=$ox+$region[0]
    $y0=$oy+$region[1]
    $sw=$region[2]
    $sh=$region[3]
    $ratio=if($options.MaxDimension){$options.MaxDimension/[math]::Max($sw,$sh)}else{1.0}
    $width=[int][math]::Round($sw*$ratio)
    $height=[int][math]::Round($sh*$ratio)
    $maxX=$maxY=0
    $mx=[math]::Floor($width/2)
    $my=[math]::Floor($height/2)
    $edges=foreach($v in 0,$my,($height-1)) {
        foreach($u in 0,$mx,($width-1)) {
            if($u -ne $mx -or $v -ne $my) {@{x=$u;y=$v}}
        }
    }
    $points=@($start.targets)+@($edges)
    for($index=0;$index -lt $points.Count;$index++) {
        $pic=Read-TargetFrame $options
        $f=$pic.frame
        $map=$pic.frameToWindow
        Assert-Check ($f.width -eq $width -and $f.height -eq $height -and
            $map.offsetX -eq $x0 -and $map.offsetY -eq $y0 -and
            [math]::Abs($map.scaleX-$sw/$width) -lt 1e-8 -and [math]::Abs($map.scaleY-$sh/$height) -lt 1e-8) "Unexpected mapping in $name"
        $point=$points[$index]
        $dx=$dy=$null
        $stream=[IO.MemoryStream]::new([Convert]::FromBase64String($pic.base64))
        try {
            $bitmap=[Drawing.Bitmap]::new($stream)
            try {
                Assert-Check ($bitmap.Width -eq $width -and $bitmap.Height -eq $height) 'Decoded image size differs from receipt'
                $radius=[int][math]::Ceiling(21*$ratio)+2
                $marks=foreach($target in $start.targets) {
                    Find-TargetPixel $bitmap (($target.x-$x0)*$width/$sw) (($target.y-$y0)*$height/$sh) $radius
                }
                $pos=if($index -lt 9){$marks[$index]}else{$point}
            } finally { $bitmap.Dispose() }
        } finally { $stream.Dispose() }
        $ex=$x0+[math]::Floor(($pos.x+0.5)*$sw/$width)
        $ey=$y0+[math]::Floor(($pos.y+0.5)*$sh/$height)
        $receipt=& $cu click -Session $binding.session -Frame $f.id -Space screenshot -X $pos.x -Y $pos.y
        Assert-Check ($receipt.steps[-1].dispatch -eq 'sent') 'Click was not dispatched'
        $n++
        $until=[Environment]::TickCount64+2500
        do {
            Start-Sleep -Milliseconds 35
            $hit=Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
        } until ($hit.releases -ge $n -or [Environment]::TickCount64 -ge $until)
        Assert-Check ($hit.primary -and $hit.activations -eq $start.activations -and
            $hit.presses -eq $n -and $hit.releases -eq $n) "Unexpected target state or click count after $n"
        if($index -lt 9) {
            $dx=$hit.down.x-$point.x
            $dy=$hit.down.y-$point.y
            $maxX=[math]::Max($maxX,[math]::Abs($dx))
            $maxY=[math]::Max($maxY,[math]::Abs($dy))
        }
        [pscustomobject]@{case=$name;index=$index;w=$width;h=$height;x=$pos.x;y=$pos.y;
            expectedX=$ex;expectedY=$ey;downX=$hit.down.x;downY=$hit.down.y;upX=$hit.up.x;upY=$hit.up.y;
            targetErrorX=$dx;targetErrorY=$dy} | Export-Csv -LiteralPath $csv -Append
        Assert-Check ($hit.down.x -eq $ex -and $hit.down.y -eq $ey -and
            $hit.up.x -eq $ex -and $hit.up.y -eq $ey) "Off-center delivery in $name point $index, see Thumbnails.csv"
    }
    Record-Check "PASS $name source=$x0,$y0 $($sw)x$sh output=$($width)x$height points=$($points.Count) mappingError=0 maxMarkerError=$maxX,$maxY"
}
Assert-Check ($n -eq 85) 'Incomplete test matrix'
Record-Check "PASS $n unique clicks, matching press and release, no extra activations"
