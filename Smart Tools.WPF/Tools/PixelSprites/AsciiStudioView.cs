using MaterialDesignThemes.Wpf;
using System.Windows;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII Studio: ASCII Art Maker and ASCII Video Maker as one tool with four tabs. Picture and Draw are the same art page
    /// (so a converted picture can be touched up by hand); the two video tabs are the same video page.
    /// </summary>
    public sealed class AsciiStudioView : ToolTabHub
    {
        /// <summary>The two shared pages, made when a tab first needs them.</summary>
        private sealed class Pages
        {
            public Action<int> Select = _ => { };
            private AsciiArtView? _art;
            private AsciiVideoView? _video;

            private AsciiArtView Art() => _art ??= new AsciiArtView { PageRequested = draw => Select(draw ? 1 : 0) };
            private AsciiVideoView Video() => _video ??= new AsciiVideoView { PageRequested = files => Select(files ? 3 : 2) };

            private HubTab ArtTab(string key, string fallback, PackIconKind icon, bool draw) =>
                new(key, fallback, icon, Art, v => ((AsciiArtView)v).CancelActiveRun(), v => ((AsciiArtView)v).ShowPage(draw));

            private HubTab VideoTab(string key, string fallback, PackIconKind icon, bool files) =>
                new(key, fallback, icon, Video, v => ((AsciiVideoView)v).CancelActiveRun(), v => ((AsciiVideoView)v).ShowSource(files));

            public HubTab[] Tabs() => new[]
            {
                ArtTab("Str_AsciiStudio_Picture", "Picture", PackIconKind.ImageFilterBlackWhite, draw: false),
                ArtTab("Str_AsciiStudio_Draw", "Draw", PackIconKind.LeadPencil, draw: true),
                VideoTab("Str_AsciiVideo_FromLink", "Video from a link", PackIconKind.LinkVariant, files: false),
                VideoTab("Str_AsciiVideo_FromFiles", "Videos from files", PackIconKind.FileVideoOutline, files: true),
            };
        }

        public AsciiStudioView() : this(new Pages()) { }

        private AsciiStudioView(Pages pages) : base("ascii-studio", "Str_Tour_AsciiStudio_Tabs", pages.Tabs()) => pages.Select = Select;
    }
}