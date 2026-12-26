using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CoopLab.Updater;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if(args.Length!=1||!args[0].EndsWith(".png",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Expected preview PNG target.");
        RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        _=new Application();
        var w=new MainWindow(false);
        if(!w.ShowInTaskbar||w.Topmost||w.WindowStyle!=WindowStyle.SingleBorderWindow)throw new InvalidOperationException("Unexpected window activation settings.");
        ((TextBlock)w.FindName("ReleaseTitle")).Text="Сборка колонии";
        ((TextBlock)w.FindName("CurrentVersion")).Text="Установлено: CoopLab R3";
        ((TextBlock)w.FindName("AvailableVersion")).Text="Доступно: Combined Trial R2";
        ((TextBlock)w.FindName("StoreLine")).Text="Steam / 1.7.5041 rev1065";
        ((TextBlock)w.FindName("GamePath")).Text=@"…\RimWorld";
        ((TextBlock)w.FindName("ProfilePath")).Text=@"…\CoopLab Profile";
        ((TextBlock)w.FindName("Changelog")).Text="Пробный переход 190 → 193. Исправление загрузки стартовых пешек и диагностика рассинхронизации. Только для нового тестового мира.";
        ((TextBlock)w.FindName("DiscoveryLine")).Text="Найдено: Steam · 1.7.5041 rev1065 · 193 модов.";
        ((Button)w.FindName("UpdateButton")).IsEnabled=true;
        var body=(UIElement)w.Content;
        w.Content=null;
        const int width=960,height=562;
        var panel=new Border { Background=new SolidColorBrush(Color.FromRgb(16,27,45)),Child=body };
        panel.Resources.MergedDictionaries.Add(w.Resources); panel.Measure(new Size(width,height)); panel.Arrange(new Rect(0,0,width,height)); panel.UpdateLayout();
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        var target=Path.GetFullPath(args[0]);Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var v=File.Create(target);encoder.Save(v);
        Console.WriteLine($"PREVIEW {width}x{height}; no window shown.");
    }
}
