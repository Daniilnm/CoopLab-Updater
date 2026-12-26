using System.Text;
using System.Text.Json;

namespace CoopLab.Core;

public sealed record DiscoveryHint(string Path,string Source,string? Platform=null,string? GameDirectory=null,bool Authoritative=false);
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

    // A selected file at a fixed local drive root is valid; the root itself remains
    // forbidden as a directory source (we never scan a whole drive).
    static bool ArchiveParent(string? parent)
    {
        if(string.IsNullOrEmpty(parent))return false;
        string? root=Path.GetPathRoot(parent);
        if(root!=null&&string.Equals(Path.TrimEndingDirectorySeparator(parent),Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase)){
            if(parent.StartsWith(@"\\",StringComparison.Ordinal)||parent.StartsWith("//",StringComparison.Ordinal)||
               OperatingSystem.IsWindows()&&new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
            Safety.Plain(parent);return Directory.Exists(parent);
        }
        return LocalDirectory(parent)!=null;
    }

    public static string? LocalArchive(string? input)
    {
        try{
            if(string.IsNullOrWhiteSpace(input)||input.Length>1024||input.Any(char.IsControl)||
               !Path.IsPathFullyQualified(input)||input.StartsWith(@"\\",StringComparison.Ordinal)||
               input.StartsWith("//",StringComparison.Ordinal)||!Path.GetExtension(input).Equals(".zip",StringComparison.OrdinalIgnoreCase))return null;
            string path=Path.GetFullPath(input);
            if(!string.Equals(path,input,StringComparison.OrdinalIgnoreCase)||!ArchiveParent(Path.GetDirectoryName(path)))return null;
            string leaf=Path.GetFileName(path);
            if(!ArchiveSource.SafeRelative(leaf)||leaf.Contains('/'))return null;
            Safety.Plain(path);
            return File.Exists(path)?path:null;
        }catch(Exception e)when(Expected(e)){return null;}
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
