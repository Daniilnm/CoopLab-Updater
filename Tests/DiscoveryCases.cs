using CoopLab.Core;

static class DiscoveryCases
{
    static Task Done(Action a){a();return Task.CompletedTask;}
    static void Check(bool found){if(!found)throw new Exception("Folder discovery assertion failed.");}
    static DiscoveryHint H(string path,string source="fixture",string? platform=null,string? game=null)=>new(path,source,platform,game);
    static string V(string path)=>"\""+path.Replace("\\","\\\\").Replace("\"","\\\"")+"\"";
    static string Write(string path,string data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,data);return path;
    }
    public static IEnumerable<(string, Func<Task>)> Create(string b)
    {
        yield return ("Discovery: Steam on custom library, escaped Unicode and whitespace", ()=>Done(()=>{
            using var f=new Fixture(b,"steam");
            var root=Path.Combine(b,"Steam fixture"); var library=Path.Combine(b,"Второй диск, игра Steam");
            var appPath=Path.Combine(library,"steamapps","appmanifest_294100.acf");
            var vdf=Write(Path.Combine(root,"steamapps","libraryfolders.vdf"),
                "\"libraryfolders\" { \"0\" { \"path\" "+V(root)+" } \"1\" { \"path\" "+V(library)+" \"apps\" { \"294100\" \"3\" } } }");
            Write(appPath,"\"AppState\" {\"appid\" \"294100\" \"installdir\" \"RimWorld\"}");
            var found=DiscoveryFiles.SteamGames([root]).ToArray();
            Check(found.Length==1&&found[0].Path==Path.Combine(library,"steamapps","common","RimWorld")&&found[0].Platform=="steam");
            Write(appPath,"\"AppState\" {\"appid\" \"294100\" \"installdir\" \"..\"}");
            Check(!DiscoveryFiles.SteamGames([root]).Any());
            Write(vdf,"\"libraryfolders\" { \"1\" { \"path\" "+V(library));
            Check(!DiscoveryFiles.SteamGames([root]).Any());
        }));
        yield return ("Discovery: only RimWorld launch options, spaces, quotes, Cyrillic and duplicate refusal",()=>Done(()=>{
            var profile=Path.Combine(b,"Настройки игрока (тест)");
            var option="-batchmode -savedatafolder=\""+profile+"\"";
            var cfg=Write(Path.Combine(b,"steam", "localconfig.vdf"),
              "\"UserLocalConfigStore\" { \"Software\" { \"Valve\" { \"Steam\" { \"apps\" { \"111\" { \"LaunchOptions\" \"-savedatafolder=C:\\\\Other\" } \"294100\" { \"LaunchOptions\" "+V(option)+" } } } } } }");
            Check(DiscoveryFiles.SteamProfile(cfg)==profile);
            Check(DiscoveryFiles.SaveDataFolder("\"game x.exe\" -savedatafolder \""+profile+"\"")==profile);
            Check(DiscoveryFiles.SaveDataFolder(option+" -savedatafolder=C:\evil")==null);
            Check(DiscoveryFiles.ParseLaunchProfile(option+" -savedatafolder=C:\\evil")==new DiscoveryFiles.LaunchProfile(true,null));
            Check(DiscoveryFiles.ParseLaunchProfile("-savedatafolder=\"unterminated")==new DiscoveryFiles.LaunchProfile(true,null));
            Check(DiscoveryFiles.ParseLaunchProfile("-notsavedatafolder=other")==new DiscoveryFiles.LaunchProfile(false,null));
            Check(DiscoveryFiles.SaveDataFolder("-savedatafolder=\"unterminated")==null);
            Check(DiscoveryFiles.SaveDataFolder("-notsavedatafolder=\""+profile+"\"")==null);
        }));
        yield return ("Discovery: Steam/GOG exact pins; missing, same-size wrong hash, and no GOG registry",()=>Done(()=>{
            using var f=new Fixture(b,"gog");
            var g=f.Profile.GameDirectory;var p=f.Profile.ProfileDirectory;
            Check(!DiscoveryFiles.GogGames([],[]).Any());
            var gogs=DiscoveryFiles.GogGames([g],[]).ToArray();
            Check(gogs.Length==1&&gogs[0].Platform=="gog");
            var selected=FolderDiscovery.Find(f.Pack,gogs,[H(p)]).Selected;
            Check(selected?.Platform=="gog"&&selected.Roots==f.Profile);
            Check(FolderDiscovery.Find(f.Pack,[H(g,platform:"steam")],[H(p)]).Selected==null);
            Write(Path.Combine(g,"goggame-1094900565.info"),"{\"gameId\":\"1094900565\"}");
            Check(DiscoveryFiles.GogGames([],[g]).Single().Path==g);
            var pin=Path.Combine(g,"RimWorld.dll");
            File.WriteAllBytes(pin,Enumerable.Repeat((byte)42,(int)new FileInfo(pin).Length).ToArray());
            Check(FolderDiscovery.Find(f.Pack,gogs,[H(p)]).Selected==null);
            File.Delete(pin);
            Check(FolderDiscovery.Find(f.Pack,gogs,[H(p)]).Selected==null);
        }));
        yield return ("Discovery: ambiguous pairs, stable saved selection, no silent replacement or game changes",()=>Done(()=>{
            using var a=new Fixture(b,"steam");using var g=new Fixture(b,"gog");
            var gg=new[]{H(a.Profile.GameDirectory,platform:"steam"),H(g.Profile.GameDirectory,platform:"gog")};
            var ps=new[]{H(a.Profile.ProfileDirectory),H(g.Profile.ProfileDirectory)};
            var ambiguous=FolderDiscovery.Find(a.Pack,gg,ps);
            Check(ambiguous.Selected==null&&ambiguous.Options.Count==4);
            var prefer=FolderDiscovery.Find(a.Pack,gg,ps,a.Profile);
            Check(prefer.Selected?.Roots==a.Profile&&prefer.Options.Count==4);
            var missing=new Roots(Path.Combine(b,"NO_SUCH_GAME"),"");
            Check(FolderDiscovery.Find(a.Pack,gg,ps,missing).Selected==null);
            var unique=FolderDiscovery.Find(a.Pack,[gg[0],gg[0]],[ps[0],ps[0]]);
            Check(unique.Selected?.Roots==a.Profile&&unique.Options.Count==1);
            var related=FolderDiscovery.Find(a.Pack,gg,[H(g.Profile.ProfileDirectory,game:g.Profile.GameDirectory)]);
            Check(related.Selected?.Roots==g.Profile);
            Check(File.ReadAllText(a.Save)=="KEEP"&&File.ReadAllText(a.Private)=="KEEP");
        }));
        yield return ("Discovery: invalid explicit game profile cannot silently fall back to Config in LocalLow",()=>Done(()=>{
            using var f=new Fixture(b,"steam");
            var g=f.Profile.GameDirectory;var p=f.Profile.ProfileDirectory;
            var missing=Path.Combine(b,"Missing active Steam profile");
            var explicitProfile=new DiscoveryHint(missing,"Steam launch options","steam",null,true);
            var result=FolderDiscovery.Find(f.Pack,[H(g,platform:"steam")],[H(p),explicitProfile]);
            Check(result.Selected==null&&result.Options.Count==1&&!result.Options[0].Automatic&&result.Issues.Count>0);
            var legit=new DiscoveryHint(p,"Steam options","steam",null,true);
            var conflict=FolderDiscovery.Find(f.Pack,[H(g,platform:"steam")],[H(p),legit,explicitProfile]);
            Check(conflict.Selected==null&&conflict.Options.Count==1&&!conflict.Options[0].Automatic);
            Check(FolderDiscovery.Find(f.Pack,[H(g,platform:"steam")],[H(p),legit]).Selected?.Roots==f.Profile);
        }));
        yield return ("Discovery: path traversal, network and symlink rejection, missing profile, order mismatch",()=>Done(()=>{
            using var f=new Fixture(b,"steam");
            var g=f.Profile.GameDirectory;var p=f.Profile.ProfileDirectory;
            foreach(var bad in new [] { Path.Combine(g,"..",Path.GetFileName(g)),@"\\invalid.invalid\not-real","relative",Path.Combine(g,"not-here") })
                Check(FolderDiscovery.Find(f.Pack,[H(bad)],[H(p)]).Selected==null);
            var link=Path.Combine(b,"fixture symlink");
            try{Directory.CreateSymbolicLink(link,p);}
            catch(IOException) when(OperatingSystem.IsWindows()){ }
            catch(UnauthorizedAccessException) when(OperatingSystem.IsWindows()){ }
            if(Directory.Exists(link)){Check(FolderDiscovery.Find(f.Pack,[H(g)],[H(link)]).Selected==null);Console.WriteLine("INFO: Windows symlink fixture exercised.");} else Console.WriteLine("INFO: Windows symlink creation unavailable in fixture.");
            Check(FolderDiscovery.Find(f.Pack,[H(g)],[H(p+"missing")]).Selected==null);
            File.WriteAllText(f.Config,"<ModsConfigData><activeMods><li>other</li></activeMods></ModsConfigData>");
            Check(FolderDiscovery.Find(f.Pack,[H(g)],[H(p)]).Selected==null);
        }));
    }
}