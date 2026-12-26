using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CoopLab.Core;

static byte[] Signed(object value,string pem)
{
    using var rsa=RSA.Create();
    rsa.ImportFromPem(File.ReadAllText(pem));
    var data=JsonSerializer.SerializeToUtf8Bytes(value,Wire.Json);
    var sig=rsa.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(data),Convert.ToBase64String(sig)),Wire.Json);
}
if(args is ["app",var exe,var ver,var secret,var destination]){
    var desc=new AppRelease(1,"cooplab-app",ver,"Обновление патчей, отдельный профиль и проверка файлов перед запуском.",new FileInfo(exe).Length,Wire.ShaFile(Path.GetFullPath(exe)));
    File.WriteAllBytes(destination,Signed(desc,secret));return;
}
if(args is not ["pack",var game,var profile,var platforms,var number,var output,var privateKey,var prev,var description]){
    Console.WriteLine("pack GAME PROFILE Engines.json BUILD OUTPUT PRIVATE_PEM PREVIOUS_SIGNED_OR_DASH DESCRIPTION");
    return;
}
output=Path.GetFullPath(output);if(Directory.Exists(output))throw new IOException("Use a new folder.");
if(Safety.Running())throw new IOException("Закрой RimWorld перед публикацией.");
int build=int.Parse(number);
var engines=Wire.Parse<Platforms>(File.ReadAllBytes(platforms));
Console.WriteLine(Pack.Detect(game,engines)+" "+engines.GameVersion);
using var signer=RSA.Create();
signer.ImportFromPem(File.ReadAllText(privateKey));
string pub=signer.ExportSubjectPublicKeyInfoPem();
Pack? previous=prev=="-"?null:Wire.VerifySigned<Pack>(File.ReadAllBytes(prev),pub);
if(previous!=null&&build<=previous.Build)throw new IOException("Номер занят.");
var config=Path.Combine(profile,"Config");
var order=Pack.LoadOrder(Path.Combine(config,"ModsConfig.xml"));
var folders=Directory.GetDirectories(Path.Combine(game,"Mods"))
    .Where(d=>File.Exists(Path.Combine(d,"About","About.xml")))
    .Select(d=>(Id:Pack.Package(Path.Combine(d,"About","About.xml")),Dir:d))
    .Where(d=>order.Contains(d.Id)).ToDictionary(x=>x.Id,x=>Path.GetFileName(x.Dir));
var names=order.Except(Pack.Dlc.Select(Pack.Official)).Select(x=>folders[x]).ToArray();
Console.WriteLine($"{order.Length} active / {names.Length} local mods");
Directory.CreateDirectory(output);
var trace=Pack.ReadTrace(config);
if(trace!=new TraceOptions(1000,"Slow"))throw new IOException("Verify trace settings on host.");
var pack=new Pack(Pack.Format,build,"1.0.0",engines,order,names,[],description,trace);
string baseDir=Path.GetDirectoryName(Path.GetFullPath(platforms))!;
var external=Wire.Parse<External[]>(File.ReadAllBytes(Path.Combine(baseDir,"External.json"))).ToDictionary(e=>e.Folder);
var included=File.ReadAllLines(Path.Combine(baseDir,"Included.txt")).ToHashSet();
foreach(var folder in names)if(included.Contains(folder)==external.ContainsKey(folder))throw new IOException("Classify "+folder);
List<Block> blocks=[];
List<(string Name,string Sha,byte[] Bytes)> batch=[];
long total=0;
void Flush()
{
    if(batch.Count==0)return;
    var content=Pack.Stamp(batch.Select(t=>(t.Name,t.Sha)));
    var reuse=previous?.Parts.SingleOrDefault(p=>p.Content==content);
    if(reuse!=null)blocks.Add(reuse);
    else{
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true)){
            List<Entry> index=[];
            foreach(var entry in batch){
                var fields=entry.Name.Split('/',3);
                string? wid=null;
                Recipe? recipe=null;
                if(fields[0]=="Mods"&&external.TryGetValue(fields[1],out var src)&&
                    fields[2] is not ("Assemblies/CoopLab.CommonSenseBillReload.dll" or "CoopLab-FloorFence.txt" or "CoopLab-ThrusterGuard.txt" or "From_patches/VanillaExpanded_VWEHW/Languages/Russian/DefInjected/ThingDef/CoopLab-MVCF-ReloadLabel-RU.xml")){
                    wid=src.Workshop;recipe=src.Recipes.GetValueOrDefault(fields[2]);
                }
                index.Add(new(entry.Name,entry.Sha,entry.Bytes.Length,wid,recipe));
                if(wid!=null)continue;
                if(Path.GetExtension(entry.Name) is not (".xml" or ".dll" or ".txt"))throw new IOException("Unexpected payload: "+entry.Name);
                var item=archive.CreateEntry(entry.Name,CompressionLevel.Fastest);
                using var s=item.Open();s.Write(entry.Bytes);
            }
            using var ix=archive.CreateEntry("index.json").Open();
            JsonSerializer.Serialize(ix,index,Wire.Json);
        }
        var bytes=buffer.ToArray();
        var block=new Block(build,Wire.Sha(bytes),bytes.Length,content,batch.Count,total);
        File.WriteAllBytes(Path.Combine(output,block.Hash+".zip"),bytes);
        blocks.Add(block);
    }
    batch.Clear();total=0;
}
var selected=names.ToHashSet();
string last="";
foreach(var (name,path) in Pack.Inventory(game,config)){
    var parts=name.Split('/');
    if(parts[0]=="Mods"&&(!selected.Contains(parts[1])||!Pack.RuntimeFile(name)))continue;
    Pack.Target(output,name);
    if(parts[0]=="Config"&&System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(path),@"(?i)password|steamid|username|[a-z]:\\|\b(?:\d{1,3}\.){3}\d{1,3}\b"))
        throw new IOException("Проверь приватные настройки "+name);
    string group=parts[0]=="Config"?"settings":external.ContainsKey(parts[1])?"external":parts[1].StartsWith("CoopLab-",StringComparison.OrdinalIgnoreCase)?"patches":parts[1];
    var data=File.ReadAllBytes(path);
    if(last!=group||group!="external"&&total+data.Length>40*1024*1024||batch.Count>=9000)Flush();
    batch.Add((name,Wire.Sha(data),data));total+=data.Length;last=group;
}
Flush();
pack=pack with {Parts=blocks.ToArray()};
pack.Validate(1,new Version(1,0,0));
var signed=Signed(pack,privateKey);
var verified=Wire.VerifySigned<Pack>(signed,pub);
File.WriteAllBytes(Path.Combine(output,"pack.json"),signed);
Console.WriteLine($"Build {build}: {verified.Parts.Length} blocks, {blocks.Count(b=>b.Build==build)} new, {blocks.Sum(b=>b.Count)} files, {blocks.Sum(b=>(long)b.Bytes)/1048576} MiB");
