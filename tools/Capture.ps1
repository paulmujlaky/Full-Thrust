# Headless captures: the game renders to a hidden window, writes <name>.png and <name>.log under -Output, and exits.
param(

    # Named views from tools/capture-views.json, or 'all'.
    [string[]]$View = @(),

    # Free-form game flags for a one-off shot, saved as -Name.
    [string]$Shot,
    [string]$Name = 'shot',

    # Game flags added to every shot, e.g. '--render-scale 0.67' to compare a setting across views.
    [string]$Extra,

    [ValidatePattern('^[1-9][0-9]*x[1-9][0-9]*$')]
    [string]$Window = '1280x720',

    [string]$Output = 'captures/latest',

    # Also keep the last N consecutive frames under <name>-tail, for spotting flicker.
    [int]$Tail = 0,

    # Hex mask of logical processors; FULLTHRUST_AFFINITY sets a default (README, Running).
    [string]$Affinity = $env:FULLTHRUST_AFFINITY,

    [switch]$Overlay,
    [switch]$NoBuild,
    [int]$TimeoutSeconds = 300

)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src/FullThrust.Game/FullThrust.Game.csproj'
$game = Join-Path $root 'src/FullThrust.Game/bin/Release/net10.0/win-x64/FullThrust.Game.exe'
$views = Get-Content (Join-Path $PSScriptRoot 'capture-views.json') -Raw | ConvertFrom-Json

$shots = [ordered]@{}

if ($View -contains 'all') {

    $View = $views.PSObject.Properties.Name

}

# Not $name: variables ignore case, so it would overwrite -Name.
foreach ($key in $View) {

    $flags = $views.$key

    if (-not $flags) {

        throw "Unknown view '$key'. Known: $($views.PSObject.Properties.Name -join ', ')"

    }

    $shots[$key] = $flags

}

if ($Shot) {

    $shots[$Name] = if ($Shot -match '--frames') { $Shot } else { "$Shot --frames 120" }

}

if ($shots.Count -eq 0) {

    throw "Pass -View <name[,name]>|all or -Shot '<game flags>'. Views: $($views.PSObject.Properties.Name -join ', ')"

}

if (-not $NoBuild) {

    dotnet build $project -c Release -m:1 --nologo -v:q -clp:ErrorsOnly

    if ($LASTEXITCODE -ne 0) {

        exit $LASTEXITCODE

    }

}

$Output = [IO.Path]::GetFullPath((Join-Path $root $Output))
New-Item -ItemType Directory -Force $Output | Out-Null

$failed = [Collections.Generic.List[string]]::new()

foreach ($name in $shots.Keys) {

    $frames = Join-Path $Output ".$name"
    $log = Join-Path $Output "$name.log"
    $png = Join-Path $Output "$name.png"

    Remove-Item -Recurse -Force $frames, $png, "$log.err" -ErrorAction SilentlyContinue

    $flags = "$($shots[$name]) $Extra --window $Window --capture-fps 60 --no-vsync --capture-dir `"$frames`""
    $flags += if ($Tail -gt 0) { " --capture-tail $Tail" } else { ' --capture-last' }

    if (-not $Overlay) {

        $flags += ' --no-overlay'

    }

    if ($Affinity) {

        $flags += " --affinity $Affinity"

    }

    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process $game -ArgumentList $flags -WorkingDirectory $root -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"

    # Caching the handle is what lets ExitCode be read after the process ends.
    $null = $process.Handle

    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {

        $process.Kill()
        $failed.Add($name)
        Write-Warning "$name timed out after $TimeoutSeconds s"
        continue

    }

    Get-Content "$log.err" -ErrorAction SilentlyContinue | Add-Content $log
    Remove-Item "$log.err" -ErrorAction SilentlyContinue

    $last = Get-ChildItem $frames -Filter *.png -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1

    if ($process.ExitCode -ne 0 -or -not $last) {

        $failed.Add($name)
        Write-Warning "$name failed (exit $($process.ExitCode)); see $log"
        continue

    }

    Copy-Item $last.FullName $png

    if ($Tail -gt 0) {

        Remove-Item -Recurse -Force "$Output/$name-tail" -ErrorAction SilentlyContinue
        Move-Item $frames "$Output/$name-tail"

    } else {

        Remove-Item -Recurse -Force $frames

    }

    $gpu = Select-String -Path $log -Pattern 'Smoke: GPU \d+x\d+, frame ([\d.]+) ms' | Select-Object -First 1
    $cpu = Select-String -Path $log -Pattern 'avg ([\d.]+) ms' | Select-Object -First 1
    $gpuMs = if ($gpu) { $gpu.Matches[0].Groups[1].Value } else { '?' }
    $cpuMs = if ($cpu) { $cpu.Matches[0].Groups[1].Value } else { '?' }

    Write-Host ("{0,-12} {1}  (frame {2} ms, GPU {3} ms, {4:F0} s)" -f $name, $png, $cpuMs, $gpuMs, $watch.Elapsed.TotalSeconds)

}

if ($failed.Count -gt 0) {

    Write-Warning ("Failed: " + ($failed -join ', '))
    exit 1

}
