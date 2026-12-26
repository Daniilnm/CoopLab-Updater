using CoopLab.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var baseDir = Path.Combine(Path.GetTempPath(), "cooplab-fixture-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(baseDir);
try
{
    var suite = new List<(string, Func<Task>)>();
    suite.Add(("Steam install, verify, no-op, rollback, private data untouched", async () =>
    {
        using var f = new Fixture(baseDir, "steam");
        var p = f.Engine.Preflight(f.Pack, f.Profile);
        Require(p.Platform == "steam" && p.Files.Count == 2 && !p.AlreadyInstalled);
        var work = await f.Engine.ApplyAsync(p, f.Source, null, default);
        Require(f.Engine.Preflight(f.Pack, f.Profile).AlreadyInstalled);
        Require(File.ReadAllText(f.Save) == "KEEP" && File.ReadAllText(f.Private) == "KEEP");
        f.Engine.Rollback(f.Profile, work);
        Require(!f.Engine.Preflight(f.Pack,f.Profile).AlreadyInstalled);
        Require(File.ReadAllText(f.Save) == "KEEP" && File.ReadAllText(f.Private) == "KEEP");
        Require(!File.Exists(f.NewAbout));
    }));
    suite.Add(("GOG uses own pinned binaries", async () =>
    {
        using var f = new Fixture(baseDir,"gog");
        Require(f.Engine.Preflight(f.Pack,f.Profile).Platform=="gog");
        File.WriteAllText(Path.Combine(f.Profile.GameDirectory,"RimWorld.dll"),"not-pinned");
        ExpectError(() => f.Engine.Preflight(f.Pack,f.Profile));
        await Task.CompletedTask;
    }));
    suite.Add(("wrong baseline order refuses", async () =>
    {
        using var f = new Fixture(baseDir,"steam");
        File.WriteAllText(f.Config,"<ModsConfigData><activeMods><li>other</li></activeMods></ModsConfigData>");
        ExpectError(() => f.Engine.Preflight(f.Pack,f.Profile));
        await Task.CompletedTask;
    }));
    suite.Add(("bad blob and interrupted download keep baseline", async () =>
    {
        using var f = new Fixture(baseDir,"steam");
        f.Blobs["new"] = Encoding.UTF8.GetBytes("wrong bytes");
        try { await f.Engine.ApplyAsync(f.Engine.Preflight(f.Pack,f.Profile),f.Source,null,default); throw new Exception("accepted tamper"); }
        catch(UpdateException) {}
        Require(File.ReadAllText(f.OldDll) == "old" && !File.Exists(f.NewAbout));
    }));
    suite.Add(("running game refuses write", async () =>
    {
        using var f = new Fixture(baseDir,"steam");
        var p=f.Engine.Preflight(f.Pack,f.Profile);
        f.IsRunning = true;
        try { await f.Engine.ApplyAsync(p,f.Source,null,default); throw new Exception("accepted while running"); }
        catch(UpdateException) {}
        Require(File.ReadAllText(f.OldDll) == "old" && !File.Exists(f.NewAbout));
    }));
    suite.Add(("blocks traversal and arbitrary DLL replacement", async () =>
    {
        using var f = new Fixture(baseDir,"steam");
        var rule=f.Pack.Files[0];
        ExpectError(() => f.Engine.Preflight(f.Pack with {Files=[rule with {RelativePath="../RimWorld.dll"}]},f.Profile));
        ExpectError(() => f.Engine.Preflight(f.Pack with {Files=[rule with {RelativePath="Assemblies/RimWorld.dll"}]},f.Profile));
        await Task.CompletedTask;
    }));
    suite.Add(("signature authenticates exact envelope bytes", async () =>
    {
        using var f = new Fixture(baseDir,"steam");
        using var rsa = RSA.Create(2048);
        var payload=JsonSerializer.SerializeToUtf8Bytes(f.Pack,Wire.Json);
        byte[] sig=rsa.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        byte[] env=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload),Convert.ToBase64String(sig)),Wire.Json);
        var trusted=Wire.Verify(env,rsa.ExportSubjectPublicKeyInfoPem());
        Require(trusted.Version==f.Pack.Version);
        sig[0] ^= 0x80;
        env=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload),Convert.ToBase64String(sig)),Wire.Json);
        ExpectError(() => Wire.Verify(env,rsa.ExportSubjectPublicKeyInfoPem()));
        await Task.CompletedTask;
    }));
    suite.Add(("replayed older signed catalog is rejected even after explicit rollback", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        var work=await f.Engine.ApplyAsync(f.Engine.Preflight(f.Pack,f.Profile),f.Source,null,default);
        f.Engine.Rollback(f.Profile,work);
        ExpectError(()=>f.Engine.Preflight(f.Pack with {Version=2},f.Profile));
        Require(!f.Engine.Preflight(f.Pack,f.Profile).AlreadyInstalled);
    }));
    suite.Add(("cancellation after one write restores old profile", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        using var cts=new CancellationTokenSource();
        var p=f.Engine.Preflight(f.Pack,f.Profile);
        var progress=new InlineProgress(x=>{if(x.Message=="Установка проверенных файлов"&&x.Current==0)cts.Cancel();});
        try{await f.Engine.ApplyAsync(p,f.Source,progress,cts.Token);throw new Exception("accepted cancellation");}
        catch(OperationCanceledException){}
        Require(await File.ReadAllTextAsync(f.OldDll)=="old"&&!File.Exists(f.NewAbout));
        Require(f.Engine.LatestRollback(f.Profile) is null&&!f.Engine.Preflight(f.Pack,f.Profile).AlreadyInstalled);
    }));
    suite.Add(("pending recovery removes only its owned temporary file", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        var work=await f.Engine.ApplyAsync(f.Engine.Preflight(f.Pack,f.Profile),f.Source,null,default);
        var receipt=Path.Combine(work,"receipt.json");
        var j=Wire.Parse<Journal>(File.ReadAllBytes(receipt)) with {State="pending"};
        File.WriteAllBytes(receipt,JsonSerializer.SerializeToUtf8Bytes(j,Wire.Json));
        var tmp=f.NewAbout+".cooplab-"+j.Id+".tmp";
        File.WriteAllText(tmp,"unfinished");
        f.Engine.Rollback(f.Profile,work);
        Require(!File.Exists(tmp)&&!f.Engine.Preflight(f.Pack,f.Profile).AlreadyInstalled);
    }));
    suite.Add(("foreign runtime pin only witnesses and never writes", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        var pin=f.Pack.ReadOnlyPins[0];
        var path=Path.Combine(f.Profile.GameDirectory,"Mods",pin.PackageId,pin.RelativePath);
        File.WriteAllText(path,"mutated base provider");
        ExpectError(()=>f.Engine.Preflight(f.Pack,f.Profile));
        Require(File.ReadAllText(path)=="mutated base provider"&&File.ReadAllText(f.OldDll)=="old");
        await Task.CompletedTask;
    }));
    suite.Add(("signed offline ZIP uses same guard and refuses extra entries", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        using var rsa=RSA.Create(2048);
        var payload=JsonSerializer.SerializeToUtf8Bytes(f.Pack,Wire.Json);
        byte[] sig=rsa.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        byte[] env=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload),Convert.ToBase64String(sig)),Wire.Json);
        var bundle=Path.Combine(baseDir,"signed.zip");
        void Create(bool extra)
        {
            using var io=File.Create(bundle);
            using var archive=new System.IO.Compression.ZipArchive(io,System.IO.Compression.ZipArchiveMode.Create);
            void Store(string name,byte[] b){ using var entry=archive.CreateEntry(name).Open();entry.Write(b); }
            Store("channel.json",env);
            foreach(var kv in f.Blobs)Store("pack-v3/"+kv.Key,kv.Value);
            if(extra)Store("fake.exe",[1]);
        }
        Create(false);
        using(var pack=new LocalPackage(bundle,rsa.ExportSubjectPublicKeyInfoPem(),"test"))
        {
            var work=await f.Engine.ApplyAsync(f.Engine.Preflight(pack.Release,f.Profile),pack.BlobAsync,null,default);
            f.Engine.Rollback(f.Profile,work);
        }
        Create(true);
        ExpectError(()=>{using var pack=new LocalPackage(bundle,rsa.ExportSubjectPublicKeyInfoPem(),"test");});
    }));
    suite.Add(("launcher version, exact signed bytes and tamper gates", async () =>
    {
        using var rsa=RSA.Create(2048);
        var app=new AppRelease(1,"cooplab-app","0.2.1","Test",3,Wire.Sha(Encoding.UTF8.GetBytes("new")));
        byte[] sig(AppRelease r) {
            var b=JsonSerializer.SerializeToUtf8Bytes(r,Wire.Json);
            return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(b),
                Convert.ToBase64String(rsa.SignData(b,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))),Wire.Json);
        }
        var k=rsa.ExportSubjectPublicKeyInfoPem();
        var e=sig(app);Require(LauncherUpdate.Verify(e,k,new Version(0,2,0),null)==app);
        ExpectError(()=>LauncherUpdate.Verify(e,k,new Version(0,2,1),null));
        ExpectError(()=>LauncherUpdate.Verify(e,k,new Version(0,2,0),new Version(0,2,2)));
        using var different=RSA.Create(2048);
        ExpectError(()=>LauncherUpdate.Verify(e,different.ExportSubjectPublicKeyInfoPem(),new Version(0,2,0),null));
        ExpectError(()=>LauncherUpdate.Verify(sig(app with {Bytes=LauncherUpdate.MaxExecutable+1}), k,new Version(0,2,0),null));
        ExpectError(()=>LauncherUpdate.Verify(sig(app with {Version="../other.exe"}), k,new Version(0,2,0),null));
        await Task.CompletedTask;
    }));
    suite.Add(("launcher atomic replacement health success and rollback failure", async () =>
    {
        var home=Path.Combine(baseDir,"app-atomic");Directory.CreateDirectory(home);
        var app=Path.Combine(home,"CoopLab.Updater.exe");File.WriteAllText(app,"old");
        var expected=Wire.ShaFile(app);
        var release=new AppRelease(1,"cooplab-app","0.2.1","New",3,Wire.Sha(Encoding.UTF8.GetBytes("new")));
        var broken=LauncherUpdate.CreateSession(app,"partial");
        File.WriteAllText(broken.Candidate,"ne");
        try{await LauncherUpdate.AtomicSwapAsync(broken,expected,release,()=>Task.FromResult(true));throw new Exception("accepted partial");}
        catch(UpdateException){}
        Require(File.ReadAllText(app)=="old");
        var fail=LauncherUpdate.CreateSession(app,"broken-health");
        File.WriteAllText(fail.Candidate,"new");
        try{await LauncherUpdate.AtomicSwapAsync(fail,expected,release,()=>Task.FromResult(false));throw new Exception("no rollback");}
        catch(UpdateException){}
        Require(File.ReadAllText(app)=="old");
        var success=LauncherUpdate.CreateSession(app,"healthy");
        File.WriteAllText(success.Candidate,"new");
        await LauncherUpdate.AtomicSwapAsync(success,expected,release,()=>Task.FromResult(true));
        Require(File.ReadAllText(app)=="new"&&File.ReadAllText(success.Backup)=="old");
        ExpectError(()=>LauncherUpdate.CreateSession(Path.Combine(home,"other.exe"),"invalid"));
        ExpectError(()=>LauncherUpdate.CreateSession(app,"../unsafe"));
    }));
    suite.Add(("launcher interrupted swap recovers or finalizes from durable signed ticket", async () =>
    {
        using var rsa=RSA.Create(2048);
        var publicKey=rsa.ExportSubjectPublicKeyInfoPem();
        var next=new Version(0,2,1);var old=new Version(0,2,0);
        foreach(var mode in new[]{"autofinish", "recover-helper", "bad-backup", "bad-ticket", "before-swap"}){
            var home=Path.Combine(baseDir,mode);Directory.CreateDirectory(home);
            var app=Path.Combine(home,LauncherUpdate.ExecutableName);File.WriteAllText(app,"old");
            var oldHash=Wire.ShaFile(app);
            var r=new AppRelease(1,"cooplab-app","0.2.1","Test",3,Wire.Sha(Encoding.UTF8.GetBytes("new")));
            var bytes=JsonSerializer.SerializeToUtf8Bytes(r,Wire.Json);
            var signed=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(bytes),
               Convert.ToBase64String(rsa.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))),Wire.Json);
            var s=LauncherUpdate.CreateSession(app,"interrupt");
            File.Copy(app,s.Helper);File.WriteAllText(s.Candidate,"new");
            File.WriteAllBytes(s.Ticket,JsonSerializer.SerializeToUtf8Bytes(new LauncherTicket(42,1,oldHash,Convert.ToBase64String(signed)),Wire.Json));
            LauncherUpdate.BeginPending(s);
            if(mode!="before-swap")File.Replace(s.Candidate,s.Target,s.Backup,false);
            if(mode=="bad-ticket"){
                var malicious=new LauncherTicket(42,1,oldHash,Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")));
                File.WriteAllBytes(s.Ticket,JsonSerializer.SerializeToUtf8Bytes(malicious,Wire.Json));
                ExpectError(()=>LauncherUpdate.RecoverInterruptedHelper(s.Helper,publicKey,old));
                Require(File.ReadAllText(app)=="new"&&File.Exists(Path.Combine(s.Root,"pending.txt")));
                continue;
            }
            if(mode=="autofinish"){
                Require(LauncherUpdate.FinishInterruptedStartup(app,publicKey,next));
                Require(LauncherUpdate.Floor(app)==next&&File.ReadAllText(s.Backup)=="old");
            }else if(mode=="recover-helper"){
                Require(LauncherUpdate.RecoverInterruptedHelper(s.Helper,publicKey,old));
                Require(Wire.ShaFile(app)==oldHash);
            }else if(mode=="bad-backup"){
                File.WriteAllText(s.Backup,"wrong");
                ExpectError(()=>LauncherUpdate.RecoverInterruptedHelper(s.Helper,publicKey,old));
                Require(File.ReadAllText(app)=="new"&&File.Exists(Path.Combine(s.Root,"pending.txt")));
                continue;
            }else{
                Require(!LauncherUpdate.FinishInterruptedStartup(app,publicKey,old));
                Require(Wire.ShaFile(app)==oldHash);
            }
            Require(!File.Exists(Path.Combine(s.Root,"pending.txt")));
        }
        await Task.CompletedTask;
    }));
    suite.Add(("same-order paired update rejects mixed versions and recovers pending journal", async () =>
    {
        using var f=new Fixture(baseDir,"steam");
        await f.Engine.ApplyAsync(f.Engine.Preflight(f.Pack,f.Profile),f.Source,null,default);
        var original=File.ReadAllText(f.NewAbout);
        var next=original.Replace("</ModMetaData>","<name>new</name></ModMetaData>");
        f.Blobs["pair-one"]=Encoding.UTF8.GetBytes("next");
        f.Blobs["pair-two"]=Encoding.UTF8.GetBytes(next);
        var pair=f.Pack with {
            Version=5, MinLauncherVersion="0.2.1",BeforeOrder=f.Pack.AfterOrder,
            Files=[f.Pack.Files[0] with {BeforeSha256=Wire.ShaFile(f.OldDll),Sha256=Wire.Sha(f.Blobs["pair-one"]),Bytes=4,Blob="pair-one"},
                f.Pack.Files[1] with {NewDirectory=null,BeforeSha256=Wire.ShaFile(f.NewAbout),Sha256=Wire.Sha(f.Blobs["pair-two"]),Bytes=f.Blobs["pair-two"].Length,Blob="pair-two"}]};
        ExpectError(()=>f.Engine.Preflight(pair with {MinLauncherVersion="0.2.2"},f.Profile));
        File.WriteAllText(f.OldDll,"next");
        ExpectError(()=>f.Engine.Preflight(pair,f.Profile));
        File.WriteAllText(f.OldDll,"new");
        File.WriteAllText(f.NewAbout,next);
        ExpectError(()=>f.Engine.Preflight(pair,f.Profile));
        File.WriteAllText(f.NewAbout,original);
        var work=await f.Engine.ApplyAsync(f.Engine.Preflight(pair,f.Profile),f.Source,null,default);
        Require(f.Engine.Preflight(pair,f.Profile).AlreadyInstalled);
        var receipt=Path.Combine(work,"receipt.json");
        var j=Wire.Parse<Journal>(File.ReadAllBytes(receipt)) with {State="pending"};
        File.WriteAllBytes(receipt,JsonSerializer.SerializeToUtf8Bytes(j,Wire.Json));
        File.WriteAllText(f.NewAbout,original);
        ExpectError(()=>f.Engine.Preflight(pair,f.Profile));
        f.Engine.Rollback(f.Profile,work);
        Require(!f.Engine.Preflight(pair,f.Profile).AlreadyInstalled&&File.ReadAllText(f.OldDll)=="new"&&File.ReadAllText(f.NewAbout)==original);
    }));
    foreach(var (name,run) in suite){ await run(); Console.WriteLine("PASS "+name); }
    Console.WriteLine($"{suite.Count}/{suite.Count} PASS");
}
finally { Directory.Delete(baseDir, true); }

