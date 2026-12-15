# hidden affects PowerShell display only. Callers and ConvertTo-Json still see image.
class TcmScreenshot {
    [object]$frame
    [string]$format
    [int]$bytes
    hidden [string]$image
}

function Resolve-ScreenshotDestination([string]$path,[string]$configuredDir,[string]$root,[int]$count){
    if($path.Length -eq 0){
        if([string]::IsNullOrWhiteSpace($configuredDir)){throw 'BAD_SCREENSHOT_DIR'}
        $base=[IO.Path]::GetFullPath($configuredDir,$root)
        $target=Join-Path $base (Get-Date -Format 'yyyy-MM-dd')
    }else{
        $provider=$null
        $drive=$null
        $target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path,[ref]$provider,[ref]$drive)
        if($provider.Name -ne 'FileSystem' -or [string]::IsNullOrWhiteSpace($path)){throw 'BAD_SAVE_DESTINATION'}
        if(![IO.Path]::EndsInDirectorySeparator($path) -and ![IO.Directory]::Exists($target)){
            if($count -gt 1){throw 'MULTIPLE_SCREENSHOTS_REQUIRE_DIRECTORY'}
            if([IO.File]::Exists($target) -or ![IO.Directory]::Exists([IO.Path]::GetDirectoryName($target))){
                throw 'BAD_SAVE_DESTINATION'
            }
            return @{path=$target;directory=$false}
        }
    }
    $dir=[IO.Directory]::CreateDirectory($target)
    return @{path=$dir.FullName;directory=$true}
}

function Write-ScreenshotFile($destination,[string]$format,[byte[]]$bytes){
    $path=$destination.path
    if($destination.directory){
        $ext=@{JPEG='jpg';PNG='png';WEBP='webp'}[$format]
        if(!$ext){throw 'BAD_FORMAT'}
        $stamp=Get-Date -Format 'HH-mm-ss-fff'
    }
    # CreateNew also protects explicit paths if another writer won the race.
    for($i=0;;$i++){
        if($destination.directory){
            $suffix=if($i){"-$i"}else{''}
            $path=Join-Path $destination.path "$stamp$suffix.$ext"
        }
        try{
            $stream=[IO.File]::Open($path,'CreateNew','Write','None')
            break
        }catch [IO.IOException]{
            if(!$destination.directory -or $i -ge 999 -or
               $_.Exception.GetBaseException().HResult -notin 0x80070050,0x800700B7){throw}
        }
    }
    try{$stream.Write($bytes)}finally{$stream.Dispose()}
    return $path
}

function Convert-ScreenshotResult($item,$destination,[bool]$includeImage){
    if($item -isnot [System.Collections.IDictionary]){return ,$item}
    if($item.Contains('snapshot')){
        $item.snapshot=Convert-ScreenshotResult $item.snapshot $destination $includeImage
    }
    if(!$item.Contains('image')){return $item}
    $bytes=[Convert]::FromBase64String($item.image)
    $item.bytes=$bytes.Length
    if($destination){
        $path=Write-ScreenshotFile $destination $item.format $bytes
        if(!$includeImage){
            $null=$item.Remove('image')
            $item.path=$path
            return $item
        }
    }
    $picture=[TcmScreenshot]$item
    if($destination){$picture | Add-Member -NotePropertyName path -NotePropertyValue $path}
    return $picture
}
