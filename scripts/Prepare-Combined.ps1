[CmdletBinding()]
param([Parameter(Mandatory)][string]$TrialZip,[Parameter(Mandatory)][string]$R3Zip,[Parameter(Mandatory)][string]$Output)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function CheckHash([string]$path,[string]$hash){
  if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $hash){throw 'Source archive digest mismatch.'}
}
CheckHash $TrialZip 'E110A41515BB9E8DF8DCC87423796A67926C5255435AD7373CAE4EAE6810F86A'
CheckHash $R3Zip '74D096DC0F37C3E5FF28B31D404436F87AF7DE1CC81FAA08CA0F768510E7185E'
$out=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $out){throw 'Use a new empty staging output.'}
if([IO.Path]::GetFileName($out) -notmatch '^pack-v4-staging(?:-[a-zA-Z0-9._-]+)?$'){throw 'Choose a pack-v4-staging output folder.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$trial=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $TrialZip).ProviderPath)
$r3=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $R3Zip).ProviderPath)
function Entry($zip,[string]$name){
  $entries=@($zip.Entries|Where-Object {$_.FullName -ceq $name})
  if($entries.Count -ne 1 -or $entries[0].Length -gt 16777216){throw 'Required archive entry absent or oversized.'}
  $st=$entries[0].Open();$m=[IO.MemoryStream]::new()
  try{$st.CopyTo($m);return ,$m.ToArray()}finally{$st.Dispose();$m.Dispose()}
}
function Json($zip,[string]$name){[Text.Encoding]::UTF8.GetString((Entry $zip $name))|ConvertFrom-Json}
function Sha([byte[]]$data){[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))}
try{
  $old=@(Json $trial 'ACTIVE-ORDER-189.json')+@('cooplab.abi.startupwitness.r3')
  $m=Json $trial 'TRIAL-MANIFEST.json'; $new=$old+@($m.orderSuffix)
  if($old.Count -ne 190 -or $new.Count -ne 193 -or $m.gameplayAdmission){throw 'Not the exact controlled trial.'}
  $eng=@(Json $trial 'ENGINE-PINS.json'|ForEach-Object {@{platform=$_.platform;files=@($_.files|ForEach-Object{@{name=$_.name;bytes=$_.bytes;sha256=$_.sha256}})}})
  $rows=[Collections.Generic.List[object]]::new()
  foreach($s in @(Json $trial 'REPLACEMENTS.json')){
    $rows.Add(@{packageId=$s.packageId;relativePath=$s.relativeDll;newDirectory=$null;beforeSha256=$s.replacementSha256;sha256=$s.replacementSha256;bytes=$s.replacementBytes;blob=($s.replacementSha256.ToLowerInvariant()+'.bin')})
  }
  foreach($rel in @('About/About.xml','Assemblies/CoopLab.AbiStartupWitness.dll')){
    $d=Entry $r3 ('Startup-Witness/CoopLab-AbiStartupWitness/'+$rel); $sha=Sha $d
    $rows.Add(@{packageId='cooplab.abi.startupwitness.r3';relativePath=$rel;newDirectory=$null;beforeSha256=$sha;sha256=$sha;bytes=$d.Length;blob=($sha.ToLowerInvariant()+'.bin')})
  }
  $map=@{'CoopLab-ExposedPawnFood-R1'='cooplab.compat.exposedpawnfood.r1';'CoopLab-PhaseRngDiagnostics-R1'='cooplab.phase-rng.diagnostics.r1';'CoopLab-GuestDiagnosticRelay-R1'='cooplab.guest.diagnostics.relay.r1'}
  $assets=@{}
  foreach($s in $m.manifest | Where-Object path -Like 'Mods/*'){
    if($s.path -cnotmatch '^Mods/(CoopLab-[A-Za-z0-9-]+)/(About/About\.xml|LoadFolders\.xml|1\.7/Assemblies/CoopLab\.[A-Za-z0-9.]+\.dll)$'){throw 'Disallowed payload path.'}
    $folder=$Matches[1];$rel=$Matches[2];$pkg=$map[$folder]
    if(!$pkg){throw 'Unrecognised CoopLab owner.'}
    $b=Entry $trial $s.path; $sha=Sha $b
    if($sha -cne $s.sha256 -or $b.Length -ne $s.bytes){throw 'Payload digest mismatch.'}
    $blob=$sha.ToLowerInvariant()+'.bin';$assets[$blob]=$b
    $rows.Add(@{packageId=$pkg;relativePath=$rel;newDirectory=$folder;beforeSha256=$null;sha256=$sha;bytes=$b.Length;blob=$blob})
  }
  if($rows.Count -ne 18 -or $assets.Count -ne 7){throw 'Unexpected payload scope.'}
  $data=[ordered]@{
    schema=1;version=4;name='R3 Combined Trial R2';channel='test'
    notes="Пробный переход 190 → 193. Точечный кандидат исправления загрузки пешек и две диагностические надстройки. Использовать на новом мире после согласия участников. Автоматический отчёт передаётся только при включённом разрешении обеих сторон. Реальная игра и передача ещё не подтверждены."
    gameVersion='1.7.5041 rev1065';engines=$eng;beforeOrder=$old;afterOrder=$new;files=$rows.ToArray()
    readOnlyPins=@(
      @{packageId='brrainz.harmony';relativePath='1.7/Assemblies/0Harmony.dll';sha256='14F05294C3D35EA3E45B15E73DE5ADA2E5FFE61C6A867DCEFD07DADCEA517981'}
      @{packageId='rwmt.multiplayer';relativePath='1.7/Assemblies/0MultiplayerAPI.dll';sha256='863766DF5FD24A31EDA1E59947F026ABD5B8DC99CB0D7BCA6A8A3D356B65AD8D'}
      @{packageId='rwmt.multiplayer';relativePath='1.7/Assemblies/MultiplayerLoader.dll';sha256='BEF876DD0DBE7B90109E3B2AB7B58FAD7B62CA9B8C0584C49D9FB841AD3BCF4F'}
      @{packageId='rwmt.multiplayer';relativePath='1.7/AssembliesCustom/Multiplayer.dll';sha256='BC027F9EC1730DACEC8F676A6804C2DBFFA6766145A6657A0A6A9B9F94AD0B65'}
      @{packageId='rwmt.multiplayer';relativePath='1.7/AssembliesCustom/MultiplayerCommon.dll';sha256='2A9355D1FCEB59D1CFB0384EF473C8DCB05EFDB5AE80CABFE97A7818F0E1BC7D'}
    )
  }
  [IO.Directory]::CreateDirectory((Join-Path $out 'pack-v4'))|Out-Null
  [IO.File]::WriteAllText((Join-Path $out 'release.json'),($data|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
  foreach($name in $assets.Keys){[IO.File]::WriteAllBytes((Join-Path $out "pack-v4/$name"),$assets[$name])}
  "STAGED 190->193: 10 guard-only pins, 8 new paths, 7 distinct owned blobs."
}finally{$trial.Dispose();$r3.Dispose()}
