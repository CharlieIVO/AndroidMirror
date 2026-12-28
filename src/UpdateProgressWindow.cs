using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// (v1.9.2) Ventana de avance de la actualización: muestra el paso actual, una barra de progreso y la lista de pasos
/// (hechos ✔, en curso ▶, pendientes ○) para saber qué está haciendo la app. Se muestra sola aunque la ventana principal
/// esté oculta en la bandeja.
/// </summary>
public sealed class UpdateProgressWindow : Window
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _step = new();
    private readonly TextBlock _detail = new();
    private readonly ProgressBar _bar = new() { Height = 8, Minimum = 0, Maximum = 100, IsIndeterminate = true };
    private readonly StackPanel _list = new();
    private readonly Button _close = new();
    private readonly List<(string Key, TextBlock Text)> _steps = [];
    private bool _finished;

    public UpdateProgressWindow(string versionText, IEnumerable<(string Key, string Label)> steps)
    {
        Title = Loc.T("Actualizando Android Mirror");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;
        ThemeManager.Attach(this);
        SetResourceReference(BackgroundProperty, "AmWindowBg");
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* sin ícono */ }

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 20) };
        _title.Text = Loc.T("Actualizando Android Mirror") + (versionText.Length > 0 ? "  ·  " + versionText : "");
        _title.FontSize = 17;
        _title.FontWeight = FontWeights.SemiBold;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        root.Children.Add(_title);

        _step.FontSize = 13;
        _step.Margin = new Thickness(0, 14, 0, 8);
        _step.TextWrapping = TextWrapping.Wrap;
        _step.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        root.Children.Add(_step);

        _bar.SetResourceReference(Control.ForegroundProperty, "AmAccent");
        root.Children.Add(_bar);

        _detail.FontSize = 11;
        _detail.Margin = new Thickness(0, 6, 0, 0);
        _detail.MinHeight = 16;
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        root.Children.Add(_detail);

        _list.Margin = new Thickness(0, 14, 0, 0);
        foreach (var (key, label) in steps)
        {
            var t = new TextBlock { Text = "○  " + label, FontSize = 12, Margin = new Thickness(0, 2, 0, 2) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
            _steps.Add((key, t));
            _list.Children.Add(t);
        }
        root.Children.Add(_list);

        var note = new TextBlock
        {
            Text = Loc.T("No cierres esta ventana. La app se reiniciará sola al terminar."),
            FontSize = 11, Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap,
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        root.Children.Add(note);

        _close.Content = Loc.T("Cerrar");
        _close.HorizontalAlignment = HorizontalAlignment.Right;
        _close.Margin = new Thickness(0, 14, 0, 0);
        _close.MinWidth = 90;
        _close.Visibility = Visibility.Collapsed;
        _close.Click += (_, _) => Close();
        root.Children.Add(_close);

        Content = root;
        Closing += (_, e) => { if (!_finished) e.Cancel = true; };   // no se puede cerrar a medias
    }

    /// <summary>Marca el paso <paramref name="key"/> como en curso (los anteriores quedan hechos).</summary>
    public void SetStep(string key, string text, double? percent = null, string detail = "")
    {
        var reached = false;
        foreach (var (k, t) in _steps)
        {
            var label = t.Text.Length > 3 ? t.Text[3..] : t.Text;
            if (k == key) { t.Text = "▶  " + label; t.FontWeight = FontWeights.SemiBold; t.SetResourceReference(TextBlock.ForegroundProperty, "AmText"); reached = true; }
            else if (!reached) { t.Text = "✔  " + label; t.FontWeight = FontWeights.Normal; t.SetResourceReference(TextBlock.ForegroundProperty, "AmText2"); }
            else { t.Text = "○  " + label; t.FontWeight = FontWeights.Normal; }
        }
        _step.Text = text;
        SetProgress(percent, detail);
    }

    public void SetProgress(double? percent, string detail = "")
    {
        if (percent is double p)
        {
            _bar.IsIndeterminate = false;
            _bar.Value = Math.Clamp(p, 0, 100);
        }
        else _bar.IsIndeterminate = true;
        _detail.Text = detail;
    }

    /// <summary>Terminó con error: muestra el motivo y deja cerrar la ventana.</summary>
    public void Fail(string message)
    {
        _finished = true;
        _bar.IsIndeterminate = false;
        _bar.Value = 0;
        _step.Text = Loc.T("No se pudo completar la actualización.");
        _detail.Text = message;
        _detail.Foreground = (Brush)FindResource("AmDanger");
        _close.Visibility = Visibility.Visible;
    }

    /// <summary>Cierra la ventana sin preguntar (al terminar bien).</summary>
    public void Finish()
    {
        _finished = true;
        try { Close(); } catch { /* ya cerrada */ }
    }
}