static void Require(bool good) { if(!good) throw new Exception("assertion failed"); }
static void ExpectError(Action run) { try { run(); } catch(UpdateException){return;} throw new Exception("expected rejection"); }

sealed class Fixture : IDisposable
{
    public Roots Profile {get;}
    public Release Pack {get;}
    public Engine Engine {get;}
    public bool IsRunning;
    public string Config {get;}
    public string OldDll {get;}
    public string NewAbout {get;}
    public string Save {get;}
    public string Private {get;}
    public Dictionary<string,byte[]> Blobs {get;} = new(StringComparer.Ordinal);
    public Task<byte[]> Source(FileRule rule, CancellationToken ct) => Task.FromResult(Blobs[rule.Blob]);
    public Fixture(string baseDir, string platform)
    {
        var path = Path.Combine(baseDir, Guid.NewGuid().ToString("N"));
        Profile = new(Path.Combine(path,"Game"), Path.Combine(path,"Profile"));
        void Put(string absolute,string value){Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);File.WriteAllText(absolute,value);}
        Engine = new Engine(() => IsRunning);
        Put(Path.Combine(Profile.GameDirectory,"RimWorld.exe"), "fake"); Put(Path.Combine(Profile.GameDirectory,"Version.txt"),"1.7.5041 rev1065");
        Put(Path.Combine(Profile.GameDirectory,"Data","Core","About","About.xml"),"<ModMetaData/>");
        foreach(var dlc in new[]{"Royalty","Ideology","Biotech","Anomaly","Odyssey"}) Put(Path.Combine(Profile.GameDirectory,"Data",dlc,"About","About.xml"),"<ModMetaData/>");
        var engines = new List<EngineStore>();
        foreach(var store in new[]{"steam","gog"})
        {
            var pins=new List<EnginePin>();
            foreach(var name in new[]{"Assembly-CSharp.dll","RimWorld.dll","UnityStubs.dll"})
            {
                var value=store+name;
                if(store==platform) Put(Path.Combine(Profile.GameDirectory,name),value);
                pins.Add(new(name,value.Length, Hash(value)));
            }
            engines.Add(new(store,pins.ToArray()));
        }
        var dir=Path.Combine(Profile.GameDirectory,"Mods","ActualPacketBOnDisk");
        Put(Path.Combine(dir,"About","About.xml"),"<ModMetaData><packageId>cooplabaudit.packetb.candidate</packageId></ModMetaData>");
        OldDll=Path.Combine(dir,"1.7","Assemblies","CoopLab.PacketB.dll"); Put(OldDll,"old");
        NewAbout=Path.Combine(Profile.GameDirectory,"Mods","CoopLab-Witness","About","About.xml");
        Config=Path.Combine(Profile.ProfileDirectory,"Config","ModsConfig.xml");
        string[] old=["ludeon.rimworld","brrainz.harmony","rwmt.multiplayer","cooplabaudit.packetb.candidate"];
        var pins2=new List<ModPin>();
        foreach(var (id,rel) in new (string,string)[]{
            ("brrainz.harmony","1.7/Assemblies/0Harmony.dll"),
            ("rwmt.multiplayer","1.7/Assemblies/0MultiplayerAPI.dll"),
            ("rwmt.multiplayer","1.7/Assemblies/MultiplayerLoader.dll"),
            ("rwmt.multiplayer","1.7/AssembliesCustom/Multiplayer.dll"),
            ("rwmt.multiplayer","1.7/AssembliesCustom/MultiplayerCommon.dll")})
        {
            var mod=Path.Combine(Profile.GameDirectory,"Mods",id);
            Put(Path.Combine(mod,"About","About.xml"),"<ModMetaData><packageId>"+id+"</packageId></ModMetaData>");
            Put(Path.Combine(mod,rel),id+rel);
            pins2.Add(new(id,rel,Hash(id+rel)));
        }
        string[] next=[..old,"cooplab.abi.startupwitness.r3"];
        Put(Config,"<ModsConfigData><version>1.7</version><activeMods>"+string.Concat(old.Select(x=>"<li>"+x+"</li>"))+"</activeMods><knownExpansions /></ModsConfigData>");
        Save=Path.Combine(Profile.ProfileDirectory,"Saves","save.rws"); Put(Save,"KEEP");
        Private=Path.Combine(Profile.ProfileDirectory,"Config","Prefs.xml"); Put(Private,"KEEP");
        const string about="<ModMetaData><packageId>cooplab.abi.startupwitness.r3</packageId></ModMetaData>";
        Blobs["new"]=Encoding.UTF8.GetBytes("new"); Blobs["about"]=Encoding.UTF8.GetBytes(about);
        Pack=new(1,3,"R3","test","Тест","1.7.5041 rev1065",engines.ToArray(),old,next,
        [new("cooplabaudit.packetb.candidate","1.7/Assemblies/CoopLab.PacketB.dll",null,Hash("old"),Hash("new"),3,"new"),
         new("cooplab.abi.startupwitness.r3","About/About.xml","CoopLab-Witness",null,Hash(about),Encoding.UTF8.GetByteCount(about),"about")],pins2.ToArray());
    }
    static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public void Dispose(){}
}

sealed class InlineProgress(Action<UpdateProgress> action) : IProgress<UpdateProgress> { public void Report(UpdateProgress value)=>action(value); }