using System.Text;
using System.Text.Json;

namespace CoopLab.Core;

public sealed record DiscoveryHint(string Path,string Source,string? Platform=null,string? GameDirectory=null,bool Authoritative=false);
public sealed record DiscoveryPair(Roots Roots,string Platform,string GameVersion,int ModCount,string GameSource,string ProfileSource,bool Automatic);
public sealed record DiscoveryIssue(string Folder,string Source,string Reason);
public sealed record DiscoveryResult(DiscoveryPair? Selected,IReadOnlyList<DiscoveryPair> Options,IReadOnlyList<DiscoveryIssue> Issues);

// Read-only facts embedded in the signed launcher binary, not a package catalog.
public sealed record FolderReference(string Schema,string GameVersion,EngineStore[] Engines,string[] BeforeOrder,string[] AfterOrder)
{
    public const string Kind="cooplab-folder-discovery-v1";
    public static FolderReference From(Release r)=>new(Kind,r.GameVersion,r.Engines,r.BeforeOrder,r.AfterOrder);
    internal void Validate()
    {
        if(Schema!=Kind||string.IsNullOrWhiteSpace(GameVersion)||GameVersion.Length>40||
            Engines is null||Engines.Length!=2||!Engines.Select(x=>x.Platform).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(["gog","steam"]))
            throw new UpdateException("Неверный эталон автоопределения.");
        string[] names=["Assembly-CSharp.dll","RimWorld.dll","UnityStubs.dll"];
        if(Engines.Any(x=>x.Files is null||!x.Files.Select(f=>f.Name).OrderBy(n=>n,StringComparer.Ordinal).SequenceEqual(names)||
                x.Files.Any(f=>f.Bytes<=0||!Safety.Digest(f.Sha256)))||
            new[]{BeforeOrder,AfterOrder}.Any(x=>x is null||x.Length is 0 or >1000||x.Any(i=>!Safety.Id(i))||x.Distinct(StringComparer.Ordinal).Count()!=x.Length))
            throw new UpdateException("Неверный эталон файлов игры или списка модов.");
    }
}

public static class FolderDiscovery
{
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    const int MaxHints=24;

    public static DiscoveryResult Find(Release release,IEnumerable<DiscoveryHint> gameHints,
        IEnumerable<DiscoveryHint> profileHints,Roots? prior=null)=>Find(FolderReference.From(release),gameHints,profileHints,prior);

