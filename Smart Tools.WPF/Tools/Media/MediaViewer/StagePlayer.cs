using Smart_Tools.WPF.Controllers;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Image = System.Windows.Controls.Image;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The Mixed page's player. Windows' own player does the work; a file it can't open, or plays without a picture
    /// (ProRes, for one, gives sound over a black screen), goes to VLC. The page doesn't have to know which one is on.
    /// </summary>
    internal sealed class StagePlayer
    {
        private readonly MediaElement _windows;
        private readonly Image _vlcImage;
        private VlcBackend? _vlc;
        private VlcPicture? _picture;
        private double _volume = 1, _speed = 1;
        private bool _muted, _closed;

        public StagePlayer(MediaElement windows, Image vlcImage)
        {
            _windows = windows;
            _vlcImage = vlcImage;
        }

        /// <summary>From VLC only; the Windows player's events are wired in the XAML.</summary>
        public event Action? VlcOpened;
        public event Action? VlcEnded;
        public event Action<string>? VlcFailed;

        /// <summary>The current file is VLC's (true from the moment it is handed over).</summary>
        public bool UsesVlc { get; private set; }

        /// <summary>VLC has been playing for a while and there is still nothing to see: the file only has sound.</summary>
        public bool SoundOnly => UsesVlc && _picture is { HasPicture: false } && Position > TimeSpan.FromSeconds(1.5);

        public TimeSpan Position
        {
            get => UsesVlc ? _vlc?.Position ?? TimeSpan.Zero : _windows.Position;
            set
            {
                if (!UsesVlc) _windows.Position = value;
                else if (_vlc != null) _vlc.Position = value;
            }
        }

        public TimeSpan? Duration => UsesVlc ? _vlc?.Duration : _windows.NaturalDuration.HasTimeSpan ? _windows.NaturalDuration.TimeSpan : null;

        public (int Width, int Height) VideoSize => UsesVlc ? _picture?.Size ?? default : (_windows.NaturalVideoWidth, _windows.NaturalVideoHeight);

        public double SpeedRatio
        {
            set
            {
                _speed = value;
                if (UsesVlc) _vlc?.SetSpeed(value);
                else _windows.SpeedRatio = value;
            }
        }

        public double Volume
        {
            set
            {
                _volume = value;
                _windows.Volume = value;
                if (UsesVlc) _vlc?.SetVolume(value);
            }
        }

        public bool IsMuted
        {
            get => _muted;
            set
            {
                _muted = value;
                _windows.IsMuted = value;
                if (UsesVlc) _vlc?.SetMute(value);
            }
        }

        public void Open(string path)
        {
            _windows.Source = new Uri(path);
            _windows.SpeedRatio = _speed;
            _windows.Play();
        }

        public void Play()
        {
            if (UsesVlc) _vlc?.Play();
            else _windows.Play();
        }

        public void Pause()
        {
            if (UsesVlc) _vlc?.Pause();
            else _windows.Pause();
        }

        /// <summary>Stops at the end of a file, which stays loaded: Play starts it again.</summary>
        public void Stop()
        {
            if (!UsesVlc) _windows.Stop();   // VLC has stopped by itself there
        }

        /// <summary>Stops and lets go of the file; the next one starts with Windows' player again.</summary>
        public void Close()
        {
            _windows.Stop();
            _windows.Source = null;
            if (!UsesVlc) return;
            UsesVlc = false;
            _vlcImage.Visibility = Visibility.Collapsed;
            if (_vlc == null) return;
            // VLC's volume and mute belong to the whole app: put them back, or Windows' player would stay quiet too.
            _vlc.SetVolume(1);
            _vlc.SetMute(false);
            _vlc.Stop();
            _picture?.Clear();
        }

        /// <summary>Called by the page's timer (VLC reports what happens this way).</summary>
        public void Poll()
        {
            if (UsesVlc) _vlc?.Poll();
        }

        /// <summary>
        /// Hands the file to VLC. Null when VLC has taken it (what follows arrives as events), else why it can't.
        /// The first start reads VLC's plugins, which can take a few seconds.
        /// </summary>
        public async Task<string?> OpenWithVlcAsync(string path, Func<bool> stillWanted)
        {
            _windows.Stop();
            _windows.Source = null;
            _windows.Visibility = Visibility.Collapsed;
            UsesVlc = true;
            try
            {
                string? error = await Task.Run(VlcPlayer.EnsureLoaded);
                if (error != null) return error;
                if (_closed || !stillWanted()) return null;

                if (_vlc == null)
                {
                    _picture = new VlcPicture(_vlcImage);
                    _vlc = new VlcBackend(_picture, _vlcImage);
                    _vlc.Opened += () => VlcOpened?.Invoke();
                    _vlc.Ended += () => VlcEnded?.Invoke();
                    _vlc.Failed += message => VlcFailed?.Invoke(message);
                }
                _picture!.Clear();
                _vlcImage.Visibility = Visibility.Visible;
                _vlc.SetSpeed(_speed);
                _vlc.SetVolume(_volume);
                _vlc.SetMute(_muted);
                _vlc.Open(path);
                Log.Info($"Mixed page: VLC plays a {Path.GetExtension(path)} file that Windows' player couldn't show.");
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>The app is closing: frees VLC, with a time limit so a stuck VLC can't hold the app open.</summary>
        public void ShutDown()
        {
            _closed = true;
            if (_vlc is not { } vlc) return;
            _vlc = null;
            bool clean = vlc.Close(TimeSpan.FromSeconds(3));
            clean &= VlcPlayer.Shutdown(TimeSpan.FromSeconds(2));
            VlcShutdown.Finish(clean);
        }
    }
}
