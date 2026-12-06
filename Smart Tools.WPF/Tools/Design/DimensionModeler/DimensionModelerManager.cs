using System.IO;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Settings and saving for the Dimension Modeler. No WPF types; the maths is in Core\.</summary>
    public static class DimensionModelerManager
    {
        private const string SettingsName = "dimension_modeler";

        public static ModelerSettings LoadSettings(string? path = null)
        {
            var settings = JsonSettings.Load<ModelerSettings>(SettingsName, path);
            if (settings.Scene?.Plan?.Image is { Data: null } image && IsKey(image.Key))
            {
                try
                {
                    string file = Path.Combine(PictureFolder(path), image.Key + ".bin");
                    if (File.Exists(file)) image.Data = Convert.ToBase64String(File.ReadAllBytes(file));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the design still opens, without its reference picture
                }
            }
            return settings;
        }

        /// <summary>
        /// Saves the settings. The plan's reference picture is not written into the settings file (it would be rewritten with every
        /// change): it goes into a file of its own beside it, and the pictures no longer used are removed.
        /// </summary>
        public static void SaveSettings(ModelerSettings settings, string? path = null)
        {
            var image = settings.Scene?.Plan?.Image;
            string? data = image?.Data;
            if (image != null && data != null && IsKey(image.Key))
            {
                try
                {
                    string folder = PictureFolder(path);
                    Directory.CreateDirectory(folder);
                    string file = Path.Combine(folder, image.Key + ".bin");
                    if (!File.Exists(file)) AtomicFile.WriteAllBytes(file, Convert.FromBase64String(data));
                    foreach (var old in Directory.GetFiles(folder, "*.bin").Where(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase)))
                        SafeFileOps.TryDelete(old);
                    image.Data = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    // could not write the picture apart: it stays inside the settings file, so nothing is lost
                }
            }
            JsonSettings.Save(SettingsName, settings, path);
            if (image != null) image.Data = data;
        }

        private static string PictureFolder(string? settingsPath) =>
            Path.Combine(Path.GetDirectoryName(settingsPath ?? JsonSettings.PathFor(SettingsName)) ?? "", "modeler-plan");

        private static bool IsKey(string? key) => key is { Length: > 0 and <= 64 } && key.All(char.IsAsciiLetterOrDigit);

        /// <summary>Writes the plan drawing as an SVG file; a taken name gets " (2)". Returns the file written.</summary>
        public static string ExportPlan(Scene scene, string path, double ratio, LengthUnit unit)
        {
            string target = SafeFileOps.UniquePath(Path.ChangeExtension(path, ".svg"));
            AtomicFile.WriteAllText(target, PlanSvg.Write(scene.Plan, scene.Name, ratio, unit));
            return target;
        }

        /// <summary>The drawing's name beside an exported model: "house.stl" goes with "house - plan.svg".</summary>
        public static string PlanPathFor(string modelPath) =>
            Path.Combine(Path.GetDirectoryName(modelPath) ?? "", Path.GetFileNameWithoutExtension(modelPath) + " - plan.svg");

        public static string DefaultFolder() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Smart Tools", "Models");

        public static string Extension(ModelerExportMode mode) =>
            mode is ModelerExportMode.AssembledObj or ModelerExportMode.PrintObj ? ".obj" : ".stl";

        /// <summary>"table.stl" for plate 2 of 3 becomes "table-plate2.stl"; a single plate keeps the name asked for.</summary>
        public static string PlatePath(string path, int number, int count) =>
            count <= 1 ? path : Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)}-plate{number}{Path.GetExtension(path)}");

        /// <summary>
        /// Writes the piece. The whole-piece modes make one file at the print scale; the print modes plan the parts onto plates
        /// (scale, clearance, flat) and make one file per plate. A file that is already there is never overwritten: the new one gets " (2)".
        /// </summary>
        public static ModelerExportResult Export(ModelerExportMode mode, string path, PieceModel model, PrintSettings print)
        {
            path = Path.ChangeExtension(path, Extension(mode));
            bool obj = Extension(mode) == ".obj";
            var files = new List<string>();

            if (mode is ModelerExportMode.AssembledObj or ModelerExportMode.AssembledStl)
            {
                files.Add(Write(PieceTransform.Scale(model, print.Scale), path, obj));
                return new ModelerExportResult(files, Array.Empty<string>());
            }

            var plan = PrintPlanner.Plan(model, print);
            foreach (var plate in plan.Plates)
            {
                var plateModel = PrintPlanner.PlateModel(plate, $"{model.Name} plate {plate.Number}");
                files.Add(Write(plateModel, PlatePath(path, plate.Number, plan.Plates.Count), obj));
            }
            return new ModelerExportResult(files, plan.TooBig.Select(p => p.Name).ToList());
        }

        /// <summary>
        /// Writes the finished design (holes cut out, hidden shapes included, lone holes left out) as one OBJ or STL file, scaled down by
        /// the print ratio (10 = 1:10). A file that is already there is never overwritten: the new one gets " (2)". Returns the file
        /// written, or null when there is nothing solid to write.
        /// </summary>
        public static string? ExportScene(Scene scene, bool obj, string path, double ratio)
        {
            var objects = new SceneMeshBuilder().Build(scene, includeHidden: true).Where(o => !o.IsHole && o.Triangles.Count > 0).ToList();
            if (objects.Count == 0) return null;
            double scale = 1 / Math.Max(1, ratio);
            string target = SafeFileOps.UniquePath(Path.ChangeExtension(path, obj ? ".obj" : ".stl"));
            if (obj)
            {
                var named = objects.Select(o => (SceneEdit.Find(scene, o.NodeId)?.Name ?? "object", o.Triangles));
                AtomicFile.WriteAllText(target, SceneFiles.ToObj(scene.Name, named, scale));
            }
            else AtomicFile.WriteAllBytes(target, SceneFiles.ToStl(objects.SelectMany(o => o.Triangles.Select(t => t.Triangle)), scale));
            return target;
        }

        private static string Write(PieceModel model, string path, bool obj)
        {
            string target = SafeFileOps.UniquePath(path);
            if (obj) AtomicFile.WriteAllText(target, PieceExport.ToObj(model));
            else AtomicFile.WriteAllBytes(target, PieceExport.ToStlBinary(model));
            return target;
        }
    }
}
