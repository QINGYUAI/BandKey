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
        & $d $serviceDll --urls "http://127.0.0.1:$listenPort" --config $config --pair-pin 123456 --dev `
            --usb-test-root $usbRoot --pipe-suffix $suffix `
            --lan-tcp-port $lanTcp --lan-udp-port $lanUdp
    } -ArgumentList $Dotnet, $Dll, $Config, $Port, $Suffix, $UsbRoot, $LanTcp, $LanUdp
}

function Get-ProbeLines {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    for ($attempt = 0; $attempt -lt 5; $attempt++) {
        try {
            return @([System.IO.File]::ReadAllLines($Path))
        }
        catch [System.IO.IOException] {
            Start-Sleep -Milliseconds 50
        }
    }
    return @()
}

function Get-AutoUnlockCount {
    param([string]$Path)

    return @(Get-ProbeLines $Path | Where-Object { $_ -like 'AUTO_UNLOCK:*' }).Count
}

function Wait-AutoUnlockCount {
    param([string]$Path, [int]$Minimum, [int]$TimeoutSeconds = 8)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Get-AutoUnlockCount $Path) -ge $Minimum) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

function Wait-ProbeLine {
    param([string]$Path, [string]$Line, [int]$TimeoutSeconds = 10)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (@(Get-ProbeLines $Path | Where-Object { $_ -eq $Line }).Count -gt 0) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

function Wait-Status {
    param([string]$TrayPipe, [scriptblock]$Predicate, [string]$Description,
        [int]$TimeoutSeconds = 5)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $status = $null
    while ((Get-Date) -lt $deadline) {
        $status = Invoke-TrayPipe $TrayPipe @{ cmd = 'GET_STATUS' }
        if (& $Predicate $status) { return $status }
        Start-Sleep -Milliseconds 100
    }
    throw "status condition not met: $Description ($($status | ConvertTo-Json -Compress))"
}

function Start-FakeCpJob {
    param([string]$PipeName, [int]$Scenario, [string]$ProbeOut, [string]$ReadyMarker)

    return Start-Job -ScriptBlock {
        param($pipeName, $scenario, $out, $marker)
        $pipe = [System.IO.Pipes.NamedPipeClientStream]::new(
            '.',
            $pipeName,
            [System.IO.Pipes.PipeDirection]::InOut,
            [System.IO.Pipes.PipeOptions]::Asynchronous)
        try {
            $pipe.Connect(10000)
            $utf8 = New-Object System.Text.UTF8Encoding($false)
            $reader = [System.IO.StreamReader]::new($pipe, $utf8, $false, 1024, $true)
            $writer = [System.IO.StreamWriter]::new($pipe, $utf8, 1024, $true)
            $writer.AutoFlush = $true
            if ($scenario -gt 0) {
                $writer.WriteLine("CP_SCENARIO:$scenario")
            }

            # The service sends UNLOCK_READY once on connect and again after parsing
            # CP_SCENARIO; receiving the second line means the scenario line is applied.
            $requiredReady = if ($scenario -gt 0) { 2 } else { 1 }
            $readyCount = 0
            $watch = [System.Diagnostics.Stopwatch]::StartNew()
            $task = $reader.ReadLineAsync()
            while ($watch.Elapsed.TotalSeconds -lt 300) {
                if (-not $task.Wait(200)) { continue }
                $line = $task.Result
                if ($null -eq $line) { break }
                Add-Content -LiteralPath $out -Value $line
                if ($line -like 'UNLOCK_READY:*') {
                    $readyCount++
                    if ($readyCount -eq $requiredReady) {
                        Add-Content -LiteralPath $out -Value $marker
                    }
                }
                elseif ($line -like 'AUTO_UNLOCK:*') {
                    $id = $line.Substring('AUTO_UNLOCK:'.Length)
                    $writer.WriteLine("AUTO_UNLOCK_ACK:$id")
                    $writer.WriteLine("AUTO_UNLOCK_SUBMITTED:$id")
                    $writer.WriteLine("UNLOCK_RESULT:${id}:success")
                }
                $task = $reader.ReadLineAsync()
            }
        }
        finally {
            $pipe.Dispose()
        }
    } -ArgumentList $PipeName, $Scenario, $ProbeOut, $ReadyMarker
}

function Wait-FakeCpReady {
    param([string]$TrayPipe, [string]$ProbeOut, [string]$ReadyMarker,
        [int]$TimeoutSeconds = 10)

    if (-not (Wait-ProbeLine $ProbeOut $ReadyMarker $TimeoutSeconds)) {
        # Services without CP_SCENARIO support never resend UNLOCK_READY; give the
        # scenario line time to reach the service before the replug assertions.
        Start-Sleep -Milliseconds 300
    }
    return Invoke-TrayPipe $TrayPipe @{ cmd = 'GET_STATUS' }
}

function Stop-FakeCpJob {
    param($Job, [string]$TrayPipe)

    if ($Job) {
        Stop-Job $Job -ErrorAction SilentlyContinue
        Remove-Job $Job -Force -ErrorAction SilentlyContinue
    }

    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        $status = Invoke-TrayPipe $TrayPipe @{ cmd = 'GET_STATUS' }
        if ($status.credentialProviderConnected -ne $true) { return }
        Start-Sleep -Milliseconds 100
    }
    throw 'fake credential provider did not disconnect'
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
        # Receive-Job can fail when the profile path is redirected (for example in
        # CI-style dotnet discovery tests); cleanup must not mask the test result.
        try { $null = Receive-Job $Job -ErrorAction SilentlyContinue } catch { }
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
$dotnetCandidates = @(
    "$env:USERPROFILE\.dotnet10\dotnet.exe",
    "$env:USERPROFILE\.dotnet\dotnet.exe"
)
$pathDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($pathDotnet) { $dotnetCandidates += $pathDotnet.Source }
if ($env:ProgramFiles) { $dotnetCandidates += "$env:ProgramFiles\dotnet\dotnet.exe" }
$dotnet = $dotnetCandidates |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) } |
    Select-Object -Unique |
    Where-Object { (& $_ --list-sdks) -match '^10\.' } |
    Select-Object -First 1
