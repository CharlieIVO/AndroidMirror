using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// "¿Mantener esta configuración de pantalla?" con cuenta regresiva (como en Windows).
/// Si el usuario no confirma a tiempo, DialogResult = false.
/// </summary>
public sealed class KeepChangesDialog : Window
{
    private int _remaining;
    private readonly TextBlock _countdown;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public KeepChangesDialog(Window owner, string description, int seconds = 15)
    {
        Owner = owner;
        _remaining = seconds;
        Title = "Android Mirror";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Topmost = true;
        ThemeManager.Attach(this);

        _countdown = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        _countdown.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");

        var keep = new Button { Content = Loc.T("Mantener cambios"), Style = (Style)Application.Current.Resources["PrimaryButton"], MinWidth = 140, IsDefault = true };
        keep.Click += (_, _) => { DialogResult = true; };
        var revert = new Button { Content = Loc.T("Revertir"), MinWidth = 100, Margin = new Thickness(8, 3, 0, 3), IsCancel = true };
        revert.Click += (_, _) => { DialogResult = false; };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            MaxWidth = 420,
            Children =
            {
                new TextBlock { Text = Loc.T("¿Mantener esta configuración de pantalla?"), FontSize = 15, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) },
                _countdown,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 14, 0, 0),
                    Children = { keep, revert },
                },
            },
        };

        UpdateText();
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            UpdateText();
            if (_remaining <= 0)
            {
                _timer.Stop();
                DialogResult = false;
            }
        };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateText() =>
        _countdown.Text = Loc.F("Se revertirá automáticamente en {0} s.", _remaining);
}