    public static DiscoveryResult Find(FolderReference reference,IEnumerable<DiscoveryHint> gameHints,
        IEnumerable<DiscoveryHint> profileHints,Roots? prior=null)
    {
        reference.Validate();
        var issues=new List<DiscoveryIssue>();
        var games=new List<(string folder,string platform,string sources)>();
        var profiles=new List<(string folder,int count,DiscoveryHint[] evidence)>();
        var gameEvidence=AddPrior(gameHints,prior?.GameDirectory).Take(MaxHints+1).ToArray();
        var profileEvidence=AddPrior(profileHints,prior?.ProfileDirectory).Take(MaxHints+1).ToArray();
        bool overflow=gameEvidence.Length>MaxHints||profileEvidence.Length>MaxHints;
        if(overflow)issues.Add(new("","Автоопределение","Слишком много расположений для автоматического выбора."));
        var scopes=profileEvidence.Where(x=>x.Authoritative).Select(x=>x with
        {
            Path=DiscoveryFiles.LocalDirectory(x.Path)??"",
            GameDirectory=x.GameDirectory==null?null:DiscoveryFiles.LocalDirectory(x.GameDirectory)??""
        }).ToArray();
        foreach(var group in Group(gameEvidence,issues))
        {
            try
            {
                string platform=Engine.DiscoveryPlatform(reference,group.Key);
                var matched=group.Where(x=>x.Platform==null||x.Platform==platform).ToArray();
                if(matched.Length==0) throw new UpdateException("Файлы игры не соответствуют указанному магазину.");
                games.Add((group.Key,platform,Sources(matched)));
            }
            catch(Exception e) when (DiscoveryFiles.Expected(e))
            {
                issues.Add(new(group.Key,Sources(group),e is UpdateException?e.Message:"Не удалось прочитать папку игры."));
            }
        }
        foreach(var group in Group(profileEvidence,issues))
        {
            try
            {
                var config=Safety.Inside(group.Key,"Config/ModsConfig.xml");
                if(!File.Exists(config))throw new UpdateException("Нет Config/ModsConfig.xml.");
                if(new FileInfo(config).Length>4*1024*1024)throw new UpdateException("Слишком большой ModsConfig.xml.");
                var order=Engine.DiscoveryLoadOrder(Safety.Xml(config));
                if(!order.SequenceEqual(reference.BeforeOrder,StringComparer.Ordinal)&&
                   !order.SequenceEqual(reference.AfterOrder,StringComparer.Ordinal))
                    throw new UpdateException("Список или порядок модов отличается от сборки ("+order.Length+" модов).");
                profiles.Add((group.Key,order.Length,group.ToArray()));
            }
            catch(Exception e) when(DiscoveryFiles.Expected(e))
            {
                issues.Add(new(group.Key,Sources(group),e is UpdateException?e.Message:"Не удалось прочитать ModsConfig.xml."));
            }
        }
        bool Scope(DiscoveryHint x,string platform,string path)=>(x.Platform is null||x.Platform==platform)&&
            (x.GameDirectory is null||Paths.Equals(x.GameDirectory,path));
        var pairs=(from g in games from p in profiles
            let evidence=p.evidence.Where(x=>Scope(x,g.platform,g.folder)).ToArray()
            where evidence.Length>0&&!Paths.Equals(g.folder,p.folder)&&!Safety.Below(g.folder,p.folder)&&!Safety.Below(p.folder,g.folder)
            let explicitPaths=scopes.Where(x=>Scope(x,g.platform,g.folder)).Select(x=>x.Path).Distinct(Paths).ToArray()
            let auto=explicitPaths.Length==0||explicitPaths.Length==1&&Paths.Equals(explicitPaths[0],p.folder)
            select new DiscoveryPair(new(g.folder,p.folder),g.platform,reference.GameVersion,p.count,g.sources,Sources(evidence),auto))
            .OrderBy(x=>x.Platform,StringComparer.Ordinal)
            .ThenBy(x=>x.Roots.GameDirectory,Paths).ThenBy(x=>x.Roots.ProfileDirectory,Paths).ToArray();
        if(pairs.Any(x=>!x.Automatic)&&!pairs.Any(x=>x.Automatic))
            issues.Insert(0,new("","Параметры запуска","В параметрах игры указан другой профиль. Проверь выбор вручную."));
        // Never replace a non-empty existing choice automatically, including an invalid/stale one.
        string? gp=DiscoveryFiles.LocalDirectory(prior?.GameDirectory),pp=DiscoveryFiles.LocalDirectory(prior?.ProfileDirectory);
        var eligible=pairs.Where(x=>x.Automatic&&(string.IsNullOrWhiteSpace(prior?.GameDirectory)||Paths.Equals(gp,x.Roots.GameDirectory))&&
            (string.IsNullOrWhiteSpace(prior?.ProfileDirectory)||Paths.Equals(pp,x.Roots.ProfileDirectory))).ToArray();
        return new(eligible.Length==1&&!overflow?eligible[0]:null,pairs,issues);
    }

    static IEnumerable<DiscoveryHint> AddPrior(IEnumerable<DiscoveryHint> hints,string? path)
    {
        if(!string.IsNullOrWhiteSpace(path))yield return new(path,"Сохранённый выбор");
        foreach(var item in hints)yield return item;
    }

    static IEnumerable<IGrouping<string,DiscoveryHint>> Group(IEnumerable<DiscoveryHint> hints,List<DiscoveryIssue> issues)
    {
        var limited=new List<DiscoveryHint>();
        foreach(var hint in hints.Take(MaxHints))
        {
            if(DiscoveryFiles.LocalDirectory(hint.Path) is string path)limited.Add(hint with {Path=path,GameDirectory=hint.GameDirectory==null?null:DiscoveryFiles.LocalDirectory(hint.GameDirectory)??""});
            else if(hint.Source=="Сохранённый выбор"||hint.GameDirectory!=null||hint.Platform!=null)
                issues.Add(new(hint.Path,hint.Source,"Папка не существует, не локальная или содержит ссылку."));
        }
        return limited.GroupBy(x=>x.Path,Paths);
    }

    static string Sources(IEnumerable<DiscoveryHint> hints)=>
        string.Join(" · ",hints.Select(x=>x.Source).Distinct(StringComparer.Ordinal).Take(3));
}

public static class DiscoveryFiles
{
    public const string SteamId="294100";
    public const string GogId="1094900565";

