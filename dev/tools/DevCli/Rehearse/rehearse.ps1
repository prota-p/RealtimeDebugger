# Runs inside a fresh Windows Sandbox (started by 'dotnet dev.cs rehearse'): installs what the README names, follows its three steps
# with the packages in C:\rehearse\in\feed, and checks through the Control API that values are observed.
# PowerShell because a fresh Windows has nothing else. ASCII only: Windows PowerShell 5.1 reads a file without a BOM as ANSI.
param([switch]$Keep, [switch]$Player)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$in = 'C:\rehearse\in'
$out = 'C:\rehearse\out'
$steps = @()

function Step($name, $ok, $detail) {
    $script:steps += [ordered]@{ name = $name; ok = [bool]$ok; detail = "$detail" }
    Add-Content "$out\progress.log" ("{0} {1} {2} {3}" -f (Get-Date -Format HH:mm:ss), $(if ($ok) { 'ok' } else { 'NG' }), $name, $detail)
}

# Through cmd: Windows PowerShell 5.1 turns a line on stderr into an error when the output is redirected
function Run($log, $command) { cmd.exe /c "$command >> `"$out\$log`" 2>&1" }

try {
    # The SDK line the README names as the minimum, with Microsoft's install script (it unpacks a zip).
    # The installer (.exe) takes about 2 minutes per MSI in the Sandbox. The script does not touch PATH, so the two folders are added here
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $installScript = "$env:TEMP\dotnet-install.ps1"
    & curl.exe -sSL --max-time 300 -o $installScript 'https://dot.net/v1/dotnet-install.ps1'
    Step 'download the SDK install script' ($LASTEXITCODE -eq 0 -and (Test-Path $installScript)) "curl exit $LASTEXITCODE"
    Run 'sdk-install.log' "powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript -Channel 10.0 -InstallDir C:\dotnet"
    $installExit = $LASTEXITCODE
    $env:DOTNET_ROOT = 'C:\dotnet'
    $env:Path = "C:\dotnet;$env:USERPROFILE\.dotnet\tools;$env:Path"
    $sdks = if (Test-Path C:\dotnet\dotnet.exe) { (& dotnet --list-sdks) -join '; ' } else { '' }
    Step 'install the .NET SDK' ($installExit -eq 0 -and $sdks) "$sdks ($([int]$watch.Elapsed.TotalSeconds) s)"
    if (-not $sdks) { throw 'no SDK' }

    # Only for the rehearsal: the packages are not on nuget.org
    Run 'nuget-source.log' "dotnet nuget add source $in\feed -n rehearsal"
    Step 'add the folder of packages as a source' ($LASTEXITCODE -eq 0) ''

    New-Item -ItemType Directory C:\work\Sample -Force | Out-Null
    Set-Location C:\work\Sample
    Run 'new.log' 'dotnet new sln'
    Run 'new.log' 'dotnet new console -o App'
    $solution = (Get-ChildItem C:\work\Sample -Filter *.sln*)[0].Name
    Run 'new.log' "dotnet sln $solution add App"
    Set-Content App\Program.cs @'
var count = 0;
while (true)
{
    count++;
    Console.WriteLine($"count={count}");
    await Task.Delay(500);
}
'@
    Step 'create a console app' ($LASTEXITCODE -eq 0) $solution

    # README step 1
    Run 'tool-install.log' 'dotnet tool install -g RealtimeDebugger --prerelease'
    Step 'dotnet tool install -g RealtimeDebugger --prerelease' ($LASTEXITCODE -eq 0) ''
    $rtd = Start-Process rtd -WorkingDirectory C:\work\Sample -RedirectStandardOutput "$out\rtd.out.log" -RedirectStandardError "$out\rtd.err.log" -PassThru
    $tokenFile = "$env:LOCALAPPDATA\RealtimeDebugger\debugger-5700.json"
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Path $tokenFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Step 'rtd starts and creates .rtd/' ((Test-Path $tokenFile) -and (Test-Path C:\work\Sample\.rtd\instrument.props)) ''
    if (-not (Test-Path $tokenFile)) { throw 'the debugger did not start' }
    # The value stays in this variable; it is never written to a log
    $headers = @{ Authorization = 'Bearer ' + (Get-Content $tokenFile -Raw | ConvertFrom-Json).token }
    $api = 'http://127.0.0.1:5700/api'

    # README step 2
    Set-Location C:\work\Sample\App
    Run 'add-package.log' 'dotnet add package RealtimeDebugger.Instrumentation --prerelease'
    Step 'dotnet add package RealtimeDebugger.Instrumentation --prerelease' ($LASTEXITCODE -eq 0) ''
    Run 'build.log' 'dotnet build'
    $buildExit = $LASTEXITCODE
    $build = Get-Content "$out\build.log" -Raw
    Step 'dotnet build' ($buildExit -eq 0) ''
    Step 'the build says "is instrumented"' ($build -match 'is instrumented') ''
    Step 'the ahead-of-time rewriter ran (no fallback message)' ($build -notmatch 'ahead-of-time rewriter could not run') ''
    Step 'the build has no warning' ($build -match '\s0 Warning\(s\)') ''
    Step 'the instrumented output is in bin\Rtd\Debug' (Test-Path C:\work\Sample\App\bin\Rtd\Debug) ''
    $app = Start-Process dotnet -ArgumentList 'run', '--no-build' -WorkingDirectory C:\work\Sample\App -RedirectStandardOutput "$out\app.out.log" -RedirectStandardError "$out\app.err.log" -PassThru

    # README step 3, through the Control API (a person looks at the screen with --keep)
    $run = $null
    $deadline = (Get-Date).AddSeconds(60)
    while (-not $run -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 1
        $run = (Invoke-RestMethod "$api/runs" -Headers $headers).runs | Where-Object { $_.projects } | Select-Object -First 1
    }
    Step 'the app connects to the debugger' $run ''
    if (-not $run) { throw 'no run connected' }
    $project = [Uri]::EscapeDataString($run.projects[0].projectStableKey)
    $base = "$api/runs/$($run.runId)/projects/$project"

    # Line 5 of Program.cs is the Console.WriteLine
    $statement = (Invoke-RestMethod "$base/statements?file=Program.cs&line=5" -Headers $headers).statements | Select-Object -First 1
    Step 'the statement on Program.cs line 5 is found' $statement "project $($run.projects[0].projectStableKey)"
    if (-not $statement) { throw 'no statement on the line' }

    $json = 'application/json'
    Invoke-RestMethod "$api/config/observation/sets/rehearsal" -Method Put -Headers $headers -ContentType $json -Body '{"name":"rehearsal","note":"placed by dotnet dev.cs rehearse"}' | Out-Null
    $placed = Invoke-RestMethod "$api/config/observation/sets/rehearsal/rows/$project/$($statement.statementId)" -Method Put -Headers $headers -ContentType $json -Body '{"trace":{"expressions":[{"expression":"count * 2"}]}}'
    Invoke-RestMethod "$api/config/observation/current-set" -Method Put -Headers $headers -ContentType $json -Body '{"setId":"rehearsal"}' | Out-Null
    Step 'a Tracepoint with the expression "count * 2" is accepted' $placed.isAccepted ''

    Start-Sleep -Seconds 5
    $latest = [long](Invoke-RestMethod "$base/records?from=0&to=0" -Headers $headers).activity.latestObservedTickSeq
    $records = (Invoke-WebRequest "$base/records?from=$([Math]::Max(0, $latest - 100))&to=$latest" -Headers $headers -UseBasicParsing).Content
    Set-Content "$out\records.json" $records -Encoding UTF8
    Step 'ticks are observed (Layer 1)' ($latest -gt 0) "latest tick $latest"
    $value = if ($records -match '"name":"count \* 2","typeName":"System\.Int32","summary":"(\d+)"') { $Matches[1] } else { $null }
    Step 'the value of the expression is recorded (Layer 2)' $value "count * 2 = $value"

    if ($Player) {
        # A Player built on another PC (instrumented there) must be observed here: it carries its Map and source and sends them when it registers.
        # Run from the read-only folder, without a window, as the real-environment tests run it
        $exe = Get-ChildItem C:\rehearse\player -Filter *.exe | Where-Object { $_.Name -notlike 'UnityCrashHandler*' } | Select-Object -First 1
        $env:RTD_TARGET_FRAME_RATE = '60'
        $unity = Start-Process $exe.FullName -ArgumentList '-batchmode', '-nographics', '-logFile', "$out\player.log" -PassThru
        $unityRun = $null
        $deadline = (Get-Date).AddSeconds(90)
        while (-not $unityRun -and (Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 1
            $unityRun = (Invoke-RestMethod "$api/runs" -Headers $headers).runs | Where-Object { $_.runId -ne $run.runId -and $_.projects } | Select-Object -First 1
        }
        Step 'the Unity Player connects to the debugger' $unityRun "$($exe.Name): $(($unityRun.projects | ForEach-Object { $_.projectStableKey }) -join ', ')"
        if ($unityRun) {
            Start-Sleep -Seconds 5
            $ticks = $unityRun.projects | ForEach-Object {
                [long](Invoke-RestMethod "$api/runs/$($unityRun.runId)/projects/$($_.buildId)/records?from=0&to=0" -Headers $headers).activity.latestObservedTickSeq
            }
            Step 'ticks of the Unity Player are observed (Layer 1)' (($ticks | Measure-Object -Maximum).Maximum -gt 0) "latest tick $(($ticks | Measure-Object -Maximum).Maximum)"
        }
        if (-not $Keep) { Stop-Process -Id $unity.Id -Force -ErrorAction SilentlyContinue }
    }

    if (-not $Keep) {
        Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
        Invoke-RestMethod "$api/shutdown" -Method Post -Headers $headers -ContentType $json -Body '{}' | Out-Null
        Step 'the debugger stops on POST /api/shutdown' ($rtd.WaitForExit(20000)) ''
    }
}
catch {
    Step 'stopped by an error' $false ($_ | Out-String).Trim()
}
finally {
    ConvertTo-Json @($steps) -Depth 4 | Set-Content "$out\result.json" -Encoding UTF8
}

exit $(if ($steps | Where-Object { -not $_.ok }) { 1 } else { 0 })
