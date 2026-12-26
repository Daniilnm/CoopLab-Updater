using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CoopLab.Core;

public sealed record AppRelease(int Schema,string Kind,string Version,string Notes,long Bytes,string Sha256);
public sealed record LauncherTicket(int ParentPid,long ParentStarted,string OriginalSha256,string Envelope);
public sealed record LauncherSession(string Target,string Root,string Directory,string Ticket,string Candidate,string Helper,string Backup,string Ready,string Healthy);

/// <summary>CoopLab self-updater. Design follows Mosslight Updater (MIT); see notices.</summary>
public static class LauncherUpdate
{
    public const string ExecutableName="CoopLab.Updater.exe";
    public const int MaxExecutable=96*1024*1024;
    const string Home="CoopLabAppState";
    const string TicketName="ticket.json";
    static string PendingPath(string state)=>Safety.Inside(state,"pending.txt");
    static string FloorPath(string target)=>Safety.Inside(Path.GetDirectoryName(target)!,Home+"/highest.json");

    public static AppRelease ParseSigned(byte[] signed,string key)
    {
        var r=Wire.VerifySigned<AppRelease>(signed,key);
        if(r.Schema!=1||r.Kind!="cooplab-app"||r.Notes is null||r.Notes.Length>4000||
            !Safety.Digest(r.Sha256)||r.Bytes is < 1 or > MaxExecutable||!AppVersion(r.Version,out _))
            throw new UpdateException("Неверное описание выпуска лаунчера.");
        return r;
    }
    public static AppRelease Verify(byte[] signed,string key,Version current,Version? floor)
    {
        var r=ParseSigned(signed,key); var next=Version.Parse(r.Version);
        if(next<=current)throw new UpdateException("Новой версии лаунчера нет.");
        if(floor is not null&&next<floor)throw new UpdateException("Этот выпуск лаунчера уже устарел.");
        return r;
    }
    static bool AppVersion(string? text,out Version? value)
    {
        if(Version.TryParse(text,out value)&&value.Build>=0&&value.Revision<0&&text==value.ToString(3))
            return true;
        value=null;return false;
    }
    static string TargetPath(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFileName(path),ExecutableName,StringComparison.Ordinal))
            throw new UpdateException("Сохрани лаунчер под именем "+ExecutableName+".");
        var dir=Safety.FullDir(Path.GetDirectoryName(path)!);
        var target=Safety.Inside(dir,ExecutableName);
        if(!File.Exists(target))throw new UpdateException("Не найден установленный лаунчер.");
        return target;
    }
    public static Version? Floor(string executable)
    {
        var p=FloorPath(TargetPath(executable))!;
        if(!File.Exists(p))return null;
        if(new FileInfo(p).Length>128||!AppVersion(File.ReadAllText(p).Trim(),out var version))
            throw new UpdateException("Повреждена запись версии лаунчера.");
        return version;
    }
    static LauncherSession Session(string target,string id)
    {
        target=TargetPath(target);
        if(!Safety.Segment(id)||id.Length>70)
            throw new UpdateException("Недопустимый идентификатор обновления.");
        var root=Safety.Inside(Path.GetDirectoryName(target)!,Home);
        var dir=Safety.Inside(root,"session-"+id);
        string FileAt(string name)=>Safety.Inside(dir,name);
        return new(target,root,dir,FileAt(TicketName),FileAt("candidate.exe"),FileAt("helper.exe"),
            FileAt("previous.exe"),FileAt("ready"),FileAt("healthy"));
    }
    public static LauncherSession CreateSession(string target,string id)
    {
        var s=Session(target,id);Directory.CreateDirectory(s.Directory);return s;
    }
    static LauncherSession FromTicket(string ticket)
    {
        if(!Path.IsPathFullyQualified(ticket)||Path.GetFileName(ticket)!=TicketName)
            throw new UpdateException("Недопустимый запрос самообновления.");
        var session=Path.GetDirectoryName(ticket)!;
        var root=Path.GetDirectoryName(session)!;
        var name=Path.GetFileName(session);
        if(Path.GetFileName(root)!=Home||!name.StartsWith("session-",StringComparison.Ordinal))
            throw new UpdateException("Запрос находится вне папки лаунчера.");
        var s=Session(Path.Combine(Path.GetDirectoryName(root)!,ExecutableName),name[8..]);
        if(!string.Equals(Path.GetFullPath(ticket),s.Ticket,StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Путь запроса изменился.");
        return s;
    }
    static FileStream Lock(string state)=>new(Safety.Inside(state,"swap.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    static string SessionId(LauncherSession s)=>Path.GetFileName(s.Directory)[8..];
    static LauncherSession? Pending(string target)
    {
        var state=Safety.Inside(Path.GetDirectoryName(target)!,Home);
        var pointer=PendingPath(state);
        if(!File.Exists(pointer))return null;
        if(new FileInfo(pointer).Length>70)throw new UpdateException("Неверный журнал обновления лаунчера.");
        return Session(target,File.ReadAllText(pointer));
    }
    public static void BeginPending(LauncherSession session)
    {
        if(FromTicket(session.Ticket)!=session)throw new UpdateException("Журнал вне папки лаунчера.");
        var temp=Safety.Inside(session.Directory,"pending.new");
        WriteNew(temp,System.Text.Encoding.UTF8.GetBytes(SessionId(session)));
        File.Move(temp,PendingPath(session.Root),false);
    }
    static void EndPending(LauncherSession s)
    {
        if(Pending(s.Target)!=s)throw new UpdateException("Журнал обновления принадлежит другой сессии.");
        File.Delete(PendingPath(s.Root));
    }
    static void KeepVersion(LauncherSession s,AppRelease release)
    {
        var floor=Floor(s.Target);
        if(floor is null||floor<Version.Parse(release.Version)){
            var pending=Safety.Inside(s.Directory,"highest.new");
            var value=System.Text.Encoding.UTF8.GetBytes(release.Version);
            if(!File.Exists(pending))WriteNew(pending,value);
            if(new FileInfo(pending).Length!=value.Length||!File.ReadAllBytes(pending).SequenceEqual(value))
                throw new UpdateException("Повреждён журнал версии лаунчера.");
            File.Move(pending,FloorPath(s.Target),true);
        }
        EndPending(s);
    }
    public static string? HelperTicket(string executable)
    {
        if(!Path.IsPathFullyQualified(executable)||Path.GetFileName(executable)!="helper.exe")return null;
        string folder=Path.GetDirectoryName(executable)!;
        if(Path.GetFileName(Path.GetDirectoryName(folder))!=Home||!Path.GetFileName(folder).StartsWith("session-",StringComparison.Ordinal))return null;
        var ticket=Safety.Inside(folder,TicketName);
        return FromTicket(ticket).Helper==executable?ticket:null;
    }
    public static bool RecoverInterruptedHelper(string helper,string key,Version oldVersion)
    {
        var s=FromTicket(HelperTicket(helper)??throw new UpdateException("Это не помощник восстановления лаунчера."));
        using var ownerLock=Lock(s.Root);
        if(Pending(s.Target)!=s)throw new UpdateException("Незавершённое обновление не найдено.");
        var t=ReadTicket(s);
        if(!Wire.HashEquals(Wire.ShaFile(helper),t.OriginalSha256))throw new UpdateException("Файл помощника изменён.");
        var r=ParseSigned(Convert.FromBase64String(t.Envelope),key);
        if(Version.Parse(r.Version)<=oldVersion)throw new UpdateException("Неверная версия восстановления.");
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName))){
            using(p)if(!p.HasExited&&p.MainModule?.FileName is string path&&string.Equals(Path.GetFullPath(path),s.Target,StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Закрой CoopLab Updater перед восстановлением.");
        }
        var actual=Wire.ShaFile(s.Target);
        if(Wire.HashEquals(actual,t.OriginalSha256)){EndPending(s);return false;}
        Candidate(s.Target,r);
        if(!Wire.HashEquals(Wire.ShaFile(s.Backup),t.OriginalSha256))throw new UpdateException("Резервная копия не совпадает. Файлы не изменены.");
        File.Replace(s.Backup,s.Target,null,false);
        if(!Wire.HashEquals(Wire.ShaFile(s.Target),t.OriginalSha256))throw new UpdateException("Не удалось проверить восстановленный файл.");
        EndPending(s);return true;
    }
    public static bool FinishInterruptedStartup(string executable,string key,Version actual)
    {
        var target=TargetPath(executable);
        var found=Pending(target);
        if(found is null)return false;
        using var ownerLock=Lock(found.Root);
        if(Pending(target)!=found)throw new UpdateException("Журнал обновления изменился.");
        var t=ReadTicket(found);
        var r=ParseSigned(Convert.FromBase64String(t.Envelope),key);
        if(Wire.HashEquals(Wire.ShaFile(target),t.OriginalSha256)){EndPending(found);return false;}
        if(Version.Parse(r.Version)!=actual||!Wire.HashEquals(Wire.ShaFile(found.Backup),t.OriginalSha256)||
            !Wire.HashEquals(Wire.ShaFile(found.Helper),t.OriginalSha256))
            throw new UpdateException("Повреждён резерв предыдущей версии лаунчера.");
        Candidate(target,r);KeepVersion(found,r);return true;
    }
    static void WriteNew(string path,byte[] content)
    {
        Safety.Plain(path);
        using var io=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,32768,FileOptions.WriteThrough);
        io.Write(content);io.Flush(true);
    }
    static LauncherTicket ReadTicket(LauncherSession s)
    {
        Safety.Plain(s.Ticket);
        if(!File.Exists(s.Ticket)||new FileInfo(s.Ticket).Length>Wire.MaxManifest+4096)
            throw new UpdateException("Запрос обновления не найден.");
        var ticket=Wire.Parse<LauncherTicket>(File.ReadAllBytes(s.Ticket));
        if(ticket.ParentPid<1||ticket.ParentStarted<1||!Safety.Digest(ticket.OriginalSha256))
            throw new UpdateException("Повреждён запрос обновления лаунчера.");
        return ticket;
    }
    static void Candidate(string path,AppRelease release)
    {
        Safety.Plain(path);
        if(!File.Exists(path)||new FileInfo(path).Length!=release.Bytes||!Wire.HashEquals(Wire.ShaFile(path),release.Sha256))
            throw new UpdateException("Файл лаунчера не совпадает с подписанным выпуском.");
    }
    static void ProductVersion(string path,AppRelease r)
    {
        var version=FileVersionInfo.GetVersionInfo(path);
        if($"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}"!=r.Version||
            !string.Equals(version.OriginalFilename,"CoopLab.Updater.dll",StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Исполняемый файл имеет другую версию или имя.");
    }
    public static LauncherSession Prepare(string executable,byte[] envelope,byte[] downloaded,string key,Version current)
    {
        var target=TargetPath(executable);
        if(Pending(target) is not null)throw new UpdateException("Сначала заверши предыдущее обновление лаунчера.");
        var release=Verify(envelope,key,current,Floor(target));
        if(downloaded.LongLength!=release.Bytes||!Wire.HashEquals(Wire.Sha(downloaded),release.Sha256))
            throw new UpdateException("Скачанный лаунчер повреждён.");
        var s=CreateSession(target,Guid.NewGuid().ToString("N"));
        WriteNew(s.Candidate,downloaded);
        Candidate(s.Candidate,release);ProductVersion(s.Candidate,release);
        Safety.Plain(s.Helper);File.Copy(target,s.Helper,false);
        var old=Wire.ShaFile(target);
        if(!Wire.HashEquals(Wire.ShaFile(s.Helper),old))throw new UpdateException("Не удалось проверить помощник обновления.");
        using var parent=Process.GetCurrentProcess();
        WriteNew(s.Ticket,JsonSerializer.SerializeToUtf8Bytes(
            new LauncherTicket(parent.Id,parent.StartTime.ToUniversalTime().Ticks,old,Convert.ToBase64String(envelope)),Wire.Json));
        return s;
    }
    static Process Start(string path,string mode,string ticket,bool hide)
    {
        Safety.Plain(path);Safety.Plain(ticket);
        var p=new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=hide,WindowStyle=hide?ProcessWindowStyle.Hidden:ProcessWindowStyle.Normal};
        p.ArgumentList.Add(mode);p.ArgumentList.Add(ticket);
        return Process.Start(p)??throw new UpdateException("Не удалось запустить помощник обновления.");
    }
    static async Task<bool> WaitMarker(Process p,string mark,string digest,int seconds)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            while(!p.HasExited)
            {
                Safety.Plain(mark);
                if(File.Exists(mark)&&new FileInfo(mark).Length==64&&Wire.HashEquals(File.ReadAllText(mark),digest))return true;
                await Task.Delay(150,timeout.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        return false;
    }
    public static async Task StartHelperAsync(LauncherSession s)
    {
        using var helper=Start(s.Helper,"--apply-app-update",s.Ticket,true);
        if(!await WaitMarker(helper,s.Ready,ReadTicket(s).OriginalSha256,12).ConfigureAwait(false))
            throw new UpdateException("Помощник не подтвердил запуск. Текущий лаунчер не заменён.");
    }
    public static async Task AtomicSwapAsync(LauncherSession s,string old,AppRelease r,Func<Task<bool>> healthCheck)
    {
        var verified=FromTicket(s.Ticket);
        if(verified!=s||File.Exists(s.Backup)||!Safety.Digest(old))
            throw new UpdateException("Неверные пути резервной копии.");
        Candidate(s.Candidate,r);
        if(!Wire.HashEquals(Wire.ShaFile(s.Target),old))throw new UpdateException("Лаунчер изменился перед заменой.");
        Safety.Plain(s.Backup);
        // Same-volume File.Replace keeps a verified previous binary without an absent-target window.
        File.Replace(s.Candidate,s.Target,s.Backup,false);
        try
        {
            Candidate(s.Target,r);
            if(!Wire.HashEquals(Wire.ShaFile(s.Backup),old))throw new UpdateException("Резервная копия лаунчера повреждена.");
            if(!await healthCheck().ConfigureAwait(false))throw new UpdateException("Новая версия не открылась. Возвращаю предыдущую.");
        }
        catch
        {
            if(Wire.HashEquals(Wire.ShaFile(s.Backup),old)&&Wire.HashEquals(Wire.ShaFile(s.Target),r.Sha256))
            {
                Safety.Plain(s.Target);
                File.Replace(s.Backup,s.Target,null,false);
                if(!Wire.HashEquals(Wire.ShaFile(s.Target),old))throw new UpdateException("Не удалось проверить прежнюю версию.");
            }
            throw;
        }
    }
    public static async Task ApplyDetachedAsync(string helperExe,string ticketPath,string key,Version helperVersion)
    {
        var s=FromTicket(ticketPath);
        if(!string.Equals(Path.GetFullPath(helperExe),s.Helper,StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Помощник запущен не из своей папки.");
        var ticket=ReadTicket(s);
        if(!Wire.HashEquals(Wire.ShaFile(s.Helper),ticket.OriginalSha256))throw new UpdateException("Помощник изменился.");
        var signed=Convert.FromBase64String(ticket.Envelope);
        var r=Verify(signed,key,helperVersion,Floor(s.Target));
        Candidate(s.Candidate,r);ProductVersion(s.Candidate,r);
        using var ownerLock=Lock(s.Root);
        if(Pending(s.Target) is not null)throw new UpdateException("Сначала заверши предыдущее обновление лаунчера.");
        using(var parent=Process.GetProcessById(ticket.ParentPid))
        {
            if(parent.StartTime.ToUniversalTime().Ticks!=ticket.ParentStarted||parent.MainModule?.FileName is not string path||
                !string.Equals(Path.GetFullPath(path),s.Target,StringComparison.OrdinalIgnoreCase)||
                !Wire.HashEquals(Wire.ShaFile(s.Target),ticket.OriginalSha256))
                throw new UpdateException("Родительский лаунчер не совпал.");
            WriteNew(s.Ready,System.Text.Encoding.ASCII.GetBytes(ticket.OriginalSha256));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await parent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        // Verify signature and current candidate fingerprint a second time before any replacement.
        r=Verify(signed,key,helperVersion,Floor(s.Target));
        Candidate(s.Candidate,r);ProductVersion(s.Candidate,r);
        BeginPending(s);
        try
        {
            await AtomicSwapAsync(s,ticket.OriginalSha256,r,async ()=>{
                using var child=Start(s.Target,"--confirm-app-update",s.Ticket,false);
                var healthy=await WaitMarker(child,s.Healthy,r.Sha256,45).ConfigureAwait(false);
                if(!healthy&&!child.HasExited&&string.Equals(child.MainModule?.FileName,s.Target,StringComparison.OrdinalIgnoreCase))
                {
                    child.Kill();
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                return healthy;
            }).ConfigureAwait(false);
        }
        catch
        {
            if(Wire.HashEquals(Wire.ShaFile(s.Target),ticket.OriginalSha256)){
                EndPending(s);
                using(Start(s.Target,"--app-update-rolled-back",s.Ticket,false)){}
            }
            throw;
        }
        KeepVersion(s,r);
    }
    public static void Confirm(string executable,string ticketPath,string key,Version actual)
    {
        var s=FromTicket(ticketPath);
        if(!string.Equals(TargetPath(executable),s.Target,StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Этот лаунчер не соответствует обновлению.");
        var t=ReadTicket(s);
        var r=ParseSigned(Convert.FromBase64String(t.Envelope),key);
        if(Version.Parse(r.Version)!=actual||!Wire.HashEquals(Wire.ShaFile(s.Backup),t.OriginalSha256))
            throw new UpdateException("Не совпала версия новой программы.");
        Candidate(s.Target,r);WriteNew(s.Healthy,System.Text.Encoding.ASCII.GetBytes(r.Sha256));
    }
}
