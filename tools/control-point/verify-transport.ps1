<#
.SYNOPSIS
  Drives a real renderer over SOAP and checks transport and volume behaviour.

.DESCRIPTION
  The unit tests cover the protocol in isolation; this checks the same paths against a running
  renderer and a real media file, which is where "declared support" and "actually works" can
  diverge. Every check prints PASS or FAIL and the script exits non-zero when anything fails.

  Pause is verified by reading the position twice: a paused player that keeps advancing is not
  paused, and that is not something a SOAP state field alone would reveal.

.EXAMPLE
  pwsh tools/control-point/verify-transport.ps1
#>
param(
    [string]$Base = 'http://127.0.0.1:18090',
    [string]$MediaUrl = 'http://192.168.1.2:18790/long.mp4'
)

$ErrorActionPreference = 'Stop'
$script:failures = 0

function Invoke-Soap([string]$Service, [string]$Action, [string]$Body) {
    $type = 'urn:schemas-upnp-org:service:' + $Service + ':1'
    $body = '<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:' +
        $Action + ' xmlns:u="' + $type + '">' + $Body + '</u:' + $Action + '></s:Body></s:Envelope>'

    $path = if ($Service -eq 'AVTransport') { 'control/avtransport' } else { 'control/renderingcontrol' }

    # Bytes, not a string: Invoke-WebRequest form-encodes a string body and the server then sees
    # no arguments at all.
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
    $response = Invoke-WebRequest -Uri "$Base/$path" -Method Post -Body $bytes `
        -ContentType 'text/xml; charset=utf-8' `
        -Headers @{ SOAPACTION = '"' + $type + '#' + $Action + '"' } -UseBasicParsing
    return $response.Content
}

function Get-Field([string]$xml, [string]$name) {
    if ($xml -match "<$name>(.*?)</$name>") { return $Matches[1] }
    return $null
}

function Check([string]$label, [bool]$ok, [string]$detail) {
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ('  [' + $mark + '] ' + $label.PadRight(32) + ' ' + $detail)
    if (-not $ok) { $script:failures++ }
}

Write-Host '== 1. load and play =='
$setUri = '<InstanceID>0</InstanceID><CurrentURI>' + $MediaUrl +
    '</CurrentURI><CurrentURIMetaData></CurrentURIMetaData>'
Invoke-Soap 'AVTransport' 'SetAVTransportURI' $setUri | Out-Null
Invoke-Soap 'AVTransport' 'Play' '<InstanceID>0</InstanceID><Speed>1</Speed>' | Out-Null
Start-Sleep -Seconds 4

$info = Invoke-Soap 'AVTransport' 'GetTransportInfo' '<InstanceID>0</InstanceID>'
Check 'Play -> PLAYING' ((Get-Field $info 'CurrentTransportState') -eq 'PLAYING') (Get-Field $info 'CurrentTransportState')

Write-Host '== 2. pause =='
Invoke-Soap 'AVTransport' 'Pause' '<InstanceID>0</InstanceID>' | Out-Null
Start-Sleep -Milliseconds 800
$info = Invoke-Soap 'AVTransport' 'GetTransportInfo' '<InstanceID>0</InstanceID>'
Check 'Pause -> PAUSED_PLAYBACK' ((Get-Field $info 'CurrentTransportState') -eq 'PAUSED_PLAYBACK') (Get-Field $info 'CurrentTransportState')

# A paused player must not advance; that is what separates "paused" from "still playing".
$p1 = Get-Field (Invoke-Soap 'AVTransport' 'GetPositionInfo' '<InstanceID>0</InstanceID>') 'RelTime'
Start-Sleep -Seconds 2
$p2 = Get-Field (Invoke-Soap 'AVTransport' 'GetPositionInfo' '<InstanceID>0</InstanceID>') 'RelTime'
Check 'pause freezes position' ($p1 -eq $p2) ($p1 + ' -> ' + $p2)

Write-Host '== 3. seek =='
Invoke-Soap 'AVTransport' 'Seek' '<InstanceID>0</InstanceID><Unit>REL_TIME</Unit><Target>00:01:00</Target>' | Out-Null
Start-Sleep -Milliseconds 900
$pos = Get-Field (Invoke-Soap 'AVTransport' 'GetPositionInfo' '<InstanceID>0</InstanceID>') 'RelTime'
$secs = -1
if ($pos -match '(\d+):(\d+):(\d+)') {
    $secs = [int]$Matches[1] * 3600 + [int]$Matches[2] * 60 + [int]$Matches[3]
}
Check 'seek to 00:01:00' ([Math]::Abs($secs - 60) -le 3) $pos

Write-Host '== 4. volume =='
Invoke-Soap 'RenderingControl' 'SetVolume' '<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredVolume>42</DesiredVolume>' | Out-Null
Start-Sleep -Milliseconds 600
$vol = Get-Field (Invoke-Soap 'RenderingControl' 'GetVolume' '<InstanceID>0</InstanceID><Channel>Master</Channel>') 'CurrentVolume'
Check 'SetVolume 42 -> GetVolume' ($vol -eq '42') $vol

Write-Host '== 5. mute =='
Invoke-Soap 'RenderingControl' 'SetMute' '<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredMute>1</DesiredMute>' | Out-Null
Start-Sleep -Milliseconds 600
$mute = Get-Field (Invoke-Soap 'RenderingControl' 'GetMute' '<InstanceID>0</InstanceID><Channel>Master</Channel>') 'CurrentMute'
Check 'SetMute 1 -> GetMute' ($mute -eq '1') $mute
Invoke-Soap 'RenderingControl' 'SetMute' '<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredMute>0</DesiredMute>' | Out-Null
Start-Sleep -Milliseconds 600
$mute = Get-Field (Invoke-Soap 'RenderingControl' 'GetMute' '<InstanceID>0</InstanceID><Channel>Master</Channel>') 'CurrentMute'
Check 'SetMute 0 -> GetMute' ($mute -eq '0') $mute

Write-Host '== 6. stop =='
Invoke-Soap 'AVTransport' 'Stop' '<InstanceID>0</InstanceID>' | Out-Null
Start-Sleep -Milliseconds 900
$info = Invoke-Soap 'AVTransport' 'GetTransportInfo' '<InstanceID>0</InstanceID>'
Check 'Stop -> STOPPED' ((Get-Field $info 'CurrentTransportState') -eq 'STOPPED') (Get-Field $info 'CurrentTransportState')

Write-Host ''
if ($script:failures -eq 0) {
    Write-Host 'ALL PASS' -ForegroundColor Green
    exit 0
}
Write-Host ($script:failures.ToString() + ' FAILED') -ForegroundColor Red
exit 1
