using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Application = System.Windows.Application;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// The hidden sign-in card for tools that download from a web link (Web Video Saver, ASCII Video Maker). It stays collapsed until
    /// <see cref="Open"/> (a site asked for an account, or the user pressed Sign in). <see cref="TryRead"/> gives the <see cref="WebSignIn"/>
    /// to use for one run. What is typed is kept in memory only: <see cref="Forget"/> clears it (hosts call it when the tool is left or the
    /// window closes). Only the browser's name is remembered (in web_video.json), never anything of the login.
    /// </summary>
    public partial class WebSignInCard : UserControl
    {
        private static readonly (string Id, string Name)[] BrowserNames =
        {
            ("firefox", "Firefox"), ("edge", "Microsoft Edge"), ("chrome", "Google Chrome"), ("brave", "Brave"),
            ("opera", "Opera"), ("vivaldi", "Vivaldi"), ("chromium", "Chromium"),
        };

        private bool _loadingBrowser;
        private Action? _acceptDialog, _closeDialog;   // set while the card is shown as a dialog

        /// <summary>"Try again" (or Enter in the password box): the host runs its download again with the sign-in now typed.</summary>
        public event Action? RetryRequested;

        public WebSignInCard()
        {
            InitializeComponent();
            PasswordReveal.WrapInPlace(PwdPassword);   // masked; the eye shows it while switched on
            foreach (var (id, name) in BrowserNames) CmbBrowser.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        }

        public bool IsOpen => Visibility == Visibility.Visible;

        /// <summary>Shows the card, with why it is needed (null = the user opened it).</summary>
        public void Open(string? why)
        {
            if (CmbBrowser.SelectedItem == null) SelectBrowser(WebVideoManager.LoadSettings().Browser);
            TxtWhy.Text = why ?? (TryFindResource("Str_WebVideo_SignInIntro") as string ?? "");
            Visibility = Visibility.Visible;
            if (RadioPassword.IsChecked == true) (TxtUser.Text.Length == 0 ? (IInputElement)TxtUser : PwdPassword).Focus();
        }

        /// <summary>
        /// Shows the card as a dialog over the window and waits. True = its button was pressed with everything filled in, and the sign-in
        /// is kept for <see cref="TryRead"/>; false = it was closed, and what was typed is forgotten. <paramref name="retry"/> names the
        /// button: "Try again" after a refused download, "Use this sign-in" when the user opened it.
        /// </summary>
        public bool ShowDialog(string? why, bool retry)
        {
            Open(why);
            Frame.Style = null;   // the dialog draws the card
            TxtRetry.SetResourceReference(TextBlock.TextProperty, retry ? "Str_WebVideo_SignInRetry" : "Str_WebVideo_SignInUse");
            bool accepted = false;
            var holder = new Border { Child = this };
            Views.AppModal.Present(null, close =>
            {
                _acceptDialog = () =>
                {
                    if (TryRead(out _, out string? problem)) { accepted = true; close(); }
                    else TxtWhy.Text = problem ?? "";
                };
                _closeDialog = close;
                Views.AppModal.CancelOnEscape(holder, close);
                return (holder, TxtUser.Text.Length == 0 ? TxtUser : PwdPassword);
            }, minWidth: 560, maxWidth: 620);
            _acceptDialog = _closeDialog = null;
            holder.Child = null;   // free the card for the next time
            if (!accepted) Forget();
            return accepted;
        }

        /// <summary>Clears everything typed and hides the card.</summary>
        public void Forget()
        {
            PwdPassword.Clear();
            TxtUser.Clear();
            TxtCookies.Clear();
            Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// The sign-in to use: <see cref="WebSignIn.None"/> while the card is hidden. False, with <paramref name="problem"/> (a sentence in the
        /// user's language), when the card is open but not filled in.
        /// </summary>
        public bool TryRead(out WebSignIn signIn, out string? problem)
        {
            signIn = WebSignIn.None;
            problem = null;
            if (!IsOpen) return true;
            if (RadioPassword.IsChecked == true)
            {
                if (TxtUser.Text.Trim().Length == 0 || PwdPassword.Password.Length == 0)
                {
                    problem = Text("Str_WebVideo_SignInMissing", "Type the user name and the password, or close the sign-in card.");
                    (TxtUser.Text.Trim().Length == 0 ? (IInputElement)TxtUser : PwdPassword).Focus();
                    return false;
                }
                signIn = new WebSignIn(WebSignInKind.Password, User: TxtUser.Text.Trim(), Password: PwdPassword.Password);
                return true;
            }
            if (RadioBrowser.IsChecked == true)
            {
                signIn = new WebSignIn(WebSignInKind.Browser, Browser: (CmbBrowser.SelectedItem as ComboBoxItem)?.Tag as string ?? "firefox");
                return true;
            }
            string file = TxtCookies.Text.Trim().Trim('"');
            if (file.Length == 0 || !File.Exists(file))
            {
                problem = Text("Str_WebVideo_CookiesMissing", "Choose the cookies.txt file, or close the sign-in card.");
                return false;
            }
            signIn = new WebSignIn(WebSignInKind.CookiesFile, CookiesFile: file);
            return true;
        }

        /// <summary>The text for what the host reports after a failed sign-in or a site that wants one, so both tools say the same words.</summary>
        public static string Describe(WebVideoProblem problem, WebSignInKind tried) => problem switch
        {
            WebVideoProblem.WrongSignIn => Text("Str_WebVideo_SignInRefused", "The site refused this sign-in. Check the user name and password (or that the browser is signed in), then try again."),
            _ when tried == WebSignInKind.None => Text("Str_WebVideo_SignInNeeded", "This video is only shown to signed-in accounts. Sign in below and press Try again. For YouTube, use Browser login or a cookies file: YouTube does not accept a password from tools."),
            _ => Text("Str_WebVideo_SignInNotEnough", "Even with this sign-in the site does not show the video. The account may not have access, or the browser may not be signed in to this site."),
        };

        private static string Text(string key, string fallback) => Application.Current?.TryFindResource(key) as string ?? fallback;

        private void SelectBrowser(string id)
        {
            _loadingBrowser = true;
            foreach (var item in CmbBrowser.Items.OfType<ComboBoxItem>())
                if (item.Tag as string == id) { CmbBrowser.SelectedItem = item; break; }
            if (CmbBrowser.SelectedItem == null) CmbBrowser.SelectedIndex = 0;
            _loadingBrowser = false;
        }

        private void Kind_Changed(object sender, RoutedEventArgs e)
        {
            if (PanelPassword == null) return;   // raised while the page is still being built
            PanelPassword.Visibility = RadioPassword.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelBrowser.Visibility = RadioBrowser.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelCookies.Visibility = RadioCookies.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Browser_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingBrowser || (CmbBrowser.SelectedItem as ComboBoxItem)?.Tag is not string id) return;
            var settings = WebVideoManager.LoadSettings();
            settings.Browser = id;   // only the browser's name is remembered
            WebVideoManager.SaveSettings(settings);
        }

        private void BtnBrowseCookies_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = Text("Str_WebVideo_CookiesFile", "Cookies file (cookies.txt)"),
                Filter = Text("Str_WebVideo_CookiesFilter", "Cookies file|*.txt|All files|*.*"),
            };
            if (dialog.ShowDialog() == true) TxtCookies.Text = dialog.FileName;
        }

        private void PwdPassword_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Accept();
        }

        private void BtnRetry_Click(object sender, RoutedEventArgs e) => Accept();

        private void Accept()
        {
            if (_acceptDialog != null) _acceptDialog();
            else RetryRequested?.Invoke();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (_closeDialog != null) _closeDialog();   // ShowDialog forgets on the way out
            else Forget();
        }
    }
}
