using System.Net;
using System.Net.Http;
namespace CoopLab.Core;

public sealed class ReleaseTransport : IDisposable
{
    readonly HttpClient http=new(new HttpClientHandler
    { AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,AutomaticDecompression=DecompressionMethods.None })
    {Timeout=TimeSpan.FromSeconds(45)};
    readonly Uri? baseUri;
    readonly string key;

    public ReleaseTransport(string repository,string publicKey)
    {
        key=publicKey;
        if(!string.IsNullOrEmpty(repository))
        {
            var p=repository.Split('/');
            if(p.Length!=2||!p.All(Safety.Segment))throw new UpdateException("Неверный репозиторий.");
            baseUri=new Uri($"https://github.com/{repository}/releases/download/");
        }
    }

    public async Task<Release> LatestAsync(string channel,CancellationToken ct)
    {
        if(channel is not("test" or "stable")||baseUri is null||string.IsNullOrWhiteSpace(key))
            throw new UpdateException("Канал обновлений пока не настроен.");
        var payload=await ReadAsync(new(baseUri,channel+"/channel.json"),Wire.MaxManifest,ct).ConfigureAwait(false);
        var release=Wire.Verify(payload,key);
        if(release.Channel!=channel)throw new UpdateException("Каталог не из выбранного канала.");
        return release;
    }
    public async Task<(AppRelease Release,byte[] Signed)> LatestLauncherAsync(Version current,Version? floor,CancellationToken ct)
    {
        if(baseUri is null||string.IsNullOrWhiteSpace(key))
            throw new UpdateException("Канал лаунчера пока не настроен.");
        var payload=await ReadAsync(new(baseUri,"app-channel/launcher.json"),Wire.MaxManifest,ct).ConfigureAwait(false);
        return (LauncherUpdate.Verify(payload,key,current,floor),payload);
    }
    public Task<byte[]> LauncherAsync(AppRelease release,CancellationToken ct)
    {
        if(baseUri is null||!Version.TryParse(release.Version,out var parsed)||parsed.Build<0||parsed.Revision>=0||
            parsed.ToString(3)!=release.Version||release.Bytes is <1 or >LauncherUpdate.MaxExecutable)
            throw new UpdateException("Недопустимый адрес файла лаунчера.");
        return ReadAsync(new(baseUri,$"app-v{release.Version}/{LauncherUpdate.ExecutableName}"),(int)release.Bytes,ct,TimeSpan.FromMinutes(8));
    }
    public Task<byte[]> BlobAsync(Release r,FileRule f,CancellationToken ct)
    {
        if(baseUri is null||r.Version<1||!Safety.Segment(f.Blob)||f.Bytes is < 1 or > Wire.MaxBlob)
            throw new UpdateException("Недопустимый адрес файла.");
        return ReadAsync(new(baseUri,$"pack-v{r.Version}/{f.Blob}"),(int)f.Bytes,ct);
    }
    async Task<byte[]> ReadAsync(Uri url,int max,CancellationToken ct,TimeSpan? delay=null)
    {
        if(baseUri is null||!url.AbsoluteUri.StartsWith(baseUri.AbsoluteUri,StringComparison.Ordinal))
            throw new UpdateException("Файл находится вне репозитория CoopLab.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(delay??TimeSpan.FromSeconds(60));
        for(int hops=0;hops<3;hops++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("CoopLab-Updater/0.2");
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token).ConfigureAwait(false);
            if(response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location=response.Headers.Location;
                if(location is null)throw new UpdateException("Пустое перенаправление GitHub.");
                var next=location.IsAbsoluteUri?location:new Uri(url,location);
                if(next.Scheme!="https"||!next.IsDefaultPort||next.UserInfo.Length!=0||next.Fragment.Length!=0||
                    !(next.AbsoluteUri.StartsWith(baseUri.AbsoluteUri,StringComparison.Ordinal)||
                      next.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new UpdateException("GitHub перенаправил загрузку в неизвестное место.");
                url=next;continue;
            }
            if(response.StatusCode==HttpStatusCode.NotFound)throw new UpdateException("В этом канале ещё нет опубликованного выпуска.");
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength>max)throw new UpdateException("Файл больше заявленного размера.");
            await using var stream=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var result=new MemoryStream();var buffer=new byte[32768];
            while(true)
            {
                int read=await stream.ReadAsync(buffer,limit.Token).ConfigureAwait(false);
                if(read==0)break;
                if(result.Length+read>max)throw new UpdateException("Файл больше заявленного размера.");
                result.Write(buffer,0,read);
            }
            return result.ToArray();
        }
        throw new UpdateException("Слишком много перенаправлений.");
    }
    public void Dispose()=>http.Dispose();
}
