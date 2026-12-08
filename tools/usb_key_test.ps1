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

function Invoke-TrayPipe {
    param(
        [string]$PipeName,
        [hashtable]$Command
    )

    $pipe = [System.IO.Pipes.NamedPipeClientStream]::new(
        '.',
        $PipeName,
        [System.IO.Pipes.PipeDirection]::InOut,
        [System.IO.Pipes.PipeOptions]::Asynchronous,
        [System.Security.Principal.TokenImpersonationLevel]::Impersonation)
    try {
        $pipe.Connect(5000)
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        $writer = [System.IO.StreamWriter]::new($pipe, $utf8, 4096, $true)
        $writer.AutoFlush = $true
        $writer.WriteLine(($Command | ConvertTo-Json -Compress))

        $reader = [System.IO.StreamReader]::new($pipe, $utf8, $false, 4096, $true)
        $line = $reader.ReadLine()
        if ([string]::IsNullOrWhiteSpace($line)) {
            throw "pipe $PipeName returned nothing"
        }
        return $line | ConvertFrom-Json
    }
    finally {
        $pipe.Dispose()
    }
}

function Start-ServiceJob {
    param($Dotnet, $Dll, $Config, $Port, $Suffix, $UsbRoot, $LanTcp, $LanUdp)

    return Start-Job -ScriptBlock {
        param($d, $serviceDll, $config, $listenPort, $suffix, $usbRoot, $lanTcp, $lanUdp)
        & $d $serviceDll --urls "http://127.0.0.1:$listenPort" --config $config --dev `
            --usb-test-root $usbRoot --pipe-suffix $suffix `
            --lan-tcp-port $lanTcp --lan-udp-port $lanUdp
    } -ArgumentList $Dotnet, $Dll, $Config, $Port, $Suffix, $UsbRoot, $LanTcp, $LanUdp
}

function Wait-ServiceReady {
    param($Port)

    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-RestMethod "http://127.0.0.1:$Port/health" -TimeoutSec 1
            if ($health -eq 'ok') { return }
        }
        catch { }
        Start-Sleep -Milliseconds 300
    }
    throw 'service did not start in time'
}

