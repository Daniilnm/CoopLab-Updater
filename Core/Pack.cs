using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace CoopLab.Core;

public record Platforms(string GameVersion,EngineStore[] Engines);
public record Block(int Build,string Hash,int Bytes,string Content,int Count,long Size);
public record TraceOptions(int Radius,string Mode);
public record Pack(string Kind,int Build,string Minimum,Platforms Game,string[] Order,string[] Folders,Block[] Parts,string Description,TraceOptions? Trace=null)
{
    public const int Limit=220*1024*1024;
    public const string Format="cooplab-full-1";
    public static readonly string[] Dlc=["Core","Royalty","Ideology","Biotech","Anomaly","Odyssey"];
    public static string Official(string d)=>"ludeon.rimworld"+(d=="Core"?"":"."+d.ToLowerInvariant());
    public void Validate(int floor,Version app)
    {
        if(Kind!=Format||Build<1||Build<floor||Parts.Length is 0 or >512||
           Parts.Any(b=>b.Build<1||b.Build>Build||!Safety.Digest(b.Content)||!Safety.Digest(b.Hash)||b.Bytes is <=28 or >Limit||b.Size<0||b.Count<=0)||
           Parts.Sum(b=>b.Size)>12L*1024*1024*1024||Parts.Sum(b=>(long)b.Count)>500000||
           !Order.All(Safety.Id)||Order.Distinct().Count()!=Order.Length||!Dlc.All(d=>Order.Contains(Official(d)))||
           Folders.Length+6!=Order.Length||Folders.Any(d=>!Safety.Segment(d))||
           Folders.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Folders.Length)
            throw new UpdateException("Неверная или устаревшая сборка.");
        if(Version.Parse(Minimum)>app) throw new UpdateException("Сначала обнови лаунчер.");
    }
    public static string Detect(string game,Platforms gameInfo)
    {
        game=Safety.FullDir(game);
        if(!File.Exists(Safety.Inside(game,"RimWorld.exe"))||!File.Exists(Safety.Inside(game,"Version.txt"))||
           File.ReadAllText(Path.Combine(game,"Version.txt")).Trim()!=gameInfo.GameVersion)
            throw new UpdateException("Нужна папка RimWorld "+gameInfo.GameVersion+" с RimWorld.exe.");
        foreach(var d in Dlc){
            var file=Safety.Inside(game,$"Data/{d}/About/About.xml");
            if(!File.Exists(file)||Package(file)!=Official(d))throw new UpdateException("Проверь установку "+d+".");
        }
        foreach(var store in gameInfo.Engines){
            if(store.Platform is not ("steam" or "gog")||store.Files.Length!=3||
                !store.Files.Select(x=>x.Name).Order().SequenceEqual(new[]{"Assembly-CSharp.dll","RimWorld.dll","UnityStubs.dll"}.Order()))continue;
            if(store.Files.All(f=>{
                var path=Safety.Inside(game,f.Name);
                return File.Exists(path)&&new FileInfo(path).Length==f.Bytes&&Wire.HashEquals(Wire.ShaFile(path),f.Sha256);
            }))return store.Platform=="steam"?"Steam":"GOG";
        }
        throw new UpdateException("Файлы движка расходятся с проверенными Steam и GOG. Сверь ревизию и целостность игры.");
    }
    public static string Package(string about)=>Safety.Xml(about).Root?.Elements()
        .FirstOrDefault(n=>n.Name.LocalName.Equals("packageId",StringComparison.OrdinalIgnoreCase))?.Value.Trim().ToLowerInvariant()??"";
    public static string[] LoadOrder(string path)=>Safety.Xml(path).Root?.Element("activeMods")?.Elements("li")
        .Select(e=>e.Value.Trim().ToLowerInvariant()).ToArray()??throw new UpdateException("Нет списка модов.");
    const string TraceFile="Mod_zz-livetest-mod-rwmt.multiplayer_Multiplayer.xml";
    public static TraceOptions ReadTrace(string config){
        string path=Safety.Inside(config,TraceFile);
        var settings=File.Exists(path)?Safety.Xml(path).Root?.Element("ModSettings"):null;
        if(!int.TryParse(settings?.Element("desyncTracesRadius")?.Value,out int radius)||
            settings?.Element("desyncTracingMode")?.Value is not string mode)throw new UpdateException("Нужны настройки диагностики Multiplayer.");
        return new(radius,mode);
    }
    public void SetTrace(string config){
        if(Trace==null)return;
        if(Trace!=new TraceOptions(1000,"Slow"))throw new UpdateException("Неизвестный режим диагностики.");
        var file=Safety.Inside(config,TraceFile);
        var xml=File.Exists(file)?Safety.Xml(file):System.Xml.Linq.XDocument.Parse("<SettingsBlock><ModSettings Class=\"Multiplayer.Client.MpSettings\"/></SettingsBlock>");
        var settings=xml.Root?.Element("ModSettings")??throw new UpdateException("Проверь настройки Multiplayer.");
        settings.SetElementValue("desyncTracesRadius",Trace.Radius);
        settings.SetElementValue("desyncTracingMode",Trace.Mode);
        xml.Save(file);
    }
    public static bool Shared(string name)=>name is "ModsConfig.xml" or "PrisonLabor_Prefs.xml" or "CameraPlusDefaultRules.xml" ||
        name.StartsWith("Mod_",StringComparison.OrdinalIgnoreCase)&&name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)
        &&!name.Contains("Multiplayer",StringComparison.OrdinalIgnoreCase);
    public static IEnumerable<string> Walk(string root)
    {
        foreach(var file in Directory.EnumerateFileSystemEntries(root)){
            var attr=File.GetAttributes(file);
            if(attr.HasFlag(FileAttributes.ReparsePoint)) throw new UpdateException("Обнаружена ссылка: "+Path.GetFileName(file));
            if(attr.HasFlag(FileAttributes.Directory)){
                foreach(var f in Walk(file))yield return f;
            }else yield return file;
        }
    }
    static readonly Regex Device=new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase);
    public static string Target(string root,string relative)
    {
        var segments=relative.Split('/');
        if(relative.Length>700||relative.Any(char.IsControl)||relative.IndexOfAny(['<','>','"','|','?','*'])>=0||segments.Any(s=>s.Length is 0 or >255||s.EndsWith('.')||s.EndsWith(' ')||Device.IsMatch(s)||
            s.IndexOfAny(Path.GetInvalidFileNameChars())!=-1||s.Contains('\\')||s.Contains(':'))||
            !(segments.Length>=3&&segments[0]=="Mods"||segments.Length==2&&segments[0]=="Config"&&Shared(segments[1])))
            throw new UpdateException("Недопустимый путь в сборке: "+relative);
        string dest=Path.GetFullPath(Path.Combine(root,relative));
        if(!Safety.Below(root,dest))throw new UpdateException("Путь за пределами сборки.");
        return dest;
    }
    public static string Stamp(IEnumerable<(string Name,string Sha)> files)=>
        Wire.Sha(Encoding.UTF8.GetBytes(string.Concat(files.Select(f=>f.Name+"\0"+f.Sha+"\n"))));
    static Entry[]? CheckIndex(string dest,Block b,ZipArchive zip,CancellationToken cancel)
    {
        if(zip.Entries.Select(e=>e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=zip.Entries.Count)
            throw new UpdateException("Повторяющийся путь в пакете.");
        var meta=zip.GetEntry("index.json");
        if(meta!=null){
            if(meta.Length>16*1024*1024)throw new UpdateException("Слишком большой индекс.");
            using var indexStream=meta.Open();
            var index=System.Text.Json.JsonSerializer.Deserialize<Entry[]>(indexStream,Wire.Json)??throw new UpdateException("Неверный индекс.");
            if(index.Length!=b.Count||index.Any(e=>e==null||e.Length<0||!Safety.Digest(e.Sha))||
                index.Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=index.Length||
                index.Sum(x=>x.Length)!=b.Size||Stamp(index.Select(x=>(x.Name,x.Sha)))!=b.Content||
                zip.Entries.Count!=1+index.Count(e=>e.Workshop==null))throw new UpdateException("Неверный индекс.");
            foreach(var item in index){
                cancel.ThrowIfCancellationRequested();
                Target(dest,item.Name);
                if(item.Workshop!=null){
                    if(!item.Name.StartsWith("Mods/",StringComparison.Ordinal)||!ulong.TryParse(item.Workshop,out _))throw new UpdateException("Неверный источник.");
                }else if(zip.GetEntry(item.Name)?.Length!=item.Length)throw new UpdateException("Неполный пакет.");
            }
            return index;
        }
        if(zip.Entries.Count!=b.Count||zip.Entries.Sum(e=>e.Length)!=b.Size)throw new UpdateException("Неверный размер пакета.");
        foreach(var e in zip.Entries){cancel.ThrowIfCancellationRequested();Target(dest,e.FullName);}
        return null;
    }
    public void Preflight(string dest,Block b,byte[] data,CancellationToken cancel,Sources sources)
    {
        if(data.Length!=b.Bytes||Wire.Sha(data)!=b.Hash)throw new UpdateException("Неверная сумма пакета.");
        using var zip=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read);
        var index=CheckIndex(dest,b,zip,cancel);
        if(index!=null){
            foreach(var item in index){
                cancel.ThrowIfCancellationRequested();
                if(item.Workshop!=null)sources.Probe(item,cancel);
                else{
                    using var stream=zip.GetEntry(item.Name)!.Open();
                    if(!Wire.HashEquals(Convert.ToHexString(SHA256.HashData(stream)),item.Sha))throw new UpdateException("Файл пакета не совпадает с индексом.");
                }
            }
        }else{
            var sums=new List<(string,string)>();
            foreach(var entry in zip.Entries){
                cancel.ThrowIfCancellationRequested();using var stream=entry.Open();
                sums.Add((entry.FullName,Convert.ToHexString(SHA256.HashData(stream))));
            }
            if(Stamp(sums)!=b.Content)throw new UpdateException("Содержимое пакета не совпадает с подписанным списком.");
        }
    }
    public void Extract(string dest,Block b,byte[] data,CancellationToken cancel,Sources sources)
    {
        if(data.Length!=b.Bytes||Wire.Sha(data)!=b.Hash)throw new UpdateException("Неверная сумма пакета.");
        using var zip=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read);
        var index=CheckIndex(dest,b,zip,cancel);
        if(index!=null)foreach(var item in index){
            cancel.ThrowIfCancellationRequested();
            if(item.Workshop!=null)sources.Copy(Target(dest,item.Name),item,cancel);
        }
        foreach(var e in zip.Entries){
            cancel.ThrowIfCancellationRequested();
            if(e.FullName=="index.json")continue;
            var path=Target(dest,e.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input=e.Open();
            using var output=new FileStream(path,FileMode.CreateNew);
            input.CopyTo(output);
            if(output.Length!=e.Length)throw new UpdateException("Файл повреждён.");
        }
    }
    public static IEnumerable<(string Name,string Path)> Inventory(string game,string config)
    {
        foreach(var f in Directory.GetFiles(config).Where(f=>Shared(Path.GetFileName(f))).Order(StringComparer.Ordinal)){
            Safety.Plain(f);yield return ("Config/"+Path.GetFileName(f),f);
        }
        var root=Path.Combine(game,"Mods");
        Safety.Plain(root);
        foreach(var f in Walk(root).Order(StringComparer.Ordinal))
            yield return ("Mods/"+Path.GetRelativePath(root,f).Replace('\\','/'),f);
    }
    public static bool RuntimeFile(string name)
{
    if(name.StartsWith("Mods/zz-admission-wyu-r3/Source/",StringComparison.Ordinal))return true;
    var part=name.Split('/');
    if(part.Any(s=>s.ToLowerInvariant() is ".vs" or ".git" or ".idea" or "obj" or "saves" or "logs" or "backups"))return false;
    string ext=Path.GetExtension(name).ToLowerInvariant();
    if(ext is ".mp4" or ".mp3" or ".flac" or ".m4a" or ".mid" or ".7z" or ".bak" or ".lnk" or ".exe" or ".pdb" or ".cs" or ".ps1" or ".bat" or ".cmd" or ".log" or ".tmp" or ".rws" or ".pem" or ".key" or ".nupkg" or ".user" or ".psd" or ".suo" or ".ini" or ".sln" or ".csproj" or ".db" or ".cache" or ".png~")return false;
    if(ext is ".ogg" or ".wav")return false;
    return true;
}
    public void CheckOriginal(string source,string profile,Ready ready,CancellationToken cancel)
    {
        const string mismatch="Исходный профиль Steam отличается. Для общей сборки нажми «Играть».";
        var config=Path.Combine(profile,"Config");
        if(Trace!=null&&ReadTrace(config)!=Trace||!LoadOrder(Path.Combine(config,"ModsConfig.xml")).SequenceEqual(Order))throw new UpdateException(mismatch);
        var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (name,_) in Inventory(ready.Game,Path.Combine(ready.Profile,"Config")))expected.Add(name);
        var contents=new List<(string,string)>();
        foreach(var (name,file) in Inventory(source,config)){
            cancel.ThrowIfCancellationRequested();
            if(!expected.Contains(name)){
                if(name.StartsWith("Config/")||Folders.Contains(name.Split('/')[1])&&RuntimeFile(name))
                    throw new UpdateException(mismatch);
                continue;
            }
            using var input=File.OpenRead(file);
            contents.Add((name,Convert.ToHexString(SHA256.HashData(input))));
        }
        if(contents.Count!=expected.Count)throw new UpdateException(mismatch);
        int start=0;
        foreach(var part in Parts){
            if(Stamp(contents.GetRange(start,part.Count))!=part.Content)throw new UpdateException(mismatch);
            start+=part.Count;
        }
    }
    public void Check(string game,string config,CancellationToken ct)
    {
        Safety.Plain(config);
        if(Trace!=null&&ReadTrace(config)!=Trace)throw new UpdateException("Изменились настройки диагностики.");
        if(!LoadOrder(Path.Combine(config,"ModsConfig.xml")).SequenceEqual(Order))throw new UpdateException("Изменился порядок модов.");
        if(!Directory.GetDirectories(Path.Combine(game,"Mods")).Select(Path.GetFileName).Order().SequenceEqual(Folders.Order()))
            throw new UpdateException("Состав папки Mods изменён.");
        var ids=Folders.Select(d=>Package(Path.Combine(game,"Mods",d,"About","About.xml"))).Concat(Dlc.Select(Official));
        if(!ids.Order().SequenceEqual(Order.Order()))throw new UpdateException("Список packageId не совпал.");
        using var items=Inventory(game,config).GetEnumerator();
        foreach(var block in Parts){
            List<(string,string)> sums=[];
            for(int i=0;i<block.Count;i++){
                ct.ThrowIfCancellationRequested();
                if(!items.MoveNext())throw new UpdateException("Не хватает файлов.");
                var (name,path)=items.Current;
                using var input=File.OpenRead(path);
                sums.Add((name,Convert.ToHexString(SHA256.HashData(input))));
            }
            if(Stamp(sums)!=block.Content)throw new UpdateException("Моды или настройки изменились.");
        }
        if(items.MoveNext())throw new UpdateException("Найдены лишние файлы.");
    }
}
