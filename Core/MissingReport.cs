using System.Net;
using System.Text;

namespace CoopLab.Core;

public static class MissingReport
{
    public static string Html(Sources sources)
    {
        var b=new StringBuilder("<!doctype html><html lang=\"ru\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\"><title>CoopLab • источники модов</title><style>body{font:16px system-ui,sans-serif;background:#10191f;color:#e8f4f3;max-width:1120px;margin:32px auto;padding:0 20px}a{color:#92e1cb}code{overflow-wrap:anywhere}table{width:100%;border-collapse:collapse;font-size:14px}th,td{text-align:left;vertical-align:top;padding:12px;border-bottom:1px solid #39505c}p{line-height:1.55}.hint{color:#adc3cb}</style></head><body><h1>Нужны точные версии модов</h1>");
        b.Append($"<p>Найдены все необходимые файлы для {sources.MatchedFolders} из {sources.ExternalFolders} сторонних папок. Совпало {sources.MatchedFiles:N0} проверенных файлов ({sources.MatchedBytes/1048576d:N1} МБ). Не совпало {sources.Missing.Count} папок.</p>");
        b.Append("<p>Укажи свою прежнюю папку Mods или ZIP. Если источник Workshop, открой официальную страницу, подпишись в своём Steam и дождись скачивания. Текущая версия Workshop может отличаться от закреплённой версии; проверка SHA-256 обязательна. Для GOG используй авторский релиз той же версии или уже имеющийся разрешённый архив. Локальный мод не имеет Workshop ID.</p><p class=\"hint\">После получения точных файлов нажми «Обновить» один раз. До этого игра не пересобирается. Для поддержки отправь Missing.txt.</p><table><thead><tr><th>Первый несовпавший файл</th><th>Причина / SHA-256</th><th>Источник</th></tr></thead><tbody>");
        const string workshop="https://steamcommunity.com/sharedfiles/filedetails/?id=";
        foreach(var row in sources.Missing.OrderBy(x=>x.Key,StringComparer.Ordinal)){
            var fields=row.Value.Split('\t',4);
            if(fields.Length!=4)throw new UpdateException("Неверная строка отчёта.");
            b.Append("<tr><td><code>").Append(WebUtility.HtmlEncode(fields[0])).Append("</code></td><td>").Append(WebUtility.HtmlEncode(fields[3])).Append("<br><code>").Append(WebUtility.HtmlEncode(fields[1])).Append("</code></td><td>");
            if(fields[2].StartsWith(workshop,StringComparison.Ordinal)&&ulong.TryParse(fields[2][workshop.Length..],out var id)&&id>0)
                b.Append("<a rel=\"noopener noreferrer\" href=\"").Append(WebUtility.HtmlEncode(fields[2])).Append("\">Steam Workshop ").Append(id).Append(" ↗</a>");
            else b.Append(WebUtility.HtmlEncode(fields[2]));
            b.Append("</td></tr>");
        }
        return b.Append("</tbody></table></body></html>").ToString();
    }
}