if (-not $dotnet) { throw 'No .NET 10 SDK found.' }
$dll = Join-Path $root 'windows\BandKeyService\bin\Release\net10.0\BandKeyService.dll'
$suffix = '_usb_' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$runDir = Join-Path $env:TEMP "bandkey_usb_key$suffix"
$usbRoot = Join-Path $env:TEMP "bandkey_usb_volume$suffix"
$cfg = Join-Path $runDir 'devices.json'
$trayPipe = 'BandKeyTrayPipe' + $suffix
$cpPipe = 'BandKeyPipe' + $suffix
$client = Join-Path $root 'tools\simulate_phone.py'
$phoneKey = Join-Path $runDir 'phone_key.pem'
$probeOut = Join-Path $runDir 'cp-probe.log'
$tokenDir = Join-Path $usbRoot 'BandKey'
$tokenPath = Join-Path $tokenDir 'usb-key.json'
$port = Get-FreeTcpPort
do { $lanTcpPort = Get-FreeTcpPort } while ($lanTcpPort -eq $port)
$lanUdpPort = Get-FreeUdpPort
$expectedDrive = [System.IO.Path]::GetFullPath($usbRoot).TrimEnd('\')

New-Item -ItemType Directory -Force -Path $runDir | Out-Null
New-Item -ItemType Directory -Force -Path $tokenDir | Out-Null

$serviceJob = $null
$fakeCpJob = $null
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
        throw "CHECK_USB_KEY before register failed (expected drive '$expectedDrive'): $($check | ConvertTo-Json -Compress)"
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

    # ===== Login scenario gate (Task 7): fake CP reports CP_SCENARIO first. =====
    # The oversize-token test overwrote the token file; restore a valid token.
    [System.IO.File]::WriteAllText($tokenPath, $token, (New-Object System.Text.UTF8Encoding($false)))
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    if (@($list.keys).Count -ne 1 -or @($list.keys)[0].keyId -ne $savedKeyId) {
        throw "usb key missing before scenario tests: $($list | ConvertTo-Json -Compress)"
    }

    # 1. Legacy CP without CP_SCENARIO stays compatible and still triggers.
    $marker = 'CP_READY_' + [guid]::NewGuid().ToString('N')
    $fakeCpJob = Start-FakeCpJob $cpPipe 0 $probeOut $marker
    $status = Wait-FakeCpReady $trayPipe $probeOut $marker
    if ($status.isLocked -ne $true) {
        throw "legacy CP without CP_SCENARIO should stay unlocked: $($status | ConvertTo-Json -Compress)"
    }
    $before = Get-AutoUnlockCount $probeOut
    $null = Invoke-TrayPipe $trayPipe @{ cmd = 'USB_TEST_REPLUG' }
    if (-not (Wait-AutoUnlockCount $probeOut ($before + 1) 8)) {
        throw "legacy CP did not receive AUTO_UNLOCK (count=$before)"
    }

    # 2. CP_SCENARIO:2 (unlock screen): replug triggers and records activity.
    Stop-FakeCpJob $fakeCpJob $trayPipe
    $fakeCpJob = $null
    $marker = 'CP_READY_' + [guid]::NewGuid().ToString('N')
    $fakeCpJob = Start-FakeCpJob $cpPipe 2 $probeOut $marker
    $status = Wait-FakeCpReady $trayPipe $probeOut $marker
    if ($status.isLocked -ne $true) {
        throw "CP_SCENARIO:2 should allow unlock: $($status | ConvertTo-Json -Compress)"
    }
    $before = Get-AutoUnlockCount $probeOut
    $null = Invoke-TrayPipe $trayPipe @{ cmd = 'USB_TEST_REPLUG' }
    if (-not (Wait-AutoUnlockCount $probeOut ($before + 1) 8)) {
        throw "CP_SCENARIO:2 did not receive AUTO_UNLOCK (count=$before)"
    }
    $null = Wait-Status $trayPipe { param($s) $s.lastUnlockMethod -eq 'usb' } `
        'lastUnlockMethod=usb' 5
    $list = Invoke-TrayPipe $trayPipe @{ cmd = 'LIST_USB_KEYS' }
    $key = @($list.keys)[0]
    if ($null -eq $key -or $null -eq $key.lastUsedAt) {
        throw "usb key lastUsedAt was not recorded: $($list | ConvertTo-Json -Compress)"
    }

    # 3. No replug: the AUTO_UNLOCK count stays unchanged.
    $steady = Get-AutoUnlockCount $probeOut
    Start-Sleep -Seconds 3
    if ((Get-AutoUnlockCount $probeOut) -ne $steady) {
        throw "AUTO_UNLOCK repeated without a replug (count=$steady -> $(Get-AutoUnlockCount $probeOut))"
    }

    # 4. A second replug adds exactly one AUTO_UNLOCK.
    $before = Get-AutoUnlockCount $probeOut
    $null = Invoke-TrayPipe $trayPipe @{ cmd = 'USB_TEST_REPLUG' }
    if (-not (Wait-AutoUnlockCount $probeOut ($before + 1) 8)) {
        throw "second replug did not receive AUTO_UNLOCK (count=$before)"
    }
    Start-Sleep -Seconds 2
    if ((Get-AutoUnlockCount $probeOut) -ne ($before + 1)) {
        throw "second replug produced more than one AUTO_UNLOCK (count=$before -> $(Get-AutoUnlockCount $probeOut))"
    }

    # 5. CP_SCENARIO:4 (CPUS_CREDUI; 3 is CPUS_CHANGE_PASSWORD): replug must not deliver AUTO_UNLOCK.
    Stop-FakeCpJob $fakeCpJob $trayPipe
    $fakeCpJob = $null
    $marker = 'CP_READY_' + [guid]::NewGuid().ToString('N')
    $fakeCpJob = Start-FakeCpJob $cpPipe 4 $probeOut $marker
    $status = Wait-FakeCpReady $trayPipe $probeOut $marker
    if ($status.isLocked -ne $false) {
        throw "CP_SCENARIO:4 should deny unlock: $($status | ConvertTo-Json -Compress)"
    }
    $before = Get-AutoUnlockCount $probeOut
    $null = Invoke-TrayPipe $trayPipe @{ cmd = 'USB_TEST_REPLUG' }
    Start-Sleep -Seconds 3
    $after = Get-AutoUnlockCount $probeOut
    if ($after -ne $before) {
        throw "CredUI scenario received AUTO_UNLOCK (count=$before -> $after)"
    }

    # 6. In the CredUI scenario a paired phone unlock is rejected with computer_not_locked.
    Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/pairing/open" `
        -ContentType 'application/json' -Body '{}' -TimeoutSec 5 | Out-Null
    & python $client --url "ws://127.0.0.1:$port/bandkey" --keyfile $phoneKey `
        --pin 123456 --expect-unlock-error computer_not_locked
    if ($LASTEXITCODE -ne 0) {
        throw "phone unlock in CredUI scenario did not fail with computer_not_locked (exit=$LASTEXITCODE)"
    }

    # 7. Switching back to CP_SCENARIO:2 restores USB triggering.
    Stop-FakeCpJob $fakeCpJob $trayPipe
    $fakeCpJob = $null
    $marker = 'CP_READY_' + [guid]::NewGuid().ToString('N')
    $fakeCpJob = Start-FakeCpJob $cpPipe 2 $probeOut $marker
    $status = Wait-FakeCpReady $trayPipe $probeOut $marker
    if ($status.isLocked -ne $true) {
        throw "switching back to CP_SCENARIO:2 should allow unlock: $($status | ConvertTo-Json -Compress)"
    }
    $before = Get-AutoUnlockCount $probeOut
    $null = Invoke-TrayPipe $trayPipe @{ cmd = 'USB_TEST_REPLUG' }
    if (-not (Wait-AutoUnlockCount $probeOut ($before + 1) 8)) {
        throw "CP_SCENARIO:2 after CredUI did not receive AUTO_UNLOCK (count=$before)"
    }

    Write-Output 'usb_key_test: PASS'
}
finally {
    if ($fakeCpJob) {
        Stop-Job $fakeCpJob -ErrorAction SilentlyContinue
        Remove-Job $fakeCpJob -Force -ErrorAction SilentlyContinue
    }
    Stop-ServiceJob $serviceJob $suffix
    if ($env:BANDKEY_TEST_VERBOSE -eq '1') {
        Write-Output '===== SERVICE LOG ====='
        $logPath = Join-Path $runDir 'service.log'
        if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath }
    }
    Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $usbRoot -Recurse -Force -ErrorAction SilentlyContinue
}
