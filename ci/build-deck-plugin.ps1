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

$unpack = Join-Path $work "unpacked"
& 7z x $installer "-o$unpack" -y | Out-Null
$api = Find-PluginApi
if (-not $api) {
    foreach ($flags in @("/S", "/quiet /norestart", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")) {
        Note "Trying silent install: $flags"
        $p = Start-Process -FilePath $installer -ArgumentList $flags -PassThru
        if (-not $p.WaitForExit(600000)) { try { $p.Kill() } catch {} }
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
logiplugintool generate HaulDeck
Pop-Location
$project = Join-Path $work "HaulDeckPlugin"
$src = Join-Path $project "src"
if (Test-Path "$src\Actions") { Remove-Item "$src\Actions" -Recurse -Force }
$ours = Join-Path $src "HaulDeck"
New-Item -ItemType Directory -Force -Path $ours | Out-Null
$features = @("HAULDECK_HOLD","HAULDECK_FOLDER_REFRESH","HAULDECK_FOLDER_HOLD","HAULDECK_FOLDER_DIALS","HAULDECK_DIAL_SLOTS","HAULDECK_PRESET_TOUCH")
$header = ($features | ForEach-Object { "#define $_" }) -join "`r`n"
Get-ChildItem "src/DeckPlugin/*.cs" | ForEach-Object {
    Set-Content -Path (Join-Path $ours $_.Name) -Value ($header + "`r`n" + (Get-Content $_.FullName -Raw)) -Encoding UTF8
}

# 4. Build. Point the template at the PluginApi.dll we found, wherever it is.
$csproj = Get-ChildItem $src -Filter *.csproj | Select-Object -First 1
Note "Template project: $($csproj.Name)"
dotnet build $project -c Release "-p:PluginApiDir=$apiDir\" 2>&1 | Tee-Object -Variable buildOut | Out-Host
if ($LASTEXITCODE -ne 0) {
    ($buildOut | Select-String ": error " | Select-Object -First 8) | ForEach-Object { Write-Host "::error title=Deck plugin build::$_" }
    exit 1
}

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
