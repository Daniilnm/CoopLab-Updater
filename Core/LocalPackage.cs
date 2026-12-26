using System.IO.Compression;
namespace CoopLab.Core;

public sealed class LocalPackage : IDisposable
{
    readonly FileStream io;
    readonly ZipArchive zip;
    readonly Dictionary<string,ZipArchiveEntry> entries;
    public Release Release {get;}
    public LocalPackage(string file,string key,string channel)
    {
        Safety.Plain(file);
        io=File.OpenRead(file);
        ZipArchive? archive=null;
        try
        {
            if(io.Length>Wire.MaxBytes+Wire.MaxManifest+65536)throw new UpdateException("Архив слишком большой.");
            archive=new ZipArchive(io,ZipArchiveMode.Read,false);
            if(archive.Entries.Count is 0 or >251)throw new UpdateException("В архиве неверный набор файлов.");
            entries=new(StringComparer.Ordinal);
            foreach(var e in archive.Entries)
            {
                if(!e.FullName.Split('/').All(Safety.Segment)||!entries.TryAdd(e.FullName,e))
                    throw new UpdateException("В архиве есть недопустимые или повторяющиеся имена.");
            }
            Release=Wire.Verify(Read("channel.json",Wire.MaxManifest),key);
            if(Release.Channel!=channel||Release.Version<1||Release.Files is null||Release.Files.Length is 0 or >250)
                throw new UpdateException("Архив не относится к выбранному каналу.");
            var expected=Release.Files.Where(f=>!Wire.HashEquals(f.BeforeSha256,f.Sha256))
                .Select(x=>Name(x)).ToHashSet(StringComparer.Ordinal);
            expected.Add("channel.json");
            if(!expected.SetEquals(entries.Keys))throw new UpdateException("Архив не совпадает с подписанным списком.");
            zip=archive;
        }
        catch{archive?.Dispose();io.Dispose();throw;}
    }
    string Name(FileRule f)
    {
        if(!Safety.Segment(f.Blob))throw new UpdateException("Недопустимый файл в каталоге.");
        return $"pack-v{Release.Version}/{f.Blob}";
    }
    byte[] Read(string name,int max)
    {
        if(!entries.TryGetValue(name,out var e)||e.Length<1||e.Length>max)throw new UpdateException("Файл отсутствует или превышает размер в подписанном каталоге.");
        using var s=e.Open();using var outp=new MemoryStream((int)e.Length);
        Span<byte> data=stackalloc byte[8192];
        while(true){int n=s.Read(data);if(n==0)break;if(outp.Length+n>max)throw new UpdateException("Файл больше заявленного размера.");outp.Write(data[..n]);}
        return outp.ToArray();
    }
    public Task<byte[]> BlobAsync(FileRule f,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(f.Bytes is <1 or >Wire.MaxBlob||Wire.HashEquals(f.BeforeSha256,f.Sha256))throw new UpdateException("Этот файл не предназначен для установки.");
        return Task.FromResult(Read(Name(f),(int)f.Bytes));
    }
    public void Dispose(){zip.Dispose();io.Dispose();}
}
