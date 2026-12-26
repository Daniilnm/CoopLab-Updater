using System.Text.Json;
using System.Xml.Linq;

namespace CoopLab.Core;

public sealed class Engine(Func<bool>? gameRunning = null)
{
    static readonly string[] EngineNames=["Assembly-CSharp.dll","RimWorld.dll","UnityStubs.dll"];
    const string JournalSchema="cooplab-transaction-v1";
    const string JournalFile="receipt.json";
    const string PrivateDirectory="CoopLabUpdater";
    static string Config(Roots roots)=>Safety.Inside(roots.ProfileDirectory,"Config/ModsConfig.xml");
    static string Mods(Roots roots)=>Safety.Inside(roots.GameDirectory,"Mods");
    static string Work(Roots roots)=>Safety.Inside(roots.ProfileDirectory,PrivateDirectory);
    static string? HashExisting(string path)=>File.Exists(path)?Wire.ShaFile(path):null;
    static string RootsHash(Roots roots)=>Wire.Sha(System.Text.Encoding.UTF8.GetBytes(
        roots.GameDirectory.ToUpperInvariant()+"\n"+roots.ProfileDirectory.ToUpperInvariant()));
    sealed class GameMutex: IDisposable
    {
        readonly Mutex mutex;
        public GameMutex(string game)
        {
            mutex=new(false,@"Local\CoopLabUpdater-"+Wire.Sha(System.Text.Encoding.UTF8.GetBytes(game.ToUpperInvariant())));
            try
            {
                if(!mutex.WaitOne(0))throw new UpdateException("Эта папка игры обновляется в другом окне.");
            }
            catch(AbandonedMutexException){}
            catch{mutex.Dispose();throw;}
        }
        public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}
    }

    void Closed(){if((gameRunning??Safety.Running)())throw new UpdateException("Закрой RimWorld и повтори. Лаунчер сам его не закрывает.");}

    static Roots ValidateRoots(Roots roots)
    {
        var g=Safety.FullDir(roots.GameDirectory); var p=Safety.FullDir(roots.ProfileDirectory);
        if(string.Equals(g,p,StringComparison.OrdinalIgnoreCase)||Safety.Below(g,p)||Safety.Below(p,g))
            throw new UpdateException("Папки игры и профиля должны быть раздельными.");
        var v=new Roots(g,p);
        if(!File.Exists(Safety.Inside(g,"RimWorld.exe"))||!Directory.Exists(Mods(v))||!File.Exists(Config(v)))
            throw new UpdateException("Не найдена игра с Mods или профиль с Config/ModsConfig.xml.");
        return v;
    }
    static readonly Version EngineVersion=Version.Parse(typeof(Engine).Assembly.GetName().Version!.ToString(3));
    static void CheckRelease(Release r)
    {
        if(r.Schema!=1||r.Version<1||r.Channel is not("test" or "stable")||string.IsNullOrWhiteSpace(r.Name)||r.Name.Length>64||
            r.Notes is null||r.Notes.Length>6000||string.IsNullOrWhiteSpace(r.GameVersion)||r.GameVersion.Length>40||
            r.Engines is null||r.Engines.Length!=2||r.BeforeOrder is null||r.AfterOrder is null||r.Files is null||r.Files.Length is 0 or >250)
            throw new UpdateException("Неподдерживаемый каталог.");
        if(r.MinLauncherVersion is string min&&
            (!Version.TryParse(min,out var required)||required.Build<0||required.Revision>=0||required.ToString(3)!=min||required>EngineVersion))
            throw new UpdateException("Нужно обновить сам лаунчер. Файлы модов не изменены.");
        if(!new[]{"gog","steam"}.SequenceEqual(r.Engines.Select(x=>x.Platform).OrderBy(x=>x,StringComparer.Ordinal)))
            throw new UpdateException("Нужны точные версии Steam и GOG.");
        foreach(var s in r.Engines)
            if(s.Files is null||!EngineNames.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(s.Files.Select(x=>x.Name).OrderBy(x=>x,StringComparer.Ordinal))||
                s.Files.Any(x=>x.Bytes<=0||!Safety.Digest(x.Sha256)))
                throw new UpdateException("Неверные отпечатки игры.");
        foreach (var list in new[]{r.BeforeOrder,r.AfterOrder})
            if(list.Length is 0 or >1000||list.Any(x=>!Safety.Id(x))||list.Distinct(StringComparer.Ordinal).Count()!=list.Length)
                throw new UpdateException("Неверный порядок модов.");
        if(r.BeforeOrder.Except(r.AfterOrder).Concat(r.AfterOrder.Except(r.BeforeOrder)).Any(x=>!Safety.Own(x)))
            throw new UpdateException("Выпуск пытается изменить набор сторонних модов.");
        if(!r.BeforeOrder.Where(x=>!Safety.Own(x)).SequenceEqual(r.AfterOrder.Where(x=>!Safety.Own(x))))
            throw new UpdateException("Выпуск переставляет сторонние моды.");
        if(r.ReadOnlyPins is null||!r.ReadOnlyPins.Select(x=>x.PackageId+"/"+x.RelativePath).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(Safety.RequiredModPins)||
            r.ReadOnlyPins.Any(x=>!Safety.Digest(x.Sha256)))
            throw new UpdateException("Неверные отпечатки Multiplayer/Harmony.");
        foreach(var f in r.Files) Safety.ValidateRule(f);
        if(r.Files.Sum(x=>x.Bytes)>Wire.MaxBytes||
            r.Files.GroupBy(x=>$"{x.PackageId}/{x.RelativePath}",StringComparer.OrdinalIgnoreCase).Any(x=>x.Count()>1)||
            r.Files.GroupBy(x=>x.Blob,StringComparer.OrdinalIgnoreCase).Any(x=>x.Select(x=>x.Sha256.ToUpperInvariant()).Distinct().Count()!=1))
            throw new UpdateException("Дубли или слишком большой набор файлов.");
        foreach(var group in r.Files.Where(x=>x.NewDirectory is not null).GroupBy(x=>x.PackageId))
        {
            if(group.Select(x=>x.NewDirectory).Distinct().Count()!=1||!group.Any(x=>x.RelativePath=="About/About.xml")||
                r.BeforeOrder.Contains(group.Key)||!r.AfterOrder.Contains(group.Key))
                throw new UpdateException("Новый мод в выпуске неполный или уже активен.");
        }
    }
    static string Platform(Release r,Roots roots)=>DiscoveryPlatform(FolderReference.From(r),roots.GameDirectory);
    internal static string DiscoveryPlatform(FolderReference r,string game)
    {
        if(!File.Exists(Safety.Inside(game,"RimWorld.exe"))||!Directory.Exists(Safety.Inside(game,"Mods")))
            throw new UpdateException("Не найдены RimWorld.exe или папка Mods.");
        var vpath=Safety.Inside(game,"Version.txt");
        if(!File.Exists(vpath)||DiscoveryFiles.ReadBounded(vpath,4096).Trim()!=r.GameVersion)
            throw new UpdateException("Версия RimWorld не входит в этот выпуск. Файлы игры менять не надо.");
        // Canonical Windows builds of this pack store the three exact runtimes in GameRoot.
        var observed=EngineNames.ToDictionary(x=>x,x=>{
            var p=Safety.Inside(game,x);
            if(!File.Exists(p))throw new UpdateException("Не найдены runtime-файлы RimWorld.");
            long size=new FileInfo(p).Length; return (size,r.Engines.Any(e=>e.Files.Any(f=>f.Name==x&&f.Bytes==size))?Wire.ShaFile(p):null);
        });
        var match=r.Engines.Where(x=>x.Files.All(f=>observed[f.Name].size==f.Bytes&&Wire.HashEquals(observed[f.Name].Item2,f.Sha256))).ToArray();
        if(match.Length!=1) throw new UpdateException("Сборка игры Steam/GOG не совпадает. Ничего не обновлено.");
        foreach(var item in new[]{"Royalty","Ideology","Biotech","Anomaly","Odyssey"})
            if(!File.Exists(Safety.Inside(game,$"Data/{item}/About/About.xml")))
                throw new UpdateException("Не найден DLC "+item+".");
        return match[0].Platform;
    }
    internal static string[] DiscoveryLoadOrder(XDocument x)
    {
        var a=x.Root?.Name=="ModsConfigData"?x.Root.Element("activeMods"):null;
        if(a is null||a.Elements().Any(y=>y.Name!="li"))throw new UpdateException("Не удалось прочитать ModsConfig.xml.");
        return a.Elements("li").Select(y=>y.Value.Trim().ToLowerInvariant()).ToArray();
    }
    static Dictionary<string,string> Providers(Roots roots,HashSet<string> required)
    {
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var dir in Directory.EnumerateDirectories(Mods(roots)))
        {
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) throw new UpdateException("В Mods есть папка-ссылка. Проверка остановлена.");
            var name=Path.GetFileName(dir); if(!Safety.Segment(name))continue;
            var about=Safety.Inside(dir,"About/About.xml");
            if(!File.Exists(about))continue;
            var id=Safety.Xml(about).Root?.Element("packageId")?.Value.Trim().ToLowerInvariant();
            if(id is not null&&required.Contains(id)&&!names.TryAdd(id,name))throw new UpdateException("Установлены две копии мода "+id+".");
        }
        return names;
    }
    public UpdatePlan Preflight(Release r, Roots input)
    {
        CheckRelease(r);
        var roots=ValidateRoots(input);
        CheckRevision(r,roots);
        var p=Platform(r,roots); var cc=Config(roots);
        var order=DiscoveryLoadOrder(Safety.Xml(cc));
        if(!order.SequenceEqual(r.BeforeOrder,StringComparer.Ordinal)&&!order.SequenceEqual(r.AfterOrder,StringComparer.Ordinal))
            throw new UpdateException("В профиле другой список или порядок модов. Выбери проверенную сборку.");
        var known=Providers(roots,r.Files.Select(x=>x.PackageId).Concat(r.ReadOnlyPins.Select(x=>x.PackageId)).ToHashSet(StringComparer.Ordinal));
        foreach(var pin in r.ReadOnlyPins)
        {
            if(!known.TryGetValue(pin.PackageId,out var installed)||
               !Wire.HashEquals(HashExisting(Safety.Inside(Mods(roots),installed+"/"+pin.RelativePath)),pin.Sha256))
                throw new UpdateException("Multiplayer или Harmony отличаются от тестовой сборки. Чужие файлы не заменяются.");
        }
        var entries=new List<PlannedFile>(); var distinct=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in r.Files)
        {
            var installed=known.TryGetValue(f.PackageId,out var folder);
            if(f.NewDirectory is not null)
            {
                if(installed&&folder!=f.NewDirectory)throw new UpdateException("Копия нового мода уже есть в другой папке.");
                folder=f.NewDirectory;
            }
            if(folder is null)throw new UpdateException("Не найден базовый мод "+f.PackageId+".");
            var target=Safety.Inside(Mods(roots),folder+"/"+f.RelativePath);
            var current=HashExisting(target);
            if(Directory.Exists(target)||!distinct.Add(target)||!Wire.HashEquals(current,f.Sha256)&&!Wire.HashEquals(current,f.BeforeSha256))
                throw new UpdateException("Файл отличается от проверенной версии: "+f.PackageId+"/"+f.RelativePath);
            entries.Add(new(f,target,current));
        }
        foreach(var group in entries.Where(x=>x.Rule.NewDirectory is not null).GroupBy(x=>x.Rule.NewDirectory!))
        {
            var expected=group.Select(x=>x.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dir=Safety.Inside(Mods(roots),group.Key);
            if(Directory.Exists(dir)) EnsureOnlyExpected(dir,expected);
        }
        if(r.BeforeOrder.SequenceEqual(r.AfterOrder,StringComparer.Ordinal)){
            // A same-order transaction may contain interdependent replacements. Require
            // an entirely old or entirely new signed state. A pending journal is recovered
            // by the existing Rollback button, never by recording a mixed preimage.
            var changed=entries.Where(x=>!Wire.HashEquals(x.Rule.BeforeSha256,x.Rule.Sha256)).ToArray();
            if(changed.Any(x=>Wire.HashEquals(x.HashBefore,x.Rule.BeforeSha256))&&
               changed.Any(x=>Wire.HashEquals(x.HashBefore,x.Rule.Sha256)))
                throw new UpdateException("Смешаны две версии связанных модов. Если обновление прервалось, сначала нажми «Откатить».");
        }
        bool complete=order.SequenceEqual(r.AfterOrder,StringComparer.Ordinal)&&entries.All(x=>Wire.HashEquals(x.HashBefore,x.Rule.Sha256));
        return new(r,roots,p,complete,entries,Wire.ShaFile(cc));
    }
    static void EnsureOnlyExpected(string dir, HashSet<string> expected)
    {
        Safety.Plain(dir);
        foreach(var child in Directory.EnumerateFileSystemEntries(dir))
        {
            Safety.Plain(child);
            if(Directory.Exists(child))EnsureOnlyExpected(child,expected);
            else if(!expected.Contains(child))throw new UpdateException("В новой папке мода есть посторонний файл.");
        }
    }
    static void AtomicWrite(string path,byte[] bytes,string? transaction=null)
    {
        Safety.Plain(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Safety.Plain(path);
        string temp=path+".cooplab-"+(transaction??Guid.NewGuid().ToString("N"))+".tmp";
        try
        {
            using(var s=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,32768,FileOptions.WriteThrough))
            {s.Write(bytes);s.Flush(true);}
            Safety.Plain(path);
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static FileStream Lock(Roots roots)
    {
        var root=Work(roots);Directory.CreateDirectory(root);
        var path=Safety.Inside(root,"update.lock");
        try{return new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new UpdateException("Этот профиль обновляется в другом окне.");}
    }
    static void WriteJournal(string dir,Journal journal)=>AtomicWrite(Safety.Inside(dir,JournalFile),JsonSerializer.SerializeToUtf8Bytes(journal,Wire.Json));
    static Journal ReadJournal(string dir)
    {
        var path=Safety.Inside(dir,JournalFile);
        if(new FileInfo(path).Length>Wire.MaxManifest)throw new UpdateException("Журнал обновления слишком большой.");
        return Wire.Parse<Journal>(File.ReadAllBytes(path));
    }
    static void CheckRevision(Release r,Roots roots)
    {
        var work=Work(roots);
        if(!Directory.Exists(work))return;
        foreach(var dir in Directory.EnumerateDirectories(work,"txn-*"))
        {
            if(!File.Exists(Safety.Inside(dir,JournalFile)))continue;
            var j=ReadJournal(dir);
            if(j.Schema!=JournalSchema||j.Id!=Path.GetFileName(dir))throw new UpdateException("Журнал обновления повреждён.");
            if(j.RootsHash==RootsHash(roots)&&j.Channel==r.Channel&&j.Version>r.Version)
                throw new UpdateException("Каталог старее уже проверенного выпуска. Автоматический даунгрейд запрещён.");
        }
    }
    public string? LatestRollback(Roots input)
    {
        var roots=ValidateRoots(input);
        string root=Work(roots);
        if(!Directory.Exists(root))return null;
        return Directory.EnumerateDirectories(root,"txn-*").Where(x=>File.Exists(Safety.Inside(x,JournalFile)))
            .OrderByDescending(Path.GetFileName,StringComparer.Ordinal).FirstOrDefault(x=>{var j=ReadJournal(x);return j.RootsHash==RootsHash(roots)&&j.State is "pending" or "committed";});
    }
    public async Task<string> ApplyAsync(UpdatePlan plan,Func<FileRule,CancellationToken,Task<byte[]>> source,
        IProgress<UpdateProgress>? progress,CancellationToken ct)
    {
        Closed();
        if(plan.AlreadyInstalled)return "";
        var r=plan.Release; var roots=plan.Roots;
        var ready=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        int i=0;
        var required=plan.Files.Where(x=>!Wire.HashEquals(x.HashBefore,x.Rule.Sha256)).ToArray();
        foreach(var p in required)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Скачивание и проверка файлов",i,required.Length));
            var b=await source(p.Rule,ct).ConfigureAwait(false);
            if(b.LongLength!=p.Rule.Bytes||!Wire.HashEquals(Wire.Sha(b),p.Rule.Sha256))
                throw new UpdateException("Скачанный файл повреждён: "+p.Rule.Blob);
            if(p.Rule.RelativePath=="About/About.xml")
            {
                using var stream=new MemoryStream(b,false);
                if(!string.Equals(Safety.Xml(stream).Root?.Element("packageId")?.Value.Trim(),p.Rule.PackageId,StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException("Новый мод имеет другой packageId.");
            }
            if(p.Rule.RelativePath=="LoadFolders.xml")
            {
                using var stream=new MemoryStream(b,false);
                var actual=Safety.Xml(stream).Root;
                var version=actual?.Elements().SingleOrDefault();
                if(actual?.Name!="loadFolders"||version?.Name!="v1.7"||actual.HasAttributes||version.HasAttributes||
                    !version.Elements().All(x=>x.Name=="li"&&!x.HasAttributes&&!x.HasElements)||
                    !version.Elements().Select(x=>x.Value).SequenceEqual(new[]{"/","1.7"},StringComparer.Ordinal))
                    throw new UpdateException("Неверная схема LoadFolders.xml.");
            }
            ready.Add(p.Target,b);i++;
        }
        ct.ThrowIfCancellationRequested();Closed();
        using var gameMutex=new GameMutex(roots.GameDirectory);
        using var mutex=Lock(roots);
        var last=LatestRollback(roots);
        if(last is not null&&ReadJournal(last).State=="pending")
            throw new UpdateException("Есть прерванное обновление. Сначала нажми «Откатить».");
        var fresh=Preflight(r,roots);
        if(!Wire.HashEquals(plan.ConfigHash,fresh.ConfigHash)||fresh.Files.Count!=plan.Files.Count||
          !fresh.Files.Zip(plan.Files).All(x=>x.First.Target==x.Second.Target&&Wire.HashEquals(x.First.HashBefore,x.Second.HashBefore)))
            throw new UpdateException("Профиль изменился после проверки. Повтори обновление.");
        var records=new List<BackupRow>();
        var next=new List<(string Target,byte[] Bytes)>();
        var workId="txn-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")+"-"+Guid.NewGuid().ToString("N");
        string dir=Safety.Inside(Work(roots),workId);
        Directory.CreateDirectory(dir);
        void Stage(string? pkg,string rel,string path,string? before,byte[] content)
        {
            string? bk=null;
            if(before is not null)
            {
                bk=$"file-{records.Count:D4}.bak";
                var old=File.ReadAllBytes(path);
                if(!Wire.HashEquals(before,Wire.Sha(old)))throw new UpdateException("Файл изменился перед копированием.");
                AtomicWrite(Safety.Inside(dir,bk),old);
            }
            records.Add(new(pkg,rel,before,Wire.Sha(content),bk));
            next.Add((path,content));
        }
        foreach(var p in fresh.Files)
            if(ready.TryGetValue(p.Target,out var bytes))
                Stage(p.Rule.PackageId,Path.GetRelativePath(Mods(roots),p.Target).Replace('\\','/'),p.Target,p.HashBefore,bytes);
        var configPath=Config(roots);
        var config=Safety.Xml(configPath);
        if(!DiscoveryLoadOrder(config).SequenceEqual(r.AfterOrder,StringComparer.Ordinal))
        {
            var list=config.Root!.Element("activeMods")!;
            list.ReplaceNodes(r.AfterOrder.Select(id=>new XElement("li",id)));
            using var outXml=new MemoryStream();
            config.Save(outXml,SaveOptions.DisableFormatting);
            Stage(null,"Config/ModsConfig.xml",configPath,fresh.ConfigHash,outXml.ToArray());
        }
        var journal=new Journal(JournalSchema,workId,"pending",r.Version,r.Channel,RootsHash(roots),records.ToArray());
        WriteJournal(dir,journal);
        try
        {
            for(int j=0;j<next.Count;j++)
            {
                ct.ThrowIfCancellationRequested();Closed();
                if(!Wire.HashEquals(HashExisting(next[j].Target),records[j].Before))
                    throw new UpdateException("Файл изменился после резервной копии.");
                progress?.Report(new("Установка проверенных файлов",j,next.Count));
                AtomicWrite(next[j].Target,next[j].Bytes,workId);
                if(!Wire.HashEquals(Wire.ShaFile(next[j].Target),records[j].After))
                    throw new UpdateException("Не удалось проверить результат записи.");
            }
            if(!Preflight(r,roots).AlreadyInstalled)throw new UpdateException("Итоговая проверка сборки не пройдена.");
            WriteJournal(dir,journal with {State="committed"});
            progress?.Report(new("Обновление проверено",next.Count,next.Count));
            return dir;
        }
        catch
        {
            try { Restore(roots,dir,journal); }
            catch { throw new UpdateException("Установка прервалась. Закрой игру и нажми «Откатить», чтобы восстановить резервную копию."); }
            throw;
        }
    }
    public void Rollback(Roots input,string transaction)
    {
        Closed();var roots=ValidateRoots(input);
        var work=Work(roots);
        var dir=Path.GetFullPath(transaction);
        if(!string.Equals(Path.GetDirectoryName(dir),work,StringComparison.OrdinalIgnoreCase)||
           !Path.GetFileName(dir).StartsWith("txn-",StringComparison.Ordinal)||LatestRollback(roots)!=dir)
            throw new UpdateException("Можно откатить только последнее обновление этого профиля.");
        using var gameMutex=new GameMutex(roots.GameDirectory);
        using var mutex=Lock(roots);
        if(LatestRollback(roots)!=dir)throw new UpdateException("Резервная копия изменилась во время проверки.");
        Restore(roots,dir,ReadJournal(dir));
    }
    void Restore(Roots roots,string dir,Journal j)
    {
        Closed();
        if(j.Schema!=JournalSchema||j.Id!=Path.GetFileName(dir)||j.RootsHash!=RootsHash(roots)||!Safety.Segment(j.Id)||j.State is not("pending" or "committed")||j.Rows.Length>251)
            throw new UpdateException("Журнал не соответствует этому профилю.");
        var plan=new List<(string Dest,byte[]? Original,string After)>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var incompleteTemps=new List<string>();
        foreach(var row in j.Rows.Reverse())
        {
            var parts=row.Relative.Split('/');
            string path;
            if(row.PackageId is null)
            {
                if(row.Relative!="Config/ModsConfig.xml"||row.Before is null)throw new UpdateException("Недопустимая запись конфигурации.");
                path=Config(roots);
            }
            else
            {
                if(parts.Length<2||!Safety.Segment(parts[0]))throw new UpdateException("Недопустимая запись мода.");
                Safety.ValidateFile(row.PackageId,string.Join('/',parts.Skip(1)));
                path=Safety.Inside(Mods(roots),row.Relative);
                var about=Safety.Inside(Mods(roots),parts[0]+"/About/About.xml");
                if(File.Exists(about))
                {
                    if(!string.Equals(Safety.Xml(about).Root?.Element("packageId")?.Value.Trim(),row.PackageId,StringComparison.OrdinalIgnoreCase))
                        throw new UpdateException("Журнал ссылается на другой мод.");
                }
                else if(row.Before is not null||!row.PackageId.StartsWith("cooplab.",StringComparison.Ordinal)||!parts[0].StartsWith("CoopLab-",StringComparison.Ordinal))
                    throw new UpdateException("Нет исходных метаданных мода.");
            }
            if(!seen.Add(path)||!Safety.Digest(row.After)||row.Before is not null&&!Safety.Digest(row.Before))
                throw new UpdateException("Журнал повреждён.");
            string temporary=path+".cooplab-"+j.Id+".tmp";
            Safety.Plain(temporary);
            if(File.Exists(temporary))incompleteTemps.Add(temporary);
            var current=HashExisting(path);
            if(Wire.HashEquals(current,row.Before))continue;
            if(!Wire.HashEquals(current,row.After))throw new UpdateException("Файл менялся после обновления. Откат не перезапишет его.");
            byte[]? bytes=null;
            if(row.Before is not null)
            {
                if(row.Backup is null||!row.Backup.StartsWith("file-",StringComparison.Ordinal)||!row.Backup.EndsWith(".bak",StringComparison.Ordinal))
                    throw new UpdateException("В журнале отсутствует резервная копия.");
                string bk=Safety.Inside(dir,row.Backup);
                if(!File.Exists(bk)||new FileInfo(bk).Length>Wire.MaxBlob)throw new UpdateException("Резервная копия отсутствует или слишком большая.");
                bytes=File.ReadAllBytes(bk);
                if(!Wire.HashEquals(Wire.Sha(bytes),row.Before))throw new UpdateException("Резервная копия повреждена.");
            }
            plan.Add((path,bytes,row.After));
        }
        foreach(var (path,bytes,after) in plan)
        {
            Closed(); Safety.Plain(path);
            if(!Wire.HashEquals(HashExisting(path),after))throw new UpdateException("Файл изменился в процессе отката.");
            if(bytes is null)File.Delete(path);else AtomicWrite(path,bytes);
        }
        foreach(var temp in incompleteTemps){Closed();Safety.Plain(temp);File.Delete(temp);}
        WriteJournal(dir,j with {State="rolled-back"});
    }
}
