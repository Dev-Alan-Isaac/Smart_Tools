using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Views
{
    // The thread profile editor: one tooth drawn across one pitch, with the pitch before and after shown faintly so you see how the
    // teeth follow each other. Drag a point to move it, click on the line's pitch to add one, right-click a point to remove it. The
    // first and last points stay on the pitch's edges and always share their height. "My profiles" keeps drawn teeth by name.
    public partial class DimensionModelerView
    {
        /// <summary>Opens the editor on <paramref name="start"/>; returns the drawn tooth, or null when cancelled.</summary>
        private List<ProfilePoint>? EditProfile(IReadOnlyList<ProfilePoint> start, double pitchMm, double depthMm)
        {
            var pts = start.Select(p => new ProfilePoint(p.U, p.H)).ToList();
            var original = pts.ToList();
            List<ProfilePoint>? result = null;
            int dragging = -1;
            const double Pad = 18;

            AppModal.Present(null, close =>
            {
                var stack = new StackPanel();
                stack.Children.Add(AppModal.Heading(Loc.T("Str_Modeler_ProfileTitle", "Draw the thread profile"), 6));
                var hint = new TextBlock
                {
                    Text = Loc.T("Str_Modeler_ProfileHint", "One tooth across one pitch, the axis at the bottom. Drag a point to move it, click the middle pitch to add one, right-click a point to remove it. The lowest point becomes the root and the highest the crest; Tooth depth sets the size."),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10),
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                stack.Children.Add(hint);

                var canvas = new Canvas { Height = 240, ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Cross, Focusable = true };
                var frame = new Border { Child = canvas, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(0) };
                frame.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
                frame.SetResourceReference(Border.BackgroundProperty, "InputBg");
                stack.Children.Add(frame);

                var info = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
                info.SetResourceReference(StyleProperty, "FieldLabel");
                stack.Children.Add(info);
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
                error.SetResourceReference(TextBlock.ForegroundProperty, "StatusErrorFg");
                stack.Children.Add(error);

                // ---- drawing ----
                double W() => Math.Max(10, canvas.ActualWidth - 2 * Pad);
                double Hh() => Math.Max(10, canvas.ActualHeight - 2 * Pad);
                double X(double u) => Pad + (u + 1) / 3 * W();
                double Y(double h) => Pad + (1 - h) * Hh();
                double U(double x) => (x - Pad) / W() * 3 - 1;
                double H(double y) => 1 - (y - Pad) / Hh();

                Line Rule(double x1, double y1, double x2, double y2, string brush, double thick, bool dashed)
                {
                    var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = thick, IsHitTestVisible = false };
                    line.SetResourceReference(Shape.StrokeProperty, brush);
                    if (dashed) line.StrokeDashArray = new DoubleCollection { 4, 4 };
                    return line;
                }
                TextBlock Note(string text, double x, double y)
                {
                    var t = new TextBlock { Text = text, FontSize = 10.5, IsHitTestVisible = false };
                    t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    Canvas.SetLeft(t, x);
                    Canvas.SetTop(t, y);
                    return t;
                }

                void Redraw()
                {
                    canvas.Children.Clear();
                    if (canvas.ActualWidth <= 0) return;
                    for (int k = 1; k < 24; k++)
                    {
                        double u = -1 + k / 8.0;
                        canvas.Children.Add(Rule(X(u), Pad, X(u), Pad + Hh(), "CardBorder", k % 8 == 0 ? 0 : 0.5, false));
                    }
                    canvas.Children.Add(Rule(X(0), 4, X(0), canvas.ActualHeight - 4, "TextSecondary", 1, true));
                    canvas.Children.Add(Rule(X(1), 4, X(1), canvas.ActualHeight - 4, "TextSecondary", 1, true));
                    canvas.Children.Add(Rule(Pad, Y(1), Pad + W(), Y(1), "TextSecondary", 0.8, true));
                    canvas.Children.Add(Rule(Pad, Y(0), Pad + W(), Y(0), "TextSecondary", 0.8, true));
                    canvas.Children.Add(Note(Loc.T("Str_Modeler_ProfileCrest", "crest (outside)"), Pad + 2, Y(1) - 15));
                    canvas.Children.Add(Note(Loc.T("Str_Modeler_ProfileRoot", "root (towards the axis)"), Pad + 2, Y(0) + 1));

                    // the solid part of the thread (under the line), three pitches: faint, strong, faint
                    for (int copy = -1; copy <= 1; copy++)
                    {
                        var fill = new Polygon { IsHitTestVisible = false, Opacity = copy == 0 ? 0.35 : 0.15 };
                        fill.SetResourceReference(Shape.FillProperty, "AccentColor");
                        foreach (var p in pts) fill.Points.Add(new Point(X(p.U + copy), Y(p.H)));
                        fill.Points.Add(new Point(X(1 + copy), Pad + Hh() + Pad));
                        fill.Points.Add(new Point(X(copy), Pad + Hh() + Pad));
                        canvas.Children.Add(fill);

                        var line = new Polyline { StrokeThickness = copy == 0 ? 2 : 1, IsHitTestVisible = false, Opacity = copy == 0 ? 1 : 0.45 };
                        line.SetResourceReference(Shape.StrokeProperty, "AccentColor");
                        foreach (var p in pts) line.Points.Add(new Point(X(p.U + copy), Y(p.H)));
                        canvas.Children.Add(line);
                    }
                    for (int i = 0; i < pts.Count; i++)
                    {
                        bool end = i == 0 || i == pts.Count - 1;
                        Shape dot = end ? new Rectangle { Width = 10, Height = 10 } : new Ellipse { Width = 10, Height = 10 };
                        dot.StrokeThickness = 2;
                        dot.IsHitTestVisible = false;
                        dot.SetResourceReference(Shape.StrokeProperty, "AccentColor");
                        dot.SetResourceReference(Shape.FillProperty, i == dragging ? "AccentColor" : "CardBg");
                        Canvas.SetLeft(dot, X(pts[i].U) - 5);
                        Canvas.SetTop(dot, Y(pts[i].H) - 5);
                        canvas.Children.Add(dot);
                    }
                    var problem = ThreadProfile.CheckDrawn(pts);
                    info.Text = Loc.F("Str_Modeler_ProfileInfo", "Pitch {0}, tooth depth {1}, {2} points",
                        LengthFormat.Number(pitchMm, _settings.Unit) + " " + LengthFormat.Suffix(_settings.Unit),
                        LengthFormat.Number(depthMm, _settings.Unit) + " " + LengthFormat.Suffix(_settings.Unit), pts.Count);
                    error.Visibility = problem == ThreadProfile.DrawnProblem.None ? Visibility.Collapsed : Visibility.Visible;
                    error.Text = ProblemText(problem);
                }

                int Near(Point at)
                {
                    for (int i = 0; i < pts.Count; i++)
                        if (Math.Abs(X(pts[i].U) - at.X) <= 8 && Math.Abs(Y(pts[i].H) - at.Y) <= 8) return i;
                    return -1;
                }

                // snapped to 1/80 of the pitch and 1/40 of the depth; Shift places freely
                (double U, double H) Snap(Point at)
                {
                    double u = U(at.X), h = Math.Clamp(H(at.Y), 0, 1);
                    if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                    {
                        u = Math.Round(u * 80) / 80;
                        h = Math.Round(h * 40) / 40;
                    }
                    return (u, h);
                }

                void MoveTo(int i, Point at)
                {
                    var (u, h) = Snap(at);
                    if (i == 0 || i == pts.Count - 1)
                    {
                        pts[0] = new ProfilePoint(0, h);   // the two ends are the same point a pitch apart
                        pts[^1] = new ProfilePoint(1, h);
                        return;
                    }
                    u = Math.Clamp(u, pts[i - 1].U + 0.005, pts[i + 1].U - 0.005);
                    pts[i] = new ProfilePoint(u, h);
                }

                canvas.SizeChanged += (_, _) => Redraw();
                canvas.MouseLeftButtonDown += (_, e) =>
                {
                    canvas.Focus();
                    var at = e.GetPosition(canvas);
                    int i = Near(at);
                    if (i < 0)
                    {
                        var (u, h) = Snap(at);
                        if (u <= 0.005 || u >= 0.995 || pts.Count >= ThreadProfile.MaxDrawnPoints) return;
                        int at2 = pts.FindIndex(p => p.U > u);
                        if (at2 <= 0 || u - pts[at2 - 1].U < 0.005 || pts[at2].U - u < 0.005) return;
                        pts.Insert(at2, new ProfilePoint(u, h));
                        i = at2;
                    }
                    dragging = i;
                    canvas.CaptureMouse();
                    Redraw();
                    e.Handled = true;
                };
                canvas.MouseMove += (_, e) =>
                {
                    if (dragging < 0) return;
                    MoveTo(dragging, e.GetPosition(canvas));
                    Redraw();
                };
                canvas.MouseLeftButtonUp += (_, _) =>
                {
                    dragging = -1;
                    canvas.ReleaseMouseCapture();
                    Redraw();
                };
                canvas.MouseRightButtonUp += (_, e) =>
                {
                    int i = Near(e.GetPosition(canvas));
                    if (i > 0 && i < pts.Count - 1 && pts.Count > 3)
                    {
                        pts.RemoveAt(i);
                        Redraw();
                    }
                    e.Handled = true;
                };

                // ---- my profiles ----
                var saved = new ComboBox { Margin = new Thickness(4, 0, 4, 0), MinWidth = 180 };
                saved.SetResourceReference(StyleProperty, "BareComboBox");
                void FillSaved()
                {
                    saved.Items.Clear();
                    saved.Items.Add(Loc.T("Str_Modeler_ProfileMine", "My profiles..."));
                    foreach (var s in _settings.MyProfiles) saved.Items.Add(s.Name);
                    saved.SelectedIndex = 0;
                }
                FillSaved();
                saved.SelectionChanged += (_, _) =>
                {
                    if (saved.SelectedIndex <= 0 || saved.SelectedIndex - 1 >= _settings.MyProfiles.Count) return;
                    if (ThreadProfile.Unpack(_settings.MyProfiles[saved.SelectedIndex - 1].Points) is { } loaded)
                    {
                        pts.Clear();
                        pts.AddRange(loaded);
                        Redraw();
                    }
                };
                var savedBar = new Border { Child = saved };
                savedBar.SetResourceReference(StyleProperty, "InputBarStyle");

                Button Small(PackIconKind icon, string tip, Action click)
                {
                    var b = new Button { Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = tip, Content = new PackIcon { Kind = icon, Width = 16, Height = 16 } };
                    b.SetResourceReference(StyleProperty, "ListToolButtonStyle");
                    b.Click += (_, _) => click();
                    return b;
                }
                var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                tools.Children.Add(savedBar);
                tools.Children.Add(Small(PackIconKind.ContentSaveOutline, Loc.T("Str_Modeler_ProfileSave", "Save to My profiles"), () =>
                {
                    if (ThreadProfile.CheckDrawn(pts) != ThreadProfile.DrawnProblem.None) return;
                    string? name = TextPromptDialog.Ask(Loc.T("Str_Tool_dimension-modeler_Name", "3D Modeler"), Loc.T("Str_Modeler_ProfileName", "Name for this profile"), "", 40);
                    if (string.IsNullOrWhiteSpace(name)) return;
                    _settings.MyProfiles.RemoveAll(s => string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
                    _settings.MyProfiles.Add(new SavedThreadProfile { Name = name.Trim(), Points = ThreadProfile.Pack(ThreadProfile.Normalize(pts)) });
                    ScheduleSave();
                    FillSaved();
                }));
                tools.Children.Add(Small(PackIconKind.DeleteOutline, Loc.T("Str_Modeler_ProfileDelete", "Remove the profile picked in My profiles"), () =>
                {
                    if (saved.SelectedIndex <= 0 || saved.SelectedIndex - 1 >= _settings.MyProfiles.Count) return;
                    _settings.MyProfiles.RemoveAt(saved.SelectedIndex - 1);
                    ScheduleSave();
                    FillSaved();
                }));
                tools.Children.Add(Small(PackIconKind.Restore, Loc.T("Str_Modeler_ProfileReset", "Back to the profile it had"), () =>
                {
                    pts.Clear();
                    pts.AddRange(original);
                    Redraw();
                }));
                stack.Children.Add(tools);

                void Accept()
                {
                    if (ThreadProfile.CheckDrawn(pts) != ThreadProfile.DrawnProblem.None)
                    {
                        Redraw();
                        return;
                    }
                    result = ThreadProfile.Normalize(pts);
                    close();
                }
                var ok = AppModal.MakeButton(Loc.T("Str_Modeler_ProfileUse", "Use this profile"), primary: true);
                ok.Click += (_, _) => Accept();
                var cancel = AppModal.MakeButton(AppModal.Text("Str_Vault_Cancel", "Cancel"), primary: false);
                cancel.Click += (_, _) => close();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
                buttons.Children.Add(cancel);
                buttons.Children.Add(ok);
                stack.Children.Add(buttons);
                stack.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter && e.OriginalSource is not System.Windows.Controls.TextBox) { Accept(); e.Handled = true; }
                };
                AppModal.CancelOnEscape(stack, close);
                return (stack, canvas);
            }, 560, 720);
            return result;
        }

        private static string ProblemText(ThreadProfile.DrawnProblem problem) => problem switch
        {
            ThreadProfile.DrawnProblem.TooFewPoints => Loc.T("Str_Modeler_ProfileTooFew", "Add at least one point between the two ends."),
            ThreadProfile.DrawnProblem.TooManyPoints => Loc.F("Str_Modeler_ProfileTooMany", "At most {0} points.", ThreadProfile.MaxDrawnPoints),
            ThreadProfile.DrawnProblem.NotLeftToRight => Loc.T("Str_Modeler_ProfileOrder", "Each point must be to the right of the one before it."),
            ThreadProfile.DrawnProblem.EndsDiffer => Loc.T("Str_Modeler_ProfileEnds", "The first and last points must be at the same height."),
            ThreadProfile.DrawnProblem.Flat => Loc.T("Str_Modeler_ProfileFlat", "The line is flat: raise or lower a point to make a tooth."),
            _ => "",
        };

        /// <summary>Opens the editor for the picked threaded part and applies the result (profile set to "drawn").</summary>
        private void DrawPickedProfile()
        {
            if (PickedNodes() is not [SceneShape { Recipe: { } recipe } shape] || !recipe.Values.ContainsKey("profile")) return;
            var spec = ThreadRecipes.Spec(recipe, inside: false);
            var start = recipe.Profile ?? spec.Profile.Points.ToList();
            if (ThreadProfile.CheckDrawn(start) != ThreadProfile.DrawnProblem.None) start = ThreadProfile.FromNumbers(0.5413, 0.125, 30, 30).Points.ToList();
            var drawn = EditProfile(start, spec.Pitch, spec.Depth);
            if (drawn == null)
            {
                RefreshInspector();   // cancelled: the profile choice goes back to what it was
                return;
            }
            ApplyRecipe(shape, RecipeMesh.Set(recipe with { Profile = drawn }, "profile", ThreadProfile.Drawn));
        }
    }
}
