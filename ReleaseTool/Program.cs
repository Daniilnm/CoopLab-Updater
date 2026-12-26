using System.Security.Cryptography;
using System.Text.Json;
using CoopLab.Core;
if(args is ["keygen", var privateDir])
{
    var p=Path.GetFullPath(privateDir);
    var appData=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))+Path.DirectorySeparatorChar;
    if(Directory.Exists(p)||File.Exists(p)||!p.StartsWith(appData,StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Choose a new private directory under LocalAppData.");
    Directory.CreateDirectory(p);
    using var rsa=RSA.Create(3072);
    File.WriteAllText(Path.Combine(p,"private.pem"),rsa.ExportPkcs8PrivateKeyPem());
    File.WriteAllText(Path.Combine(p,"public.pem"),rsa.ExportSubjectPublicKeyInfoPem());
    Console.WriteLine("Created distinct CoopLab keypair. Do not copy private.pem.");
    return;
}
if(args is [("sign" or "sign-app") and var mode,var plain,var key,var output])
{
    var payload=File.ReadAllBytes(plain);
    if(payload.Length>128*1024)throw new InvalidOperationException("Release declaration too large.");
    if(mode=="sign"){
        var release=Wire.Parse<Release>(payload);
        if(release.Schema!=1||release.Version<1||release.Channel is not("test" or "stable"))
            throw new InvalidOperationException("Invalid mod release declaration.");
    }
    using var rsa=RSA.Create();
    rsa.ImportFromPem(File.ReadAllText(key));
    if(rsa.KeySize<3072)throw new InvalidOperationException("Unexpected release key.");
    var signature=rsa.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    var envelope=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload),Convert.ToBase64String(signature)),Wire.Json);
    if(mode=="sign-app") LauncherUpdate.ParseSigned(envelope,rsa.ExportSubjectPublicKeyInfoPem());
    using var destination=new FileStream(output,FileMode.CreateNew,FileAccess.Write);
    destination.Write(envelope);
    Console.WriteLine("Signed channel envelope.");
    return;
}
if(args is ["check",var channel,var pub,var game,var profile])
{
    var release=Wire.Verify(File.ReadAllBytes(channel),File.ReadAllText(pub));
    var p=new Engine().Preflight(release,new(game,profile));
    Console.WriteLine($"{p.Platform}: {release.Version}, {release.AfterOrder.Length} IDs, {p.Files.Count} files, alreadyInstalled={p.AlreadyInstalled}");
    return;
}
Console.WriteLine("keygen <new LocalAppData directory> | sign <release.json> <private.pem> <channel.json> | sign-app <launcher-release.json> <private.pem> <launcher.json> | check <channel.json> <public.pem> <GameRoot> <Profile>");
Environment.ExitCode=2;
