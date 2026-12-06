using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The Plan tab: toolbar around <see cref="PlanCanvas"/>. It shows the design's plan and reports every change to the modeler,
    /// which keeps it in the design (so undo, saving and the .dmodel file include it).
    /// </summary>
    public partial class PlanEditorView : UserControl
    {
        private const int LongestSide = 3000;                       // pixels: enough to read a drawing, small enough to keep in the design
        private const long MaxPictureBytes = 100L * 1024 * 1024;
        private const string PictureFilter = "Drawings (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.pdf)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.pdf";

        private ModelerSettings _settings = new();
        private PlanDrawing _plan = PlanDrawing.Empty;
        private bool _showing;

        public PlanEditorView()
        {
            InitializeComponent();
            Canvas.Changed += (next, status) => Changed?.Invoke(next, status);
            Canvas.Status += text => Status?.Invoke(text);
            Canvas.SelectionChanged += ShowSizes;
            Canvas.ToolLeft += () => ChooseTool(ToolSelect);
            Canvas.ScaleAsked += AskScale;
        }

        public event Action<PlanDrawing, string?>? Changed;

        public event Action<string>? Status;

        public event Action? SettingsChanged;

        public event Action? RaiseRequested;

        public event Action? ExportRequested;

        private static string Title => Loc.T("Str_Tool_dimension-modeler_Name", "3D Modeler");

        public void Init(ModelerSettings settings)
        {
            _settings = settings;
            Canvas.Grid = () => _settings.SnapGridMm;
            RefreshSettings();
        }

        /// <summary>Shows this plan (after any change of the design, undo included).</summary>
        public void Load(PlanDrawing plan)
        {
            _plan = plan;
            Canvas.Load(plan);
            _showing = true;
            SliderOpacity.Value = plan.Image?.Opacity ?? 0.6;
            _showing = false;
            Canvas.PreviewOpacity(null);
            SliderOpacity.IsEnabled = BtnRemovePicture.IsEnabled = plan.Image != null;
            BtnRaise.IsEnabled = PlanBuild.HasSomethingToRaise(plan);
            BtnDrawing.IsEnabled = !plan.IsEmpty;
            ShowSizes();
            ShowHint();
        }

        /// <summary>The unit or another setting changed.</summary>
        public void RefreshSettings()
        {
            Canvas.Unit = _settings.Unit;
            Canvas.NewThickness = _settings.PlanWallMm;
            Canvas.NewHeight = _settings.PlanWallHeightMm;
            Canvas.NewFloor = _settings.PlanFloorMm;
            ShowSizes();
            ShowHint();
            Canvas.InvalidateVisual();
        }

        public void FocusCanvas() => Canvas.Focus();

        public bool HandleKey(Key key) => Canvas.HandleKey(key);

        private void Tool_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton radio) ChooseTool(radio);
        }

        private void ChooseTool(RadioButton radio)
        {
            radio.IsChecked = true;
            if (!Enum.TryParse<PlanTool>(radio.Tag as string, out var tool)) return;
            Canvas.Tool = tool;
            Canvas.Focus();
            ShowHint();
        }

        private void ShowHint()
        {
            var (key, fallback) = Canvas.Tool switch
            {
                PlanTool.Wall => ("Str_Modeler_Plan_HintWall", "Click the corners of the wall. Click the first one, double-click or press Enter to finish · Shift keeps it straight · Backspace undoes a corner."),
                PlanTool.Room => ("Str_Modeler_Plan_HintRoom", "Click two opposite corners (or drag): four walls."),
                PlanTool.Floor => ("Str_Modeler_Plan_HintFloor", "Click the corners of the floor, then the first one again (or Enter)."),
                PlanTool.Line => ("Str_Modeler_Plan_HintLine", "Lines stay on the drawing only. Double-click or Enter to finish."),
                PlanTool.Scale => ("Str_Modeler_Plan_HintScale", "Click the two ends of a length you know on the picture, then type how long it really is."),
                _ => _plan.IsEmpty
                    ? ("Str_Modeler_Plan_HintEmpty", "Add a picture of your drawing, set its scale, then draw the walls over it. Or just start drawing.")
                    : ("Str_Modeler_Plan_Hint", "Click picks, drag moves a corner or the whole line, Delete removes · right-drag moves the view, wheel zooms."),
            };
            string text = Loc.T(key, fallback);
            if (_plan.Image is { Calibrated: false } && Canvas.Tool != PlanTool.Scale)
                text = Loc.T("Str_Modeler_Plan_NotScaled", "The picture has no real scale yet: use Set scale first.") + "\n" + text;
            TxtPlanHint.Text = text;
        }

        // =================================================================
        //  Wall and floor sizes
        // =================================================================

        private void ShowSizes()
        {
            var picked = Canvas.Selected;
            string Show(double mm) => LengthFormat.Number(mm, _settings.Unit) + " " + LengthFormat.Suffix(_settings.Unit);
            TxtWall.Text = Show(picked is { Kind: PlanKind.Wall } ? picked.Thickness : _settings.PlanWallMm);
            TxtHeight.Text = Show(picked is { Kind: PlanKind.Wall } ? picked.Height : _settings.PlanWallHeightMm);
            TxtFloor.Text = Show(picked is { Kind: PlanKind.Floor } ? picked.Height : _settings.PlanFloorMm);
        }

        private void Size_LostFocus(object sender, RoutedEventArgs e) => ReadSize((TextBox)sender);

        private void Size_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            ReadSize((TextBox)sender);
            Canvas.Focus();
            e.Handled = true;
        }

        /// <summary>A typed size changes the picked wall or floor; it is also what the next ones get.</summary>
        private void ReadSize(TextBox box)
        {
            string which = (string)box.Tag;
            double max = which == "wall" ? PlanEdit.MaxThickness : SceneEdit.MaxSize;
            string before = box.Text;
            if (!LengthFormat.TryParseMm(before, _settings.Unit, out double mm) || mm < PlanEdit.MinThickness || mm > max)
            {
                ShowSizes();
                return;
            }
            var picked = Canvas.Selected;
            // a box left as it was shown keeps the exact value
            double shown = which switch
            {
                "wall" => picked is { Kind: PlanKind.Wall } ? picked.Thickness : _settings.PlanWallMm,
                "height" => picked is { Kind: PlanKind.Wall } ? picked.Height : _settings.PlanWallHeightMm,
                _ => picked is { Kind: PlanKind.Floor } ? picked.Height : _settings.PlanFloorMm,
            };
            if (before == LengthFormat.Number(shown, _settings.Unit) + " " + LengthFormat.Suffix(_settings.Unit)) return;

            if (which == "wall") _settings.PlanWallMm = mm;
            else if (which == "height") _settings.PlanWallHeightMm = mm;
            else _settings.PlanFloorMm = mm;
            SettingsChanged?.Invoke();

            PlanItem? next = (which, picked?.Kind) switch
            {
                ("wall", PlanKind.Wall) => picked! with { Thickness = mm },
                ("height", PlanKind.Wall) => picked! with { Height = mm },
                ("floor", PlanKind.Floor) => picked! with { Height = mm },
                _ => null,
            };
            RefreshSettings();
            if (next != null) Changed?.Invoke(PlanEdit.Replace(_plan, next), null);
        }

        // =================================================================
        //  The reference picture and its scale
        // =================================================================

        private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_showing && Canvas != null) Canvas.PreviewOpacity(e.NewValue);
        }

        private void Opacity_Commit(object sender, RoutedEventArgs e)
        {
            if (_plan.Image is not { } image || Math.Abs(image.Opacity - SliderOpacity.Value) < 0.005) return;
            Changed?.Invoke(_plan with { Image = image with { Opacity = SliderOpacity.Value } }, null);
        }

        private void BtnRemovePicture_Click(object sender, RoutedEventArgs e)
        {
            if (_plan.Image != null)
                Changed?.Invoke(_plan with { Image = null }, Loc.T("Str_Modeler_Plan_PictureRemoved", "Picture removed. Ctrl+Z brings it back."));
        }

        private void BtnPlanFit_Click(object sender, RoutedEventArgs e) => Canvas.Fit();

        private void BtnRaise_Click(object sender, RoutedEventArgs e) => RaiseRequested?.Invoke();

        private void BtnDrawing_Click(object sender, RoutedEventArgs e) => ExportRequested?.Invoke();

        private void AskScale(OutlinePoint a, OutlinePoint b)
        {
            double now = PlanEdit.Distance(a, b);
            if (now < 1e-6) return;
            string? typed = TextPromptDialog.Ask(Title,
                Loc.F("Str_Modeler_Plan_ScalePrompt", "How long is that really? (a number, or with a unit: 3.5 m, 120 cm). It reads {0} now.", LengthFormat.Format(now, _settings.Unit)),
                LengthFormat.Number(now, _settings.Unit));
            if (typed == null) return;
            if (!LengthFormat.TryParseMm(typed, _settings.Unit, out double mm) || mm <= 0 || mm / now > 10000 || mm / now < 0.0001)
            {
                Status?.Invoke(Loc.T("Str_Modeler_Plan_BadLength", "That is not a length I can use."));
                return;
            }
            Changed?.Invoke(PlanEdit.Calibrate(_plan, a, b, mm), Loc.F("Str_Modeler_Plan_Scaled", "Scale set: that stretch is {0}.", LengthFormat.Format(mm, _settings.Unit)));
            Canvas.Fit();
            ChooseTool(ToolSelect);
        }

        private async void BtnPicture_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = Title, Filter = PictureFilter };
            if (dialog.ShowDialog() == true) await AddPictureAsync(dialog.FileName);
        }

        /// <summary>Puts a picture or a PDF page under the drawing. Its scale is a guess until Set scale is used.</summary>
        private async Task AddPictureAsync(string path)
        {
            string name = Path.GetFileName(path);
            BtnPicture.IsEnabled = false;
            try
            {
                if (new FileInfo(path).Length > MaxPictureBytes)
                {
                    Status?.Invoke(Loc.T("Str_Modeler_Plan_TooBig", "That file is too big."));
                    return;
                }
                Status?.Invoke(Loc.F("Str_Modeler_Importing", "Reading {0}...", name));
                (byte[] Data, int Width, int Height, double MmPerPixel) read;
                if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    using var pdf = await PdfExtrasManager.PageRenderer.OpenAsync(path, null);
                    int page = 0;
                    if (pdf.PageCount > 1)
                    {
                        string? typed = TextPromptDialog.Ask(Title, Loc.F("Str_Modeler_Plan_PagePrompt", "Which page holds the drawing? (1 to {0})", pdf.PageCount), "1", 6);
                        if (typed == null) return;
                        page = int.TryParse(typed, out int n) ? Math.Clamp(n, 1, pdf.PageCount) - 1 : 0;
                    }
                    var (points, _) = pdf.SizeOf(page);
                    var picture = await pdf.RenderAsync(page, LongestSide, CancellationToken.None);
                    // a first guess: a 1:100 drawing at its paper size (a page's size is in 96ths of an inch)
                    read = (Png(picture), picture.PixelWidth, picture.PixelHeight, points * 25.4 / 96 * 100 / picture.PixelWidth);
                }
                else read = await Task.Run(() => ReadPicture(path));

                var image = new PlanImage(PlanEdit.KeyFor(read.Data), read.Data, read.Width, read.Height, read.MmPerPixel,
                    -read.Width * read.MmPerPixel / 2, -read.Height * read.MmPerPixel / 2, 0.6);
                Changed?.Invoke(_plan with { Image = image }, Loc.F("Str_Modeler_Plan_Added", "Added {0}. Now use Set scale: click the two ends of a length you know.", name));
                Canvas.Fit();
                ChooseTool(ToolScale);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException
                or System.Runtime.InteropServices.COMException or OutOfMemoryException or OverflowException)
            {
                Log.Info($"Plan picture not read: {ex.Message}");
                Status?.Invoke(Loc.F("Str_Modeler_OpenFailed", "Couldn't open that design: {0}", ex.Message));
            }
            finally
            {
                BtnPicture.IsEnabled = true;
            }
        }

        /// <summary>The picture's bytes to keep: a small PNG or JPEG as it is, anything else (or a very large one) redrawn as PNG. Guessed 10 m wide.</summary>
        private static (byte[] Data, int Width, int Height, double MmPerPixel) ReadPicture(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource source = decoder.Frames[0];
            int longest = Math.Max(source.PixelWidth, source.PixelHeight);
            bool keep = longest <= LongestSide && bytes.Length <= 8 * 1024 * 1024 && decoder is PngBitmapDecoder or JpegBitmapDecoder;
            if (longest > LongestSide)
            {
                double f = (double)LongestSide / longest;
                source = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(f, f));
            }
            var data = keep ? bytes : Png(source);
            return (data, source.PixelWidth, source.PixelHeight, 10000.0 / source.PixelWidth);
        }

        private static byte[] Png(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
    }
}
