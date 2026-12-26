using CoopLab.Core;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

void Assert(bool good,string message){if(!good)throw new Exception(message);}
async Task Reject(Func<Task> action){
    try{await action();}
    catch(Exception e)when(e is UpdateException or IOException or CryptographicException or OperationCanceledException){return;}
    throw new Exception("Unexpected success");
}
Version ver=new(1,0,0);
if(args is ["locate"]&&OperatingSystem.IsWindows()){
    var found=WindowsFolderDiscovery.Detect();
    Console.WriteLine(JsonSerializer.Serialize(found,Wire.Json));return;
}
if(args is ["detect"]&&OperatingSystem.IsWindows()){
    var result=WindowsFolderDiscovery.Detect();
    Console.WriteLine($"Game {result.Game}, Steam {result.SteamGame}, profile {result.SteamProfile}, options {result.HasSteamOptions}, {result.Sources.Length} sources");
    return;
}
if(args is ["swap",var oldApp,var newApp]){
    var path=Path.GetFullPath(oldApp);
    var key=JsonDocument.Parse(File.ReadAllBytes("App/ReleaseTrust.json")).RootElement.GetProperty("publicKey").GetString()!;
    var envelope=File.ReadAllBytes("launcher.json");
    var current=new Version(0,2,2);
    var next=LauncherUpdate.Verify(envelope,key,current,null);
    var digest=Wire.ShaFile(path);
    var detached=LauncherUpdate.Prepare(path,envelope,File.ReadAllBytes(newApp),key,current);
    await Reject(()=>LauncherUpdate.AtomicSwapAsync(detached,digest,next,()=>Task.FromResult(false)));
    Assert(Wire.ShaFile(path)==digest,"rollback failed");
    detached=LauncherUpdate.Prepare(path,envelope,File.ReadAllBytes(newApp),key,current);
    await LauncherUpdate.AtomicSwapAsync(detached,digest,next,()=>Task.FromResult(true));
    Assert(Wire.ShaFile(path)==next.Sha256,"swap failed");
    Console.WriteLine("Signed EXE and rollback verified in scratch.");return;
}
if(args is ["compare",var source,var profilePath,var staging]){
    var path=Path.GetFullPath(staging);
    var key=JsonDocument.Parse(File.ReadAllBytes("App/ReleaseTrust.json")).RootElement.GetProperty("publicKey").GetString()!;
    var pack=Wire.VerifySigned<Pack>(File.ReadAllBytes(Path.Combine(path,"Game","cooplab.signed")),key);
    pack.Validate(1,ver);
    var local=new Ready(Path.Combine(path,"Game"),path,Pack.Detect(source,pack.Game),pack);
    pack.Check(local.Game,Path.Combine(path,"Config"),default);
    pack.CheckOriginal(source,profilePath,local,default);
    Console.WriteLine($"Read-only verified build {pack.Build} and original: {pack.Parts.Sum(b=>b.Count)} files, {pack.Order.Length} IDs");
    return;
}
if(args is [var gamePath,var dir,var target,var trust,..]){
    var config=JsonDocument.Parse(File.ReadAllBytes(trust)).RootElement;
    var publicKey=config.GetProperty("publicKey").GetString()!;
    var repo=config.GetProperty("repository").GetString()!;
    using var http=new ReleaseTransport(repo,publicKey);
    var signedPack=dir=="web"?await Install.Catalog(repo,default):File.ReadAllBytes(Path.Combine(dir,"pack.json"));
    var release=Wire.VerifySigned<Pack>(signedPack,publicKey);
    var instance=new Install(target,publicKey,ver);
    int reads=0;
    var result=await instance.Sync(gamePath,signedPack,(b,ct)=>{
        reads++;
        if(dir=="web"||!File.Exists(Path.Combine(dir,b.Hash+".zip")))return http.Get($"full-{b.Build}/{b.Hash}.zip",b.Bytes,ct);
        return File.ReadAllBytesAsync(Path.Combine(dir,b.Hash+".zip"),ct);
    },(s,n)=>Console.WriteLine($"{n}% {s}"),default);
    if(args.Length==5){
        release.CheckOriginal(gamePath,args[4],result,default);Console.WriteLine("Steam profile matched.");
    }
    Console.WriteLine($"{result.Store} {result.Release.Order.Length} IDs, {release.Parts.Sum(b=>b.Count)} files verified, {reads} fetches, args {result.Command().ArgumentList[0]}");
    return;
}
using var signer=RSA.Create(2048);
string pub=signer.ExportSubjectPublicKeyInfoPem();
byte[] Sign(object thing){
    var bytes=JsonSerializer.SerializeToUtf8Bytes(thing,Wire.Json);
    var signature=signer.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(bytes),Convert.ToBase64String(signature)),Wire.Json);
}
var root=Directory.CreateTempSubdirectory("cooplab-test-").FullName;
try{
    var app=new AppRelease(1,"cooplab-app","1.1.0","",4,Wire.Sha([1,2,3,4]));
    Assert(LauncherUpdate.Verify(Sign(app),pub,ver,null)==app,"app signature");
    await Reject(()=>Task.FromResult(LauncherUpdate.Verify(Sign(app),pub,ver,new Version(2,0,0))));
    foreach(var bad in new[]{"Mods/../x","Mods/a/b:stream","Config/Prefs.xml","Mods/x/NUL.txt","Mods/x/a\\b","/Mods/x/b"})
        await Reject(()=>Task.FromResult(Pack.Target(root,bad)));
    var game=Path.Combine(root,"игра с пробелами");
    void Write(string rel,string text){
        var path=Path.Combine(game,rel);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,text);
    }
    Write("RimWorld.exe","stub");
    Write("Version.txt","test");
    Write("Mods/own/file","original");
    string About(string id)=>"<ModMetaData><packageId>"+id+"</packageId></ModMetaData>";
    foreach(var d in Pack.Dlc)Write("Data/"+d+"/About/About.xml",About(Pack.Official(d)));
    var ids=Pack.Dlc.Select(Pack.Official).Append("local.patch").ToArray();
    var entries=new Dictionary<string,string>{
        ["Config/ModsConfig.xml"]="<ModsConfigData><activeMods>"+string.Concat(ids.Select(x=>"<li>"+x+"</li>"))+"</activeMods></ModsConfigData>",
        ["Mods/patch/About/About.xml"]=About("local.patch"),
        ["Mods/patch/Assemblies/patch.dll"]="test"
    };

    byte[] data;
    using(var ms=new MemoryStream()){
        using(var z=new ZipArchive(ms,ZipArchiveMode.Create,true)){
            foreach(var pair in entries){using var s=z.CreateEntry(pair.Key).Open();s.Write(Encoding.UTF8.GetBytes(pair.Value));}
        }
        data=ms.ToArray();
    }
    var block=new Block(1,Wire.Sha(data),data.Length,Pack.Stamp(entries.Select(e=>(e.Key,Wire.Sha(Encoding.UTF8.GetBytes(e.Value))))),entries.Count,entries.Values.Sum(x=>x.Length));
    var pins=new[]{"Assembly-CSharp.dll","RimWorld.dll","UnityStubs.dll"};
    var stores=new[]{"steam","gog"}.Select(store=>new EngineStore(store,pins.Select(name=>new EnginePin(name,store.Length,Wire.Sha(Encoding.UTF8.GetBytes(store)))).ToArray())).ToArray();
    var p=new Pack(Pack.Format,1,"1.0.0",new("test",stores),ids,["patch"],[block],"test");
    p=p with {Trace=new TraceOptions(1000,"Slow")};
    var signed=Sign(p);
    foreach(var store in stores){
        foreach(var f in pins)Write(f,store.Platform);
        var client=new Install(Path.Combine(root,store.Platform),pub,ver);
        int reads=0;
        Task<Ready> Sync(byte[] manifest)=>client.Sync(game,manifest,(_,_)=>{reads++;return Task.FromResult(data);},(_,_)=>{},default);
        var changed=signed.ToArray();changed[changed.Length/2]^=1;
        await Reject(()=>Sync(changed));
        using(var stop=new CancellationTokenSource()){
            await Reject(()=>client.Sync(game,signed,(_,_)=>{stop.Cancel();return Task.FromCanceled<byte[]>(stop.Token);},(_,_)=>{},stop.Token));
            Assert(!Directory.Exists(Path.Combine(client.Home,"Game")),"cancelled download activated");
        }
        var ready=await Sync(signed);
        Assert(ready.Store.ToLowerInvariant()==store.Platform,"platform");
        Assert(ready.Command().ArgumentList.Single()=="-savedatafolder="+ready.Profile,"args");
        var dll=Path.Combine(ready.Game,"Mods/patch/Assemblies/patch.dll");
        string user=Path.Combine(ready.Profile,"Config/Mod_zz_Multiplayer.xml");
        File.WriteAllText(user,"player");
        string mp=Path.Combine(ready.Profile,"Config/Mod_zz-livetest-mod-rwmt.multiplayer_Multiplayer.xml");
        File.WriteAllText(mp,"<SettingsBlock><ModSettings><username>Guest</username><desyncTracesRadius>2</desyncTracesRadius></ModSettings></SettingsBlock>");
        File.WriteAllText(dll,"broken");
        await Sync(signed);
        Assert(File.ReadAllText(mp).Contains("<username>Guest</username>")&&Pack.ReadTrace(Path.GetDirectoryName(mp)!)==p.Trace,"personal data or trace settings");
        Assert(File.ReadAllText(user)=="player"&&File.ReadAllText(dll)=="test"&&reads==1,"cache repair");
        File.WriteAllText(Path.Combine(ready.Game,"Mods/extra"),"extra");
        File.WriteAllBytes(Path.Combine(client.Home,"Cache",block.Hash+".zip"),[1]);
        await Sync(signed);Assert(reads==2,"bad cache");
        var stage=Path.Combine(client.Home,"Stage");
        var previous=Path.Combine(client.Home,"Previous");
        Directory.Delete(previous,true);Directory.CreateDirectory(previous);
        Directory.CreateDirectory(Path.Combine(stage,"Config"));
        File.WriteAllText(Path.Combine(client.Home,"switching"),"switch");
        Directory.Move(ready.Game,Path.Combine(previous,"Game"));
        Directory.CreateDirectory(ready.Game);
        await Sync(signed);
        Assert(File.ReadAllText(dll)=="test"&&File.ReadAllText(user)=="player","interrupted switch");
        await Sync(Sign(p with {Build=2}));
        Assert(File.Exists(Path.Combine(previous,"Game","cooplab.signed")),"previous missing");await Reject(()=>Sync(signed));
        Assert(File.ReadAllText(Path.Combine(game,"Mods/own/file"))=="original","source changed");
        Write(pins[0],"bad");await Reject(()=>Sync(Sign(p with {Build=2})));
        Console.WriteLine(store.Platform+" OK");
    }
    File.Delete(Path.Combine(game,"Data/Odyssey/About/About.xml"));
    await Reject(()=>Task.FromResult(Pack.Detect(game,p.Game)));
    Console.WriteLine("PASS signatures, app floor, paths, stores, clean install, corruption, cache, upgrade, downgrade, config, original, DLC");
}finally{Directory.Delete(root,true);}
