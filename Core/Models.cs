using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoopLab.Core;

public class UpdateException(string message) : Exception(message);
public sealed class MissingSourcesException(int count,bool prepared) : UpdateException(
    $"Нужны точные версии {count} модов. Укажи прежнюю папку Mods или ZIP, либо открой список источников. " +
    (prepared?"Источник изменился во время подготовки; старый профиль не переключён.":"Установка не начата."))
{
    public int Count {get;}=count;
}
public sealed record Envelope(string Payload,string Signature);
public sealed record EnginePin(string Name,long Bytes,string Sha256);
public sealed record EngineStore(string Platform,EnginePin[] Files);
public static class Wire
{
    public const int MaxManifest = 1024 * 1024;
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
