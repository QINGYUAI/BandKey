param(
    [switch]$DropAfterSubmit,
    [switch]$DropWithoutResult
)

$ErrorActionPreference = 'Stop'
if ($DropAfterSubmit -and $DropWithoutResult) {
    throw 'DropAfterSubmit and DropWithoutResult cannot be used together'
}

function Get-FreeTcpPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Get-FreeUdpPort {
    $socket = [System.Net.Sockets.UdpClient]::new(0)
    try { return $socket.Client.LocalEndPoint.Port } finally { $socket.Dispose() }
}

$root = Split-Path -Parent $PSScriptRoot
$dotnet = @(
    "$env:USERPROFILE\.dotnet10\dotnet.exe",
    "$env:USERPROFILE\.dotnet\dotnet.exe"
) | Where-Object { (Test-Path -LiteralPath $_) -and ((& $_ --list-sdks) -match '^10\.') } |
    Select-Object -First 1
if (-not $dotnet) { throw 'No .NET 10 SDK found.' }
$dll = Join-Path $root 'windows\BandKeyService\bin\Release\net10.0\BandKeyService.dll'
$runId = [guid]::NewGuid().ToString('N').Substring(0, 12)
$pipeSuffix = "-$runId"
$runDir = Join-Path $env:TEMP "bandkey_pipe_$runId"
$cfg = Join-Path $runDir 'devices.json'
$key = Join-Path $runDir 'phone_key.pem'
$probeOut = Join-Path $runDir 'probe.log'
$outcomeDir = Join-Path $runDir 'outcomes'
$client = Join-Path $root 'tools\simulate_phone.py'
$port = Get-FreeTcpPort
do { $lanTcpPort = Get-FreeTcpPort } while ($lanTcpPort -eq $port)
$lanUdpPort = Get-FreeUdpPort

New-Item -ItemType Directory -Force -Path $runDir | Out-Null

$serviceJob = Start-Job -ScriptBlock {
    param($d, $serviceDll, $config, $listenPort, $suffix, $lanTcp, $lanUdp)
    & $d $serviceDll --urls "http://127.0.0.1:$listenPort" --config $config --pair-pin 123456 --dev `
        --pipe-suffix $suffix --lan-tcp-port $lanTcp --lan-udp-port $lanUdp
} -ArgumentList $dotnet, $dll, $cfg, $port, $pipeSuffix, $lanTcpPort, $lanUdpPort

$probeJob = $null
try {
    $deadline = (Get-Date).AddSeconds(15)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 1
            if ($health -eq 'ok') { $ready = $true; break }
        }
        catch { }
        Start-Sleep -Milliseconds 300
    }
    if (-not $ready) { throw 'service did not start in time' }

    Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/pairing/open" `
        -ContentType 'application/json' -Body '{}' -TimeoutSec 5 | Out-Null
    $probeJob = Start-Job -ScriptBlock {
        param($out, $seconds, $pipeName, $dropAfterSubmit, $dropWithoutResult, $journalDir)
        $pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::Asynchronous)
        $pipe.Connect(10000)
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        $reader = [System.IO.StreamReader]::new($pipe, $utf8, $false, 1024, $true)
        $writer = [System.IO.StreamWriter]::new($pipe, $utf8, 1024, $true)
        $writer.AutoFlush = $true
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        $task = $reader.ReadLineAsync()
        $journalId = $null
        while ($watch.Elapsed.TotalSeconds -lt $seconds) {
            if (-not $task.Wait(100)) { continue }
            $line = $task.Result
            if ($null -eq $line) { break }
            Add-Content -LiteralPath $out -Value $line
            if ($line -like 'AUTO_UNLOCK:*') {
                $id = $line.Substring('AUTO_UNLOCK:'.Length)
                $writer.WriteLine("AUTO_UNLOCK_ACK:$id")
                $writer.WriteLine("AUTO_UNLOCK_SUBMITTED:$id")
                if ($dropAfterSubmit) {
                    $journalId = $id
                    break
                }
                if ($dropWithoutResult) {
                    break
                }
                $writer.WriteLine("UNLOCK_RESULT:${id}:success")
            }
            $task = $reader.ReadLineAsync()
        }
        $pipe.Dispose()

        if ($journalId) {
            Start-Sleep -Milliseconds 300
            New-Item -ItemType Directory -Force -Path $journalDir | Out-Null
            $finalPath = Join-Path $journalDir "$journalId.result"
            $tempPath = "$finalPath.tmp"
            [IO.File]::WriteAllText($tempPath, 'success', [Text.UTF8Encoding]::new($false))
            Move-Item -LiteralPath $tempPath -Destination $finalPath -Force
        }
    } -ArgumentList $probeOut, 30, "BandKeyPipe$pipeSuffix", $DropAfterSubmit.IsPresent, $DropWithoutResult.IsPresent, $outcomeDir

    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        if ((Test-Path $probeOut) -and (Select-String -Path $probeOut -Pattern 'UNLOCK_READY' -Quiet)) {
            break
        }
        Start-Sleep -Milliseconds 200
    }

    $expectedState = if ($DropWithoutResult) { 'failed' } else { 'succeeded' }
    $statusTimeout = if ($DropWithoutResult) { 12 } else { 5 }
    python $client --url "ws://127.0.0.1:$port/bandkey" --keyfile $key --pin 123456 `
        --expect-state $expectedState --status-timeout $statusTimeout
    Start-Sleep -Seconds 2
}
finally {
    if ($probeJob) {
        Stop-Job $probeJob -ErrorAction SilentlyContinue
        Remove-Job $probeJob -Force -ErrorAction SilentlyContinue
    }
    Stop-Job $serviceJob -ErrorAction SilentlyContinue
    $serviceOutput = Receive-Job $serviceJob -ErrorAction SilentlyContinue
    Remove-Job $serviceJob -Force -ErrorAction SilentlyContinue
}

Write-Output '===== PIPE PROBE ====='
if (Test-Path $probeOut) { Get-Content $probeOut }
Write-Output '===== SERVICE OUTPUT ====='
$serviceOutput

Remove-Item -LiteralPath $runDir -Recurse -Force -ErrorAction SilentlyContinue
