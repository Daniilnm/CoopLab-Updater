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
    bool detecting,updating; int selectionRevision;
    public MainWindow(bool detectOnLoad=true)
    {
        InitializeComponent();
        trust=App.ReleaseTrust;
        try{if(File.Exists(settingsFile)&&new FileInfo(settingsFile).Length<8192)
            prefs=Wire.Parse<Preferences>(File.ReadAllBytes(settingsFile));}catch(Exception ex) when(ex is IOException or JsonException or UpdateException){}
        RenderSettings();
        if(detectOnLoad)Loaded+=async (_,_)=>await DetectFoldersAsync(false);
    }
    sealed record FolderOption(DiscoveryPair Match)
    {
        public string Label=>$"{Store(Match)} · {Match.GameVersion} · {Match.ModCount} · {Match.Roots.ProfileDirectory}";
        public string Detail=>$"{Store(Match)} · {Match.GameVersion}\nИгра: {Match.Roots.GameDirectory}\n{Match.GameSource}\nПрофиль: {Match.Roots.ProfileDirectory}\n{Match.ProfileSource}";
    }

    static string Store(DiscoveryPair pair)=>pair.Platform=="steam"?"Steam":"GOG";

    async void FindFoldersClick(object sender,RoutedEventArgs e)=>await DetectFoldersAsync(true);

    async Task DetectFoldersAsync(bool showAlternatives)
    {
        if(detecting||updating)return;
        detecting=true;FindFoldersButton.IsEnabled=false;
        DiscoveryLine.Text="Ищу установку и профиль…";
        DiscoveryLine.ToolTip=null;
        FolderOptions.Visibility=Visibility.Collapsed;
        int revision=selectionRevision;
        try
        {
            var prior=new Roots(prefs.Game,prefs.Profile);
            var result=await Task.Run(async()=>{
                using var referenceStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("CoopLab.Updater.DiscoveryReference.json");
                if(referenceStream is null)throw new UpdateException("Нет эталона автоопределения.");
                using var raw=new MemoryStream();referenceStream.CopyTo(raw);
                var reference=Wire.Parse<FolderReference>(raw.ToArray());
                return await WindowsFolderDiscovery.FindAsync(reference,prior);
            });
            if(revision!=selectionRevision||updating)return;
            if(result.Selected is { } match)
            {
                prefs=new(match.Roots.GameDirectory,match.Roots.ProfileDirectory);
                RenderSettings();
                DiscoveryLine.Text=$"Найдено: {Store(match)} · {match.GameVersion} · {match.ModCount} модов.";
                DiscoveryLine.ToolTip=new FolderOption(match).Detail+"\nПеред обновлением файлы проверяются отдельно.";
            }
            else
            {
                bool hasPrior=!string.IsNullOrWhiteSpace(prior.GameDirectory)||!string.IsNullOrWhiteSpace(prior.ProfileDirectory);
                DiscoveryLine.Text=result.Options.Count switch
                {
                    0=>hasPrior?"Подходящая пара не найдена. Твой выбор не изменён.":"Подходящая пара не найдена. Укажи папки вручную.",
                    1=>"Нашла другую подходящую пару. Твой выбор не изменён.",
                    _=>"Нашла несколько подходящих пар. Выбери свою."
                };
                if(result.Issues.Count>0)
                {
                    DiscoveryLine.Text+=" "+result.Issues[0].Reason;
                    DiscoveryLine.ToolTip=string.Join("\n",result.Issues.Take(6).Select(x=>$"{x.Source}: {x.Folder}\n{x.Reason}"));
                }
            }

            var options=result.Options;
            if(options.Count>0&&(result.Selected is null||showAlternatives&&options.Count>1))
            {
                FolderChoices.ItemsSource=options.Select(x=>new FolderOption(x)).ToArray();
                FolderChoices.SelectedIndex=-1;
                FolderOptions.Visibility=Visibility.Visible;
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or UpdateException or InvalidOperationException)
        {
            if(revision==selectionRevision&&!updating)DiscoveryLine.Text="Не удалось проверить папки. Их можно указать вручную.";
        }
        finally{detecting=false;FindFoldersButton.IsEnabled=!updating;}
    }

    void ChooseFoldersClick(object sender,RoutedEventArgs e)
    {
        if(updating)return;
        if(FolderChoices.SelectedItem is not FolderOption option){DiscoveryLine.Text="Сначала выбери игру и профиль из списка.";return;}
        selectionRevision++;
        prefs=new(option.Match.Roots.GameDirectory,option.Match.Roots.ProfileDirectory);
        FolderOptions.Visibility=Visibility.Collapsed;
        DiscoveryLine.Text=$"Выбрано: {Store(option.Match)} · {option.Match.GameVersion} · {option.Match.ModCount} модов.";
        DiscoveryLine.ToolTip=option.Detail+"\nПеред обновлением файлы проверяются отдельно.";
        Save();
    }

    void MarkManualChoice()
    {
        selectionRevision++;
        FolderOptions.Visibility=Visibility.Collapsed;
        DiscoveryLine.Text="Папки выбраны вручную. Перед обновлением лаунчер проверит сборку.";
        DiscoveryLine.ToolTip=null;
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
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){StatusLine.Text="Папки выбраны, но их не удалось запомнить.";}
        RenderSettings();
    }
    void GameClick(object s,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog { Title="Папка с RimWorld.exe" };
        if(d.ShowDialog(this)!=true)return;
        if(!File.Exists(Path.Combine(d.FolderName,"RimWorld.exe"))){StatusLine.Text="Выбери папку, где лежит RimWorld.exe.";return;}
        prefs=prefs with {Game=d.FolderName};MarkManualChoice();Save();
    }
    void ProfileClick(object s,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog { Title="Папка с Config/ModsConfig.xml" };
        if(d.ShowDialog(this)!=true)return;
        if(!File.Exists(Path.Combine(d.FolderName,"Config","ModsConfig.xml"))){StatusLine.Text="В выбранной папке нет Config/ModsConfig.xml.";return;}
        prefs=prefs with {Profile=d.FolderName};MarkManualChoice();Save();
    }
    void Busy(bool busy)
    {
        updating=busy; if(busy){selectionRevision++; if(detecting)DiscoveryLine.Text="Автопоиск приостановлен. Можно повторить после обновления.";}
        FindFoldersButton.IsEnabled=!busy&&!detecting; FolderChoices.IsEnabled=ChooseFoldersButton.IsEnabled=!busy;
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
        catch(Exception ex){StatusLine.Text="Лаунчер: "+Explain(ex,"Лаунчер не обновлён.");}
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
        catch(Exception ex){StatusLine.Text="Модпак (TEST): "+Explain(ex,"Обновить не удалось.");}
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