    internal static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or NotSupportedException or ArgumentException or
        UpdateException or FormatException or JsonException or System.Xml.XmlException;

    // Reject noncanonical, network, device and alternate-stream paths before touching the filesystem.
    public static string? LocalDirectory(string? input)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(input)||input.Length>1024||input.Any(char.IsControl)||
                input.StartsWith(@"\\",StringComparison.Ordinal)||input.StartsWith("//",StringComparison.Ordinal)||
                !Path.IsPathFullyQualified(input))return null;
            var raw=Path.TrimEndingDirectorySeparator(input.Replace(Path.AltDirectorySeparatorChar,Path.DirectorySeparatorChar));
            var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            var root=Path.GetPathRoot(path)!;
            if(!string.Equals(raw,path,StringComparison.OrdinalIgnoreCase)||
                path.AsSpan(root.Length).Contains(':')||path.AsSpan(root.Length).Contains('?')||path.AsSpan(root.Length).Contains('*'))
                return null;
            if(OperatingSystem.IsWindows()&&(new DriveInfo(root).DriveType!=DriveType.Fixed||
                path[root.Length..].Split(Path.DirectorySeparatorChar).Any(x=>x.EndsWith(' ')||x.EndsWith('.'))))return null;
            return Safety.FullDir(path);
        }
        catch(Exception ex) when(Expected(ex)){return null;}
    }

    internal static string ReadBounded(string path,int bytes)
    {
        Safety.Plain(path);
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file.Length>bytes)throw new FormatException("Metadata exceeds size limit.");
        var payload=new byte[(int)file.Length];
        file.ReadExactly(payload.AsSpan());
        if(file.ReadByte()!=-1)throw new FormatException("Metadata changed while read.");
        return Encoding.UTF8.GetString(payload).TrimStart('\uFEFF');
    }

    public static IEnumerable<DiscoveryHint> SteamGames(IEnumerable<string> steamRoots)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var root in steamRoots.Take(6).Select(LocalDirectory).OfType<string>())
        {
            var lib=TryVdf(Path.Combine(root,"steamapps","libraryfolders.vdf"))?.Child("libraryfolders");
            IEnumerable<string> libraries=lib?.Entries.Where(x=>x.Key.All(char.IsAsciiDigit))
                .Select(x=>x.Value.Text??x.Value.Get("path")).OfType<string>().Take(18)??[];
            foreach(var path in libraries.Prepend(root).Select(LocalDirectory).OfType<string>())
            {
                if(!seen.Add(path)||seen.Count>24)continue;
                var file=Path.Combine(path,"steamapps","appmanifest_"+SteamId+".acf");
                var app=TryVdf(file)?.Child("AppState"); var leaf=app?.Get("installdir");
                if(app?.Get("appid")==SteamId&&Safety.Segment(leaf)&&leaf is not "." and not "..")
                    yield return new(Path.Combine(path,"steamapps","common",leaf!),"Steam · манифест приложения","steam");
            }
        }
    }

    public static IEnumerable<DiscoveryHint> GogGames(IEnumerable<string> registryPaths,IEnumerable<string> knownPaths)
    {
        foreach(var path in registryPaths.Take(6))
            yield return new(path,"GOG · реестр","gog");
        foreach(var path in knownPaths.Take(18).Select(LocalDirectory).OfType<string>())
        {
            bool correct=false;
            try
            {
                var info=Path.Combine(path,"goggame-"+GogId+".info");
                using var j=JsonDocument.Parse(ReadBounded(info,128*1024));
                if(j.RootElement.ValueKind==JsonValueKind.Object&&j.RootElement.TryGetProperty("gameId",out var id))
                    correct=(id.ValueKind is JsonValueKind.Number or JsonValueKind.String)&&id.ToString()==GogId;
            }
            catch(Exception e) when(Expected(e)){ }
            if(correct)yield return new(path,"GOG · манифест игры","gog");
        }
    }

    public sealed record LaunchProfile(bool IsExplicit,string? Path);

    public static LaunchProfile SteamProfileEvidence(string config)=>
        ParseLaunchProfile(TryVdf(config)?.Child("UserLocalConfigStore")?.Child("Software")?.Child("Valve")?
            .Child("Steam")?.Child("apps")?.Child(SteamId)?.Get("LaunchOptions"));

    public static string? SteamProfile(string config)=>SteamProfileEvidence(config).Path;
    public static string? SaveDataFolder(string? command)=>ParseLaunchProfile(command).Path;

    public static LaunchProfile ParseLaunchProfile(string? command)
    {
        if(string.IsNullOrWhiteSpace(command))return new(false,null);
        const string opt="-savedatafolder";
        // When direct RimWorld options are malformed, don't accidentally treat an explicit profile
        // as if the user requested the default profile.
        LaunchProfile Malformed()=>new(System.Text.RegularExpressions.Regex.IsMatch(command,
            @"(?:^|[\s""])-savedatafolder(?=[=\s""]|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase|
            System.Text.RegularExpressions.RegexOptions.CultureInvariant),null);
        if(command.Length>8192||command.Any(c=>c=='\0'||c=='\r'||c=='\n'))return Malformed();
        var args=TokenizeCommand(command);
        if(args==null)return Malformed();
        bool present=false;string? path=null;
        foreach(var (arg,index) in args.Select((x,i)=>(x,i)))
        {
            string? found;
            if(arg.Equals(opt,StringComparison.OrdinalIgnoreCase))found=index+1<args.Count?args[index+1]:"";
            else if(arg.StartsWith(opt+"=",StringComparison.OrdinalIgnoreCase))found=arg[(opt.Length+1)..];
            else continue;
            if(present||string.IsNullOrWhiteSpace(found))return new(true,null);
            present=true;path=found;
        }
        return new(present,path);
    }


    static List<string>? TokenizeCommand(string command)
    {
        var args=new List<string>();var token=new StringBuilder();bool quoted=false,started=false;
        for(int i=0;i<command.Length;)
        {
            char c=command[i];
            if(char.IsWhiteSpace(c)&&!quoted)
            {
                if(started){args.Add(token.ToString());token.Clear();started=false;}
                i++;continue;
            }
            started=true;
            if(c=='\\')
            {
                int start=i++;while(i<command.Length&&command[i]=='\\')i++;
                int n=i-start;
                if(i<command.Length&&command[i]=='"')
                {
                    token.Append('\\',n/2);
                    if(n%2==1)token.Append('"');else quoted=!quoted;
                    i++;
                }
                else token.Append('\\',n);
            }
            else if(c=='"'){quoted=!quoted;i++;}
            else{token.Append(c);i++;}
        }
        if(quoted)return null;
        if(started)args.Add(token.ToString());return args;
    }

    static VdfNode? TryVdf(string file)
    {
        try{return new VdfParser(ReadBounded(file,4*1024*1024)).Parse();}
        catch(Exception e) when(Expected(e)){return null;}
    }

    sealed class VdfNode
    {
        public string? Text;
        // Ambiguous duplicate metadata values are not accepted as a known location.
        public readonly List<KeyValuePair<string,VdfNode>> Entries=[];
        public VdfNode? Child(string name)
        {
            var result=Entries.Where(x=>string.Equals(x.Key,name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return result.Length==1?result[0].Value:null;
        }
        public string? Get(string name)=>Child(name)?.Text;
    }

    sealed class VdfParser(string input)
    {
        int position,tokens;
        string? Next()
        {
            while(position<input.Length)
            {
                if(char.IsWhiteSpace(input[position])){position++;continue;}
                if(position+1<input.Length&&input[position]=='/'&&input[position+1]=='/')
                {while(position<input.Length&&input[position]!='\n')position++;continue;}
                break;
            }
            if(position==input.Length)return null;
            if(++tokens>150000)throw new FormatException();
            char c=input[position++];
            if(c is '{' or '}')return c.ToString();
            if(c!='"')throw new FormatException();
            var value=new StringBuilder();
            while(position<input.Length)
            {
                c=input[position++];
                if(c=='"')return "\0"+value;
                if(c=='\\'&&position<input.Length&&input[position] is '\\' or '"')c=input[position++];
                value.Append(c);
                if(value.Length>65536)throw new FormatException();
            }
            throw new FormatException();
        }
        VdfNode Block(int depth)
        {
            if(depth>32)throw new FormatException();
            var node=new VdfNode();
            while(true)
            {
                var name=Next();
                if(name==null&&depth==0||name=="}"&&depth>0)return node;
                if(name is null||!name.StartsWith('\0'))throw new FormatException();
                var value=Next();
                if(value=="{")node.Entries.Add(new(name[1..],Block(depth+1)));
                else if(value!=null&&value.StartsWith('\0'))node.Entries.Add(new(name[1..],new(){Text=value[1..]}));
                else throw new FormatException();
            }
        }
        public VdfNode Parse()=>Block(0);
    }
}