using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CoopLab.Core;

internal static partial class Safety
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,100}$",RegexOptions.CultureInvariant)]
    private static partial Regex IdRx();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,100}$",RegexOptions.CultureInvariant)]
    private static partial Regex SegmentRx();
    [GeneratedRegex(@"^[0-9a-fA-F]{64}$",RegexOptions.CultureInvariant)]
    private static partial Regex ShaRx();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase)]
    private static partial Regex Device();
    static readonly HashSet<string> Special = new(StringComparer.Ordinal)
    { "cooplabaudit.packetb.candidate","rwlab.audit.packetf","rwlab.audit.packetf.production","local.rwmt.cbf.dungeonrest","rwmt.multiplayercompatibility" };
    public static readonly string[] RequiredModPins=
    ["brrainz.harmony/1.7/Assemblies/0Harmony.dll",
     "rwmt.multiplayer/1.7/Assemblies/0MultiplayerAPI.dll",
     "rwmt.multiplayer/1.7/Assemblies/MultiplayerLoader.dll",
     "rwmt.multiplayer/1.7/AssembliesCustom/Multiplayer.dll",
     "rwmt.multiplayer/1.7/AssembliesCustom/MultiplayerCommon.dll"];
    public static bool Id(string? x)=>x is not null && IdRx().IsMatch(x);
    public static bool Digest(string? x)=>x is not null && ShaRx().IsMatch(x);
    public static bool Own(string id)=>id.StartsWith("cooplab.",StringComparison.Ordinal) || Special.Contains(id);
    public static bool Segment(string? s)=>s is not null && SegmentRx().IsMatch(s) && !s.EndsWith('.') && !Device().IsMatch(s);
    public static string FullDir(string x)
    {
        if(string.IsNullOrWhiteSpace(x) || !Path.IsPathFullyQualified(x) || x.StartsWith(@"\\",StringComparison.Ordinal))
            throw new UpdateException("Выберите локальную папку.");
        var p=Path.TrimEndingDirectorySeparator(Path.GetFullPath(x));
        if(!Directory.Exists(p) || p==Path.GetPathRoot(p)) throw new UpdateException("Папка не найдена или выбран корень диска.");
        Plain(p);
        return p;
    }
    public static bool Below(string root,string path)=>path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string Inside(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative) || relative.Length>240 || !relative.Split('/').All(Segment))
            throw new UpdateException("Небезопасный путь в выпуске.");
        var p=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!Below(root,p)) throw new UpdateException("Путь находится вне выбранной папки.");
        Plain(p);
        return p;
    }
    public static void Plain(string p)
    {
        for(var next=p;next is not null;next=Path.GetDirectoryName(next))
        {
            FileAttributes attr;
            try { attr=File.GetAttributes(next); }
            catch(FileNotFoundException){continue;}
            catch(DirectoryNotFoundException){continue;}
            if((attr & FileAttributes.ReparsePoint)!=0)
                throw new UpdateException("Ссылки и перенаправленные папки не используются: "+Path.GetFileName(next));
        }
    }
    public static void ValidateRule(FileRule f)
    {
        if(!Id(f.PackageId)||!Own(f.PackageId)||f.RelativePath is null||!f.RelativePath.Split('/').All(Segment)||
            !Digest(f.Sha256)||f.BeforeSha256 is not null&&!Digest(f.BeforeSha256)||f.Bytes<1||f.Bytes>Wire.MaxBlob||!Segment(f.Blob))
            throw new UpdateException("Недопустимый файл в выпуске.");
        if(f.NewDirectory is not null &&
            (!f.PackageId.StartsWith("cooplab.",StringComparison.Ordinal)||!f.NewDirectory.StartsWith("CoopLab-",StringComparison.Ordinal)||
             !Segment(f.NewDirectory)||f.BeforeSha256 is not null))
            throw new UpdateException("Новая папка должна принадлежать CoopLab.");
        if(f.NewDirectory is null && f.BeforeSha256 is null && !f.PackageId.StartsWith("cooplab.",StringComparison.Ordinal))
            throw new UpdateException("Чужой мод не получит новый файл.");
        ValidateFile(f.PackageId,f.RelativePath);
    }
    public static void ValidateFile(string package,string path)
    {
        if(!Id(package)||!Own(package)) throw new UpdateException("Неуправляемый мод.");
        var parts=path.Split('/');
        if(!parts.All(Segment)) throw new UpdateException("Недопустимый файл мода.");
        var name=parts.Last();
        bool binary = (parts is ["Assemblies",_] || parts is ["1.7","Assemblies",_]) &&
            name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
        bool controlledBinary = name.StartsWith("CoopLab.",StringComparison.OrdinalIgnoreCase)||
            (package=="rwlab.audit.packetf"&&name=="AuditPacketF.Compat.dll")||
            (package=="rwlab.audit.packetf.production"&&name=="AuditPacketF.Production.dll")||
            (package=="local.rwmt.cbf.dungeonrest"&&name=="CbfRwmtSleep.dll");
        bool ownXml=package.StartsWith("cooplab.",StringComparison.Ordinal)&&(path=="About/About.xml"||
            path=="LoadFolders.xml"&&package is ("cooplab.phase-rng.diagnostics.r1" or "cooplab.guest.diagnostics.relay.r1")||
            parts.Length>=4&&parts[0]=="Languages"&&parts[1]=="Russian"&&
            parts[2] is "DefInjected" or "Keyed"&&name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase));
        if(!(binary&&controlledBinary)&&!ownXml) throw new UpdateException("Выпуск попытался изменить файл вне списка CoopLab.");
    }
    public static XDocument Xml(string path)
    {
        Plain(path);
        using var io=File.OpenRead(path);
        return Xml(io);
    }
    public static XDocument Xml(Stream stream)
    {
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024});
        return XDocument.Load(reader,LoadOptions.PreserveWhitespace);
    }
    public static bool Running()
    {
        // Fail closed on all RimWorld instances; only query processes and never stop them.
        var processes=Process.GetProcesses();
        try{return processes.Any(x=>x.ProcessName.StartsWith("RimWorld",StringComparison.OrdinalIgnoreCase));}
        finally{foreach(var p in processes)p.Dispose();}
    }
}
