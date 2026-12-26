using System.Diagnostics;
using System.Security.Cryptography;

namespace CoopLab.Core;

public sealed record Ready(string Game,string Profile,string Store,Pack Release)
{
    public ProcessStartInfo Command(){
        var command=new ProcessStartInfo(Path.Combine(Game,"RimWorld.exe")){WorkingDirectory=Game,UseShellExecute=false};
        command.ArgumentList.Add("-savedatafolder="+Profile);
        return command;
    }
}

public sealed class Install(string root,string pub,Version version)
{
    public string Home {get;}=Path.GetFullPath(root);
    string At(string name)=>Safety.Inside(Home,name);
    string Config=>At("Profile/Config");
    string Game=>At("Game");
    public static void Atomic(string path,byte[] data)
    {
        Safety.Plain(path);
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        using(var s=new FileStream(tmp,FileMode.CreateNew)){s.Write(data);s.Flush(true);}
        File.Move(tmp,path,true);
    }

    void ManagedGameClosed()
    {
        foreach(var p in Process.GetProcessesByName("RimWorld")){
            using(p){
                try{
                    var executable=p.MainModule?.FileName;
                    if(executable==null||Safety.Below(Game,executable))throw new UpdateException("Закрой игру из профиля CoopLab.");
                }
                catch(System.ComponentModel.Win32Exception){throw new UpdateException("Не удалось проверить запущенный RimWorld. Закрой его и повтори.");}
                catch(InvalidOperationException)when(p.HasExited){}
            }
        }
    }
    public static void Closed()
    {
        if(Safety.Running())throw new UpdateException("Закрой RimWorld и повтори.");
    }
    public static async Task<byte[]> Catalog(string repo,CancellationToken cancel,bool launcher=false)
    {
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
            {Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=Wire.MaxManifest};
        var file=launcher?"launcher.json":"pack.json";
        return await client.GetByteArrayAsync($"https://raw.githubusercontent.com/{repo}/main/{file}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}",cancel);
    }
    static void ClearStage(string directory)
    {
        if(!Directory.Exists(directory))return;
        Safety.Plain(directory);
        foreach(var path in Pack.Walk(directory))File.SetAttributes(path,FileAttributes.Normal);
        Directory.Delete(directory,true);
    }
    void ClearMissingReports(){
        foreach(var name in new[]{"Missing.txt","Missing.html"}){
            try{var path=At(name);if(File.Exists(path))File.Delete(path);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or UpdateException){ /* Optional report cleanup must not invalidate a verified profile. */ }
        }
    }
    void Recover()
    {
        if(!File.Exists(At("switching")))return;
        foreach(var (target,sub) in new[]{(Game,"Game"),(Config,"Config")}){
            string old=At("Previous/"+sub),next=At("Stage/"+sub);
            if(!Directory.Exists(next)&&Directory.Exists(target))Directory.Move(target,next);
            if(Directory.Exists(old))Directory.Move(old,target);
        }
        File.Delete(At("switching"));
    }
    void Commit()
    {
        ManagedGameClosed();
        ClearStage(At("Previous"));
        Directory.CreateDirectory(At("Previous"));
        Atomic(At("switching"),[1]);
        try{
            if(Directory.Exists(Game))Directory.Move(Game,At("Previous/Game"));
            if(Directory.Exists(Config))Directory.Move(Config,At("Previous/Config"));
            Directory.Move(At("Stage/Game"),Game);
            Directory.Move(At("Stage/Config"),Config);
            File.Delete(At("switching"));
        }catch{Recover();throw;}
    }
    static IEnumerable<string> LocalFiles(string source)
    {
        foreach(var f in Directory.GetFiles(source)){
            var ext=Path.GetExtension(f).ToLowerInvariant();
            if(ext is ".dll" or ".exe" or ".vdf" or ".txt" or ".info" or ".json" or ".zip" or ".jpg" or ".ico"
                &&!Path.GetFileName(f).StartsWith("unins",StringComparison.OrdinalIgnoreCase)){
                Safety.Plain(f);yield return f;
            }
        }
        foreach(var dir in new[]{"Data","vulkan","RimWorld_Data","MonoBleedingEdge","Plugins"}){
            var root=Safety.Inside(source,dir);
            if(Directory.Exists(root))foreach(var path in Pack.Walk(root))yield return path;
        }
    }
    static string Hash(string f){
        using var input=File.OpenRead(f);return Convert.ToHexString(SHA256.HashData(input));
    }
    static void LocalGame(string source,string dest,bool copy,CancellationToken ct)
    {
        Safety.Plain(dest);
        var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in LocalFiles(source)){
            ct.ThrowIfCancellationRequested();
            var path=Path.Combine(dest,Path.GetRelativePath(source,f));
            expected.Add(path);
            if(copy){
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(f,path);
            }else{
                if(!File.Exists(path)||new FileInfo(path).Length!=new FileInfo(f).Length||Hash(path)!=Hash(f))
                    throw new UpdateException("Обновилась локальная игра.");
            }
        }
        if(!copy&&LocalFiles(dest).Any(f=>!expected.Contains(f)))throw new UpdateException("Обнаружены лишние файлы игры.");
    }
    public async Task<Ready> Sync(string source,byte[] signed,
        Func<Block,CancellationToken,Task<byte[]>> fetch,Action<string,int> progress,CancellationToken cancel,string extra="",string[]? locations=null)
    {
        ManagedGameClosed();
        source=Safety.FullDir(source);
        Safety.Plain(Home);
        if(Safety.Below(Home,source)||Safety.Below(source,Home)||Home.Equals(source,StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Выбери исходную установку Steam или GOG.");
        Directory.CreateDirectory(Home);
        using var gate=new FileStream(At("sync.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Recover();
        var p=Wire.VerifySigned<Pack>(signed,pub);
        var saved=At("Game/cooplab.signed");
        int floor=0;
        if(File.Exists(saved)){
            var old=Wire.VerifySigned<Pack>(File.ReadAllBytes(saved),pub);
            floor=old.Build;
            if(old.Build==p.Build&&!signed.SequenceEqual(File.ReadAllBytes(saved)))throw new UpdateException("Конфликт версий сборки.");
        }
        p.Validate(floor,version);
        progress("Проверяю движок и пять DLC…",3);
        var store=Pack.Detect(source,p.Game);
        var ready=new Ready(Game,At("Profile"),store,p);
        if(floor==p.Build){
            try{
                progress("Сверяю игру, моды и настройки…",12);
                Pack.Detect(Game,p.Game);
                LocalGame(source,Game,false,cancel);
                p.Check(Game,Config,cancel);
                ManagedGameClosed();ClearMissingReports();return ready;
            }catch(Exception e)when(e is UpdateException or IOException or System.Xml.XmlException){
                progress("Восстанавливаю сборку из проверенных пакетов…",14);
            }
        }
        var stage=At("Stage");
        var cache=At("Cache");
        Directory.CreateDirectory(cache);
        var bytes=p.Parts.Sum(b=>(long)b.Bytes);
        long missing=p.Parts.Where(b=>!File.Exists(At($"Cache/{b.Hash}.zip"))).Sum(b=>(long)b.Bytes);
        if(new DriveInfo(Path.GetPathRoot(Home)!).AvailableFreeSpace < missing+16L*1024*1024)
            throw new UpdateException("Освободи место для проверенных пакетов.");
        long done=0;
        foreach(var b in p.Parts){
            cancel.ThrowIfCancellationRequested();
            var path=At($"Cache/{b.Hash}.zip");
            if(!File.Exists(path)||new FileInfo(path).Length!=b.Bytes||Hash(path)!=b.Hash){
                for(int attempt=1;;attempt++){
                    progress($"Загружаю пакеты · {done/1048576} из {bytes/1048576} МБ",15+(int)(done*20/bytes));
                    try{
                        var data=await fetch(b,cancel).ConfigureAwait(false);
                        if(data.Length!=b.Bytes||Wire.Sha(data)!=b.Hash)throw new IOException("Повреждён пакет.");
                        Atomic(path,data);break;
                    }catch(Exception e)when(attempt<3&&!cancel.IsCancellationRequested&&e is HttpRequestException or IOException or TaskCanceledException){
                        await Task.Delay(1000*attempt,cancel);
                    }
                }
            }
            done+=b.Bytes;
        }
        bool archiveSelected=extra!=""&&Path.GetExtension(extra).Equals(".zip",StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(extra);
        using var sources=new Sources([Path.Combine(Game,"Mods"),Path.Combine(source,"Mods"),archiveSelected?"":extra,
            extra==""||archiveSelected?"":Path.Combine(extra,"Mods"),..locations??[],
            Path.GetFullPath(Path.Combine(source,"../../workshop/content/294100"))],archiveSelected?extra:null);
        void RequireSources(bool prepared=false){
            if(sources.Missing.Count==0)return;
            Atomic(At("Missing.txt"),System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine,sources.Missing.Values)));
            Atomic(At("Missing.html"),System.Text.Encoding.UTF8.GetBytes(MissingReport.Html(sources)));
            throw new MissingSourcesException(sources.Missing.Count,prepared);
        }
        for(int i=0;i<p.Parts.Length;i++){
            progress($"Проверяю наличие точных модов · пакет {i+1} из {p.Parts.Length}",35+13*i/p.Parts.Length);
            var b=p.Parts[i];
            p.Preflight(stage,b,File.ReadAllBytes(At($"Cache/{b.Hash}.zip")),cancel,sources);
        }
        RequireSources();
        cancel.ThrowIfCancellationRequested();
        ClearStage(stage);
        if(new DriveInfo(Path.GetPathRoot(Home)!).AvailableFreeSpace < LocalFiles(source).Sum(f=>new FileInfo(f).Length)+p.Parts.Sum(b=>b.Size)+512L*1024*1024)
            throw new UpdateException("Освободи место на системном диске для отдельной копии и резерва.");
        progress("Готовлю отдельную копию RimWorld…",50);
        var next=At("Stage/Game");
        Directory.CreateDirectory(next);
        Directory.CreateDirectory(At("Profile"));
        LocalGame(source,next,true,cancel);
        for(int i=0;i<p.Parts.Length;i++){
            progress($"Устанавливаю моды · пакет {i+1} из {p.Parts.Length}",54+32*i/p.Parts.Length);
            var b=p.Parts[i];
            p.Extract(stage,b,File.ReadAllBytes(At($"Cache/{b.Hash}.zip")),cancel,sources);
        }
        RequireSources(prepared:true);
        Directory.Move(At("Stage/Mods"),At("Stage/Game/Mods"));
        string nextConfig=At("Stage/Config");
        if(Directory.Exists(Config)){
            foreach(var path in Pack.Walk(Config)){
                var rel=Path.GetRelativePath(Config,path);
                if(Pack.Shared(rel))continue;
                string dest=Path.Combine(nextConfig,rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(path,dest);
            }
        }
        p.SetTrace(nextConfig);
        progress("Проверяю контрольные суммы и порядок загрузки…",88);
        Pack.Detect(next,p.Game);
        LocalGame(source,next,false,cancel);
        p.Check(next,nextConfig,cancel);
        Atomic(At("Stage/Game/cooplab.signed"),signed);
        cancel.ThrowIfCancellationRequested();
        progress("Переключаю профиль…",98);Commit();
        ClearMissingReports();
        return ready;
    }
}
