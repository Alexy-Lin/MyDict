using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using MyDict.Models;

namespace MyDict.Views;

public partial class WordCard : UserControl
{
    public static readonly DependencyProperty TitleSizeProperty =
        DependencyProperty.Register(nameof(TitleSize), typeof(double), typeof(WordCard), new PropertyMetadata(26.0));

    public static readonly DependencyProperty BodySizeProperty =
        DependencyProperty.Register(nameof(BodySize), typeof(double), typeof(WordCard), new PropertyMetadata(15.0));

    public double TitleSize
    {
        get => (double)GetValue(TitleSizeProperty);
        set => SetValue(TitleSizeProperty, value);
    }

    public double BodySize
    {
        get => (double)GetValue(BodySizeProperty);
        set => SetValue(BodySizeProperty, value);
    }

    /// <summary>Raised when the user clicks a related word (base form or inflection).</summary>
    public event Action<string>? WordRequested;

    public WordCard() => InitializeComponent();

    private WordView? View => DataContext as WordView;

    private void Speak_Click(object sender, RoutedEventArgs e)
    {
        if (View is { Found: true } v) App.Instance.Speech.Speak(v.Word);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        try
        {
            Clipboard.SetText(v.ToPlainText());
        }
        catch { }
    }

    private void Lemma_Click(object sender, RoutedEventArgs e)
    {
        if (View is { HasLemma: true } v) WordRequested?.Invoke(v.LemmaWord);
    }

    private void Form_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { Tag: string word }) WordRequested?.Invoke(word);
    }

    private void Word_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string word }) WordRequested?.Invoke(word);
    }
}
