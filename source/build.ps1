param([string]$GameRoot, [string]$OutputDirectory, [ValidateSet('KK','KKS')][string]$Game='KK')
$ErrorActionPreference='Stop'
$sunshine=$Game -eq 'KKS'
if (!$GameRoot) { $GameRoot=if ($sunshine) { $env:KKS_ROOT } else { $env:KOIKATU_ROOT } }
if (!$OutputDirectory) { $OutputDirectory=Join-Path $PSScriptRoot $(if ($sunshine) { '../build/KKS' } else { '../build' }) }
if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    throw 'Pass -GameRoot with the installation folder for the selected game.'
}
$compiler=Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'
$sourceFiles=@(Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | Sort-Object Name)
$output=New-Item -ItemType Directory -Force -Path $OutputDirectory
$maker=if ($sunshine) { 'KoikatsuSunshine' } else { 'Koikatu' }
foreach($application in @('CharaStudio',$maker)) {
    $managed=Join-Path $GameRoot ($application+'_Data/Managed')
    $dll=if($application -eq 'CharaStudio'){"${Game}_TexturePainting.dll"}else{"${Game}_TexturePainting.MakerCompileCheck.dll"}
    $arguments=@('/nologo','/target:library','/optimize+','/warn:4','/warnaserror+','/nostdlib+',('/out:'+(Join-Path $output.FullName $dll)))
    foreach($name in @('mscorlib','System','System.Core','UnityEngine','UnityEngine.UI','Assembly-CSharp')) {
        $arguments+='/reference:'+(Join-Path $managed ($name+'.dll'))
    }
    if ($sunshine) {
        $arguments+='/define:KKS'
        $arguments+=@(Get-ChildItem -LiteralPath $managed -File -Filter 'UnityEngine.*Module.dll' | ForEach-Object { '/reference:'+$_.FullName })
        foreach ($name in 'netstandard','Assembly-CSharp-firstpass') { $arguments+='/reference:'+(Join-Path $managed ($name+'.dll')) }
    }
    $extendedSave=if ($sunshine){'plugins/KKS_BepisPlugins/KKS_ExtensibleSaveFormat.dll'}else{'plugins/KK_BepisPlugins/ExtensibleSaveFormat.dll'}
    foreach($reference in @('core/BepInEx.dll','core/0Harmony.dll',("plugins/"+$Game+"API.dll"),$extendedSave)) {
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
