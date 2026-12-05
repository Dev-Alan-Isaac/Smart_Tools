using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controls;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The memorial card for Toxy (typing "toxy" in Home's search or Ctrl+K, see <see cref="Controllers.MemorialEgg"/>), shown as a modal
    /// with <see cref="Show"/>. Same design as the Fail Reporter's MementoView.
    ///
    /// PhotoPath / BackgroundImagePath are relative to the app's folder. A missing or unreadable file falls back to a paw in the frame and
    /// the plain card colour; it never crashes.
    /// </summary>
    public partial class MemorialView : UserControl
    {
        private const string PhotoPath = @"Images\Memento.jpeg";
        private const string BackgroundImagePath = @"Images\Memento-bg.png";
        private const int HeartCount = 9;

        private readonly Action _close;

        private MemorialView(Action close)
        {
            _close = close;
            InitializeComponent();

            bool hasPhoto = TryLoadImage(PhotoPath, 700, bitmap =>
                PhotoBorder.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill });
            IconFallback.Visibility = hasPhoto ? Visibility.Collapsed : Visibility.Visible;
            TryLoadImage(BackgroundImagePath, 1640, bitmap =>
                BackdropImage.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill });

            BtnClose.Click += (_, _) => _close();
            AppModal.CancelOnEscape(this, _close);

            Loaded += (_, _) =>
            {
                UiMotion.FadeIn(TextPanel, 6, 900);
                if (!UiMotion.Enabled) return;
                StartHeartbeat();
                StartDriftingHearts();
            };
            Unloaded += (_, _) => StopAnimations();
        }

        /// <summary>Shows the memorial over the window until it is closed (close button or Esc).</summary>
        public static void Show()
        {
            AppModal.Present(null, close =>
            {
                var view = new MemorialView(close);
                // shrinks with a small window, never grows past its own size
                return (new Viewbox { Child = view, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }, view.BtnClose);
            }, minWidth: 0, maxWidth: 820, bare: true);
        }

        private void StartHeartbeat()
        {
            var beat = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(2.4) };
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(720))));
            HeartScale.BeginAnimation(ScaleTransform.ScaleXProperty, beat);
            HeartScale.BeginAnimation(ScaleTransform.ScaleYProperty, beat);
        }

        private void StartDriftingHearts()
        {
            var rng = new Random();
            var tint = new SolidColorBrush(Color.FromArgb(0x70, 0xD9, 0x7A, 0xA0));
            tint.Freeze();
            for (var i = 0; i < HeartCount; i++)
            {
                var size = rng.Next(10, 20);
                var heart = new PackIcon
                {
                    Kind = i % 3 == 0 ? PackIconKind.Paw : PackIconKind.Heart,
                    Width = size,
                    Height = size,
                    Foreground = tint,
                    Opacity = 0
                };
                Canvas.SetLeft(heart, rng.Next(20, (int)Width - 40));
                Canvas.SetTop(heart, Height);
                HeartLayer.Children.Add(heart);

                var duration = TimeSpan.FromSeconds(rng.Next(9, 15));
                var delay = TimeSpan.FromSeconds(rng.NextDouble() * 8);

                var rise = new DoubleAnimation(Height + 10, -30, duration) { BeginTime = delay, RepeatBehavior = RepeatBehavior.Forever };
                var fade = new DoubleAnimationUsingKeyFrames { BeginTime = delay, Duration = duration, RepeatBehavior = RepeatBehavior.Forever };
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.2)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.8, KeyTime.FromPercent(0.7)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));

                heart.BeginAnimation(Canvas.TopProperty, rise);
                heart.BeginAnimation(OpacityProperty, fade);
            }
        }

        /// <summary>The endless animations stop with the card, so nothing keeps ticking after it is closed.</summary>
        private void StopAnimations()
        {
            HeartScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            HeartScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            foreach (UIElement heart in HeartLayer.Children)
            {
                heart.BeginAnimation(Canvas.TopProperty, null);
                heart.BeginAnimation(OpacityProperty, null);
            }
            HeartLayer.Children.Clear();
        }

        /// <summary>Loads a picture from the app's folder; false (nothing applied) when it is missing or cannot be read.</summary>
        private static bool TryLoadImage(string path, int decodeWidth, Action<BitmapImage> apply)
        {
            try
            {
                string fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);
                if (!File.Exists(fullPath)) return false;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = decodeWidth;
                bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                apply(bitmap);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                return false;
            }
        }
    }
}
