param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference='Stop'
$owners=Get-Content "$PSScriptRoot/../ReleaseTool/Included.txt"
$extra=@(
'Mods/zz-livetest-mod-rwmt.multiplayercompatibility/Assemblies/CoopLab.CommonSenseBillReload.dll',
'Mods/zz-livetest-mod-kamikadza13.combatextended/From_patches/VanillaExpanded_VWEHW/Languages/Russian/DefInjected/ThingDef/CoopLab-MVCF-ReloadLabel-RU.xml',
'Mods/zz-livetest-mod-rw.mod.simplestairs/CoopLab-FloorFence.txt',
'Mods/zz-livetest-mod-soa.compactworkbenches/CoopLab-ThrusterGuard.txt')
$meta=0;$own=0;$settings=0
foreach($file in Get-ChildItem -LiteralPath $Folder -Filter '*.zip'){
    if($file.BaseName -cne (Get-FileHash $file.FullName).Hash){throw 'Digest mismatch'}
    $archive=[IO.Compression.ZipFile]::OpenRead($file.FullName)
    try{
        foreach($item in $archive.Entries){
            $path=$item.FullName
            if($path -ceq 'index.json'){$meta++;continue}
            if($path -match '(^|/)\.\.(/|$)|\\|:|doorsandcorners|prepatcher|[.]rws|steam_api|Assembly-CSharp'){throw "Unexpected file $path"}
            if($path -match '^Config/(ModsConfig|PrisonLabor_Prefs|CameraPlusDefaultRules|Mod_[^/]+)\.xml$' -and $path -notmatch 'Multiplayer'){$settings++;continue}
            if($path -cin $extra){$own++;continue}
            if($path -match '^Mods/([^/]+)/.+\.(xml|dll)$' -and $Matches[1] -cin $owners){
                if($item.Name -like '*.dll' -and $item.Name -notmatch '^(CoopLab\.|AuditPacketF\.|CbfRwmtSleep\.dll)'){throw "Unexpected DLL $path"}
                $own++;continue
            }
            throw "Not a CoopLab patch $path"
        }
    }finally{$archive.Dispose()}
}
"Only $meta JSON indexes, $own CoopLab files and $settings shared config files."
