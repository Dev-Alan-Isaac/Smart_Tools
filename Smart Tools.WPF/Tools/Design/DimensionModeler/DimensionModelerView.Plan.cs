using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace Smart_Tools.WPF.Views
{
    // The Plan tab beside the 3D view: switching, raising the drawing into walls and floors, and saving the drawing as its own file.
    // The drawing is part of the design (Scene.Plan), so every change goes through Change like any other.
    public partial class DimensionModelerView
    {
        private bool _planShown;

        private bool CanExport => _scene.Nodes.Count > 0 || !_scene.Plan.IsEmpty;

        private void InitPlan()
        {
            PlanPage.Init(_settings);
            PlanPage.Changed += (plan, status) => Change(_scene with { Plan = plan }, status);
            PlanPage.Status += text => TxtStatus.Text = text;
            PlanPage.SettingsChanged += ScheduleSave;
            PlanPage.RaiseRequested += RaisePlan;
            PlanPage.ExportRequested += ExportPlanAlone;
        }

        private void View_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string view }) ShowPlan(view == "plan");
        }

        private void ShowPlan(bool on)
        {
            if (on)
            {
                CancelDrag();
                CancelDrawing();
                StopMeasuring();
            }
            _planShown = on;
            RefreshTitle();
            (on ? ViewPlan : ViewModel).IsChecked = true;
            var plan = on ? Visibility.Visible : Visibility.Collapsed;
            var model = on ? Visibility.Collapsed : Visibility.Visible;
            PlanPage.Visibility = plan;
            Toolbar.Visibility = model;
            ModelArea.Visibility = model;
            // cards that only act on the 3D view
            CardShapes.Visibility = CardMechanical.Visibility = CardExamples.Visibility = CardPrint.Visibility = model;
            if (on)
            {
                PlanPage.Load(_scene.Plan);
                PlanPage.FocusCanvas();
            }
            else
            {
                StageHost.Focus();
                RedrawOverlay();
            }
        }

        /// <summary>Keys while the Plan tab is open: undo and redo are the design's, the rest belongs to the drawing.</summary>
        private void PlanKeyDown(KeyEventArgs e, bool typing)
        {
            if (typing) return;
            var mods = Keyboard.Modifiers;
            bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
            if (ctrl && e.Key == Key.Z && !shift) Undo();
            else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && shift))) Redo();
            else if (ctrl || mods.HasFlag(ModifierKeys.Alt) || !PlanPage.HandleKey(e.Key)) return;
            e.Handled = true;
        }

        private void RaisePlan()
        {
            if (!PlanBuild.HasSomethingToRaise(_scene.Plan)) return;
            bool replace = false;
            if (PlanBuild.Made(_scene) != null)
            {
                var answer = AppModal.Show(
                    Loc.T("Str_Modeler_Plan_ReplaceMade", "Walls were already made from this plan. Replace them? (Holes and shapes you added to that group are kept.)\n\nNo adds a second copy."),
                    Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
                replace = answer == MessageBoxResult.Yes;
            }
            if (PlanBuild.Raise(_scene, Loc.T("Str_Modeler_Plan_Group", "Plan"), Loc.T("Str_Modeler_Plan_Wall", "Wall"),
                    Loc.T("Str_Modeler_Plan_Floor", "Floor"), replace) is not { } raised)
            {
                TxtStatus.Text = Loc.F("Str_Modeler_TooMany", "A design can have at most {0} shapes.", SceneEdit.MaxShapes);
                return;
            }
            Change(raised.Scene, Loc.F("Str_Modeler_Plan_Raised", "Made {0} shapes from the plan. For a door or window, add a hole and put it into this group.", raised.Shapes), fit: true);
            ShowPlan(false);
            Pick(new[] { raised.GroupId });
        }

        private void ExportPlanAlone()
        {
            if (_scene.Plan.IsEmpty) return;
            var dialog = new SaveFileDialog
            {
                Title = Title,
                Filter = "SVG (*.svg)|*.svg",
                FileName = SafeFileName(_scene.Name) + " - plan.svg",
                InitialDirectory = StartFolder(),
                OverwritePrompt = false,   // an existing file is never replaced: the new one gets " (2)"
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                string file = DimensionModelerManager.ExportPlan(_scene, dialog.FileName, _settings.ScaleRatio, _settings.Unit);
                TxtStatus.Text = Loc.F("Str_Modeler_Saved", "Saved {0}", Path.GetFileName(file));
                SavedFileDialog.Show(Title, file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TxtStatus.Text = Loc.F("Str_Modeler_SaveFailed", "Couldn't save: {0}", ex.Message);
            }
        }
    }
}
