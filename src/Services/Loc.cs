using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace AndroidMirror.Services;

/// <summary>
/// Idiomas: Español (México) es el idioma base (los textos del código y del XAML están en español);
/// para inglés se traduce con el diccionario de <see cref="LocStrings"/>.
/// </summary>
public static class Loc
{
    public const string Spanish = "es-MX";
    public const string English = "en";

    public static string Language { get; private set; } = Spanish;
    public static bool IsEnglish => Language == English;

    public static void SetLanguage(string language) =>
        Language = language == English ? English : Spanish;

    /// <summary>Traduce un texto en español al idioma actual.</summary>
    public static string T(string es) =>
        IsEnglish && (LocStrings.En.TryGetValue(es, out var en) || LocStringsV14.En.TryGetValue(es, out en)
                      || LocStringsV15.En.TryGetValue(es, out en) || LocStringsV18.En.TryGetValue(es, out en)
                      || LocStringsV21.En.TryGetValue(es, out en)) ? en : es;

    /// <summary>Traduce y aplica string.Format.</summary>
    public static string F(string es, params object?[] args) => string.Format(T(es), args);

    // ------------------------------------------------------------------
    // Traducción de los textos fijos de una ventana (XAML)
    // ------------------------------------------------------------------
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, string>> Originals = new();

    /// <summary>
    /// Recorre la ventana y traduce Text / Content / Header / ToolTip / Title.
    /// Los elementos cuyo nombre está en <paramref name="skipNames"/> (textos que cambia el código) se omiten.
    /// </summary>
    public static void Apply(DependencyObject root, ISet<string> skipNames)
    {
        Walk(root, skipNames);
    }

    private static void Walk(DependencyObject node, ISet<string> skip)
    {
        if (node is FrameworkElement { Name: { Length: > 0 } name } && skip.Contains(name)) return;

        switch (node)
        {
            case Window w:
                w.Title = Translate(w, "Title", w.Title);
                break;
            // Textos con formato mixto (varios Run, p. ej. el título "Android Mirror") no se tocan: se perdería el formato
            case TextBlock tb when tb.Inlines.Count <= 1:
                tb.Text = Translate(tb, "Text", tb.Text);
                break;
            case HeaderedContentControl hc when hc.Header is string h:
                hc.Header = Translate(hc, "Header", h);
                break;
        }
        if (node is ContentControl { Content: string c } cc and not Window)
            cc.Content = Translate(cc, "Content", c);
        if (node is FrameworkElement { ToolTip: string tip } fe)
            fe.ToolTip = Translate(fe, "ToolTip", tip);

        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject d) Walk(d, skip);
    }

    private static string Translate(DependencyObject obj, string property, string current)
    {
        var map = Originals.GetOrCreateValue(obj);
        if (!map.TryGetValue(property, out var original))
        {
            original = current;          // la primera vez se guarda el texto original (español)
            map[property] = original;
        }
        return T(original);
    }
}
