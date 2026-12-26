#requires -Version 7.2
param([Parameter(Mandatory)][string]$Notes,[string]$Game,[string]$Profile,
      [string]$Keys="$env:LOCALAPPDATA\CoopLabPublisher-20261226",[switch]$DryRun)
$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot/.."
try{
    . "$PSScriptRoot/GitHub.ps1"
    if(!(Test-Path "$Keys/private.pem")){throw 'Missing publisher key'}
    if($Notes.Length -gt 250){throw 'Use a short public release note'}
    dotnet build ReleaseTool -c Release
    if($LASTEXITCODE){throw 'Publisher build failed'}
    dotnet build Tests -c Release
    if($LASTEXITCODE){throw 'Tests build failed'}
    $test="Tests/bin/Release/net10.0/CoopLab.Tests.dll"
    dotnet $test
    if($LASTEXITCODE){throw 'Tests failed'}
    $tool='ReleaseTool/bin/Release/net10.0/CoopLab.ReleaseTool.dll'
    if(!$Game -or !$Profile){
        $loc=dotnet $test locate | ConvertFrom-Json
        if(!$Game){$Game=$loc.steamGame}
        if(!$Profile){$Profile=$loc.steamProfile}
        if(!$Game -or !$Profile){throw 'No unambiguous Steam profile. Specify -Game and -Profile.'}
    }
    $catalog=Invoke-CoopApi '/contents/pack.json?ref=main'
    $bytes=[Convert]::FromBase64String($catalog.content)
    $info=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String(([Text.Encoding]::UTF8.GetString($bytes)|ConvertFrom-Json).payload))|ConvertFrom-Json
    $next=1+[int]$info.build
    $base=[IO.Directory]::CreateDirectory("$PWD/artifacts").FullName
    [IO.File]::WriteAllBytes("$base/previous.json",$bytes)
    $out="$base/full-$next"
    if(!(Test-Path -LiteralPath $out)){
        dotnet $tool pack $Game $Profile ReleaseTool/Engines.json $next $out "$Keys/private.pem" "$base/previous.json" $Notes
        if($LASTEXITCODE){throw 'Packing failed. Inspect the incomplete staging folder before retrying.'}
    }
    if(!(Test-Path "$out/pack.json")){throw 'Incomplete previous staging directory'}
    $candidate=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String((Get-Content "$out/pack.json" -Raw|ConvertFrom-Json).payload))|ConvertFrom-Json
    if($candidate.build -ne $next -or $candidate.description -cne $Notes){throw "Existing draft $out differs. Check it before retry."}
    & "$PSScriptRoot/Inspect.ps1" $out
    dotnet $test $Game $out "$base/acceptance" App/ReleaseTrust.json $Profile
    if($LASTEXITCODE){throw 'Profile differs from candidate'}
    if($DryRun){'Verified. No publication.';return}
    $files=@(Get-ChildItem "$out/*.zip") + @(Get-Item "$out/pack.json")
    Publish-CoopAssets "full-$next" "CoopLab • сборка $next" $Notes $files $true
    foreach($part in $candidate.parts){
        if($part.build -ne $next){continue}
        $uri="https://github.com/$repository/releases/download/full-$next/$($part.hash).zip"
        Invoke-WebRequest $uri -OutFile "$base/readback.zip" -TimeoutSec 120
        if((Get-FileHash "$base/readback.zip").Hash -cne $part.hash){throw 'Published bytes differ'}
    }
    $content=[Convert]::ToBase64String([IO.File]::ReadAllBytes("$out/pack.json"))
    $sent=Invoke-CoopApi '/contents/pack.json' PUT @{message="Release verified CoopLab build $next";content=$content;sha=$catalog.sha;branch='main'}
    $sent.commit.html_url
}finally{Pop-Location}
