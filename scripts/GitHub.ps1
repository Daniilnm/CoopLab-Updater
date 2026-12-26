$ErrorActionPreference='Stop'
$repository='Daniilnm/CoopLab-Updater'
$api="https://api.github.com/repos/$repository"
$env:GIT_TERMINAL_PROMPT='0'
$env:GCM_INTERACTIVE='never'
$credential=("protocol=https"+[char]10+"host=github.com"+[char]10+[char]10) | git credential fill
$line=$credential | Where-Object { $_ -like 'password=*' }
if(!$line){throw 'Sign in to GitHub through Git Credential Manager.'}
$headers=@{Authorization='Bearer '+$line.Substring(9);Accept='application/vnd.github+json'}
function Invoke-CoopApi([string]$path,[string]$method='GET',$data=$null){
    $params=@{Uri=$api+$path;Headers=$headers;TimeoutSec=60;Method=$method}
    if($data){$params.Body=[Text.Encoding]::UTF8.GetBytes(($data|ConvertTo-Json -Depth 6));$params.ContentType='application/json'}
    Invoke-RestMethod @params
}
function Publish-CoopAssets([string]$tag,[string]$title,[string]$notes,[array]$files,[bool]$activate=$false){
    if($tag -notmatch '^(full-[0-9]+|app-v[0-9.]+)$'){throw "Unexpected tag"}
    $release=Invoke-CoopApi '/releases?per_page=100' | ForEach-Object {$_} | Where-Object tag_name -eq $tag | Select-Object -First 1
    if(!$release){
        $release=Invoke-CoopApi '/releases' POST @{tag_name=$tag;name=$title;body=$notes;draft=$true;prerelease=$true;make_latest='false'}
    }
    foreach($file in $files){
        if($file.Name -notmatch '^([A-F0-9]{64}\.zip|pack\.json|CoopLab\.Updater\.exe|CoopLab-[0-9.]+-win-x64\.zip|launcher\.json)$'){throw "Unexpected file"}
        $asset=$release.assets | Where-Object name -eq $file.Name
        if(!$asset){
            if(!$release.draft){throw 'Immutable release'}
            $url="https://uploads.github.com/repos/$repository/releases/$($release.id)/assets?name=$($file.Name)"
            $asset=Invoke-RestMethod -Uri $url -Headers $headers -Method Post -ContentType 'application/octet-stream' -InFile $file.FullName -TimeoutSec 300
        }
        if($file.Length -ne $asset.size -or $asset.digest -ne ('sha256:'+(Get-FileHash $file.FullName).Hash)){throw "Wrong GitHub digest $($file.Name)"}
        "Verified $($file.Name) $($asset.size)"
    }
    if($activate -and $release.draft){
        $check=Invoke-CoopApi "/releases/$($release.id)"
        if($check.assets.Count -ne $files.Count){throw 'Unexpected assets in draft'}
        $live=Invoke-CoopApi "/releases/$($release.id)" PATCH @{draft=$false;prerelease=$true;make_latest='false'}
        $live.html_url
    }
}
