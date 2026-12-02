using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SimpleMusicPro.Editing;

namespace SimpleMusicPro.App;

/// <summary>
/// Asks what a blank score starts with: its title, time signature, key, tempo and how many bars. Everything can be
/// changed afterwards except the time and key (the number of bars in the panel).
/// </summary>
public sealed class NewScoreWindow : Window
{
    private static (string Name, int Numerator, int Denominator)[] Times => BlankChoices.Times;
    private static (string Name, int Sharps)[] Keys => BlankChoices.Keys;

    private readonly TextBox _title = new(), _tempo = new() { Text = BlankChoices.DefaultTempo.ToString() }, _bars = new() { Text = BlankChoices.DefaultBars.ToString() };
    private readonly ComboBox _time = new(), _key = new();

    public ScoreSession? Result { get; private set; }

    public NewScoreWindow()
    {
        Title = "New score";
        SizeToContent = SizeToContent.Height;
        Width = 380;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BarBrush");
        Foreground = (Brush)Application.Current.FindResource("GreenBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 15.5;

        foreach (var t in Times) _time.Items.Add(t.Name);
        _time.SelectedIndex = 0;
        foreach (var k in Keys) _key.Items.Add(k.Name);
        _key.SelectedIndex = 0;

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        void Field(string label, Control box)
        {
            panel.Children.Add(new TextBlock { Text = label, Foreground = (Brush)Application.Current.FindResource("GreenDimBrush") });
            box.Margin = new Thickness(0, 2, 0, 10);
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            panel.Children.Add(box);
        }
        Field("Title", _title);
        Field("Time signature", _time);
        Field("Key", _key);
        Field("Tempo (beats a minute)", _tempo);
        Field("Bars (more can be added later)", _bars);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var ok = new Button { Content = "Start", IsDefault = true, Margin = new Thickness(0, 0, 6, 0), MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => Start();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => Keyboard.Focus(_title);
    }

    private void Start()
    {
        if (!double.TryParse(_tempo.Text.Trim(), out double tempo) || tempo is < 20 or > 400)
        {
            MessageBox.Show(this, "The tempo is a number of beats a minute, from 20 to 400.", "New score", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!int.TryParse(_bars.Text.Trim(), out int bars) || bars < 1 || bars > ScoreSession.MaxBars)
        {
            MessageBox.Show(this, $"The bars are a number from 1 to {ScoreSession.MaxBars}.", "New score", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var time = Times[Math.Max(0, _time.SelectedIndex)];
        var key = Keys[Math.Max(0, _key.SelectedIndex)];
        Result = ScoreSession.Blank(_title.Text, time.Numerator, time.Denominator, key.Sharps, false, tempo, bars);
        DialogResult = true;
    }
}
