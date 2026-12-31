using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

public partial class MainWindow
{
    private void PositionDialogueFrame()
    {
        if (dialoguePresentation == null) return;
        var frame = dialoguePresentation.Frame;
        Point position = dialoguePresentation.FramePosition;
        double width = dialoguePresentation.FrameSize.Width;
        double height = dialoguePresentation.FrameSize.Height;
        DialoguePlaybackFrameArt.Source = frame;
        DialoguePlaybackFrameArt.Width = width;
        DialoguePlaybackFrameArt.Height = height;
        Canvas.SetLeft(DialoguePlaybackFrameArt, position.X - width / 2);
        Canvas.SetTop(DialoguePlaybackFrameArt, position.Y - height / 2);
        DialoguePlaybackText.Width = width - 40;
        DialoguePlaybackText.Height = height - 10;
        Canvas.SetLeft(DialoguePlaybackText, position.X - width / 2 + 20);
        Canvas.SetTop(DialoguePlaybackText, position.Y - height / 2 + 5);
        FitDialogueText();
    }

    private void ShowDialoguePresentationText(DialoguePreviewFrame frame)
    {
        bool intro = !string.IsNullOrWhiteSpace(frame.Introduction) && !frame.SceneEnd;
        bool wasVisible = DialoguePlaybackIntroCard.Visibility == Visibility.Visible && DialoguePlaybackIntroText.Text == frame.Introduction;
        DialoguePlaybackIntroCard.Visibility = intro ? Visibility.Visible : Visibility.Collapsed;
        DialoguePlaybackFrameArt.Visibility = frame.SceneEnd ? Visibility.Collapsed : Visibility.Visible;
        DialoguePlaybackText.Visibility = frame.SceneEnd ? Visibility.Collapsed : Visibility.Visible;
        DialoguePlaybackText.Text = frame.Lines.Count == 0
            ? Loc.T(frame.SceneEnd ? "Fim da cena" : "Evento musical sem fala") : frame.Text;
        FitDialogueText();
        int textTick = frame.Lines.Count > 0 ? frame.Lines.Min(line => line.Time) : FirstPresentationTick(frame);
        double textDelay = Math.Clamp(textTick - FirstPresentationTick(frame), 0, 120) / 60d;
        RevealDialogueElement(DialoguePlaybackFrameArt, textDelay, 0);
        RevealDialogueElement(DialoguePlaybackText, textDelay, 0);
        if (frame.SceneEnd) DialoguePlaybackSpeaker.Text = Loc.T("Fim da cena");
        if (!intro) return;
        DialoguePlaybackIntroText.Text = frame.Introduction;
        if (!wasVisible)
        {
            double delay = frame.IntroductionTime.HasValue
                ? Math.Clamp(frame.IntroductionTime.Value - FirstPresentationTick(frame), 0, 120) / 60d : 0;
            RevealDialogueElement(DialoguePlaybackIntroCard, delay, 0.20);
        }
    }

    private static int FirstPresentationTick(DialoguePreviewFrame frame)
    {
        return frame.Lines.Select(line => line.Time).Concat(frame.PortraitCues.Select(cue => cue.Time))
            .DefaultIfEmpty(0).Min();
    }

