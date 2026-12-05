using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Smart_Tools.WPF.Views
{
    // Generated parts (the Mechanical card): screws, nuts, threaded rods, threaded holes, worms. They are shapes whose surface is
    // rebuilt from their settings, so a pitch or a size can be changed at any time under Properties. A thread inside a group shows
    // plain while editing (cutting it is slow) and is cut for real for export, printing, or when "Show real threads" is ticked.
    public partial class DimensionModelerView
    {
        private static readonly IReadOnlyList<(string Type, PackIconKind Icon, bool Hole)> RecipeTiles = new[]
        {
            (ThreadRecipes.Screw, PackIconKind.ScrewMachineRoundTop, false),
            (ThreadRecipes.Nut, PackIconKind.Nut, false),
            (ThreadRecipes.Rod, PackIconKind.ScrewLag, false),
            (ThreadRecipes.Hole, PackIconKind.ScrewFlatTop, true),
            (ThreadRecipes.Worm, PackIconKind.CogTransferOutline, false),
            (GearRecipes.Spur, PackIconKind.Cog, false),
            (GearRecipes.Helical, PackIconKind.CogClockwise, false),
            (GearRecipes.Herringbone, PackIconKind.CogTransfer, false),
            (GearRecipes.WormWheel, PackIconKind.CogSync, false),
            (GearRecipes.Rack, PackIconKind.Ruler, false),
        };

        // the English fallbacks; the view looks each up as Str_Modeler_Recipe_<type>
        private static readonly Dictionary<string, string> RecipeNames = new()
        {
            [ThreadRecipes.Screw] = "Screw",
            [ThreadRecipes.Nut] = "Nut",
            [ThreadRecipes.Rod] = "Threaded rod",
            [ThreadRecipes.Hole] = "Threaded hole",
            [ThreadRecipes.Worm] = "Worm",
            [GearRecipes.Spur] = "Spur gear",
            [GearRecipes.Helical] = "Helical gear",
            [GearRecipes.Herringbone] = "Herringbone gear",
            [GearRecipes.WormWheel] = "Worm wheel",
            [GearRecipes.Rack] = "Rack",
        };

        private void InitRecipes()
        {
            foreach (var (type, icon, hole) in RecipeTiles)
            {
                string name = RecipeName(type);
                PanelMechanical.Children.Add(MakeTile(icon, name, Loc.T($"Str_Modeler_Recipe_{type}_Tip", name), hole, () => AddRecipe(type, hole)));
            }
        }

        private static string RecipeName(string type) => Loc.T($"Str_Modeler_Recipe_{type}", RecipeNames.TryGetValue(type, out var n) ? n : type);

        /// <summary>The icon of a shape in lists and the Properties title.</summary>
        private static PackIconKind ShapeIcon(SceneShape s) => s.Kind switch
        {
            ShapeKind.Mesh => PackIconKind.VectorTriangle,
            ShapeKind.Recipe => RecipeTiles.FirstOrDefault(t => t.Type == s.Recipe?.Type).Icon is var i && i != default ? i : PackIconKind.Cog,
            _ => ShapeTiles.FirstOrDefault(t => t.Kind == s.Kind).Icon is var k && k != default ? k : PackIconKind.CubeOutline,
        };

        /// <summary>A short description: "M8 x 30", "Ø 7.5 x 1.1 x 30, 2 starts, left hand", "m 1.5 x 40".</summary>
        private static string RecipeSummary(ShapeRecipe r)
        {
            string N(double v) => NumberInput.Format(Math.Round(v, 2));
            if (GearRecipes.Types.Contains(r.Type))
            {
                string gear = r.Type == GearRecipes.Rack
                    ? $"m {N(r.Get("module"))} × {N(r.Get("length"))}"
                    : Loc.F("Str_Modeler_RecipeGearSummary", "m {0}, {1} teeth", N(r.Get("module")), N(r.Get("teeth")));
                return r.Choice("hand") == 1 && r.Type is GearRecipes.Helical or GearRecipes.Herringbone or GearRecipes.WormWheel
                    ? gear + ", " + Loc.T("Str_Modeler_RecipeLeft", "left hand") : gear;
            }
            int size = r.Choice("size");
            string thread = r.Type == ThreadRecipes.Worm ? $"m {N(r.Get("module"))}"
                : size >= 0 && size < IsoMetric.All.Count ? IsoMetric.All[size].Name
                : $"Ø {N(r.Get("diameter"))} × {N(r.Get("pitch"))}";
            var parts = new List<string> { r.Type == ThreadRecipes.Nut ? thread : $"{thread} × {N(r.Get("length"))}" };
            if (r.Get("starts", 1) > 1) parts.Add(Loc.F("Str_Modeler_RecipeStarts", "{0} starts", N(r.Get("starts"))));
            if (r.Choice("hand") == 1) parts.Add(Loc.T("Str_Modeler_RecipeLeft", "left hand"));
            return string.Join(", ", parts);
        }

        private void AddRecipe(string type, bool hole)
        {
            var recipe = RecipeMesh.New(type);
            var size = RecipeMesh.Get(recipe).NaturalSize;
            var shape = new SceneShape("", RecipeName(type), ShapeKind.Recipe, NewShapeCentre(size), size, Vec3.Zero, IsHole: hole, Recipe: recipe);
            bool wasEmpty = _scene.Nodes.Count == 0;
            var next = SceneEdit.Add(_scene, shape, out string id);
            if (id.Length == 0)
            {
                TxtStatus.Text = Loc.F("Str_Modeler_TooMany", "A design can have at most {0} shapes.", SceneEdit.MaxShapes);
                return;
            }
            Change(next, hole
                ? Loc.T("Str_Modeler_RecipeHoleAdded", "Threaded hole added. Pick it and a part (Ctrl+click), then Group (Ctrl+G) to cut the thread. It shows plain until you export or tick Show real threads.")
                : Loc.T("Str_Modeler_RecipeAdded", "Added. Change its size, pitch and profile under Properties."), fit: wasEmpty);
            Pick(new[] { id });
        }

        // =================================================================
        //  Properties block
        // =================================================================

        private void RefreshRecipeBlock(SceneShape? shape)
        {
            PanelRecipe.Children.Clear();
            if (shape is not { Kind: ShapeKind.Recipe, Recipe: { } recipe })
            {
                PanelRecipe.Visibility = Visibility.Collapsed;
                return;
            }
            PanelRecipe.Visibility = Visibility.Visible;
            var head = new TextBlock { Text = Loc.F("Str_Modeler_RecipeHeader", "{0} settings", RecipeName(recipe.Type)) };
            head.SetResourceReference(FrameworkElement.StyleProperty, "PanelLabel");
            PanelRecipe.Children.Add(head);

            foreach (var p in RecipeMesh.Params(recipe.Type))
                if (p.Shown?.Invoke(recipe) != false) PanelRecipe.Children.Add(RecipeRow(p, recipe));

            var mesh = RecipeMesh.Get(recipe);
            var notes = new List<string> { Loc.F("Str_Modeler_RecipeTriangles", "{0} triangles", mesh.Triangles.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)) };
            var n = mesh.NaturalSize;
            if (Math.Abs(shape.Size.X - n.X) > n.X * 0.005 || Math.Abs(shape.Size.Y - n.Y) > n.Y * 0.005 || Math.Abs(shape.Size.Z - n.Z) > n.Z * 0.005)
                notes.Add(Loc.T("Str_Modeler_RecipeStretched", "Stretched: its sizes no longer match its settings. Change any setting to put it back to true size."));
            if (SceneEdit.TopOf(_scene, shape.Id)?.Id != shape.Id && !_settings.ShowRealThreads)
                notes.Add(Loc.T("Str_Modeler_RecipePlainNote", "Shown plain inside its group while you edit; exports and prints get the real thread."));
            notes.AddRange(PrintWarnings(recipe));
            foreach (var text in notes)
            {
                var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                note.SetResourceReference(FrameworkElement.StyleProperty, "PanelCaption");
                PanelRecipe.Children.Add(note);
            }

            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            if (recipe.Type is ThreadRecipes.Screw or ThreadRecipes.Rod)
            {
                buttons.Children.Add(RecipeButton(PackIconKind.Nut, Loc.T("Str_Modeler_RecipeAddNut", "Matching nut"), () => AddMatching(shape, ThreadRecipes.Nut, false)));
                buttons.Children.Add(RecipeButton(PackIconKind.ScrewFlatTop, Loc.T("Str_Modeler_RecipeAddHole", "Matching hole"), () => AddMatching(shape, ThreadRecipes.Hole, true)));
            }
            else if (recipe.Type is ThreadRecipes.Nut or ThreadRecipes.Hole)
                buttons.Children.Add(RecipeButton(PackIconKind.ScrewMachineRoundTop, Loc.T("Str_Modeler_RecipeAddScrew", "Matching screw"), () => AddMatching(shape, ThreadRecipes.Screw, false)));
            else if (recipe.Type is GearRecipes.Spur or GearRecipes.Helical or GearRecipes.Herringbone)
            {
                buttons.Children.Add(RecipeButton(PackIconKind.Cog, Loc.T("Str_Modeler_RecipeAddGear", "Matching gear"), () => AddPartner(shape, PartnerKind.Gear)));
                if (recipe.Type == GearRecipes.Spur)
                    buttons.Children.Add(RecipeButton(PackIconKind.Ruler, Loc.T("Str_Modeler_RecipeAddRack", "Matching rack"), () => AddPartner(shape, PartnerKind.Rack)));
            }
            else if (recipe.Type == ThreadRecipes.Worm)
                buttons.Children.Add(RecipeButton(PackIconKind.CogSync, Loc.T("Str_Modeler_RecipeAddWheel", "Matching worm wheel"), () => AddPartner(shape, PartnerKind.Wheel)));
            if (recipe.Values.ContainsKey("profile"))
                buttons.Children.Add(RecipeButton(PackIconKind.Draw, Loc.T("Str_Modeler_ProfileDrawButton", "Draw the profile"), DrawPickedProfile));
            if (buttons.Children.Count > 0) PanelRecipe.Children.Add(buttons);
        }

        /// <summary>What may not come out of a 0.4 mm nozzle, at the chosen print scale.</summary>
        private IEnumerable<string> PrintWarnings(ShapeRecipe r)
        {
            double scale = Math.Max(1, _settings.ScaleRatio);
            if (r.Type == ThreadRecipes.Worm || GearRecipes.Types.Contains(r.Type))
            {
                if (GearRecipes.Types.Contains(r.Type) && r.Get("backlash") < 0.05)
                    yield return Loc.T("Str_Modeler_RecipeWarnBacklash", "Printing: with no backlash printed gears bind; 0.1 to 0.2 mm is usual.");
                if (r.Get("module") / scale < 1)
                    yield return Loc.T("Str_Modeler_RecipeWarnModule", "Printing: teeth this small (module under 1) usually come out soft or fused.");
                yield break;
            }
            if (r.Get("pitch") / scale < 0.8)
                yield return Loc.T("Str_Modeler_RecipeWarnPitch", "Printing: a pitch under 0.8 mm is finer than most nozzles can draw.");
            if (r.Get("diameter") / scale < 5)
                yield return Loc.T("Str_Modeler_RecipeWarnSmall", "Printing: threads under M5 rarely work printed; a plain hole with a heat-set insert or a self-tapping screw is stronger.");
            if (r.Type is ThreadRecipes.Nut or ThreadRecipes.Hole && r.Get("clearance") < 0.1)
                yield return Loc.T("Str_Modeler_RecipeWarnClearance", "Printing: with almost no clearance a printed screw will not turn; 0.2 to 0.4 mm is usual.");
        }

        private UIElement RecipeRow(RecipeParam p, ShapeRecipe recipe)
        {
            var label = new TextBlock
            {
                Text = Loc.T($"Str_Modeler_RecipeParam_{p.Key}", p.Spec.Label),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
            };
            label.ToolTip = label.Text;
            label.SetResourceReference(FrameworkElement.StyleProperty, "FieldLabel");

            FrameworkElement input;
            if (p.IsChoice)
            {
                var combo = new ComboBox { Margin = new Thickness(4, 0, 4, 0) };
                combo.SetResourceReference(FrameworkElement.StyleProperty, "BareComboBox");
                foreach (var id in p.Choices!)
                    combo.Items.Add(p.Key == "size" && id != "custom" ? id : Loc.T($"Str_Modeler_RecipeChoice_{p.Key}_{id}", Capital(id)));
                combo.SelectedIndex = Math.Clamp(recipe.Choice(p.Key), 0, p.Choices!.Count - 1);
                combo.SelectionChanged += (_, _) =>
                {
                    if (_fillingInspector || combo.SelectedIndex < 0) return;
                    if (p.Key == "profile" && combo.SelectedIndex == ThreadProfile.Drawn)
                        Dispatcher.BeginInvoke(DrawPickedProfile);   // after the list has closed
                    else CommitRecipe(p.Key, combo.SelectedIndex);
                };
                input = combo;
            }
            else
            {
                double v = recipe.Get(p.Key, p.Spec.Default);
                var box = new TextBox { Text = RecipeText(p, v), Tag = p };
                box.SetResourceReference(FrameworkElement.StyleProperty, "PanelBox");
                box.LostFocus += (_, _) => CommitRecipeBox(box);
                box.KeyDown += RecipeBox_KeyDown;
                input = box;
            }
            var bar = new Border { Width = 118, Child = input };
            bar.SetResourceReference(FrameworkElement.StyleProperty, "InputBarStyle");

            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(label);
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            return row;
        }

        private static string Capital(string id) => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..];

        private string RecipeText(RecipeParam p, double v) => p.IsLength ? LengthFormat.Number(v, _settings.Unit) : NumberInput.Format(Math.Round(v, 4));

        private bool TryReadRecipe(RecipeParam p, string text, out double value) =>
            p.IsLength ? LengthFormat.TryParseMm(text, _settings.Unit, out value) : NumberInput.TryParse(text, out value);

        private void RecipeBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox { Tag: RecipeParam p } box) return;
            switch (e.Key)
            {
                case Key.Enter:
                    CommitRecipeBox(box);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    RefreshInspector();
                    StageHost.Focus();
                    e.Handled = true;
                    break;
                case Key.Up:
                case Key.Down:
                    if (!TryReadRecipe(p, box.Text, out double v)) break;
                    var mods = Keyboard.Modifiers;
                    double step = p.Spec.Step * (mods.HasFlag(ModifierKeys.Control) ? 10 : mods.HasFlag(ModifierKeys.Shift) && !p.Spec.Integer ? 0.1 : 1);
                    box.Text = RecipeText(p, Math.Clamp(v + (e.Key == Key.Up ? step : -step), p.Spec.Min, p.Spec.Max));
                    CommitRecipeBox(box);
                    e.Handled = true;
                    break;
            }
        }

        private void CommitRecipeBox(TextBox box)
        {
            if (_fillingInspector || box.Tag is not RecipeParam p || PickedNodes() is not [SceneShape { Recipe: { } recipe }]) return;
            if (!TryReadRecipe(p, box.Text, out double v))
            {
                RefreshInspector();
                return;
            }
            if (Math.Abs(v - recipe.Get(p.Key)) < 1e-9) return;
            CommitRecipe(p.Key, v);
        }

        /// <summary>One setting changed: the part is rebuilt at its true size, keeping its middle and the height of its bottom.</summary>
        private void CommitRecipe(string key, double value)
        {
            if (PickedNodes() is not [SceneShape { Recipe: { } recipe } shape]) return;
            if (IsLocked(shape.Id))
            {
                TxtStatus.Text = Loc.T("Str_Modeler_LockedNoEdit", "That is locked: unlock it under Objects to change it.");
                RefreshInspector();
                return;
            }
            var next = RecipeMesh.Set(recipe, key, value);
            if (next.Equals(recipe))
            {
                RefreshInspector();   // the value was out of range and came back the same
                return;
            }
            ApplyRecipe(shape, next);
        }

        /// <summary>The part with new settings, rebuilt at its true size, keeping its middle and the height of its bottom.</summary>
        private void ApplyRecipe(SceneShape shape, ShapeRecipe next)
        {
            if (IsLocked(shape.Id))
            {
                TxtStatus.Text = Loc.T("Str_Modeler_LockedNoEdit", "That is locked: unlock it under Objects to change it.");
                RefreshInspector();
                return;
            }
            var before = SceneEdit.BoundsOf(_scene, shape);
            var changed = SceneEdit.Replace(_scene, shape with { Recipe = next, Size = RecipeMesh.Get(next).NaturalSize });
            var after = SceneEdit.BoundsOf(changed, SceneEdit.Find(changed, shape.Id)!);
            var shift = new Vec3(before.Centre.X - after.Centre.X, before.Min.Y - after.Min.Y, before.Centre.Z - after.Centre.Z);
            Change(SceneEdit.Translate(changed, new[] { shape.Id }, shift));
        }

        private Button RecipeButton(PackIconKind icon, string text, Action click)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal };
            stack.Children.Add(new PackIcon { Kind = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = stack, Height = 32, Margin = new Thickness(0, 0, 6, 6) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "NeutralIconButtonStyle");
            button.Click += (_, _) => click();
            return button;
        }

        /// <summary>A part that fits the picked one (same thread; a nut or a hole gets its usual clearance), placed beside it.</summary>
        private void AddMatching(SceneShape source, string type, bool hole)
        {
            if (source.Recipe is not { } from) return;
            var made = RecipeMesh.New(type);
            var shared = new[] { "diameter", "pitch", "starts", "hand", "profile", "depth", "crest", "flankDown", "flankUp", "taper", "quality" };
            var values = new Dictionary<string, double>(made.Values);
            foreach (var key in shared)
                if (from.Values.TryGetValue(key, out var v) && values.ContainsKey(key)) values[key] = v;
            values["size"] = from.Get("size");
            made = RecipeMesh.Resolve(made with { Values = values, Profile = from.Profile });
            int size = made.Choice("size");
            if (size >= 0 && size < IsoMetric.All.Count) made = RecipeMesh.Set(made, "size", size);   // standard head / nut sizes for a standard thread

            var natural = RecipeMesh.Get(made).NaturalSize;
            var b = SceneEdit.BoundsOf(_scene, source);
            var centre = new Vec3(b.Max.X + 10 + natural.X / 2, natural.Y / 2, b.Centre.Z);
            var shape = new SceneShape("", RecipeName(type), ShapeKind.Recipe, centre, natural, Vec3.Zero, IsHole: hole, Recipe: made);
            var next = SceneEdit.Add(_scene, shape, out string id);
            if (id.Length == 0) return;
            Change(next, Loc.F("Str_Modeler_RecipeMatched", "{0} added beside it with the same thread.", RecipeName(type)));
            Pick(new[] { id });
        }
        private enum PartnerKind { Gear, Rack, Wheel }

        /// <summary>A gear, rack or worm wheel that meshes with the picked part, placed and turned so the teeth fit (see <see cref="RecipePairs"/>).</summary>
        private void AddPartner(SceneShape source, PartnerKind kind)
        {
            SceneShape? made;
            if (kind == PartnerKind.Rack)
            {
                double length = Math.Max(60, 2 * RecipeMesh.Get(source.Recipe!).NaturalSize.X);
                made = RecipePairs.Rack(source, length, RecipeName(GearRecipes.Rack));
            }
            else
            {
                int initial = kind == PartnerKind.Wheel ? 30 : (int)source.Recipe!.Get("teeth", 20);
                string? typed = TextPromptDialog.Ask(Loc.T("Str_Tool_dimension-modeler_Name", "3D Modeler"),
                    Loc.T("Str_Modeler_RecipeAskTeeth", "How many teeth should the new gear have? (6 to 200)"), initial.ToString(System.Globalization.CultureInfo.CurrentCulture), 5);
                if (typed == null) return;
                if (!NumberInput.TryParse(typed, out double teeth) || teeth < 6 || teeth > 200)
                {
                    TxtStatus.Text = Loc.T("Str_Modeler_RecipeBadTeeth", "A gear needs 6 to 200 teeth.");
                    return;
                }
                made = kind == PartnerKind.Wheel
                    ? RecipePairs.Wheel(source, (int)Math.Round(teeth), RecipeName(GearRecipes.WormWheel))
                    : RecipePairs.Gear(source, (int)Math.Round(teeth), RecipeName(source.Recipe!.Type));
            }
            if (made == null) return;
            var next = SceneEdit.Add(_scene, made, out string id);
            if (id.Length == 0)
            {
                TxtStatus.Text = Loc.F("Str_Modeler_TooMany", "A design can have at most {0} shapes.", SceneEdit.MaxShapes);
                return;
            }
            Change(next, kind == PartnerKind.Wheel
                ? Loc.T("Str_Modeler_RecipeWheelAdded", "Worm wheel added across the worm at the meshing distance. Turn it a little if its teeth sit on the worm's thread.")
                : Loc.T("Str_Modeler_RecipePartnerAdded", "Added at the meshing distance, turned so its teeth fit. Move both together to keep them meshing."));
            Pick(new[] { id });
        }
    }
}
