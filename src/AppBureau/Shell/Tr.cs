using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace AppBureau.Shell;

/// <summary>
/// Textes XAML traduits. On écrit le texte français comme d'habitude, préfixé de <c>l:Tr.</c> :
/// <code>&lt;TextBlock l:Tr.Text="Fond d'écran" /&gt;   &lt;Button l:Tr.Content="Actualiser" l:Tr.ToolTip="…" /&gt;</code>
/// La propriété réelle (Text, Content…) reçoit la traduction, et se met à jour quand la langue change.
/// </summary>
public static class Tr
{
    private enum Kind { Text, Content, Header, Placeholder, ToolTip, Name, OnContent, OffContent }

    // Éléments à retraduire au changement de langue (références faibles : rien n'est retenu en mémoire).
    private static readonly List<(WeakReference<DependencyObject> Target, Kind Kind, string French)> Targets = [];
    private static int _pruneAt = 512;

    static Tr() => Loc.Changed += Refresh;

    public static readonly DependencyProperty TextProperty = Register("Text", Kind.Text);
    public static readonly DependencyProperty ContentProperty = Register("Content", Kind.Content);
    public static readonly DependencyProperty HeaderProperty = Register("Header", Kind.Header);
    public static readonly DependencyProperty PlaceholderProperty = Register("Placeholder", Kind.Placeholder);
    public static readonly DependencyProperty ToolTipProperty = Register("ToolTip", Kind.ToolTip);
    public static readonly DependencyProperty NameProperty = Register("Name", Kind.Name);
    public static readonly DependencyProperty OnContentProperty = Register("OnContent", Kind.OnContent);
    public static readonly DependencyProperty OffContentProperty = Register("OffContent", Kind.OffContent);

    public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string v) => o.SetValue(TextProperty, v);
    public static string GetContent(DependencyObject o) => (string)o.GetValue(ContentProperty);
    public static void SetContent(DependencyObject o, string v) => o.SetValue(ContentProperty, v);
    public static string GetHeader(DependencyObject o) => (string)o.GetValue(HeaderProperty);
    public static void SetHeader(DependencyObject o, string v) => o.SetValue(HeaderProperty, v);
    public static string GetPlaceholder(DependencyObject o) => (string)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string v) => o.SetValue(PlaceholderProperty, v);
    public static string GetToolTip(DependencyObject o) => (string)o.GetValue(ToolTipProperty);
    public static void SetToolTip(DependencyObject o, string v) => o.SetValue(ToolTipProperty, v);
    public static string GetName(DependencyObject o) => (string)o.GetValue(NameProperty);
    public static void SetName(DependencyObject o, string v) => o.SetValue(NameProperty, v);
    public static string GetOnContent(DependencyObject o) => (string)o.GetValue(OnContentProperty);
    public static void SetOnContent(DependencyObject o, string v) => o.SetValue(OnContentProperty, v);
    public static string GetOffContent(DependencyObject o) => (string)o.GetValue(OffContentProperty);
    public static void SetOffContent(DependencyObject o, string v) => o.SetValue(OffContentProperty, v);

    private static DependencyProperty Register(string name, Kind kind) =>
        DependencyProperty.RegisterAttached(name, typeof(string), typeof(Tr), new PropertyMetadata(null, (o, e) =>
        {
            if (e.NewValue is not string french)
                return;
            Apply(o, kind, french);
            lock (Targets)
            {
                // Les grilles de vignettes créent beaucoup d'éléments : on ne nettoie que de temps en temps.
                // (Un même élément traduit deux fois : la dernière entrée, appliquée en dernier, l'emporte.)
                if (Targets.Count >= _pruneAt)
                {
                    Targets.RemoveAll(t => !t.Target.TryGetTarget(out _));
                    _pruneAt = Math.Max(512, Targets.Count * 2);
                }
                Targets.Add((new WeakReference<DependencyObject>(o), kind, french));
            }
        }));

    private static void Refresh()
    {
        List<(DependencyObject, Kind, string)> alive = [];
        lock (Targets)
        {
            Targets.RemoveAll(t => !t.Target.TryGetTarget(out _));
            foreach (var t in Targets)
                if (t.Target.TryGetTarget(out var o))
                    alive.Add((o, t.Kind, t.French));
        }
        foreach (var (o, kind, french) in alive)
            Apply(o, kind, french);
    }

    private static void Apply(DependencyObject o, Kind kind, string french)
    {
        var text = Loc.T(french);
        switch (kind)
        {
            case Kind.Text:
                switch (o)
                {
                    case TextBlock t: t.Text = text; break;
                    case Run r: r.Text = text; break;
                    case MenuFlyoutItem m: m.Text = text; break;
                    case SelectorBarItem s: s.Text = text; break;
                    case TextBox b: b.Text = text; break;
                }
                break;
            case Kind.Content when o is ContentControl c: c.Content = text; break;
            case Kind.Header:
                switch (o)
                {
                    case ToggleSwitch t: t.Header = text; break;
                    case ComboBox c: c.Header = text; break;
                    case Slider s: s.Header = text; break;
                    case TextBox b: b.Header = text; break;
                    case PasswordBox p: p.Header = text; break;
                }
                break;
            case Kind.Placeholder:
                switch (o)
                {
                    case TextBox b: b.PlaceholderText = text; break;
                    case AutoSuggestBox a: a.PlaceholderText = text; break;
                    case PasswordBox p: p.PlaceholderText = text; break;
                    case ComboBox c: c.PlaceholderText = text; break;
                }
                break;
            case Kind.ToolTip: ToolTipService.SetToolTip(o, text); break;
            case Kind.Name: AutomationProperties.SetName(o, text); break;
            case Kind.OnContent when o is ToggleSwitch t: t.OnContent = text; break;
            case Kind.OffContent when o is ToggleSwitch t: t.OffContent = text; break;
        }
    }
}
