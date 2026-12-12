using System.Windows;

namespace LiteEditor;

/// <summary>
/// Set on a panel to make it compact, as in full screen: everything inside it can tell, and
/// descriptions with the Help style step aside so that the canvas gets the room.
/// </summary>
public static class Compact
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(Compact), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsOn(DependencyObject element) => (bool)element.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject element, bool value) => element.SetValue(IsOnProperty, value);
}
