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

    /// <summary>
    /// Makes a pen draw the moment it touches down. Otherwise Windows holds the click back to see
    /// whether the pen is held still for a right-click, or flicked, and shows a ripple for each tap.
    /// </summary>
    public static void DrawWithPenAtOnce(Window window)
    {
        const int disablePressAndHold = 0x00000001;
        const int disablePenTapFeedback = 0x00000008;
        const int disablePenBarrelFeedback = 0x00000010;
        const int disableFlicks = 0x00010000;
        _ = SetProp(new WindowInteropHelper(window).EnsureHandle(), "MicrosoftTabletPenServiceProperty",
            disablePressAndHold | disablePenTapFeedback | disablePenBarrelFeedback | disableFlicks);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr window, string name, IntPtr data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
