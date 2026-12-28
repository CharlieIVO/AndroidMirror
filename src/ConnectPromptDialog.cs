using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>"Se conectó X. ¿Quieres comenzar a transmitir?" — aparece aunque la app esté en la bandeja.</summary>
public sealed class ConnectPromptDialog : Window
{
    private readonly CheckBox _remember;

    /// <summary>true si el usuario marcó "transmitir automáticamente la próxima vez".</summary>
    public bool RememberAuto => _remember.IsChecked == true;

    public ConnectPromptDialog(string model)
    {
        Title = Loc.T("Teléfono conectado");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowActivated = true;
        ThemeManager.Attach(this);

        var start = new Button
        {
            Content = Loc.T("Transmitir"),
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            MinWidth = 120,
            IsDefault = true,
        };
        start.Click += (_, _) => DialogResult = true;
        var later = new Button { Content = Loc.T("Ahora no"), MinWidth = 100, Margin = new Thickness(8, 3, 0, 3), IsCancel = true };
        later.Click += (_, _) => DialogResult = false;

        _remember = new CheckBox
        {
            Content = Loc.T("Transmitir automáticamente la próxima vez con este teléfono"),
            Margin = new Thickness(0, 12, 0, 0),
        };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            MaxWidth = 420,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "📱", FontSize = 34, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock
                        {
                            Text = Loc.F("Se conectó {0}.\n¿Quieres comenzar a transmitir la pantalla?", model),
                            FontSize = 14,
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = 340,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
                _remember,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 14, 0, 0),
                    Children = { start, later },
                },
            },
        };

        Loaded += (_, _) =>
        {
            SystemSounds.Asterisk.Play();
            Activate();
        };
    }
}
