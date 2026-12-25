param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$UmmDir = "$env:USERPROFILE\AppData\LocalLow\Owlcat Games\Warhammer 40000 Rogue Trader\UnityModManager"
)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'WH40KRT_Data/Managed'
$sdk = dotnet --list-sdks | Where-Object { $_ -match '^9\.0\.\d+ ' } | Select-Object -Last 1
if ($sdk -notmatch '^(9\.0\.\d+) \[(.+)\]') { throw 'Install the .NET 9 SDK.' }
$csc = Join-Path $Matches[2] "$($Matches[1])/Roslyn/bincore/csc.dll"
$info = Get-Content "$PSScriptRoot/Info.json" -Raw | ConvertFrom-Json
$out = Join-Path $PSScriptRoot 'build'
$folder = Join-Path $out 'LargeShipGridFix'
New-Item -ItemType Directory -Force $folder | Out-Null
$files = 'Grid','Rules','Anchors','Ram','Line','Maneuvers','Broadside','SidePointer','Escorts','SmoothTurns','TurnDiagnostics','Lance','RangeUpgrades' |
    ForEach-Object { "$PSScriptRoot/src/$_.cs" }
$refs='mscorlib','Unity.Mathematics','Unity.Collections','Kingmaker.PubSubSystem.Core.Interfaces','StateHasher','System','System.Core','0Harmony','Code','netstandard','Kingmaker.Enums','AstarPathfindingProject','RogueTrader.GameCore','UnityEngine.CoreModule','Owlcat.Runtime.UI','UnityEngine.UI','Unity.TextMeshPro','UniRx','UnityEngine.UIModule','UnityEngine.InputLegacyModule','UnityEngine.PhysicsModule','UnityEngine.IMGUIModule' | ForEach-Object {"/r:$_.dll"}
$dll = Join-Path $folder $info.AssemblyName
dotnet $csc /nologo /noconfig /nostdlib /target:library /optimize+ /deterministic "/r:$UmmDir/UnityModManager.dll" "/lib:`"$managed`"" @refs "/out:$dll" @files
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Copy-Item "$PSScriptRoot/Info.json","$PSScriptRoot/README.txt" $folder -Force
$zip = "$out/Ship-Movement-Fixes-$($info.Version)-UMM.zip"
$archive = [IO.Compression.ZipArchive]::new([IO.File]::Create($zip),[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in 'Info.json','README.txt',$info.AssemblyName) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$folder/$name","LargeShipGridFix/$name") | Out-Null
    }
} finally { $archive.Dispose() }
Write-Output $zip
