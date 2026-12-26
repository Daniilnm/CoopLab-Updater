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
        _=new App();
        var w=new MainWindow(true);
        ((TextBlock)w.FindName("Summary")).Text="Сборка №3   •   187 модов   •   1.7.5041 rev1065";
        ((TextBlock)w.FindName("Location")).Text=@"D:\Games\Steam\steamapps\common\RimWorld";
        ((Button)w.FindName("Native")).Visibility=Visibility.Visible;
        var body=(UIElement)w.Content;
        w.Content=null;
        const int width=814,height=586;
        var panel=new Border{Background=w.Background,Child=body};
        System.Windows.Documents.TextElement.SetForeground(panel,w.Foreground);
        System.Windows.Documents.TextElement.SetFontSize(panel,14);System.Windows.Documents.TextElement.SetFontFamily(panel,w.FontFamily);
        panel.Resources.MergedDictionaries.Add(w.Resources);
        panel.Measure(new Size(width,height));panel.Arrange(new Rect(0,0,width,height));panel.UpdateLayout();
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var v=File.Create(args[0]);encoder.Save(v);
    }
}
