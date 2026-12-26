using CoopLab.Core;
using System.Text.Json;

static class DiscoveryProbe
{
    static Release Verified(string certificate,string envelope)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(certificate));
        return Wire.Verify(File.ReadAllBytes(envelope),doc.RootElement.GetProperty("publicKey").GetString()!);
    }

    public static int ProjectReference(string certificate,string envelope,string output)
    {
        var release=Verified(certificate,envelope);
        File.WriteAllBytes(output,JsonSerializer.SerializeToUtf8Bytes(FolderReference.From(release),Wire.Json));
        Console.WriteLine($"Projected only discovery facts from signed {release.Name}; active orders {release.BeforeOrder.Length}/{release.AfterOrder.Length}");
        return 0;
    }

    public static async Task<int> ReadOnly(string certificate,string envelope,string projected)
    {
        if(!OperatingSystem.IsWindows())return 2;
        var basis=FolderReference.From(Verified(certificate,envelope));
        var projectedBytes=File.ReadAllBytes(projected);
        if(!projectedBytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(basis,Wire.Json)))throw new Exception("Reference projection mismatch");
        var started=System.Diagnostics.Stopwatch.StartNew();
        var result=await WindowsFolderDiscovery.FindAsync(Wire.Parse<FolderReference>(projectedBytes));
        Console.WriteLine($"verified trusted reference projection, version {basis.GameVersion}");
        Console.WriteLine($"verified pairs={result.Options.Count} elapsedMs={started.ElapsedMilliseconds}");
        foreach(var option in result.Options)
            Console.WriteLine($"pair platform={option.Platform} version={option.GameVersion} mods={option.ModCount} drive={Path.GetPathRoot(option.Roots.GameDirectory)} gameSource={option.GameSource} profileSource={option.ProfileSource}");
        foreach(var reason in result.Issues.Select(x=>x.Reason).Distinct())
            Console.WriteLine("excluded: "+reason);
        Console.WriteLine($"selected={result.Selected?.Platform??"NONE"}");
        return result.Selected==null?3:0;
    }
}