using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Numeris.Controls;

/// <summary>Korttien yhtenäinen otsikkorivi: otsikko ja alaotsikko vasemmalla, yhteenveto oikealla.</summary>
public sealed partial class CardHeader : UserControl
{
    public CardHeader()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(CardHeader),
            new PropertyMetadata("", OnTextChanged));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(CardHeader),
            new PropertyMetadata("", OnTextChanged));

    public static readonly DependencyProperty SummaryProperty =
        DependencyProperty.Register(nameof(Summary), typeof(string), typeof(CardHeader),
            new PropertyMetadata("", OnTextChanged));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(Subtitle) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SummaryVisibility => string.IsNullOrWhiteSpace(Summary) ? Visibility.Collapsed : Visibility.Visible;

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CardHeader header)
        {
            header.Bindings.Update();
        }
    }
}
