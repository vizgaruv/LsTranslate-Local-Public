using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LsTranslate.Core;

namespace LsTranslate.App;

public partial class ChatCard : UserControl
{
    private readonly Storyboard blink = new() { RepeatBehavior = RepeatBehavior.Forever };
    private bool finished, blinking;
    private Translation? outcome;
    internal DisplayEntry? ExportEntry { get; set; }

    private readonly ChatLine line;

    public ChatCard(Message message, Settings settings)
    {
        line = message.Line;
        InitializeComponent();
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(1),
            KeyFrames =
            {
                new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500)))
            }
        };
        Storyboard.SetTarget(animation, CursorBlock);
        Storyboard.SetTargetProperty(animation, new PropertyPath(OpacityProperty));
        blink.Children.Add(animation);
        Loaded += (_, _) =>
        {
            if (!finished) { blink.Begin(this, true); blinking = true; }
        };

        Speaker.Text = message.Line.Speaker;
        Time.Text = $"LS{message.Line.Channel}  {message.Line.Time}";
        SetBody(Original, message.Line.Body);
        if (message.Mention is string name)
        {
            MentionTag.Visibility = Visibility.Visible;
            Incoming.Text = $"▶ INCOMING — TO: {name.ToUpperInvariant()}";
        }
        Apply(settings);
    }

    private static void SetBody(RichTextBox target, string text)
    {
        var inlines = ((Paragraph)target.Document.Blocks.FirstBlock!).Inlines;
        inlines.Clear();
        int start = 0;
        foreach (Match token in Regex.Matches(text, @"\{[^{}]*\}"))
        {
            if (start < token.Index) inlines.Add(new Run(text[start..token.Index]));
            var run = new Run(token.Value);
            run.SetResourceReference(TextElement.ForegroundProperty,"Token");
            inlines.Add(run);
            start = token.Index + token.Length;
        }
        if (start < text.Length) inlines.Add(new Run(text[start..]));
    }

    private void ResizeFrame(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width - .5, h = e.NewSize.Height - .5;
        FrameBase.Data = TextureLayer.Data = Frame.Data = SelfTint.Data = Geometry.Parse(FormattableString.Invariant($"M.5,.5 H{w - 14} L{w},{14} V{h} H14 L.5,{h - 14} Z"));
    }

    internal void SetTexture(Brush? brush) => TextureLayer.Fill = brush;

    public void Apply(Settings settings)
    {
        var look = settings.Look ?? new();
        bool alert = MentionTag.Visibility == Visibility.Visible;
        FrameBase.Fill = (Brush)FindResource(alert ? "AlertFill" : "PanelFill");
        Frame.Stroke = Bar.Fill = (Brush)FindResource(alert ? "Yellow" : "Neon");
        bool self = settings.IsSelf(line);
        Speaker.Text = self ? "自分 / SELF  " + line.Speaker : line.Speaker;
        Frame.StrokeThickness = self ? 2.5 : 1;
        Bar.Width = self ? 6 : 3;
        SelfTint.Visibility = self ? Visibility.Visible : Visibility.Collapsed;
        if (self) Frame.Stroke = Bar.Fill = Brushes.Aqua;
        Glow.Color = ((SolidColorBrush)Bar.Fill).Color;
        Speaker.FontFamily = Visuals.Family(look.Speaker);
        Speaker.FontSize = Appearance.Size(2,look.Speaker,15.5);
        Time.FontFamily = Visuals.Family(look.Time,"Consolas");
        Time.FontSize = Appearance.Size(3,look.Time,11.5);
        Japanese.FontFamily = Visuals.Family(look.Translation);
        Japanese.FontSize = Appearance.Size(5,look.Translation,Appearance.Legacy(settings.FontSize));
        Japanese.Document.LineHeight = 1.65 * Japanese.FontSize;
        bool primary = outcome != null && string.IsNullOrEmpty(outcome.Text);
        Original.FontFamily = Visuals.Family(look.Original);
        Original.FontSize = Appearance.Size(4,look.Original,primary ? Japanese.FontSize : 12.5);
        Original.Document.LineHeight = (primary ? 1.65 : 1.44) * Original.FontSize;
        Pending.FontFamily = CursorBlock.FontFamily = Incoming.FontFamily = Visuals.Family(look.Controls,"Consolas, Yu Gothic UI");
        Pending.FontSize = CursorBlock.FontSize = Appearance.Size(1,look.Controls,primary ? 12 : 14);
        Incoming.FontSize = Appearance.Size(1,look.Controls,11.5);
        Pending.Foreground = (Brush)FindResource(primary ? "Yellow" : "Signal");
        Original.FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal;
        Original.Foreground = primary ? Brushes.White : (Brush)FindResource("Muted");
        foreach (var body in new[] { Original, Japanese })
        {
            body.Document.FontFamily = body.FontFamily;
            body.Document.FontSize = body.FontSize;
            body.Document.FontWeight = body.FontWeight;
            body.Document.Foreground = body.Foreground;
        }
        Original.Visibility = outcome == null || outcome.ShowOriginal(settings.ShowOriginal)
            ? Visibility.Visible : Visibility.Collapsed;
        Original.IsEnabled = Original.Visibility == Visibility.Visible;
        if (!Original.IsEnabled)
            Original.Selection.Select(Original.Document.ContentStart, Original.Document.ContentStart);
    }

    public void Finish(Translation result, Settings settings)
    {
        if (finished) return;

        if (blinking) { blink.Stop(this); blinking = false; }
        CursorBlock.Visibility = Visibility.Collapsed;
        outcome = result;
        SetBody(Japanese, result.Text ?? "");
        Japanese.Visibility = result.Text == null ? Visibility.Collapsed : Visibility.Visible;
        Pending.Text = result.LocalNotice ? (result.Text == null ? "通知・原文" : "通知・定型訳") : result.Error ?? "";
        Pending.FontSize = 12;
        Pending.Foreground = (Brush)FindResource("Muted");
        Pending.Visibility = result.Error == null && !result.LocalNotice ? Visibility.Collapsed : Visibility.Visible;
        Apply(settings);
        finished = true;
    }

    internal void MarkFailed()
    {
        finished = true;
        CursorBlock.Visibility = Visibility.Collapsed;
        Japanese.Visibility = Visibility.Collapsed;
        Original.Visibility = Visibility.Visible;
        Original.IsEnabled = true;
        outcome = new(null, "表示エラー");
        Pending.Text = "表示エラー";
        Pending.Visibility = Visibility.Visible;
        if (blinking) { blink.Stop(this); blinking = false; }
    }
}
