using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

namespace LiteEditor;

public partial class App : Application
{
    /// <summary>Where settings that belong to this user are kept.</summary>
    internal static string DataFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiteEditor");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Make number boxes use the decimal separator from the user's Windows settings.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));

        var window = new MainWindow();
        window.Show();

        // Supports "Open with" and dropping files on the program's icon.
        if (e.Args.Length > 0) _ = window.OpenFilesAsync(e.Args);
    }

    /// <summary>Gives a window a dark title bar to match the theme. Ignored by older Windows versions.</summary>
    public static void UseDarkTitleBar(Window window)
    {
        const int useImmersiveDarkMode = 20;
        var enabled = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).EnsureHandle(), useImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
