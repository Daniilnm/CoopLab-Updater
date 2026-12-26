using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CoopLab.Core;

public static partial class Safety
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,100}$",RegexOptions.CultureInvariant)]
    private static partial Regex IdRx();
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,100}$",RegexOptions.CultureInvariant)]
    private static partial Regex SegmentRx();
    [GeneratedRegex(@"^[0-9a-fA-F]{64}$",RegexOptions.CultureInvariant)]
    private static partial Regex ShaRx();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase)]
    private static partial Regex Device();
    public static bool Id(string? x)=>x is not null && IdRx().IsMatch(x);
    public static bool Digest(string? x)=>x is not null && ShaRx().IsMatch(x);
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
