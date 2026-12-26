using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CoopLab.Core;

[SupportedOSPlatform("windows")]
public static class WindowsFolderDiscovery
{
    const string SteamKey=@"SOFTWARE\Valve\Steam";
    const string GogKey=@"SOFTWARE\GOG.com\Games\"+DiscoveryFiles.GogId;
    static readonly RegistryView[] Views=[RegistryView.Registry64,RegistryView.Registry32];

    public static async Task<DiscoveryResult> FindAsync(FolderReference reference,Roots? prior=null)
    {
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var hint in RegistryStrings(SteamKey,"SteamPath").Concat(RegistryStrings(SteamKey,"InstallPath"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")))
            if(DiscoveryFiles.LocalDirectory(hint) is string root)roots.Add(root);
        var games=DiscoveryFiles.SteamGames(roots).ToList();
        var profiles=new List<DiscoveryHint>();
        var active=ActiveSteamUser();
        foreach(var root in roots.Take(6))
        {
            var dir=DiscoveryFiles.LocalDirectory(Path.Combine(root,"userdata"));
            if(dir is null)continue;
            var user=active>0?Path.Combine(dir,active.ToString(System.Globalization.CultureInfo.InvariantCulture)):SingleSteamUser(dir);
            if(user!=null&&DiscoveryFiles.LocalDirectory(user) is string local)
            {
                var info=DiscoveryFiles.SteamProfileEvidence(Path.Combine(local,"config","localconfig.vdf"));
                if(info.IsExplicit)profiles.Add(new(info.Path??"","Параметры запуска Steam","steam",null,true));
            }
        }

        string[] known=StandardGogDirectories();
        var gog=DiscoveryFiles.GogGames(RegistryStrings(GogKey,"path"),known).ToArray();
        games.AddRange(gog);
        profiles.Add(new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData","LocalLow","Ludeon Studios","RimWorld by Ludeon Studios"),"Стандартный профиль Windows"));
        foreach(var item in GogLaunch())
            profiles.Add(new(item.Profile,"Параметры запуска GOG","gog",item.Game,true));
        foreach(var path in gog.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(8))
            foreach(var shortcut in GogShortcuts(path))
                profiles.Add(new(shortcut,"Ярлык RimWorld (GOG)","gog",path,true));

        foreach(var run in await RunningGamesAsync().ConfigureAwait(false))
        {
            var game=Path.GetDirectoryName(run.Executable)!;
            games.Add(new(game,"Запущенный RimWorld"));
            var parsed=DiscoveryFiles.ParseLaunchProfile(run.CommandLine);
            if(parsed.IsExplicit)profiles.Add(new(parsed.Path??"","Запущенный RimWorld",null,game,true));
        }
        return FolderDiscovery.Find(reference,games,profiles,prior);
    }

    static T? WithKey<T>(RegistryHive hive,RegistryView view,string key,Func<RegistryKey,T?> action)
    {
        try
        {
            using var root=RegistryKey.OpenBaseKey(hive,view);
            using var k=root.OpenSubKey(key,false);
            return k is not null?action(k):default;
        }
        catch(Exception e) when(DiscoveryFiles.Expected(e)){return default;}
    }

    static IEnumerable<string> RegistryStrings(string key,string name)
    {
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
            foreach(var view in Views)
                if(WithKey<string>(hive,view,key,k=>k.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string) is string value)
                    yield return value;
    }

    static uint ActiveSteamUser()
    {
        foreach(var view in Views)
        {
            uint result=WithKey<uint>(RegistryHive.CurrentUser,view,SteamKey+@"\ActiveProcess",k=>
                k.GetValue("ActiveUser") is int i?unchecked((uint)i):0u);
            if(result>0)return result;
        }
        return 0;
    }

    static string? SingleSteamUser(string userdata)
    {
        try
        {
            // No reading across Steam users: proceed only if the active account is known or one account exists.
            var folders=Directory.EnumerateDirectories(userdata).Take(17).ToArray();
            if(folders.Length>16)return null;
            var matches=folders.Where(path=>uint.TryParse(Path.GetFileName(path),out uint id)&&id>0).ToArray();
            return matches.Length==1?matches[0]:null;
        }
        catch(Exception e) when(DiscoveryFiles.Expected(e)){return null;}
    }

    static string[] StandardGogDirectories()
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var d in DriveInfo.GetDrives().Take(12))
            if(d.DriveType==DriveType.Fixed)paths.Add(Path.Combine(d.RootDirectory.FullName,"GOG Games","RimWorld"));
        foreach(string p in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                  Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)})
            if(!string.IsNullOrEmpty(p))paths.Add(Path.Combine(p,"GOG Galaxy","Games","RimWorld"));
        return paths.ToArray();
    }

    sealed record GogProfile(string Game,string Profile);
    static IEnumerable<GogProfile> GogLaunch()
    {
        foreach(var h in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
            foreach(var view in Views)
            {
                var found=WithKey<GogProfile>(h,view,GogKey,k=>{
                    string? path=k.GetValue("path",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    string? args=k.GetValue("launchParam",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    var parsed=DiscoveryFiles.ParseLaunchProfile(args);
                    return path!=null&&parsed.IsExplicit?new(path,parsed.Path??""):null;
                });
                if(found!=null)yield return found;
            }
    }

    static IEnumerable<string> GogShortcuts(string path)
    {
        if(DiscoveryFiles.LocalDirectory(path) is not string game)return [];
        var candidates=new List<string> {Path.Combine(game,"RimWorld.lnk")};
        foreach(var scope in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms})
        {
            string programs=Environment.GetFolderPath(scope);
            if(programs.Length>0)candidates.Add(Path.Combine(programs,"GOG.com","RimWorld","RimWorld.lnk"));
        }
        return candidates.Select(x=>ShortcutProfile(x,game)).OfType<string>();
    }

    static string? ShortcutProfile(string path,string game)
    {
        object? link=null;
        try
        {
            if(DiscoveryFiles.LocalDirectory(Path.GetDirectoryName(path)) is null||!File.Exists(path))return null;
            Safety.Plain(path);
            if(new FileInfo(path).Length is <=0 or >65536)return null;
            var type=Type.GetTypeFromCLSID(new("00021401-0000-0000-C000-000000000046"));
            if(type==null)return null;
            link=Activator.CreateInstance(type);
            if(link is not IPersistFile persist||link is not IShellLinkForRead shell)return null;
            persist.Load(path,0);
            var target=new StringBuilder(1024); var arguments=new StringBuilder(8193);
            // SLGP_RAWPATH reads the link's stored target. Never call Resolve or launch it.
            if(shell.GetPath(target,target.Capacity,IntPtr.Zero,4)!=0||
               !string.Equals(target.ToString(),Path.Combine(game,"RimWorld.exe"),StringComparison.OrdinalIgnoreCase)||
               shell.GetArguments(arguments,arguments.Capacity)!=0)return null;
            var parsed=DiscoveryFiles.ParseLaunchProfile(arguments.ToString());
            return parsed.IsExplicit?parsed.Path??"":null;
        }
        catch(Exception e) when(DiscoveryFiles.Expected(e)||e is COMException or InvalidCastException){return null;}
        finally{if(link!=null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);}
    }

    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkForRead
    {
        [PreserveSig] int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder file,int max,IntPtr findData,uint flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        [PreserveSig] int GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder args,int max);
    }

    sealed record Running(string Executable,string CommandLine);
    static async Task<Running[]> RunningGamesAsync()
    {
        try
        {
            using var me=Process.GetCurrentProcess();
            int session=me.SessionId;
            using var p=new Process{StartInfo=new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"))
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8
            }};
            foreach(string argument in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",
                "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false); " +
                "$ErrorActionPreference='SilentlyContinue'; "+
                $"Get-CimInstance Win32_Process -Filter \"SessionId={session} AND (Name='RimWorld.exe' OR Name='RimWorldWin64.exe')\" "+
                "| Select-Object -First 4 ExecutablePath,CommandLine | ConvertTo-Json -Compress"})
                p.StartInfo.ArgumentList.Add(argument);
            if(!p.Start())return [];
            using var timeout=new CancellationTokenSource(2200);
            string json;
            try
            {
                // In PowerShell 5 one object can serialize as an object rather than an array.
                json=await p.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException)
            {
                // Only our timed-out, hidden metadata helper is stopped, not an existing game.
                try{p.Kill();}catch(InvalidOperationException){} catch(System.ComponentModel.Win32Exception){}
                return [];
            }
            if(json.Length==0||json.Length>96*1024)return [];
            using var d=JsonDocument.Parse(json);
            var items=d.RootElement.ValueKind==JsonValueKind.Array?d.RootElement.EnumerateArray().ToArray():[d.RootElement];
            return items.Take(4).Where(x=>x.ValueKind==JsonValueKind.Object)
                .Select(x=>new Running(x.GetProperty("ExecutablePath").GetString()??"",x.GetProperty("CommandLine").GetString()??""))
                .Where(x=>Path.GetFileName(x.Executable).Equals("RimWorld.exe",StringComparison.OrdinalIgnoreCase)&&
                    DiscoveryFiles.LocalDirectory(Path.GetDirectoryName(x.Executable))!=null).ToArray();
        }
        catch(Exception e) when(DiscoveryFiles.Expected(e)||e is InvalidOperationException or
            System.ComponentModel.Win32Exception or KeyNotFoundException){return [];}
    }
}