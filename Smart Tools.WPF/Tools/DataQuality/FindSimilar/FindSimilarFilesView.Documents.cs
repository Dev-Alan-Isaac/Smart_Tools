using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The compare overlay for documents: one list of what changed between the kept file and the other one, drawn
    /// like File Differences (same rows and templates), with what is the same folded away.
    /// </summary>
    public partial class SimilarFileFinderView
    {
        private IReadOnlyList<FileDiffRow> _documentRows = Array.Empty<FileDiffRow>();
        private readonly HashSet<int> _openedGaps = new();

        private async Task ShowDocumentsAsync(SimilarFileItem original, SimilarFileItem copy, CancellationToken token)
        {
            ClearDocuments();
            if (!File.Exists(original.FullPath)) return;   // already said

            bool sheets = DocumentSketcher.IsSheet(copy.Name) && DocumentSketcher.IsSheet(original.Name);
            ShowCompareStatus(Loc.T("Str_Similar_DocReading", "Comparing the contents..."));
            try
            {
                var (diff, changes) = await Task.Run(() =>
                {
                    byte[] a = File.ReadAllBytes(original.FullPath), b = File.ReadAllBytes(copy.FullPath);
                    if (DocumentSketcher.LinesToCompare(original.FullPath, a, copy.FullPath, b, token) is not var (left, right)) return (null, default);
                    var cells = sheets ? SheetChanges.Between(DocumentSketcher.ReadTables(original.FullPath, a, token)!.Value.Tables, DocumentSketcher.ReadTables(copy.FullPath, b, token)!.Value.Tables) : default;
                    return (FileDifferencesManager.DiffLines(left, right, new FileDiffOptions { IgnoreWhitespace = true }, token), cells);
                }, token);
                if (token.IsCancellationRequested) return;
                if (diff == null)
                {
                    ShowCompareStatus(Loc.F("Str_Similar_DocUnreadable", "\"{0}\" can't be read any more. Scan again.", copy.Name));
                    return;
                }

                _documentRows = diff.Rows;
                ShowDocumentRows();
                ShowCompareStatus(DescribeChanges(diff, sheets ? changes : null, copy.Matches(original)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) ShowCompareStatus(ex.Message);
            }
        }

        private static string DescribeChanges(FileDiffResult diff, SheetChanges? cells, bool same)
        {
            if (cells is { Any: true } c)
                return Loc.F("Str_Similar_DocCells", "Cells changed: {0:N0}. Rows only on the right: {1:N0}. Rows only on the left: {2:N0}.", c.Cells, c.RowsAdded, c.RowsRemoved);
            if (cells != null && diff.ChangeBlocks > 0) return Loc.T("Str_Similar_DocOrder", "The same rows, in another order or layout.");
            if (diff.ChangeBlocks > 0) return Loc.N(diff.ChangeBlocks, "Str_Similar_DocChangesOne", "{0:N0} place differs.", "Str_Similar_DocChangesMany", "{0:N0} places differ.", diff.ChangeBlocks);
            return same
                ? Loc.T("Str_Similar_DocSame", "The contents are the same.")
                : Loc.T("Str_Similar_DocSameText", "The text is the same. The format, or pictures, comments or formulas, are not.");
        }

        private void ShowDocumentRows() =>
            ListDocument.ItemsSource = FileDifferencesManager.Project(_documentRows, onlyChanges: true, _openedGaps, (start, count) => new FileDiffRow
            {
                Kind = FileDiffLineKind.Gap,
                GapStart = start,
                GapCount = count,
                GapText = Loc.F("Str_FileDiff_GapText", "⋯  {0} unchanged lines - click to show", count.ToString("N0")),
            }).Rows;

        private void ClearDocuments()
        {
            _documentRows = Array.Empty<FileDiffRow>();
            _openedGaps.Clear();
            ListDocument.ItemsSource = null;
        }

        private void ListDocument_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not FileDiffRow { Kind: FileDiffLineKind.Gap } gap) return;
            _openedGaps.Add(gap.GapStart);
            ShowDocumentRows();
        }
    }
}
