$ErrorActionPreference = 'Stop'

function Get-FreeTcpPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Get-FreeUdpPort {
    $socket = [System.Net.Sockets.UdpClient]::new(0)
    try { return $socket.Client.LocalEndPoint.Port } finally { $socket.Dispose() }
}

function Assert-BandKeyAcl {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return }
    $currentSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $allowed = @('S-1-5-18', 'S-1-5-32-544', $currentSid)
    $acl = Get-Acl -LiteralPath $Path
    foreach ($entry in $acl.Access) {
        $sid = try {
            $entry.IdentityReference.Translate(
                [System.Security.Principal.SecurityIdentifier]).Value
        } catch {
            $entry.IdentityReference.Value
        }

        if ($allowed -notcontains $sid) {
            throw "ACL 未收紧: $Path 包含 $sid"
        }
    }
}

$root = Split-Path -Parent $PSScriptRoot
$dotnet = @(
    "$env:USERPROFILE\.dotnet10\dotnet.exe",
    "$env:USERPROFILE\.dotnet\dotnet.exe"
) | Where-Object { (Test-Path -LiteralPath $_) -and ((& $_ --list-sdks) -match '^10\.') } |
    Select-Object -First 1
if (-not $dotnet) { throw 'No .NET 10 SDK found.' }
$dll = Join-Path $root 'windows\BandKeyService\bin\Release\net10.0\BandKeyService.dll'
$runDir = Join-Path $env:TEMP ('bandkey_e2e_' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$cfg = Join-Path $runDir 'devices.json'
$key = Join-Path $runDir 'phone_key.pem'
$client = Join-Path $root 'tools\simulate_phone.py'
$lanClient = Join-Path $root 'tools\lan_smoke_test.py'
$port = Get-FreeTcpPort
$suffix = '_e2e_' + [guid]::NewGuid().ToString('N').Substring(0, 8)
do { $lanTcpPort = Get-FreeTcpPort } while ($lanTcpPort -eq $port)
$lanUdpPort = Get-FreeUdpPort

New-Item -ItemType Directory -Force -Path $runDir | Out-Null
& "$env:SystemRoot\System32\icacls.exe" $runDir /grant "*S-1-1-0:(OI)(CI)M" /Q | Out-Null

$job = Start-Job -ScriptBlock {
    param($d, $serviceDll, $config, $listenPort, $pipeSuffix, $lanTcp, $lanUdp)
    & $d $serviceDll --urls "http://127.0.0.1:$listenPort" --config $config --pair-pin 123456 --dev `
        --pipe-suffix $pipeSuffix --lan-tcp-port $lanTcp --lan-udp-port $lanUdp
} -ArgumentList $dotnet, $dll, $cfg, $port, $suffix, $lanTcpPort, $lanUdpPort

try {
    $deadline = (Get-Date).AddSeconds(15)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        $tcp = New-Object System.Net.Sockets.TcpClient
        try {
            $async = $tcp.BeginConnect('127.0.0.1', $port, $null, $null)
            if ($async.AsyncWaitHandle.WaitOne(300)) {
                $tcp.EndConnect($async)
                $ready = $true
            }
        }
        catch { }
        finally { $tcp.Close() }
        if ($ready) { break }
        Start-Sleep -Milliseconds 300
    }
    if (-not $ready) { throw '服务未在超时时间内启动' }

    $lanStatus = Invoke-RestMethod -Uri "http://127.0.0.1:$port/status" -TimeoutSec 5
    if (-not $lanStatus.lanTcpListening -or -not $lanStatus.lanUdpListening) {
        throw "LAN 监听未启动: $($lanStatus | ConvertTo-Json -Compress)"
    }
    Assert-BandKeyAcl $runDir
    Assert-BandKeyAcl $cfg
    Assert-BandKeyAcl (Join-Path $runDir 'service.log')
    Assert-BandKeyAcl (Join-Path $runDir 'server-identity.dat')

    Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/pairing/open" `
        -ContentType 'application/json' -Body '{}' -TimeoutSec 5 | Out-Null
    python $client --url "ws://127.0.0.1:$port/bandkey" --keyfile $key --pin 123456 --replay --nfc

    $status = Invoke-RestMethod -Uri "http://127.0.0.1:$port/status" -TimeoutSec 5
    Write-Output "status_after_unlock: $($status | ConvertTo-Json -Compress)"
    $dots = [string]::new([char]0x00B7, 3)
    $expectedHint = "BK-NFC $dots 8F2A"
    if ($status.lastUnlockMethod -ne 'nfc') {
        throw "lastUnlockMethod 未记录为 nfc"
    }
    if ($status.nfcKeyHint -ne $expectedHint) {
        throw "nfcKeyHint 不符合预期: $($status.nfcKeyHint)"
    }
    if ($null -eq $status.nfcLastUsedAt) {
        throw "nfcLastUsedAt 未记录"
    }

    python $lanClient --host 127.0.0.1 --dev-http-port $port --tcp-port $lanTcpPort `
        --udp-port $lanUdpPort --keyfile (Join-Path $runDir 'lan_key.pem') --pin 123456
}
finally {
    Stop-Job $job -ErrorAction SilentlyContinue
    $serviceOutput = Receive-Job $job -ErrorAction SilentlyContinue
    Remove-Job $job -Force -ErrorAction SilentlyContinue
}

Write-Output '===== SERVICE OUTPUT ====='
$serviceOutput
Write-Output '===== devices.json ====='
if (Test-Path $cfg) { Get-Content $cfg -Raw }
Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
