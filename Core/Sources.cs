using System.Text;
using System.Text.RegularExpressions;

namespace CoopLab.Core;

public record Recipe(string Name,string Path,string Sha);
public record External(string Folder,string Workshop,Dictionary<string,Recipe> Recipes);
public record Entry(string Name,string Sha,long Length,string? Workshop,Recipe? Recipe);

public sealed class Sources:IDisposable
{
    readonly string[] roots;
    readonly ArchiveSource? archive;
    readonly Dictionary<string,string[]> dirs=new();
    public Dictionary<string,string> Missing {get;}=new();
    readonly HashSet<string> externalFolders=new(StringComparer.OrdinalIgnoreCase);
    public int ExternalFolders=>externalFolders.Count;
    public int MatchedFolders=>externalFolders.Count-Missing.Count;
    public int MatchedFiles {get;private set;}
    public long MatchedBytes {get;private set;}
    public Sources(string[] directories,string? archivePath=null){
        roots=directories.Where(Directory.Exists).Select(Safety.FullDir).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(archivePath!=null)archive=new ArchiveSource(archivePath);
    }
    public void Dispose()=>archive?.Dispose();
    const long MaxFile=512L*1024*1024;
    const long MaxRecipe=32L*1024*1024;
    public void Probe(Entry e,CancellationToken cancel){
        var fields=e.Name.Split('/',3);
        if(fields.Length!=3)throw new UpdateException("Неверный внешний файл.");
        externalFolders.Add(fields[1]);
        if(Resolve(e,false,cancel)!=null){MatchedFiles++;MatchedBytes+=e.Length;}
    }
    public void Copy(string dest,Entry e,CancellationToken cancel){var data=Resolve(e,true,cancel);if(data!=null)Write(dest,data);}
    byte[]? Resolve(Entry e,bool copy,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string[] fields=e.Name.Split('/',3);
        if(fields.Length!=3||fields[0]!="Mods"||e.Length<0||e.Length>MaxFile||!Safety.Digest(e.Sha))throw new UpdateException("Неверный внешний файл.");
        string folder=fields[1];
        if(Missing.ContainsKey(folder))return null;
        if(!Safety.Segment(folder)||!ulong.TryParse(e.Workshop,out _))throw new UpdateException("Неверный источник.");
        if(!dirs.TryGetValue(folder,out var paths)){
            paths=roots.SelectMany(r=>new[]{Path.Combine(r,folder),e.Workshop=="0"?Path.Combine(r,folder):Path.Combine(r,e.Workshop!)})
                .Where(Directory.Exists).Select(Safety.FullDir).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            dirs.Add(folder,paths);
        }
        string reason=paths.Length==0?"Папка не найдена":"Файл отсутствует";
        foreach(string root in paths){
            string input=Path.GetFullPath(Path.Combine(root,fields[2]));
            if(!Safety.Below(root,input))throw new UpdateException("Неверный путь мода.");
            Safety.Plain(input);
            if(File.Exists(input)){
                reason="Размер или SHA-256 не совпадает";
                using var f=File.OpenRead(input);
                if(f.Length==e.Length){
                    if(!copy&&Wire.HashEquals(HashExact(f,e.Length,cancel),e.Sha))return [];
                    if(copy){var data=ReadExact(f,e.Length,cancel);if(Wire.HashEquals(Wire.Sha(data),e.Sha))return data;}
                }
            }
            if(e.Recipe is Recipe recipe){
                var origin=Path.GetFullPath(Path.Combine(root,recipe.Path));
                if(!Safety.Below(root,origin)||!Safety.Digest(recipe.Sha))throw new UpdateException("Неверный исходный файл преобразования.");
                Safety.Plain(origin);
                if(!File.Exists(origin))continue;
                using var f=File.OpenRead(origin);
                if(f.Length>MaxRecipe)continue;
                var bytes=ReadExact(f,f.Length,cancel);
                if(!Wire.HashEquals(Wire.Sha(bytes),recipe.Sha))continue;
                var generated=Transform(bytes,recipe.Name);
                if(generated.LongLength==e.Length&&Wire.HashEquals(Wire.Sha(generated),e.Sha))return copy?generated:[];
            }
        }
        if(archive!=null){
            foreach(var item in archive.Candidates(folder,e.Workshop,fields[2])){
                reason="Размер или SHA-256 не совпадает (ZIP)";
                if(item.Length!=e.Length)continue;
                using var f=item.Open();
                if(!copy&&Wire.HashEquals(HashExact(f,e.Length,cancel),e.Sha))return [];
                if(copy){var data=ReadExact(f,e.Length,cancel);if(Wire.HashEquals(Wire.Sha(data),e.Sha))return data;}
            }
            if(e.Recipe is Recipe recipe){
                if(!Safety.Digest(recipe.Sha))throw new UpdateException("Неверный исходный файл преобразования.");
                foreach(var item in archive.Candidates(folder,e.Workshop,recipe.Path)){
                    if(item.Length>MaxRecipe)continue;
                    using var f=item.Open();var bytes=ReadExact(f,item.Length,cancel);
                    if(!Wire.HashEquals(Wire.Sha(bytes),recipe.Sha))continue;
                    var generated=Transform(bytes,recipe.Name);
                    if(generated.LongLength==e.Length&&Wire.HashEquals(Wire.Sha(generated),e.Sha))return copy?generated:[];
                }
            }
        }
        string source=e.Workshop=="0"?"Нужна прежняя локальная папка CoopLab":$"https://steamcommunity.com/sharedfiles/filedetails/?id={e.Workshop}";
        Missing[folder]=$"{e.Name}\t{e.Sha}\t{source}\t{reason}";
        return null;
    }
    static string? HashExact(Stream stream,long length,CancellationToken cancel){
        if(length<0||length>MaxFile)throw new UpdateException("Слишком большой внешний файл.");
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer=new byte[65536];long remaining=length;
        while(remaining>0){
            cancel.ThrowIfCancellationRequested();int read=stream.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
            if(read<=0)return null;hash.AppendData(buffer,0,read);remaining-=read;
        }
        cancel.ThrowIfCancellationRequested();
        return stream.ReadByte()==-1?Convert.ToHexString(hash.GetHashAndReset()):null;
    }
    static byte[] ReadExact(Stream stream,long length,CancellationToken cancel){
        if(length<0||length>MaxFile)throw new UpdateException("Слишком большой внешний файл.");
        var data=new byte[checked((int)length)];int offset=0;
        while(offset<data.Length){
            cancel.ThrowIfCancellationRequested();int n=stream.Read(data,offset,Math.Min(65536,data.Length-offset));
            if(n<=0)throw new UpdateException("Исходный файл изменился во время проверки.");offset+=n;
        }
        cancel.ThrowIfCancellationRequested();
        if(stream.ReadByte()!=-1)throw new UpdateException("Исходный файл изменился во время проверки.");
        return data;
    }
    static void Write(string path,byte[] bytes){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var s=new FileStream(path,FileMode.CreateNew);
        s.Write(bytes);
    }
    static byte[] Transform(byte[] data,string rule){
        var s=Encoding.UTF8.GetString(data);
        const string bom="\uFEFF";
        switch(rule){
            case "lts":s=Regex.Replace(s.TrimStart('\uFEFF'),@"(<DoBillsHaulLTSFireplace\.label>[\s\S]*)",m=>Regex.Replace(m.Value,@"DoBillsCookLTSFireplace\.(verb|gerund)","DoBillsHaulLTSFireplace.$1"));break;
            case "factory":s=Regex.Replace(s,@"(<VFEFactory_AutocycleWhenGrown>[^\r\n]*?)</VFEFactory_AutocycleWhenGrownDesc>","$1</VFEFactory_AutocycleWhenGrown>");break;
            case "deathrattle":s=Regex.Replace(s,@"1\.6\\ModCompatibility\\(EPOEForked|Biotech)","1.6/ModCompatibility/$1");break;
            case "stairs":
                s=bom+string.Join("\r\n",s.TrimStart('\uFEFF').Replace("encoding=\"utf-8\" ?>","encoding=\"utf-8\"?>").Split("\r\n").Where(x=>!string.IsNullOrWhiteSpace(x)));
                const string target="      <WoodLog>1</WoodLog>\r\n    </costList>";
                int at=s.IndexOf(target+"\r\n    <costStuffCount>1</costStuffCount>",StringComparison.Ordinal);
                if(at<0)return [];
                s=s.Remove(at+target.Length,"\r\n    <costStuffCount>1</costStuffCount>".Length);break;
            case "soa":
                var matches=Regex.Matches(s,"(?m)^  <Operation Class=\"PatchOperationAdd\" MayRequire=\"vanillaexpanded\\.vfepropsanddecor\">\\r\\n([\\s\\S]*?)^  </Operation>");
                if(matches.Count!=6)return [];
                List<string> lines=["<?xml version=\"1.0\" encoding=\"utf-8\"?>","<Patch>","  <Operation Class=\"PatchOperationFindMod\">","    <mods>","      <li>Vanilla Furniture Expanded - Props and Decor</li>","    </mods>","    <match Class=\"PatchOperationSequence\">","      <operations>"];
                foreach(Match m in matches){
                    lines.Add("        <li Class=\"PatchOperationAdd\">");
                    lines.AddRange(m.Groups[1].Value.TrimEnd().Split("\r\n").Select(x=>"      "+x));
                    lines.Add("        </li>");
                }
                lines.AddRange(["      </operations>","    </match>","  </Operation>","</Patch>"]);
                s=bom+string.Join("\r\n",lines);break;
            case "vf-log":s=s.Replace("<update>true</update>","<update>false</update>");break;
            case "vf-label":s=s.Replace("<VF_JobLimitations>Max Workers per Job</VF_JobLimitations>","<VF_JobLimitations>Vehicle Jobs</VF_JobLimitations>");break;
            case "cea-load":s=Regex.Replace(s,@"(?s)</v1\.6>[\r\n]+\t<v1\.7>.*?</v1\.7>\t\t","</v1.6>\t");break;
            case "cea-about":s=Regex.Replace(s.Replace("17.2.2.0","16.2.1.2"),@"(?m)^\t\t<li>1\.7</li>\t\t\r?\n","");break;
            case "cea-winchester":s=s.Replace("<recoilAmount>2.24</recoilAmount>","<recoilAmount>2.36</recoilAmount>");break;
            case "cea-gatling":s=s.Replace("<recoilAmount>0.65</recoilAmount>","<recoilAmount>0.6</recoilAmount>");break;
            default:return [];
        }
        return Encoding.UTF8.GetBytes(s);
    }
}
