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
Version ver=new(1,0,2);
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
    var p=new Pack(Pack.Format,1,"1.0.1",new("test",stores),ids,["patch"],[block],"test");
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
    // Regression: a missing external source must fail before rebuilding or clearing Stage.
    foreach(var f in pins)Write(f,"steam");
    string[] externalFolders=["external-one","external-two"];
    var extIds=Pack.Dlc.Select(Pack.Official).Concat(["external.one","external.two","local.patch"]).ToArray();
    var indexed=new SortedDictionary<string,string>(StringComparer.Ordinal){
        ["Config/ModsConfig.xml"]="<ModsConfigData><activeMods>"+string.Concat(extIds.Select(x=>"<li>"+x+"</li>"))+"</activeMods></ModsConfigData>",
        ["Mods/external-one/About/About.xml"]=About("external.one"),
        ["Mods/external-one/file.txt"]="original-one",
        ["Mods/external-two/About/About.xml"]=About("external.two"),
        ["Mods/external-two/file.txt"]="original-two",
        ["Mods/patch/About/About.xml"]=About("local.patch"),
        ["Mods/patch/Assemblies/patch.dll"]="test"
    };
    var extEntries=indexed.Select(e=>new Entry(e.Key,Wire.Sha(Encoding.UTF8.GetBytes(e.Value)),Encoding.UTF8.GetByteCount(e.Value),
        e.Key.StartsWith("Mods/external-one/",StringComparison.Ordinal)?"101":e.Key.StartsWith("Mods/external-two/",StringComparison.Ordinal)?"0":null,null)).ToArray();
    byte[] indexedData;
    using(var ms=new MemoryStream()){
        using(var z=new ZipArchive(ms,ZipArchiveMode.Create,true)){
            foreach(var e in extEntries.Where(x=>x.Workshop==null)){using var stream=z.CreateEntry(e.Name).Open();stream.Write(Encoding.UTF8.GetBytes(indexed[e.Name]));}
            using var indexStream=z.CreateEntry("index.json").Open();JsonSerializer.Serialize(indexStream,extEntries,Wire.Json);
        }
        indexedData=ms.ToArray();
    }
    var indexedBlock=new Block(1,Wire.Sha(indexedData),indexedData.Length,Pack.Stamp(extEntries.Select(e=>(e.Name,e.Sha))),extEntries.Length,extEntries.Sum(e=>e.Length));
    var indexedPack=new Pack(Pack.Format,1,"1.0.1",new("test",stores),extIds,[..externalFolders,"patch"],[indexedBlock],"external preflight",p.Trace);
    var indexedSigned=Sign(indexedPack);
    var preflight=new Install(Path.Combine(root,"first-install"),pub,ver);
    string sentinel=Path.Combine(preflight.Home,"Stage","do-not-rebuild-yet.txt");
    Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);File.WriteAllText(sentinel,"existing stage");
    int indexedFetches=0;List<string> phases=[];
    Task<Ready> SyncIndexed(string source="")=>preflight.Sync(game,indexedSigned,(_,_)=>{indexedFetches++;return Task.FromResult(indexedData);},(message,_)=>phases.Add(message),default,source);
    for(int attempt=0;attempt<2;attempt++){
        phases.Clear();await Reject(()=>SyncIndexed());
        Assert(File.Exists(sentinel),"Missing external mods must not clear preexisting Stage");
        Assert(!Directory.Exists(Path.Combine(preflight.Home,"Stage","Game")),"Missing external mods must not copy the game");
        Assert(!Directory.Exists(Path.Combine(preflight.Home,"Game")),"Unresolved external mods activated");
        Assert(!phases.Any(x=>x.Contains("Готовлю отдельную копию")||x.Contains("Устанавливаю моды")),"Missing mods entered expensive install stages");
        string[] report=File.ReadAllLines(Path.Combine(preflight.Home,"Missing.txt"));
        Assert(report.Length==2&&report.Any(x=>x.Contains("external-one")&&x.Contains("id=101"))&&report.Any(x=>x.Contains("external-two")),"Coherent missing list");
        Assert(indexedFetches==1,"Verified downloaded cache was not reused");
        string html=File.ReadAllText(Path.Combine(preflight.Home,"Missing.html"));
        Assert(html.Contains("https://steamcommunity.com/sharedfiles/filedetails/?id=101")&&html.Contains("Нужна прежняя локальная папка CoopLab")&&html.Contains("SHA-256"),"Missing report needs direct official links and explicit local-only source");
    }
    string import=Path.Combine(root,"старые моды");
    foreach(var e in extEntries.Where(x=>x.Workshop!=null)){
        var dest=Path.Combine(import,e.Name[5..]);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.WriteAllText(dest,indexed[e.Name]);
    }
    var imported=await SyncIndexed(import);
    Assert(!File.Exists(sentinel)&&!File.Exists(Path.Combine(preflight.Home,"Missing.txt"))&&!File.Exists(Path.Combine(preflight.Home,"Missing.html"))&&indexedFetches==1,"Exact source bootstrap failed");
    Assert(File.ReadAllText(Path.Combine(import,"external-one","file.txt"))=="original-one","Imported source mutated");
    Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);File.WriteAllText(sentinel,"unchanged on fast path");
    phases.Clear();var sameReady=await SyncIndexed(import);
    Assert(File.ReadAllText(sentinel)=="unchanged on fast path"&&sameReady.Command().ArgumentList.Single()=="-savedatafolder="+sameReady.Profile,"Verified installed Play path touched the transaction or lost launch args");
    Assert(indexedFetches==1&&!phases.Any(x=>x.Contains("Готовлю отдельную копию")||x.Contains("Устанавливаю моды")),"Successful import not idempotent");
    if(!OperatingSystem.IsWindows()){
        string unsafeReport=Path.Combine(preflight.Home,"Missing.txt");
        string unrelated=Path.Combine(root,"do-not-touch-report-target.txt");File.WriteAllText(unrelated,"keep");
        File.CreateSymbolicLink(unsafeReport,unrelated);
        phases.Clear();await SyncIndexed(import);
        Assert(File.ReadAllText(unrelated)=="keep"&&File.Exists(unsafeReport)&&File.ReadAllText(sentinel)=="unchanged on fast path"&&
            !phases.Any(x=>x.Contains("Готовлю отдельную копию")||x.Contains("Устанавливаю моды")),"Report cleanup reinstalled a verified game or followed a symlink");
    }
    Console.WriteLine("PASS first-install missing-source preflight, coherent report, retry cache, exact import, idempotency");

    // A selected previous kit ZIP can be used without unpacking arbitrary files.
    string archive=Path.Combine(root,"предыдущая сборка.zip");
    void PreviousZip(string file,string? unsafeEntry=null,int attrs=0){
        using var z=ZipFile.Open(file,ZipArchiveMode.Create);
        foreach(var e in extEntries.Where(x=>x.Workshop!=null)){
            string n=e.Name.StartsWith("Mods/external-one/",StringComparison.Ordinal)?e.Name.Replace("Mods/external-one/","previous/Mods/101/"):"previous/"+e.Name;
            using var stream=z.CreateEntry(n).Open();stream.Write(Encoding.UTF8.GetBytes(indexed[e.Name]));
        }
        using(var stream=z.CreateEntry("previous/ignored.txt").Open()){stream.WriteByte(9);}
        if(unsafeEntry!=null){var entry=z.CreateEntry(unsafeEntry);entry.ExternalAttributes=attrs;using var stream=entry.Open();stream.WriteByte(1);}
    }
    PreviousZip(archive);
    string beforeZip=Wire.ShaFile(archive);
    var zipClient=new Install(Path.Combine(root,"zip-client"),pub,ver);
    Task<Ready> SyncZip(Install target,string input)=>target.Sync(game,indexedSigned,(_,_)=>Task.FromResult(indexedData),(_,_)=>{},default,input);
    var zipReady=await SyncZip(zipClient,archive);
    Assert(File.ReadAllText(Path.Combine(zipReady.Game,"Mods/external-one/file.txt"))=="original-one"&&File.ReadAllText(Path.Combine(zipReady.Game,"Mods/external-two/file.txt"))=="original-two","Exact external archive import");
    Assert(Wire.ShaFile(archive)==beforeZip&&!File.Exists(Path.Combine(zipReady.Game,"ignored.txt")),"Archive mutated or unrelated entry copied");
    await SyncZip(zipClient,archive);
    foreach(var (bad,attrs) in new[]{("../escape.txt",0),("previous/Mods/101/FILE.TXT",0),("previous/Mods/101/link",unchecked((int)0xA0000000)),("previous/Mods/101/evil:ads",0),("previous/Mods/101/NUL.txt",0)}){
        string name=Path.Combine(root,Guid.NewGuid()+".zip");PreviousZip(name,bad,attrs);
        var rejectClient=new Install(Path.Combine(root,Guid.NewGuid().ToString()),pub,ver);
        await Reject(()=>SyncZip(rejectClient,name));
        Assert(!Directory.Exists(Path.Combine(rejectClient.Home,"Stage","Game"))&&!Directory.Exists(Path.Combine(rejectClient.Home,"Game")),"Unsafe ZIP began copy or activated");
    }
    // A dishonest ZIP can understate decompressed length. The hash probe must read at most signed length + 1.
    var archiveParent=typeof(DiscoveryFiles).GetMethod("ArchiveParent",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
    string driveRoot=Path.GetPathRoot(root)!;
    Assert(archiveParent!=null&&(bool)archiveParent.Invoke(null,[driveRoot])!&&DiscoveryFiles.LocalDirectory(driveRoot)==null,"Explicit ZIP at fixed drive root should be accepted without scanning root directory");
    var boundedMethod=typeof(Sources).GetMethod("HashExact",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
    Assert(boundedMethod!=null,"External probe needs an exact-length bounded hash helper");
    using(var excessive=new CountingSource(4*1024*1024)){
        Assert(boundedMethod!.Invoke(null,[excessive,12L,CancellationToken.None])==null&&excessive.BytesRead==13,"External hash probe read beyond signed length + one");
    }
    using(var exact=new CountingSource(12)){
        Assert((string?)boundedMethod!.Invoke(null,[exact,12L,CancellationToken.None])==Wire.Sha(new byte[12])&&exact.BytesRead==12,"Exact-length source hash failed");
    }
    string dishonest=Path.Combine(root,"dishonest.zip");
    using(var z=ZipFile.Open(dishonest,ZipArchiveMode.Create)){
        foreach(var e in extEntries.Where(x=>x.Workshop!=null)){
            using var f=z.CreateEntry(e.Name,CompressionLevel.Optimal).Open();
            if(e.Name=="Mods/external-one/file.txt")f.Write(new byte[4*1024*1024]);else f.Write(Encoding.UTF8.GetBytes(indexed[e.Name]));
        }
    }
    var dishonestBytes=File.ReadAllBytes(dishonest);var marker=Encoding.UTF8.GetBytes("Mods/external-one/file.txt");bool patched=false;
    for(int i=0;i<dishonestBytes.Length-46-marker.Length;i++){
        if(!dishonestBytes.AsSpan(i,4).SequenceEqual(new byte[]{0x50,0x4b,0x01,0x02})||!dishonestBytes.AsSpan(i+46,marker.Length).SequenceEqual(marker))continue;
        int local=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(dishonestBytes.AsSpan(i+42,4));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dishonestBytes.AsSpan(i+24,4),12);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dishonestBytes.AsSpan(local+22,4),12);patched=true;break;
    }
    Assert(patched,"Malformed ZIP fixture was not created");File.WriteAllBytes(dishonest,dishonestBytes);
    var dishonestClient=new Install(Path.Combine(root,"dishonest-client"),pub,ver);
    await Reject(()=>SyncZip(dishonestClient,dishonest));
    Assert(!Directory.Exists(Path.Combine(dishonestClient.Home,"Stage","Game"))&&!Directory.Exists(Path.Combine(dishonestClient.Home,"Game")),"Dishonest ZIP began copy or activated");

    Console.WriteLine("PASS selected prior ZIP exact import, no unrelated copies, unsafe entry rejection, no early copy");

    File.Delete(Path.Combine(game,"Data/Odyssey/About/About.xml"));
    await Reject(()=>Task.FromResult(Pack.Detect(game,p.Game)));
    Console.WriteLine("PASS signatures, app floor, paths, stores, clean install, corruption, cache, upgrade, downgrade, config, original, DLC");
}finally{Directory.Delete(root,true);}

sealed class CountingSource(long length):Stream
{
    public long BytesRead {get;private set;}
    public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
    public override long Length=>length;
    public override long Position {get=>BytesRead;set=>throw new NotSupportedException();}
    public override int Read(byte[] buffer,int offset,int count){int n=(int)Math.Min(count,length-BytesRead);Array.Clear(buffer,offset,n);BytesRead+=n;return n;}
    public override void Flush()=>throw new NotSupportedException();
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
}
