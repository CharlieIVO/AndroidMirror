using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

// Sección "Ayuda": manual de usuario completo con búsqueda (contenido en Services\HelpContent.cs)
public partial class MainWindow
{
    private readonly Dictionary<string, FrameworkElement> _helpCards = [];

    /// <summary>Abre la configuración directamente en la ayuda (botón ? del panel o F1).</summary>
    private void ShowHelp()
    {
        ShowFromTray();
        ShowPage("PageHelp");
        Dispatcher.BeginInvoke(() => HelpSearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Arma las tarjetas de la ayuda en el idioma actual.</summary>
    private void BuildHelp()
    {
        if (HelpPanel == null) return;
        HelpPanel.Children.Clear();
        HelpChips.Children.Clear();
        _helpCards.Clear();

        foreach (var section in HelpContent.Sections)
        {
            var body = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 2, 0, 8) };
            var icon = new TextBlock { Text = section.Icon, Style = (Style)FindResource("Icon"), FontSize = 17, Margin = new Thickness(0, 0, 10, 0) };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AmAccent");
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = section.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(header);

            foreach (var b in section.Blocks) body.Children.Add(BuildHelpBlock(b));

            var card = new Border { Style = (Style)FindResource("Card"), Child = body, Tag = section };
            _helpCards[section.Id] = card;
            HelpPanel.Children.Add(card);

            // Acceso rápido (chip) a cada sección
            var chip = new Button
            {
                Content = section.Title,
                Style = (Style)FindResource("LinkButton"),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12,
            };
            chip.SetResourceReference(BackgroundProperty, "AmAccentSoft");
            chip.Click += (_, _) => card.BringIntoView(new Rect(0, -10, 1, 60));
            HelpChips.Children.Add(chip);
        }
        HelpSearch_Changed(HelpSearchBox, null!);
    }

    private FrameworkElement BuildHelpBlock(HelpBlock b)
    {
        TextBlock Text(string t, double size = 13) => new() { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

        switch (b.Kind)
        {
            case "li":
            {
                var row = new DockPanel { Margin = new Thickness(4, 3, 0, 3) };
                // Pasos numerados ("1. …"): el número es la viñeta
                var numbered = System.Text.RegularExpressions.Regex.Match(b.Text, @"^(\d+)\.\s+(.*)$");
                if (numbered.Success)
                {
                    var num = Text(numbered.Groups[1].Value + ".", 13);
                    num.FontWeight = FontWeights.SemiBold;
                    num.Margin = new Thickness(0, 0, 8, 0);
                    num.VerticalAlignment = VerticalAlignment.Top;
                    num.SetResourceReference(TextBlock.ForegroundProperty, "AmAccent");
                    DockPanel.SetDock(num, Dock.Left);
                    row.Children.Add(num);
                    row.Children.Add(Text(numbered.Groups[2].Value));
                    return row;
                }
                var dot = Text("•", 13);
                dot.Margin = new Thickness(0, 0, 8, 0);
                dot.VerticalAlignment = VerticalAlignment.Top;
                dot.SetResourceReference(TextBlock.ForegroundProperty, "AmAccent");
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(Text(b.Text));
                return row;
            }
            case "key":
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 3, 8, 3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = b.Key, FontWeight = FontWeights.SemiBold, FontSize = 12 },
                };
                chip.SetResourceReference(Border.BackgroundProperty, "AmControlAltBg");
                row.Children.Add(chip);
                var desc = Text(b.Text);
                Grid.SetColumn(desc, 1);
                row.Children.Add(desc);
                return row;
            }
            case "tip":
            {
                var tip = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 6, 0, 2),
                };
                tip.SetResourceReference(Border.BackgroundProperty, "AmAccentSoft");
                var row = new DockPanel();
                var bulb = new TextBlock { Text = "\uE82F", Style = (Style)FindResource("Icon"), FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
                bulb.SetResourceReference(TextBlock.ForegroundProperty, "AmAccent");
                DockPanel.SetDock(bulb, Dock.Left);
                row.Children.Add(bulb);
                row.Children.Add(Text(b.Text, 12.5));
                tip.Child = row;
                return tip;
            }
            default:
            {
                var p = Text(b.Text);
                p.Margin = new Thickness(0, 3, 0, 5);
                return p;
            }
        }
    }

    private void HelpSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (HelpPanel == null) return;
        var q = HelpSearchBox.Text.Trim();
        var visible = 0;
        foreach (var card in _helpCards.Values)
        {
            var s = (HelpSection)card.Tag;
            var match = q.Length == 0
                || s.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || s.Blocks.Any(b => b.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                     || (b.Key?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false));
            card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) visible++;
        }
        HelpChips.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HelpEmptyText.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.Folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    private void ShowActivity_Click(object sender, RoutedEventArgs e) => ShowPage("PageActivity");
}
