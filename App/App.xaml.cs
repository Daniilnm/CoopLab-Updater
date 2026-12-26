using System.Reflection;
using System.Text.Json;
using System.Windows;
using CoopLab.Core;

namespace CoopLab.Updater;

internal sealed record Trust(string Repository,string PublicKey);
public partial class App : Application
{
    internal static readonly Version CurrentVersion=Version.Parse(Assembly.GetExecutingAssembly().GetName().Version!.ToString(3));
    internal static Trust ReleaseTrust{
        get{
            using var rs=Assembly.GetExecutingAssembly().GetManifestResourceStream("CoopLab.Updater.ReleaseTrust.json");
            return rs is null?new("",""):JsonSerializer.Deserialize<Trust>(rs,Wire.Json)??new("","");
        }
    }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(e.Args is ["--apply-app-update",var ticket]){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            try{
                await LauncherUpdate.ApplyDetachedAsync(Environment.ProcessPath!,ticket,ReleaseTrust.PublicKey,CurrentVersion);
                Shutdown(0);
            }
            catch{Shutdown(1);}
            return;
        }

        if(e.Args.Length==0&&System.IO.Path.GetFileName(Environment.ProcessPath)=="helper.exe"){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            try{
                var restored=LauncherUpdate.RecoverInterruptedHelper(Environment.ProcessPath!,ReleaseTrust.PublicKey,CurrentVersion);
                MessageBox.Show(restored?"Прежняя версия восстановлена. Открой CoopLab.Updater.exe.":"Обновление не применялось. Открой CoopLab.Updater.exe.","Восстановление CoopLab");
                Shutdown(0);
            }
            catch(Exception ex){
                MessageBox.Show(ex is UpdateException?ex.Message:"Восстановление не выполнено. Файлы не изменены.","Восстановление CoopLab");Shutdown(1);
            }
            return;
        }
        var window=new MainWindow {ShowActivated=e.Args.Length==0};
        MainWindow=window;
        if(e.Args is ["--confirm-app-update",var accepted])
        {
            window.ContentRendered+=(_,_)=>{
                try{ LauncherUpdate.Confirm(Environment.ProcessPath!,accepted,ReleaseTrust.PublicKey,CurrentVersion); }
                catch{ Shutdown(1); }
            };
        }
        if(e.Args is ["--app-update-rolled-back",_]) window.AppRolledBack();
        if(e.Args.Length==0&&System.IO.Path.GetFileName(Environment.ProcessPath)==LauncherUpdate.ExecutableName){
            window.ContentRendered+=async (_,_)=>{
                try{
                    if(await Task.Run(()=>LauncherUpdate.FinishInterruptedStartup(Environment.ProcessPath!,ReleaseTrust.PublicKey,CurrentVersion)))
                        window.AppRecoveryMessage("Проверка прерванного обновления завершена. Лаунчер обновлён.");
                }
                catch(System.IO.IOException){window.AppRecoveryMessage("Обновление выполняется или папка недоступна.");}
                catch{window.AppRecoveryMessage("Не удалось завершить восстановление. Подробности в README.");}
            };
        }
        window.Show();
        if(e.Args.Length==0)
            window.Activate(); // Normal Windows activation for an explicit launch, not an always-on-top override.
    }
}
