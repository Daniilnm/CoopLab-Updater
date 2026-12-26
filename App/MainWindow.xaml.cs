using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using CoopLab.Core;
using Microsoft.Win32;

namespace CoopLab.Updater;

public partial class MainWindow : Window
{
    readonly Engine engine=new();
    readonly string settingsFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CoopLabUpdater","client.json");
    readonly Trust trust;
    Preferences prefs=new("","");
    public MainWindow()
    {
        InitializeComponent();
        trust=App.ReleaseTrust;
        try{if(File.Exists(settingsFile)&&new FileInfo(settingsFile).Length<8192)
            prefs=Wire.Parse<Preferences>(File.ReadAllBytes(settingsFile));}catch(Exception ex) when(ex is IOException or JsonException or UpdateException){}
        RenderSettings();
    }
    void RenderSettings()
    {
        GamePath.Text=string.IsNullOrWhiteSpace(prefs.Game)?"Где находится RimWorld.exe":prefs.Game;
        GamePath.ToolTip=GamePath.Text;
        ProfilePath.Text=string.IsNullOrWhiteSpace(prefs.Profile)?"Где находится папка Config":prefs.Profile;
        ProfilePath.ToolTip=ProfilePath.Text;
        UpdateButton.IsEnabled=!string.IsNullOrWhiteSpace(prefs.Game)&&!string.IsNullOrWhiteSpace(prefs.Profile);
        RollbackButton.IsEnabled=OfflineButton.IsEnabled=UpdateButton.IsEnabled;
    }
    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
            string temp=settingsFile+".tmp";
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(prefs,Wire.Json));
            File.Move(temp,settingsFile,true);
        }
        catch(IOException){StatusLine.Text="Папки выбраны, но их не удалось запомнить.";}
        RenderSettings();
    }
    void GameClick(object s,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog { Title="Папка с RimWorld.exe" };
        if(d.ShowDialog(this)!=true)return;
        if(!File.Exists(Path.Combine(d.FolderName,"RimWorld.exe"))){StatusLine.Text="Выбери папку, где лежит RimWorld.exe.";return;}
        prefs=prefs with {Game=d.FolderName};Save();
    }
    void ProfileClick(object s,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog { Title="Папка с Config/ModsConfig.xml" };
        if(d.ShowDialog(this)!=true)return;
        if(!File.Exists(Path.Combine(d.FolderName,"Config","ModsConfig.xml"))){StatusLine.Text="В выбранной папке нет Config/ModsConfig.xml.";return;}
        prefs=prefs with {Profile=d.FolderName};Save();
    }
    void Busy(bool busy)
    {
        LauncherButton.IsEnabled=GameButton.IsEnabled=ProfileButton.IsEnabled=!busy;
        if(busy) UpdateButton.IsEnabled=RollbackButton.IsEnabled=OfflineButton.IsEnabled=false;
        else RenderSettings();
    }
    internal void AppRecoveryMessage(string message) => StatusLine.Text=message;
    internal void AppRolledBack() => StatusLine.Text="Новая версия лаунчера не запустилась. Возвращена прежняя.";
    async void LauncherClick(object s,RoutedEventArgs e)
    {
        Busy(true);DownloadProgress.Value=0;
        StatusLine.Text="Проверяем подписанное обновление лаунчера…";
        try
        {
            var executable=Environment.ProcessPath??throw new UpdateException("Не найден исполняемый файл лаунчера.");
            using var feed=new ReleaseTransport(trust.Repository,trust.PublicKey);
            var (release,signed)=await feed.LatestLauncherAsync(App.CurrentVersion,LauncherUpdate.Floor(executable),default);
            var question=$"CoopLab Updater {App.CurrentVersion} → {release.Version}\nРазмер: {release.Bytes/(1024.0*1024):0.#} МБ\n\n{release.Notes}\n\nСкачать и перезапустить только лаунчер? RimWorld не изменится.";
            if(MessageBox.Show(this,question,"Обновить лаунчер",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
            { StatusLine.Text="Лаунчер не изменён.";return; }
            StatusLine.Text="Скачиваем и проверяем новую версию лаунчера…";DownloadProgress.IsIndeterminate=true;
            var bytes=await feed.LauncherAsync(release,default);
            var ticket=await Task.Run(()=>LauncherUpdate.Prepare(executable,signed,bytes,trust.PublicKey,App.CurrentVersion));
            StatusLine.Text="Перезапускаем лаунчер. RimWorld не изменится.";
            await LauncherUpdate.StartHelperAsync(ticket);
            Application.Current.Shutdown();
        }
        catch(Exception ex){StatusLine.Text=Explain(ex,"Лаунчер не обновлён.");}
        finally{DownloadProgress.IsIndeterminate=false;Busy(false);}
    }
    async void UpdateClick(object s,RoutedEventArgs e)
    {
        await InstallAsync(null);
    }
    async void OfflineClick(object s,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Подписанный архив CoopLab",Filter="ZIP-архив|*.zip",CheckFileExists=true};
        if(dialog.ShowDialog(this)==true)await InstallAsync(dialog.FileName);
    }
    async Task InstallAsync(string? path)
    {
        Busy(true);DownloadProgress.Value=0;
        StatusLine.Text="Проверяем подписанный каталог…";
        try
        {
            using var feed=new ReleaseTransport(trust.Repository,trust.PublicKey);
            using var local=path is null?null:await Task.Run(()=>new LocalPackage(path,trust.PublicKey,"test"));
            var release=local?.Release??await feed.LatestAsync("test",default);
            ReleaseTitle.Text=release.Name;
            AvailableVersion.Text="Доступно: "+release.Name;
            Changelog.Text=release.Notes;
            StatusLine.Text="Проверяем версию Steam/GOG и порядок модов…";
            var roots=new Roots(prefs.Game,prefs.Profile);
            var plan=await Task.Run(()=>engine.Preflight(release,roots));
            StoreLine.Text=(plan.Platform=="steam"?"Steam":"GOG")+" / "+release.GameVersion;
            if(plan.AlreadyInstalled)
            {
                CurrentVersion.Text="Установлено: "+release.Name;
                StatusLine.Text="Файлы и порядок модов совпадают. Скачивать ничего не нужно.";
                DownloadProgress.Value=1;return;
            }
            CurrentVersion.Text=$"Подходит исходный порядок: {release.BeforeOrder.Length} модов";
            var changed=plan.Files.Where(x=>!Wire.HashEquals(x.HashBefore,x.Rule.Sha256)).ToArray();
            AvailableVersion.Text=$"Доступно: {release.Name} / {changed.Sum(x=>x.Rule.Bytes)/1024.0:0.#} КиБ";
            var progress=new Progress<UpdateProgress>(p=>{StatusLine.Text=p.Message;DownloadProgress.Value=p.Total>0?p.Current/(double)p.Total:0;});
            await Task.Run(()=>engine.ApplyAsync(plan,(f,ct)=>local is null?feed.BlobAsync(release,f,ct):local.BlobAsync(f,ct),progress,default));
            CurrentVersion.Text="Установлено: "+release.Name;
            StatusLine.Text="Готово. Запускай RimWorld обычным способом.";
            DownloadProgress.Value=1;
        }
        catch(Exception ex){StatusLine.Text=Explain(ex,"Обновить не удалось.");}
        finally{Busy(false);}
    }
    async void RollbackClick(object s,RoutedEventArgs e)
    {
        Busy(true);
        try
        {
            var roots=new Roots(prefs.Game,prefs.Profile);
            string? last=await Task.Run(()=>engine.LatestRollback(roots));
            if(last is null){StatusLine.Text="В этом профиле нет резервной копии.";return;}
            if(MessageBox.Show(this,"Вернуть файлы до последнего обновления? Сейвы не изменятся.","CoopLab",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            await Task.Run(()=>engine.Rollback(roots,last));
            StatusLine.Text="Файлы до обновления восстановлены. Сейвы не изменены.";
            CurrentVersion.Text="Версия возвращена из резервной копии.";
            DownloadProgress.Value=0;
        }
        catch(Exception ex){StatusLine.Text=Explain(ex,"Откат не выполнен.");}
        finally{Busy(false);}
    }
    static string Explain(Exception ex,string title)=>ex switch
    {
        UpdateException x=>x.Message,
        HttpRequestException=>title+" Нет доступа к GitHub. Проверь соединение и повтори.",
        OperationCanceledException=>title+" Истекло время ожидания.",
        UnauthorizedAccessException=>title+" У этой папки нет доступа на запись.",
        IOException=>title+" Один из файлов занят, недоступен или повреждён.",
        _=>title+" Проверь папки и версию игры."
    };

    sealed record Preferences(string Game,string Profile);
}
