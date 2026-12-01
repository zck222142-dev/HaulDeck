# Builds the HaulDeck Loupedeck plugin on a GitHub build machine.
# Loupedeck's PluginApi.dll is only needed to compile; it comes from the official
# Loupedeck installer, installed on the (throwaway) build machine. Nothing from
# Loupedeck is stored in the repo or shipped in the release.
param([string]$InstallerUrl, [string]$OutDir = "dist-deck")
$ErrorActionPreference = "Continue"
function Note($msg) { Write-Host "::notice title=Deck plugin::$msg"; Write-Host $msg }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$work = Join-Path $env:RUNNER_TEMP "deckbuild"
New-Item -ItemType Directory -Force -Path $work | Out-Null

# 1. Official Loupedeck installer
$installer = Join-Path $work "LoupedeckInstaller.exe"
Invoke-WebRequest -Uri $InstallerUrl -OutFile $installer
Note ("Installer downloaded: {0:N1} MB" -f ((Get-Item $installer).Length / 1MB))

# 2. Find PluginApi.dll: try unpacking first, then a silent install.
function Find-PluginApi {
    $roots = @("$env:ProgramFiles", "${env:ProgramFiles(x86)}", "$env:LOCALAPPDATA", "$env:ProgramData", $work)
    foreach ($r in $roots) {
        if (-not $r -or -not (Test-Path $r)) { continue }
        $hit = Get-ChildItem -Path $r -Recurse -Filter PluginApi.dll -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

# Unpack the installer, then anything packed inside it (msi / cab / 7z / zip), a few levels deep.
$unpack = Join-Path $work "unpacked"
& 7z x $installer "-o$unpack" -y | Out-Null
for ($level = 0; $level -lt 3; $level++) {
    $inner = Get-ChildItem $unpack -Recurse -Include *.msi,*.cab,*.7z,*.zip,*.nupkg -ErrorAction SilentlyContinue
    foreach ($f in $inner) {
        $dest = "$($f.FullName)_x"
        if (Test-Path $dest) { continue }
        & 7z x $f.FullName "-o$dest" -y | Out-Null
    }
}
$api = Find-PluginApi
if ($api) { Note "Found PluginApi.dll inside the installer" }
if (-not $api) {
    # Silent install, each try capped at 4 minutes so a hidden prompt can't hang the build.
    foreach ($flags in @("/S", "/quiet /norestart", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")) {
        Note "Trying silent install: $flags"
        $p = Start-Process -FilePath $installer -ArgumentList $flags -PassThru
        $done = $p.WaitForExit(240000)
        if (-not $done) { Note "Install with $flags timed out"; try { $p.Kill($true) } catch { try { $p.Kill() } catch {} } }
        # Close anything the installer started (Loupedeck itself, updaters).
        Get-Process | Where-Object { $_.Name -match 'Loupedeck|LogiPlugin|Logi' } | ForEach-Object { try { $_.Kill() } catch {} }
        Start-Sleep -Seconds 5
        $api = Find-PluginApi
        if ($api) { break }
    }
}
if (-not $api) { Write-Host "::error title=Deck plugin::PluginApi.dll not found"; exit 1 }
Note "PluginApi.dll: $api"
$apiDir = Split-Path $api

# 3. Official project template + our sources (all optional features on)
dotnet tool install --global LogiPluginTool | Out-Null
$env:PATH += ";$env:USERPROFILE\.dotnet\tools"
Push-Location $work
$null | logiplugintool generate HaulDeck   # no keyboard: never wait for an answer
Pop-Location
$project = Join-Path $work "HaulDeckPlugin"
$src = Join-Path $project "src"
if (Test-Path "$src\Actions") { Remove-Item "$src\Actions" -Recurse -Force }
$ours = Join-Path $src "HaulDeck"
New-Item -ItemType Directory -Force -Path $ours | Out-Null
$features = [System.Collections.Generic.List[string]]@("HAULDECK_HOLD","HAULDECK_FOLDER_REFRESH","HAULDECK_FOLDER_HOLD","HAULDECK_FOLDER_DIALS","HAULDECK_DIAL_SLOTS","HAULDECK_PRESET_TOUCH","HAULDECK_VOLUME_DIAL")

function Copy-Sources {
    Get-ChildItem $ours -Filter *.cs | Remove-Item -Force
    $header = ($features | ForEach-Object { "#define $_" }) -join "`r`n"
    Get-ChildItem "src/DeckPlugin/*.cs" | ForEach-Object {
        Set-Content -Path (Join-Path $ours $_.Name) -Value ($header + "`r`n" + (Get-Content $_.FullName -Raw)) -Encoding UTF8
    }
}

# Which "#if HAULDECK_*" blocks surround a line of one of our files?
function Features-At($file, [int]$line) {
    $active = New-Object System.Collections.Generic.List[string]
    $lines = Get-Content (Join-Path $ours $file)
    for ($i = 0; $i -lt [Math]::Min($line, $lines.Count); $i++) {
        $t = $lines[$i].Trim()
        if ($t.StartsWith("#if ")) { $active.Add($t.Substring(4).Trim()) }
        elseif ($t.StartsWith("#endif") -and $active.Count -gt 0) { $active.RemoveAt($active.Count - 1) }
    }
    return $active | Where-Object { $_ -like "HAULDECK_*" }
}

# 4. Build. The template finds the installed PluginApi.dll by itself (as it does on a
#    normal PC with Loupedeck installed). If an optional feature
#    doesn't compile against this Loupedeck version, turn off just that feature and retry.
$csproj = Get-ChildItem $src -Filter *.csproj | Select-Object -First 1
# Show how the template references PluginApi (one annotation, lines joined with %0A).
$refLines = (Get-Content $csproj.FullName | Select-String -Pattern 'PluginApi|TargetFramework' | ForEach-Object { $_.Line.Trim() }) -join '%0A'
Note "Template project: $($csproj.Name)%0A$refLines"
# Loupedeck 6.x (what Razer Stream Controller owners run) loads plugins on .NET 8, so build
# for .NET 8 when the template aims higher. If that can't build, fall back to the template's own.
$origProj = Get-Content $csproj.FullName -Raw
$net8 = $origProj -replace '<TargetFramework>net\d+\.\d+</TargetFramework>', '<TargetFramework>net8.0</TargetFramework>'
$triedNet8 = $net8 -ne $origProj
if ($triedNet8) { Set-Content $csproj.FullName $net8 -Encoding UTF8; Note "Building for .NET 8" }
$built = $false
for ($attempt = 0; $attempt -lt 8; $attempt++) {
    Copy-Sources
    $buildOut = $null | dotnet build $project -c Release 2>&1
    $buildOut | Out-Host
    if ($LASTEXITCODE -eq 0) { $built = $true; break }

    $dropped = $false
    foreach ($m in [regex]::Matches(($buildOut -join "`n"), '(HaulDeck\w+\.cs)\((\d+),\d+\): error[^\r\n]*')) {
        Write-Host "::warning title=Deck plugin build::$($m.Value)"
        foreach ($f in (Features-At $m.Groups[1].Value ([int]$m.Groups[2].Value))) {
            if ($features.Remove($f)) { Note "Turning off $f for this Loupedeck version"; $dropped = $true }
        }
    }
    if (-not $dropped) {
        if ($triedNet8) {
            Note ".NET 8 build failed, using the template's own .NET version instead"
            Set-Content $csproj.FullName $origProj -Encoding UTF8
            $triedNet8 = $false
            continue
        }
        break
    }
}
Note ("Target: " + ((Select-String -Path $csproj.FullName -Pattern '<TargetFramework>[^<]+' | Select-Object -First 1).Matches[0].Value))
if (-not $built) { Write-Host "::error title=Deck plugin::build failed"; exit 1 }
Note ("Built with: " + ($features -join ", "))
Set-Content -Path (Join-Path $OutDir "features.txt") -Value ($features -join ",")

# 5. Package: the folder that holds metadata\LoupedeckPackage.yaml is the plugin package.
$yaml = Get-ChildItem $project -Recurse -Filter LoupedeckPackage.yaml |
    Where-Object { $_.FullName -match '\\bin\\' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $yaml) { Write-Host "::error title=Deck plugin::no built package found"; exit 1 }
$pkg = Split-Path (Split-Path $yaml.FullName)
# Never ship Loupedeck's own files, only ours.
Get-ChildItem $pkg -Recurse -Include PluginApi.dll,PluginApi.xml | Remove-Item -Force -ErrorAction SilentlyContinue
$lplug = Join-Path $OutDir "HaulDeck.lplug4"
Compress-Archive -Path "$pkg\*" -DestinationPath "$lplug.zip" -Force
Move-Item "$lplug.zip" $lplug -Force
Note ("Packaged HaulDeck.lplug4 ({0:N0} KB)" -f ((Get-Item $lplug).Length / 1KB))
