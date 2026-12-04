param([string]$GameRoot=$env:KOIKATU_ROOT, [string]$OutputDirectory=(Join-Path $PSScriptRoot '../build'))
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    throw 'Pass -GameRoot with your Koikatu installation folder, or set KOIKATU_ROOT.'
}
$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'
$sourceFiles=@(Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | Sort-Object Name)
$output=New-Item -ItemType Directory -Force -Path $OutputDirectory
foreach($application in @('CharaStudio','Koikatu')) {
    $managed=Join-Path $GameRoot ($application+'_Data/Managed')
    $dll=if($application -eq 'CharaStudio'){'KK_TexturePainting.dll'}else{'KK_TexturePainting.MakerCompileCheck.dll'}
    $arguments=@('/nologo','/target:library','/optimize+','/warn:4','/warnaserror+','/nostdlib+',('/out:'+(Join-Path $output.FullName $dll)))
    foreach($name in @('mscorlib','System','System.Core','UnityEngine','UnityEngine.UI','Assembly-CSharp')) {
        $arguments+='/reference:'+(Join-Path $managed ($name+'.dll'))
    }
    foreach($reference in @('core/BepInEx.dll','core/0Harmony.dll','plugins/KKAPI.dll','plugins/KK_BepisPlugins/ExtensibleSaveFormat.dll')) {
        $arguments+='/reference:'+(Join-Path $GameRoot ('BepInEx/'+$reference))
    }
    foreach($asset in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Artwork') -File -Filter '*.png'){
        $arguments+='/resource:'+$asset.FullName+',TexturePainting.Artwork.'+$asset.Name
    }
    $arguments+=$sourceFiles.FullName
    $response=Join-Path $output.FullName ($application+'.rsp')
    [IO.File]::WriteAllLines($response,[string[]]($arguments | ForEach-Object {'"'+$_+'"'}))
    & $compiler '/noconfig' ('@'+$response)
    if($LASTEXITCODE){throw "Compile failed for $application"}
}
