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


    public record Found(string Game,string SteamGame,string SteamProfile,string[] Sources,string[] Candidates,string SteamExe,bool HasSteamOptions);
    public static Found Detect(string prior="")
    {
        var roots=RegistryStrings(SteamKey,"SteamPath").Concat(RegistryStrings(SteamKey,"InstallPath"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"))
            .Select(DiscoveryFiles.LocalDirectory).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var steam=DiscoveryFiles.SteamGames(roots).Select(x=>x.Path)
            .Where(x=>File.Exists(Path.Combine(x,"RimWorld.exe"))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string steamGame=steam.Length==1?steam[0]:"",steamProfile="",exe="";
        bool hasOptions=true;
        foreach(var root in roots){
            var userdata=Path.Combine(root,"userdata");
            uint user=ActiveSteamUser();
            var folder=user==0?SingleSteamUser(userdata):Path.Combine(userdata,user.ToString());
            if(folder==null)continue;
            var config=Path.Combine(folder,"config","localconfig.vdf");
            if(!File.Exists(config)||!File.Exists(Path.Combine(root,"steam.exe")))continue;
            var evidence=DiscoveryFiles.SteamProfileEvidence(config);
            hasOptions=evidence.IsExplicit;
            steamProfile=DiscoveryFiles.LocalDirectory(evidence.Path)??"";
            exe=Path.Combine(root,"steam.exe");break;
        }
        var gog=DiscoveryFiles.GogGames(RegistryStrings(GogKey,"path"),StandardGogDirectories()).Select(x=>x.Path)
            .Where(x=>File.Exists(Path.Combine(x,"RimWorld.exe"))).ToArray();
        var candidates=steam.Concat(gog).Concat(DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed)
            .SelectMany(d=>new[]{@"Games\RimWorld",@"RimWorld",@"SteamLibrary\steamapps\common\RimWorld",@"Games\GOG Galaxy\Games\RimWorld"}
                .Select(p=>Path.Combine(d.RootDirectory.FullName,p))))
            .Select(DiscoveryFiles.LocalDirectory).OfType<string>().Where(x=>File.Exists(Path.Combine(x,"RimWorld.exe")))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var game=File.Exists(Path.Combine(prior,"RimWorld.exe"))?prior:candidates.Length==1?candidates[0]:"";
        var sources=new List<string>();
        foreach(var path in candidates){
            sources.Add(Path.Combine(path,"Mods"));
            sources.Add(Path.GetFullPath(Path.Combine(path,"../../workshop/content/294100")));
        }
        foreach(var root in roots)sources.Add(Path.Combine(root,@"steamapps\workshop\content\294100"));
        foreach(var root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),AppContext.BaseDirectory}){
            try{
                if(DiscoveryFiles.LocalDirectory(root)==null)continue;
                foreach(var dir in Directory.EnumerateDirectories(root).Where(x=>Path.GetFileName(x).StartsWith("RimWorld-Coop",StringComparison.OrdinalIgnoreCase)||
                    Path.GetFileName(x).StartsWith("CoopLab-",StringComparison.OrdinalIgnoreCase)).Take(12)){
                    sources.Add(Path.Combine(dir,"Mods"));sources.Add(Path.Combine(dir,"Payload"));
                }
            }catch(Exception e)when(DiscoveryFiles.Expected(e)){}
        }
        return new(game,steamGame,steamProfile,sources.Select(DiscoveryFiles.LocalDirectory).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),candidates,exe,hasOptions);
    }
}
