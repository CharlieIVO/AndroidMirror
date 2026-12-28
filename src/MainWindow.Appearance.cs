using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

// Apariencia (tema, acento, Mica) y navegación entre secciones de la configuración
public partial class MainWindow
{
    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList?.SelectedItem is not ListBoxItem { Tag: string page } || ContentArea == null) return;
        foreach (UIElement child in ContentArea.Children)
            if (child is FrameworkElement fe)
            {
                fe.Visibility = fe.Name == page ? Visibility.Visible : Visibility.Collapsed;
                if (fe.Name == page && fe is ScrollViewer sv) sv.ScrollToTop();
            }
        // (v1.8) Archivos y Apps cargan el teléfono seleccionado al mostrarse
        OnSectionShown(page);
    }

    /// <summary>Muestra una sección (p. ej. "PageActivity").</summary>
    private void ShowPage(string page)
    {
        var item = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag as string == page);
        if (item != null) NavList.SelectedItem = item;
    }

    private static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);

    /// <summary>Mosaicos de tema y círculos de color de acento.</summary>
    private void BuildAppearanceUi()
    {
        if (ThemeTiles == null) return;
        ThemeTiles.Children.Clear();
        var modes = new (string Id, string Name, Color Bg, Color Side, Color Card, Color Text)[]
        {
            ("light", "Claro", Hex("#F2F2F7"), Hex("#E9E9EE"), Hex("#FFFFFF"), Hex("#1C1C1E")),
            ("dark", "Oscuro", Hex("#1C1C1E"), Hex("#252527"), Hex("#2C2C2E"), Hex("#F5F5F7")),
            ("midnight", "Medianoche", Hex("#000000"), Hex("#0A0A0B"), Hex("#121214"), Hex("#F5F5F7")),
            ("system", "Automático", Hex("#F2F2F7"), Hex("#E9E9EE"), Hex("#FFFFFF"), Hex("#1C1C1E")),
        };
        var accent = (Brush)FindResource("AmAccent");
        foreach (var m in modes)
        {
            var selected = _settings.ThemeMode == m.Id;
            var preview = new Grid { Height = 74, ClipToBounds = true };
            preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            preview.ColumnDefinitions.Add(new ColumnDefinition());
            preview.Children.Add(new Border { Background = new SolidColorBrush(m.Side) });
            var content = new Border { Background = new SolidColorBrush(m.Bg) };
            Grid.SetColumn(content, 1);
            var lines = new StackPanel { Margin = new Thickness(8) };
            lines.Children.Add(new Border { Height = 10, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(m.Card), Margin = new Thickness(0, 0, 0, 5) });
            lines.Children.Add(new Border { Height = 10, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(m.Card), Margin = new Thickness(0, 0, 12, 5) });
            lines.Children.Add(new Border { Height = 8, Width = 26, CornerRadius = new CornerRadius(4), Background = accent, HorizontalAlignment = HorizontalAlignment.Left });
            content.Child = lines;
            preview.Children.Add(content);
            if (m.Id == "system")
            {
                // mitad clara / mitad oscura
                var half = new Border { Background = new SolidColorBrush(Hex("#1C1C1E")), Opacity = 0.92 };
                Grid.SetColumnSpan(half, 2);
                half.Clip = new PathGeometry([new PathFigure(new Point(120, 0), [new LineSegment(new Point(300, 0), false), new LineSegment(new Point(300, 80), false), new LineSegment(new Point(60, 80), false)], true)]);
                preview.Children.Add(half);
            }

            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(selected ? 3 : 1),
                BorderBrush = selected ? accent : (Brush)FindResource("AmBorder"),
                Child = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = preview },
                Cursor = Cursors.Hand,
                Margin = new Thickness(6, 0, 6, 0),
            };
            var tile = new StackPanel();
            tile.Children.Add(frame);
            tile.Children.Add(new TextBlock
            {
                Text = Loc.T(m.Name), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            });
            var id = m.Id;
            tile.MouseLeftButtonUp += (_, _) => SetAppearance(mode: id);
            ThemeTiles.Children.Add(tile);
        }

        AccentSwatches.Children.Clear();
        foreach (var a in ThemeManager.Accents)
        {
            var selected = _settings.Accent == a.Id;
            var dot = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand, ToolTip = Loc.T(a.Name) };
            dot.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(17),
                BorderThickness = new Thickness(selected ? 2.5 : 0),
                BorderBrush = new SolidColorBrush(ThemeManager.IsDark ? a.Dark : a.Light),
            });
            dot.Children.Add(new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(ThemeManager.IsDark ? a.Dark : a.Light),
            });
            var id = a.Id;
            dot.MouseLeftButtonUp += (_, _) => SetAppearance(accent: id);
            AccentSwatches.Children.Add(dot);
        }
        AccentNameText.Text = Loc.T(ThemeManager.CurrentAccent.Name);
        UpdateSidebarBackground();
    }

    private void SetAppearance(string? mode = null, string? accent = null)
    {
        if (mode != null) _settings.ThemeMode = mode;
        if (accent != null) _settings.Accent = accent;
        _settings.Save();
        ThemeManager.Apply(_settings.ThemeMode, _settings.Accent, _settings.Mica);
        BuildAppearanceUi();
    }

    private void Appearance_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs || MicaCheck == null) return;
        _settings.Mica = MicaCheck.IsChecked == true;
        SetAppearance();
    }

    /// <summary>Con Mica, la barra lateral deja ver el fondo translúcido del sistema.</summary>
    private void UpdateSidebarBackground()
    {
        if (SidebarBorder == null) return;
        var micaActive = _settings.Mica && Environment.OSVersion.Version.Build >= 22621;
        if (micaActive) SidebarBorder.Background = Brushes.Transparent;
        else SidebarBorder.SetResourceReference(Border.BackgroundProperty, "AmSidebarBg");
    }
}
