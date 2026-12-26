using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoopLab.Core;

public sealed class UpdateException(string message) : Exception(message);
public sealed record Roots(string GameDirectory,string ProfileDirectory);
public sealed record Envelope(string Payload,string Signature);
public sealed record EnginePin(string Name,long Bytes,string Sha256);
public sealed record EngineStore(string Platform,EnginePin[] Files);
public sealed record ModPin(string PackageId,string RelativePath,string Sha256);
public sealed record FileRule(string PackageId,string RelativePath,string? NewDirectory,string? BeforeSha256,string Sha256,long Bytes,string Blob);
public sealed record Release(int Schema,int Version,string Name,string Channel,string Notes,string GameVersion,EngineStore[] Engines,
    string[] BeforeOrder,string[] AfterOrder,FileRule[] Files,ModPin[] ReadOnlyPins,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? MinLauncherVersion=null);
public sealed record PlannedFile(FileRule Rule,string Target,string? HashBefore);
public sealed record UpdatePlan(Release Release,Roots Roots,string Platform,bool AlreadyInstalled,IReadOnlyList<PlannedFile> Files,string ConfigHash);
public sealed record UpdateProgress(string Message,int Current,int Total);
public sealed record BackupRow(string? PackageId,string Relative,string? Before,string After,string? Backup);
public sealed record Journal(string Schema,string Id,string State,int Version,string Channel,string RootsHash,BackupRow[] Rows);

public static class Wire
{
    public const int MaxManifest = 1024 * 1024;
    public const int MaxBlob = 16 * 1024 * 1024;
    public const int MaxBytes = 64 * 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 16,
        PropertyNameCaseInsensitive = false
    };
    public static T Parse<T>(byte[] bytes) where T:class =>
        JsonSerializer.Deserialize<T>(bytes,Json) ?? throw new UpdateException("Неверный формат манифеста.");
    public static Release Verify(byte[] envelope,string publicKey)=>VerifySigned<Release>(envelope,publicKey);
    public static T VerifySigned<T>(byte[] envelope,string publicKey) where T:class
    {
        if(envelope.Length is 0 or >MaxManifest || string.IsNullOrWhiteSpace(publicKey))
            throw new UpdateException("Подписанный каталог не задан или слишком большой.");
        try
        {
            var signed=Parse<Envelope>(envelope);
            var contents=Convert.FromBase64String(signed.Payload);
            var signature=Convert.FromBase64String(signed.Signature);
            using var rsa=RSA.Create();
            rsa.ImportFromPem(publicKey);
            if(rsa.KeySize<2048 || !rsa.VerifyData(contents,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new UpdateException("Подпись каталога не прошла проверку. Ничего не изменено.");
            return Parse<T>(contents);
        }
        catch(Exception ex) when(ex is JsonException or CryptographicException or FormatException or ArgumentException)
        { throw new UpdateException("Не удалось прочитать или проверить подписанный каталог."); }
    }
    public static string Sha(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
    public static string ShaFile(string path)
    {
        Safety.Plain(path);
        using var s= File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
    public static bool HashEquals(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
}
