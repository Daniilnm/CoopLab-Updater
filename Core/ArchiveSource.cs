using System.IO.Compression;

namespace CoopLab.Core;

/// <summary>Read-only sources from one explicitly selected previous mod ZIP.</summary>
internal sealed class ArchiveSource:IDisposable
{
    const long MaxArchive=12L*1024*1024*1024;
    const long MaxFile=512L*1024*1024;
    readonly FileStream file;
    readonly ZipArchive zip;
    readonly Dictionary<string,List<ZipArchiveEntry>> entries=new(StringComparer.OrdinalIgnoreCase);
    internal ArchiveSource(string input)
    {
        var path=DiscoveryFiles.LocalArchive(input)??throw new UpdateException("Выбери локальный ZIP прежней сборки.");
        file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            if(file.Length<=0||file.Length>MaxArchive)throw new UpdateException("Размер ZIP вне допустимого предела.");
            zip=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true);
            try{
                if(zip.Entries.Count>500000)throw new UpdateException("Слишком много файлов в ZIP.");
                long total=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var e in zip.Entries){
                    var n=e.FullName;bool directory=n.EndsWith('/');
                    if(directory)n=n[..^1];
                    // Validate all names incl. unused entries. These names are never written to disk.
                    if(!SafeRelative(n)||!seen.Add(n))throw new UpdateException("Недопустимый или повторяющийся путь в ZIP.");
                    int type=(e.ExternalAttributes>>16)&0xf000;
                    if((e.ExternalAttributes&0x400)!=0||type is not (0 or 0x8000 or 0x4000)||
                        type==0x4000&&!directory||type==0x8000&&directory)
                        throw new UpdateException("ZIP содержит ссылку или специальный файл.");
                    if(e.Length<0||e.Length>MaxFile||e.CompressedLength<0||e.CompressedLength>file.Length||
                       (total+=e.Length)>MaxArchive)throw new UpdateException("Размер содержимого ZIP вне допустимого предела.");
                    if(directory){if(e.Length!=0)throw new UpdateException("Недопустимая папка ZIP.");continue;}
                    var parts=n.Split('/');
                    // Root <mod>/<file>, or an enclosing folder containing Mods/<mod>/<file>.
                    if(parts.Length>=2)Add(n,e);
                    for(int i=0;i<Math.Min(5,parts.Length-2);i++){
                        if(parts[i].Equals("Mods",StringComparison.OrdinalIgnoreCase))Add(string.Join('/',parts.Skip(i+1)),e);
                    }
                }
            }catch{zip.Dispose();throw;}
        }catch{file.Dispose();throw;}
    }
    internal static bool SafeRelative(string relative)
    {
        if(relative.Length is 0 or >680||relative.StartsWith('/')||relative.Contains('\\')||relative.Any(char.IsControl)
            ||relative.IndexOfAny([':', '<', '>', '"', '|', '?', '*'])>=0)return false;
        var parts=relative.Split('/');
        if(parts.Length>64||parts.Any(x=>x.Length is 0 or >255||x.EndsWith('.')||x.EndsWith(' ')))return false;
        foreach(var part in parts){
            var baseName=part.Split('.')[0].ToUpperInvariant();
            if(baseName is "CON" or "PRN" or "AUX" or "NUL"||baseName.Length==4&&
                (baseName.StartsWith("COM",StringComparison.Ordinal)||baseName.StartsWith("LPT",StringComparison.Ordinal))&&baseName[3] is >= '1' and <= '9')return false;
        }
        return true;
    }
    void Add(string key,ZipArchiveEntry e){
        if(!entries.TryGetValue(key,out var list)){list=[];entries.Add(key,list);}
        if(!list.Contains(e))list.Add(e);
    }
    internal IEnumerable<ZipArchiveEntry> Candidates(string folder,string? id,string rel)
    {
        if(!SafeRelative(rel))throw new UpdateException("Неверный путь внешнего файла.");
        if(entries.TryGetValue(folder+"/"+rel,out var named))foreach(var e in named)yield return e;
        if(id!=null&&id!="0"&&id!=folder&&entries.TryGetValue(id+"/"+rel,out var numbered))foreach(var e in numbered)yield return e;
    }
    public void Dispose(){zip.Dispose();file.Dispose();}
}