    private static void RevealDialogueElement(UIElement element, double delay, double fade)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = 1;
        if (delay <= 0 && fade <= 0) return;
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(delay))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(delay + Math.Max(0.001, fade)))));
        element.BeginAnimation(OpacityProperty, animation);
    }

    private void FitDialogueText()
    {
        var text = DialoguePlaybackText;
        if (string.IsNullOrEmpty(text.Text) || text.Width <= 0 || text.Height <= 0) return;
        var face = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
        double dpi = VisualTreeHelper.GetDpi(text).PixelsPerDip;
        double width = text.Width - 2, height = text.Height - 2;
        FormattedText Measure(string value, double size) =>
            new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.White, dpi);

        // Fit the original line breaks to the localized frame first. For very
        // long edited strings, allow wrapping and fit the resulting text block.
        double fontSize = 15;
        foreach (string line in text.Text.Split('\n'))
        {
            double lineWidth = Measure(line, 15).WidthIncludingTrailingWhitespace;
            if (lineWidth > width) fontSize = Math.Min(fontSize, 15 * width / lineWidth);
        }
        fontSize = Math.Clamp(fontSize, 10, 15);
        double low = 2, high = fontSize;
        for (int i = 0; i < 12; i++)
        {
            double candidate = (low + high) / 2;
            var measured = Measure(text.Text, candidate);
            measured.MaxTextWidth = width;
            if (measured.Height <= height) low = candidate;
            else high = candidate;
        }
        text.FontSize = low;
    }

    private void ResetDialogueImages()
    {
        foreach (var image in new[] { DialoguePlaybackLeft, DialoguePlaybackRight })
        {
            image.BeginAnimation(Canvas.LeftProperty, null);
            image.BeginAnimation(Canvas.TopProperty, null);
            image.BeginAnimation(OpacityProperty, null);
            image.Opacity = 0;
            Canvas.SetLeft(image, image == DialoguePlaybackLeft ? -98 : 402);
            Canvas.SetTop(image, 140);
        }
    }

    private static void SizeDialogueSprite(Image image, int side, DialogueLine? portrait)
    {
        if (image.Source is not BitmapSource bitmap) return;
        // Keep the complete authored ANM rectangle, including transparent margins.
        // All dialogue sheets share a logical portrait height of roughly 1024 pixels.
        double height = 270;
        double width = height * bitmap.PixelWidth / bitmap.PixelHeight;
        double previousHeight = double.IsNaN(image.Height) ? height : image.Height;
        double previousWidth = double.IsNaN(image.Width) ? width : image.Width;
        if (Math.Abs(previousHeight - height) < 0.01 && Math.Abs(previousWidth - width) < 0.01 &&
            !double.IsNaN(image.Height) && !double.IsNaN(image.Width)) return;
        double top = Canvas.GetTop(image);
        double left = Canvas.GetLeft(image);
        image.BeginAnimation(Canvas.TopProperty, null);
        image.BeginAnimation(Canvas.LeftProperty, null);
        image.Width = width;
        image.Height = height;
        Canvas.SetTop(image, top + previousHeight - height);
        // The right-hand anchor is centered on the sprite rather than on its
        // left edge; keep that anchor stable when switching expressions.
        Canvas.SetLeft(image, left + (side == 1 ? (previousWidth - width) / 2 : 0));
    }

    private void PlayDialogueMotions(DialoguePreviewFrame frame)
    {
        if (DialoguePlaybackPanel.Visibility != Visibility.Visible) return;
        bool sequential = frame.Scene == lastPresentationScene && dialoguePlaybackIndex == lastPresentationIndex + 1;
        SizeDialogueSprite(DialoguePlaybackLeft, 0, frame.LeftPortrait);
        SizeDialogueSprite(DialoguePlaybackRight, 1, frame.RightPortrait);
        if (!sequential)
        {
            ResetDialogueImages();
            // Seeking reconstructs the portrait positions from the preceding
            // commands in this scene, then plays the current transition.
            foreach (var prior in currentPreviewFrames.Take(dialoguePlaybackIndex).Where(item => item.Scene == frame.Scene))
                foreach (var cue in prior.PortraitCues)
                    ApplyDialogueMotion(cue.Side, cue.State, false, false);
        }
        foreach (int side in new[] { 0, 1 })
        {
            Image image = side == 0 ? DialoguePlaybackLeft : DialoguePlaybackRight;
            var cues = frame.PortraitCues.Where(cue => cue.Side == side).ToArray();
            if (cues.Length > 0)
            {
                ApplyDialogueMotionTrack(side, cues, FirstPresentationTick(frame));
            }
            else if (image.Source != null && image.Opacity == 0 && !frame.SceneEnd)
            {
                bool speaking = frame.Lines.Any(line => side == 0 ? line.Face is "face00" or "face01" :
                    line.Face != null && line.Face is not ("face00" or "face01"));
                ApplyDialogueMotion(side, speaking ? 3 : 4, true, false);
            }
            if (image.Source == null) image.Opacity = 0;
        }
        lastPresentationScene = frame.Scene;
        lastPresentationIndex = dialoguePlaybackIndex;
    }

    private void ApplyDialogueMotionTrack(int side, IReadOnlyList<DialoguePortraitCue> cues, int firstTick)
    {
        Image image = side == 0 ? DialoguePlaybackLeft : DialoguePlaybackRight;
        if (dialoguePresentation == null || image.Source == null) return;
        double width = image.Width, height = image.Height;
        var x = new PortraitTrack(Canvas.GetLeft(image));
        var y = new PortraitTrack(Canvas.GetTop(image));
        var opacity = new PortraitTrack(image.Opacity);

        foreach (var cue in cues.OrderBy(cue => cue.Time))
        {
            int tick = Math.Clamp(cue.Time - firstTick, 0, 600);
            if (cue.State == 0)
            {
                opacity.Interrupt(tick);
                opacity.Add(tick, 0, true);
                continue;
            }
            if (!dialoguePresentation.Motions.TryGetValue((side, cue.State), out var motion)) continue;
            x.Interrupt(tick);
            y.Interrupt(tick);
            opacity.Interrupt(tick);
            if (cue.State == 1 && motion.Start is Point start)
            {
                x.Add(tick, PortraitAnchorLeft(side, start.X, width, false), true);
                y.Add(tick, start.Y - height, true);
                opacity.Add(tick, 0, true);
            }
            bool leaving = cue.State is 2 or 5;
            Point target = motion.Target ?? motion.Start ?? (side == 0 ? new Point(30, 422) : new Point(274, 419));
            x.Add(tick + motion.MoveFrames, PortraitAnchorLeft(side, target.X, width, !leaving), motion.MoveFrames == 0);
            y.Add(tick + motion.MoveFrames, target.Y - height, motion.MoveFrames == 0);
            double finalOpacity = motion.Opacity ?? (leaving ? 0 : cue.State == 4 ? 0.5 : 1);
            int fade = leaving && motion.Opacity == null ? motion.MoveFrames : motion.FadeFrames;
            opacity.Add(tick + fade, finalOpacity, fade == 0 || (leaving && motion.Opacity == null));
        }

        x.Apply(image, Canvas.LeftProperty);
        y.Apply(image, Canvas.TopProperty);
        opacity.Apply(image, OpacityProperty);
    }

    private sealed class PortraitTrack(double initial)
    {
        private readonly List<(int Tick, double Value, bool Discrete)> points = [(0, initial, true)];

        public void Add(int tick, double value, bool discrete)
        {
            points.Add((tick, value, discrete));
        }

        public void Interrupt(int tick)
        {
            var previous = points.Last(point => point.Tick <= tick);
            int nextIndex = points.FindIndex(point => point.Tick > tick);
            double value = previous.Value;
            if (nextIndex >= 0)
            {
                var next = points[nextIndex];
                if (!next.Discrete)
                    value += (next.Value - value) * (tick - previous.Tick) / (next.Tick - previous.Tick);
                points.RemoveRange(nextIndex, points.Count - nextIndex);
            }
            Add(tick, value, false);
        }

        public void Apply(Image image, DependencyProperty property)
        {
            image.BeginAnimation(property, null);
            image.SetValue(property, points[^1].Value);
            if (points[^1].Tick == 0) return;
            var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            foreach (var point in points)
            {
                var time = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(point.Tick / 60d));
                animation.KeyFrames.Add(point.Discrete
                    ? new DiscreteDoubleKeyFrame(point.Value, time)
                    : new LinearDoubleKeyFrame(point.Value, time));
            }
            image.BeginAnimation(property, animation);
        }
    }
    private void ApplyDialogueMotion(int side, int state, bool animate, bool entrance)
    {
        Image image = side == 0 ? DialoguePlaybackLeft : DialoguePlaybackRight;
        if (dialoguePresentation == null || !dialoguePresentation.Motions.TryGetValue((side, state), out var motion))
        {
            if (state == 0) image.Opacity = 0;
            return;
        }
        double height = double.IsNaN(image.Height) ? 270 : image.Height;
        Point fallback = side == 0 ? new(30, 422) : new(274, 419);
        Point target = motion.Target ?? motion.Start ?? fallback;
        double width = double.IsNaN(image.Width) ? 164 : image.Width;
        bool leaving = state is 2 or 5;
        double targetLeft = PortraitAnchorLeft(side, target.X, width, !leaving);
        double startLeft = entrance && motion.Start.HasValue
            ? PortraitAnchorLeft(side, motion.Start.Value.X, width, false) : Canvas.GetLeft(image);
        double startY = entrance && motion.Start.HasValue ? motion.Start.Value.Y : Canvas.GetTop(image) + height;
        double targetOpacity = motion.Opacity ?? (leaving ? 0 : state == 4 ? 0.5 : 1);
        double currentOpacity = entrance ? 0 : image.Opacity;
        int frames = animate ? motion.MoveFrames : 0;
        int fade = animate ? motion.FadeFrames : 0;

        SetAnimatedDouble(image, Canvas.LeftProperty, startLeft, targetLeft, frames);
        SetAnimatedDouble(image, Canvas.TopProperty, startY - height, target.Y - height, frames);
        if (animate && leaving && motion.Opacity == null)
        {
            image.BeginAnimation(OpacityProperty, null);
            image.Opacity = targetOpacity;
            var end = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(frames / 60d), FillBehavior = FillBehavior.Stop };
            end.KeyFrames.Add(new DiscreteDoubleKeyFrame(currentOpacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            end.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(frames / 60d))));
            image.BeginAnimation(OpacityProperty, end);
        }
        else SetAnimatedDouble(image, OpacityProperty, currentOpacity, targetOpacity, fade);
    }

    private static double PortraitAnchorLeft(int side, double coordinate, double width, bool visible)
    {
        double left = coordinate - (side == 1 ? width / 2 : 0);
        return left;
    }

    private static void SetAnimatedDouble(Image image, DependencyProperty property, double from, double to, int frames)
    {
        image.BeginAnimation(property, null);
        image.SetValue(property, to);
        if (frames <= 0 || Math.Abs(from - to) < 0.001) return;
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(frames / 60d)) { FillBehavior = FillBehavior.Stop };
        image.BeginAnimation(property, animation);
    }
}
