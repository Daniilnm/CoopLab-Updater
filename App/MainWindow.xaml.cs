using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using CoopLab.Core;

namespace CoopLab.Updater;
public partial class MainWindow:Window
{
    readonly Trust trust=App.ReleaseTrust;
    readonly string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CoopLab","RimWorld");
    string game="",extra="",steamGame="",steamProfile="";
    CancellationTokenSource? active;
    public MainWindow():this(false){}
    public MainWindow(bool preview)
    {
        InitializeComponent();
        AppUpdate.Content=$"Лаунчер {App.CurrentVersion}   ↻";
        Title=$"CoopLab  •  RimWorld  {App.CurrentVersion}";
        if(!preview)Loaded+=Load;
        Closing+=(_,e)=>{if(active!=null){active.Cancel();e.Cancel=true;}};
    }
    void ShowPaths(){
        Location.Text=game==""?"Выбери папку с RimWorld.exe":game;
        Location.ToolTip=Location.Text;
        SourceLine.Text=extra==""?"Автопоиск в игре, Workshop и профиле CoopLab":extra;
        SourceLine.ToolTip=extra==""&&detected!=null?string.Join(Environment.NewLine,detected.Sources):SourceLine.Text;
        Native.Visibility=game!=""&&game.Equals(steamGame,StringComparison.OrdinalIgnoreCase)&&(steamProfile!=""||detected?.HasSteamOptions==false)?Visibility.Visible:Visibility.Collapsed;
    }
    void Busy(bool busy){
        Choose.IsEnabled=Mods.IsEnabled=Play.IsEnabled=Native.IsEnabled=AppUpdate.IsEnabled=MissingList.IsEnabled=!busy;
        Update.Content=busy?"Отмена":"Обновить";
        if(!busy){active?.Dispose();active=null;}
    }
    void Error(Exception ex){
        State.Text=ex is MissingSourcesException missing?$"Нужны точные версии {missing.Count} модов":ex is OperationCanceledException?"Операция остановлена":"Проверка не завершена";
        Detail.Text=ex switch{
            OperationCanceledException=>"Повтори обновление. Проверенные пакеты останутся в кэше.",
            System.Net.Http.HttpRequestException=>"GitHub недоступен. Проверь подключение и повтори.",
            UnauthorizedAccessException=>"Нет доступа к папке. Проверь права записи и закрой игру.",
            _=>ex.Message};
        Detail.ToolTip=ex.Message;
        Bar.Value=0;Percent.Text="";
    }
    WindowsFolderDiscovery.Found? detected;
    void FindGame(){
        detected=WindowsFolderDiscovery.Detect(game);
        game=detected.Game;steamGame=detected.SteamGame;steamProfile=detected.SteamProfile;
        if(game==""&&detected.Candidates.Length>1){
            State.Text="Найдено несколько установок";
            Detail.Text="Выбери Steam или GOG в списке.";
        }
    }
    async void Load(object sender,RoutedEventArgs args){
        try{
            Safety.Plain(home);Directory.CreateDirectory(home);
            var path=Safety.Inside(home,"paths.json");
            if(File.Exists(path)&&Wire.Parse<string[]>(File.ReadAllBytes(path)) is [var a,var b]){
                game=DiscoveryFiles.LocalDirectory(a)??"";extra=DiscoveryFiles.LocalDirectory(b)??DiscoveryFiles.LocalArchive(b)??"";
            }
            FindGame();ShowPaths();
            if(game!="")Detail.Text="Папка игры найдена. Нажми «Обновить», чтобы сверить файлы и подготовить профиль.";
            var bytes=await Install.Catalog(trust.Repository,default);
            var p=Wire.VerifySigned<Pack>(bytes,trust.PublicKey);
            p.Validate(0,App.CurrentVersion);
            Info(p);
            if(File.Exists(Path.Combine(home,"Missing.html")))OpenHomeButton();
            try{
                var app=LauncherUpdate.ParseSigned(await Install.Catalog(trust.Repository,default,true),trust.PublicKey);
                if(Version.Parse(app.Version)>App.CurrentVersion)AppUpdate.Content="Обновить до "+app.Version;
            }catch(System.Net.Http.HttpRequestException){}
        }catch(Exception e){if(active==null)Error(e);}
    }
    void Info(Pack p){
        Summary.Text=$"Сборка №{p.Build}   •   {p.Folders.Length} модов   •   {p.Game.GameVersion}";
        ReleaseNote.Text=p.Description;ReleaseNote.ToolTip=p.Description;
    }
    void Save()=>Install.Atomic(Safety.Inside(home,"paths.json"),JsonSerializer.SerializeToUtf8Bytes(new[]{game,extra}));
    void Pick(bool mods){
        if(mods){
            var menu=new System.Windows.Controls.ContextMenu();
            var folder=new System.Windows.Controls.MenuItem{Header="Выбрать прежнюю папку Mods…"};
            folder.Click+=(_,_)=>Browse(true);menu.Items.Add(folder);
            var zip=new System.Windows.Controls.MenuItem{Header="Выбрать прежний ZIP сборки…"};
            zip.Click+=(_,_)=>BrowseArchive();menu.Items.Add(zip);
            var auto=new System.Windows.Controls.MenuItem{Header="Автопоиск в игре и Workshop"};
            auto.Click+=(_,_)=>{try{extra="";ShowPaths();Save();Detail.Text="Нажми «Обновить» для проверки.";}catch(Exception ex){Error(ex);}};menu.Items.Add(auto);
            menu.PlacementTarget=Mods;menu.IsOpen=true;return;
        }
        if(detected?.Candidates.Length>1){
            var menu=new System.Windows.Controls.ContextMenu();
            foreach(string path in detected.Candidates){
                var item=new System.Windows.Controls.MenuItem{Header=path};
                item.Click+=(_,_)=>{game=path;ShowPaths();};menu.Items.Add(item);
            }
            var browse=new System.Windows.Controls.MenuItem{Header="Другая папка…"};
            browse.Click+=(_,_)=>Browse(false);menu.Items.Add(browse);
            menu.PlacementTarget=Choose;menu.IsOpen=true;return;
        }
        Browse(mods);
    }
    void Browse(bool mods){
        var picker=new OpenFolderDialog{Title=mods?"Выбери папку Mods из прежней сборки":"Выбери папку с RimWorld.exe"};
        if(picker.ShowDialog(this)!=true)return;
        try{
            string folder=Safety.FullDir(picker.FolderName);
            if(mods)extra=folder;
            else{
                if(!File.Exists(Path.Combine(folder,"RimWorld.exe")))throw new UpdateException("В этой папке нет RimWorld.exe.");
                game=folder;
            }
            ShowPaths();Save();State.Text="Папка выбрана";Detail.Text="Нажми «Обновить» для проверки.";
        }catch(Exception ex){Error(ex);}
    }
    void BrowseArchive(){
        var picker=new OpenFileDialog{Title="Выбери свой ZIP прежней сборки",Filter="ZIP сборки (*.zip)|*.zip",CheckFileExists=true,Multiselect=false};
        if(picker.ShowDialog(this)!=true)return;
        try{
            extra=DiscoveryFiles.LocalArchive(picker.FileName)??throw new UpdateException("Выбери локальный ZIP без ссылок.");
            ShowPaths();Save();State.Text="ZIP выбран";Detail.Text="Нажми «Обновить». Будут проверены только нужные файлы, архив не изменится.";
        }catch(Exception ex){Error(ex);}
    }
    void OpenHomeButton(){ReleaseNote.Text="Список также сохранён в Missing.txt";MissingList.Visibility=Visibility.Visible;}
    void OpenMissing(object s,RoutedEventArgs e){
        try{
            var file=Safety.Inside(home,"Missing.html");
            if(!File.Exists(file)){MissingList.Visibility=Visibility.Collapsed;return;}
            Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
        }catch(Exception ex){Error(ex);}
    }
    void SelectGame(object s,RoutedEventArgs e)=>Pick(false);
    void SelectMods(object s,RoutedEventArgs e)=>Pick(true);
    void OpenHome(object s,RoutedEventArgs e){
        try{Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={home}});}
        catch(Exception ex){Error(ex);}
    }
    void DoUpdate(object s,RoutedEventArgs e){if(active!=null)active.Cancel();else Run(false,false);}
    void StartPlay(object s,RoutedEventArgs e)=>Run(true,false);
    void SteamPlay(object s,RoutedEventArgs e)=>Run(true,true);
    async void Run(bool launch,bool native)
    {
        if(game==""){Pick(false);if(game=="")return;}
        active=new();var ct=active.Token;Busy(true);
        try{
            Save();
            State.Text="Получаю сборку с GitHub…";Detail.Text="Проверяю подпись выпуска.";Bar.Value=0;Percent.Text="";
            var bytes=await Install.Catalog(trust.Repository,ct);
            var p=Wire.VerifySigned<Pack>(bytes,trust.PublicKey);Info(p);
            using var feed=new ReleaseTransport(trust.Repository,trust.PublicKey);
            var sync=new Install(home,trust.PublicKey,App.CurrentVersion);
            void Progress(string message,int percent)=>Dispatcher.Invoke(()=>{
                Bar.Value=percent;State.Text=message;Percent.Text=percent+"%";
                Detail.Text="Сборка №"+p.Build+"  •  "+p.Order.Length+" позиций. Сохранения остаются в своём профиле.";
            });
            var ready=await Task.Run(()=>sync.Sync(game,bytes,(b,t)=>feed.Get($"full-{b.Build}/{b.Hash}.zip",b.Bytes,t),Progress,ct,extra,detected?.Sources),ct);
            ProcessStartInfo command=ready.Command();
            if(native){
                Progress("Проверяю исходный профиль Steam…",99);
                FindGame();
                if(!game.Equals(steamGame,StringComparison.OrdinalIgnoreCase)||ready.Store!="Steam"||detected==null||detected.SteamExe==""||steamProfile==""&&detected.HasSteamOptions)
                    throw new UpdateException("Проверь профиль Steam или используй «Играть».");
                if(!Directory.Exists(Path.Combine(game,"Mods")))throw new UpdateException("Нажми «Играть». Лаунчер сам передаст путь к отдельному профилю.");
                await Task.Run(()=>p.CheckOriginal(game,steamProfile==""?ready.Profile:steamProfile,ready,ct),ct);
                command=new ProcessStartInfo(detected.SteamExe){UseShellExecute=false,ArgumentList={"-applaunch","294100"}};
                if(!detected.HasSteamOptions)command.ArgumentList.Add("-savedatafolder="+ready.Profile);
            }
            ct.ThrowIfCancellationRequested();if(launch)Install.Closed();
            MissingList.Visibility=Visibility.Collapsed;
            Bar.Value=100;Percent.Text="100%";State.Text=$"{ready.Store}  •  Сборка №{p.Build} совпадает";
            Detail.Text=$"Проверено {p.Parts.Sum(b=>b.Count):N0} файлов и {p.Order.Length} позиций. Для теста выберите новый мир.";
            if(launch){
                Process.Start(command);
                State.Text="Команда запуска отправлена";
                Detail.Text=native&&steamProfile!=""?"Steam использует заданный профиль.":"Путь к профилю передан автоматически.";
            }
        }catch(Exception ex){Error(ex);if(File.Exists(Path.Combine(home,"Missing.html")))OpenHomeButton();}
        finally{Busy(false);}
    }
    public void AppRolledBack()=>AppRecoveryMessage("Предыдущая версия лаунчера восстановлена.");
    public void AppRecoveryMessage(string text)=>Detail.Text=text;
    async void Upgrade(object s,RoutedEventArgs e)
    {
        active=new();var ct=active.Token;Busy(true);
        try{
            State.Text="Проверяю версию лаунчера…";Detail.Text="Сверяю цифровую подпись.";
            string exe=Environment.ProcessPath!;
            using var feed=new ReleaseTransport(trust.Repository,trust.PublicKey);
            var (release,signed)=await feed.LatestLauncherAsync(App.CurrentVersion,LauncherUpdate.Floor(exe),ct);
            if(MessageBox.Show(this,$"Установить {release.Version} и перезапустить лаунчер?\n\n{release.Notes}","CoopLab",MessageBoxButton.YesNo)!=MessageBoxResult.Yes){
                State.Text="Лаунчер не изменён";Detail.Text="Установлена версия "+App.CurrentVersion;return;
            }
            var data=await feed.LauncherAsync(release,ct);
            var session=await Task.Run(()=>LauncherUpdate.Prepare(exe,signed,data,trust.PublicKey,App.CurrentVersion),ct);
            await LauncherUpdate.StartHelperAsync(session);
            Busy(false);Application.Current.Shutdown();
        }catch(UpdateException ex)when(ex.Message.Contains("Новой версии")){
            State.Text="Установлена последняя версия лаунчера";Detail.Text="CoopLab "+App.CurrentVersion;
        }catch(Exception ex){Error(ex);}
        finally{Busy(false);}
    }
}
