using Smart_Tools.WPF.Models;
using System.Net;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>A text/background pair written out as a ready-to-use file: HTML page, CSS, plain text or Markdown.</summary>
    public static class ContrastCheckerExport
    {
        public static string Extension(string format) => "." + format;

        /// <summary>One file per format in <paramref name="folder"/>. A name that is taken gets a number. Returns the paths written.</summary>
        public static List<string> SaveAll(string folder, string name, IEnumerable<string> formats, RgbColor text, RgbColor background)
        {
            var written = new List<string>();
            foreach (string format in formats)
            {
                string path = SafeFileOps.UniquePath(System.IO.Path.Combine(folder, name + Extension(format)));
                AtomicFile.WriteAllText(path, Build(format, text, background));
                written.Add(path);
            }
            return written;
        }

        public static string Build(string format, RgbColor text, RgbColor background)
        {
            var (ratio, checks) = ContrastCheckerManager.Evaluate(text, background);
            string r = ContrastCheckerManager.FormatRatio(ratio);
            string textLabel = Loc.T("Str_Palette_TextColor", "Text color");
            string backLabel = Loc.T("Str_Palette_BackgroundColor", "Background color");
            string ratioLabel = Loc.T("Str_ContrastChecker_ExportRatio", "Contrast ratio");
            string Result(ContrastCheck c) => c.Pass ? Loc.T("Str_Palette_Pass", "Pass") : Loc.T("Str_Palette_Fail", "Fail");

            var sb = new StringBuilder();
            switch (format)
            {
                case "css":
                    sb.AppendLine($"/* {textLabel}: {text.Hex} | {backLabel}: {background.Hex} | {ratioLabel}: {r} */");
                    foreach (var c in checks) sb.AppendLine($"/* {c.Label} ({c.Needs}): {Result(c)} */");
                    sb.AppendLine();
                    sb.Append(Css(text, background, ""));
                    break;

                case "html":
                    sb.AppendLine("<!DOCTYPE html>");
                    sb.AppendLine("<html>");
                    sb.AppendLine("<head>");
                    sb.AppendLine("  <meta charset=\"utf-8\">");
                    sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
                    sb.AppendLine($"  <title>{text.Hex} / {background.Hex}</title>");
                    sb.AppendLine("  <style>");
                    sb.Append(Css(text, background, "    "));
                    sb.AppendLine();
                    sb.AppendLine("    body { font-family: system-ui, sans-serif; max-width: 640px; margin: 40px auto; padding: 0 16px; }");
                    sb.AppendLine("    .color-pair { padding: 28px; border-radius: 12px; border: 1px solid rgb(128 128 128 / 0.3); }");
                    sb.AppendLine("    .color-pair-button { padding: 9px 18px; border-radius: 8px; font: inherit; font-weight: 600; }");
                    sb.AppendLine("  </style>");
                    sb.AppendLine("</head>");
                    sb.AppendLine("<body>");
                    sb.AppendLine("  <div class=\"color-pair\">");
                    sb.AppendLine($"    <h1>{H(Loc.T("Str_Palette_SampleLarge", "Large sample text"))}</h1>");
                    sb.AppendLine($"    <p>{H(Loc.T("Str_Palette_SampleSmall", "This is how normal-size text looks on this background."))}</p>");
                    sb.AppendLine($"    <button class=\"color-pair-button\">{H(Loc.T("Str_ContrastChecker_AButtonOrField", "A button or field"))}</button>");
                    sb.AppendLine("  </div>");
                    sb.AppendLine($"  <p>{H(textLabel)}: <code>{text.Hex}</code> · {H(backLabel)}: <code>{background.Hex}</code> · {H(ratioLabel)}: <strong>{r}</strong></p>");
                    sb.AppendLine("  <ul>");
                    foreach (var c in checks) sb.AppendLine($"    <li>{H(c.Label)} ({c.Needs}): {H(Result(c))}</li>");
                    sb.AppendLine("  </ul>");
                    sb.AppendLine("</body>");
                    sb.AppendLine("</html>");
                    break;

                case "md":
                    sb.AppendLine($"# {text.Hex} / {background.Hex}");
                    sb.AppendLine();
                    sb.AppendLine("| | HEX | RGB | HSL |");
                    sb.AppendLine("|---|---|---|---|");
                    sb.AppendLine($"| {textLabel} | `{text.Hex}` | `{ColorManager.ToCssRgb(text)}` | `{ColorManager.ToCssHsl(text)}` |");
                    sb.AppendLine($"| {backLabel} | `{background.Hex}` | `{ColorManager.ToCssRgb(background)}` | `{ColorManager.ToCssHsl(background)}` |");
                    sb.AppendLine();
                    sb.AppendLine($"**{ratioLabel}:** {r}");
                    sb.AppendLine();
                    foreach (var c in checks) sb.AppendLine($"- [{(c.Pass ? "x" : " ")}] {c.Label} ({c.Needs}): {Result(c)}");
                    sb.AppendLine();
                    sb.AppendLine("```css");
                    sb.Append(Css(text, background, ""));
                    sb.AppendLine("```");
                    break;

                default:
                    sb.AppendLine($"{textLabel}: {text.Hex}  {ColorManager.ToCssRgb(text)}  {ColorManager.ToCssHsl(text)}");
                    sb.AppendLine($"{backLabel}: {background.Hex}  {ColorManager.ToCssRgb(background)}  {ColorManager.ToCssHsl(background)}");
                    sb.AppendLine($"{ratioLabel}: {r}");
                    sb.AppendLine();
                    foreach (var c in checks) sb.AppendLine($"{c.Label} ({c.Needs}): {Result(c)}");
                    break;
            }
            return sb.ToString();
        }

        private static string Css(RgbColor text, RgbColor background, string indent)
        {
            string[] lines =
            {
                ":root {",
                $"  --text-color: {text.Hex};",
                $"  --background-color: {background.Hex};",
                "}",
                "",
                ".color-pair {",
                "  color: var(--text-color);",
                "  background-color: var(--background-color);",
                "}",
                "",
                ".color-pair-button {",
                "  color: var(--text-color);",
                "  background-color: transparent;",
                "  border: 2px solid var(--text-color);",
                "}",
            };
            return string.Concat(lines.Select(l => (l.Length > 0 ? indent + l : "") + Environment.NewLine));
        }

        private static string H(string s) => WebUtility.HtmlEncode(s);
    }
}
