using System.Text;
using System.Text.RegularExpressions;

namespace CoopLab.Core;

public record Recipe(string Name,string Path,string Sha);
public record External(string Folder,string Workshop,Dictionary<string,Recipe> Recipes);
public record Entry(string Name,string Sha,long Length,string? Workshop,Recipe? Recipe);

public sealed class Sources
{
    readonly string[] roots;
    readonly Dictionary<string,string[]> dirs=new();
    public Dictionary<string,string> Missing {get;}=new();
    public Sources(params string[] directories){
        roots=directories.Where(Directory.Exists).Select(Safety.FullDir).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public void Copy(string dest,Entry e)
    {
        string[] fields=e.Name.Split('/',3);
        string folder=fields[1];
        if(Missing.ContainsKey(folder))return;
        if(!Safety.Segment(folder)||!ulong.TryParse(e.Workshop,out _))throw new UpdateException("Неверный источник.");
        if(!dirs.TryGetValue(folder,out var paths)){
            paths=roots.SelectMany(r=>new[]{Path.Combine(r,folder),Path.Combine(r,e.Workshop!)})
                .Where(Directory.Exists).Select(Safety.FullDir).ToArray();
            dirs.Add(folder,paths);
        }
        foreach(string root in paths){
            string input=Path.GetFullPath(Path.Combine(root,fields[2]));
            if(!Safety.Below(root,input))throw new UpdateException("Неверный путь мода.");
            if(File.Exists(input)&&new FileInfo(input).Length==e.Length){
                var data=File.ReadAllBytes(input);
                if(Wire.Sha(data)==e.Sha){Write(dest,data);return;}
            }
            if(e.Recipe is Recipe recipe){
                var origin=Path.GetFullPath(Path.Combine(root,recipe.Path));
                if(!Safety.Below(root,origin)||!File.Exists(origin))continue;
                var bytes=File.ReadAllBytes(origin);
                if(Wire.Sha(bytes)!=recipe.Sha)continue;
                var generated=Transform(bytes,recipe.Name);
                if(Wire.Sha(generated)==e.Sha){Write(dest,generated);return;}
            }
        }
        Missing[folder]=e.Workshop=="0"?$"{e.Name}\t{e.Sha}\tНужна прежняя папка CoopLab":$"{e.Name}\t{e.Sha}\thttps://steamcommunity.com/sharedfiles/filedetails/?id={e.Workshop}";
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