function Stop-ServiceJob {
    param($Job, $Suffix)

    if ($Job) {
        Stop-Job $Job -ErrorAction SilentlyContinue
        $null = Receive-Job $Job -ErrorAction SilentlyContinue
        Remove-Job $Job -Force -ErrorAction SilentlyContinue
    }

    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        $processes = @(Get-CimInstance Win32_Process | Where-Object {
            $_.Name -in @('dotnet.exe', 'BandKeyService.exe') -and
            $_.CommandLine -like '*BandKeyService.dll*' -and
            $_.CommandLine -like "*$Suffix*"
        })
        if ($processes.Count -eq 0) { return }
        foreach ($process in $processes) {
            Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
        }
        Start-Sleep -Milliseconds 200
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
$suffix = '_usb_' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$runDir = Join-Path $env:TEMP "bandkey_usb_key$suffix"
$usbRoot = Join-Path $env:TEMP "bandkey_usb_volume$suffix"
$cfg = Join-Path $runDir 'devices.json'
$trayPipe = 'BandKeyTrayPipe' + $suffix
$tokenDir = Join-Path $usbRoot 'BandKey'
$tokenPath = Join-Path $tokenDir 'usb-key.json'
$port = Get-FreeTcpPort
do { $lanTcpPort = Get-FreeTcpPort } while ($lanTcpPort -eq $port)
$lanUdpPort = Get-FreeUdpPort
$expectedDrive = $usbRoot.TrimEnd('\')

New-Item -ItemType Directory -Force -Path $runDir | Out-Null
New-Item -ItemType Directory -Force -Path $tokenDir | Out-Null

$serviceJob = $null
try {
    $serviceJob = Start-ServiceJob $dotnet $dll $cfg $port $suffix $usbRoot $lanTcpPort $lanUdpPort
    Wait-ServiceReady $port

    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if ($list.event -ne 'USB_KEYS' -or @($list.keys).Count -ne 0) {
        throw "initial LIST_USB_KEYS failed: $($list | ConvertTo-Json -Compress)"
    }
    $status = Invoke-TrayPipe $trayPipe @{ cmd = 'GET_STATUS' }
    if ($status.event -ne 'STATUS' -or $status.usbKeyCount -ne 0) {
        throw "initial GET_STATUS failed: $($status | ConvertTo-Json -Compress)"
    }

    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $secretBytes = New-Object byte[] 32
    $rng.GetBytes($secretBytes)
    $rng.Dispose()
    $secret = [Convert]::ToBase64String($secretBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $keyId = [guid]::NewGuid().ToString('N')
    $token = [ordered]@{ v = 1; type = 'bandkey-usb-key'; keyId = $keyId; secret = $secret } |
        ConvertTo-Json -Compress
    [System.IO.File]::WriteAllText($tokenPath, $token, (New-Object System.Text.UTF8Encoding($false)))

    $check = Invoke-TrayPipe $trayPipe @{ cmd = 'CHECK_USB_KEY'; driveRoot = $usbRoot }
    if ($check.event -ne 'USB_KEY_CHECK' -or $check.ok -ne $true -or
        $check.bound -ne $false -or $check.hasTokenFile -ne $true -or
        $check.volumeLabel -ne 'BANDKEY-TEST' -or $check.driveLetter -ne $expectedDrive) {
        throw "CHECK_USB_KEY before register failed: $($check | ConvertTo-Json -Compress)"
    }

    $register = Invoke-TrayPipe $trayPipe @{ cmd = 'REGISTER_USB_KEY'; driveRoot = $usbRoot; name = 'Test USB Key' }
    if ($register.event -ne 'USB_KEY_REGISTERED' -or $register.success -ne $true -or
        $null -eq $register.key -or $register.key.volumeSerial -ne '12345678' -or
        $register.key.diskSerialBound -ne $true) {
        throw "REGISTER_USB_KEY failed: $($register | ConvertTo-Json -Compress)"
    }
    if ($register.key.keyId -ne $keyId) {
        throw "REGISTER_USB_KEY returned unexpected keyId: $($register | ConvertTo-Json -Compress)"
    }

    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    $keys = @($list.keys)
    if ($list.event -ne 'USB_KEYS' -or $keys.Count -ne 1) {
        throw "LIST_USB_KEYS after register failed: $($list | ConvertTo-Json -Compress)"
    }
    if ($keys[0].present -ne $true -or $keys[0].driveLetter -ne $expectedDrive -or
        $keys[0].volumeLabel -ne 'BANDKEY-TEST' -or $keys[0].keyId -ne $keyId) {
        throw "LIST_USB_KEYS entry is invalid: $($list | ConvertTo-Json -Compress)"
    }
    $status = Invoke-TrayPipe $trayPipe @{ cmd = 'GET_STATUS' }
    if ($status.usbKeyCount -ne 1) {
        throw "GET_STATUS usbKeyCount after register is invalid: $($status | ConvertTo-Json -Compress)"
    }

    $again = Invoke-TrayPipe $trayPipe @{ cmd = 'REGISTER_USB_KEY'; driveRoot = $usbRoot; name = 'Test USB Key 2' }
    if ($again.success -ne $true) {
        throw "REGISTER_USB_KEY replacement failed: $($again | ConvertTo-Json -Compress)"
    }
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if (@($list.keys).Count -ne 1) {
        throw "LIST_USB_KEYS count after replacement is invalid: $($list | ConvertTo-Json -Compress)"
    }

    $delete = Invoke-TrayPipe $trayPipe @{ cmd = 'DELETE_USB_KEY'; keyId = $keyId }
    if ($delete.event -ne 'USB_KEY_DELETED' -or $delete.success -ne $true) {
        throw "DELETE_USB_KEY failed: $($delete | ConvertTo-Json -Compress)"
    }
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if (@($list.keys).Count -ne 0) {
        throw "LIST_USB_KEYS is not empty after delete: $($list | ConvertTo-Json -Compress)"
    }
    $deleteAgain = Invoke-TrayPipe $trayPipe @{ cmd = 'DELETE_USB_KEY'; keyId = $keyId }
    if ($deleteAgain.success -ne $false -or $deleteAgain.error -ne 'not_found') {
        throw "second DELETE_USB_KEY failed: $($deleteAgain | ConvertTo-Json -Compress)"
    }

    $reregister = Invoke-TrayPipe $trayPipe @{ cmd = 'REGISTER_USB_KEY'; driveRoot = $usbRoot; name = 'Persisted Key' }
    if ($reregister.success -ne $true) {
        throw "REGISTER_USB_KEY before restart failed: $($reregister | ConvertTo-Json -Compress)"
    }

    Stop-ServiceJob $serviceJob $suffix
    $serviceJob = $null
    $serviceJob = Start-ServiceJob $dotnet $dll $cfg $port $suffix $usbRoot $lanTcpPort $lanUdpPort
    Wait-ServiceReady $port
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if (@($list.keys).Count -ne 1 -or @($list.keys)[0].name -ne 'Persisted Key') {
        throw "LIST_USB_KEYS after restart failed: $($list | ConvertTo-Json -Compress)"
    }
    $savedKeyId = @($list.keys)[0].keyId

    $badCheck = Invoke-TrayPipe $trayPipe @{ cmd = 'CHECK_USB_KEY'; driveRoot = $runDir }
    if ($badCheck.ok -ne $false -or $badCheck.error -ne 'not_removable') {
        throw "CHECK_USB_KEY with non-removable root failed: $($badCheck | ConvertTo-Json -Compress)"
    }
    $badRegister = Invoke-TrayPipe $trayPipe @{ cmd = 'REGISTER_USB_KEY'; driveRoot = $runDir; name = 'Bad Root' }
    if ($badRegister.success -ne $false -or $badRegister.error -ne 'not_removable') {
        throw "REGISTER_USB_KEY with non-removable root failed: $($badRegister | ConvertTo-Json -Compress)"
    }

    [System.IO.File]::WriteAllBytes($tokenPath, (New-Object byte[] 5000))
    $oversize = Invoke-TrayPipe $trayPipe @{ cmd = 'REGISTER_USB_KEY'; driveRoot = $usbRoot; name = 'Oversize Token' }
    if ($oversize.success -ne $false -or $oversize.error -ne 'token_invalid') {
        throw "REGISTER_USB_KEY with oversize token failed: $($oversize | ConvertTo-Json -Compress)"
    }
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if (@($list.keys).Count -ne 1 -or @($list.keys)[0].keyId -ne $savedKeyId) {
        throw "failed registration changed the key list: $($list | ConvertTo-Json -Compress)"
    }

    Write-Output 'usb_key_test: PASS'
}
finally {
    Stop-ServiceJob $serviceJob $suffix
    if ($env:BANDKEY_TEST_VERBOSE -eq '1') {
        Write-Output '===== SERVICE LOG ====='
        $logPath = Join-Path $runDir 'service.log'
        if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath }
    }
    Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $usbRoot -Recurse -Force -ErrorAction SilentlyContinue
}
