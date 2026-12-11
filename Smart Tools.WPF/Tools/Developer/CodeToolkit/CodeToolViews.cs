using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Views
{
    // The Code Toolkit's three modes as three tools (2026-12-11). One page and engine behind them: CodeToolkitView.

    public sealed class CodeMinifierView : CodeToolkitView
    {
        public CodeMinifierView() : base(CodeToolMode.Minify) { }
    }

    public sealed class CodeBeautifierView : CodeToolkitView
    {
        public CodeBeautifierView() : base(CodeToolMode.Beautify) { }
    }

    public sealed class CodeDiffView : CodeToolkitView
    {
        public CodeDiffView() : base(CodeToolMode.Diff) { }
    }
}
