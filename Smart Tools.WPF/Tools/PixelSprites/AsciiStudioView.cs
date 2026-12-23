using MaterialDesignThemes.Wpf;
using System.Windows;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII Studio: one tool with three modes, chosen with tiles on top of the options sidebar. Pictures (GIFs too) and Draw are the same
    /// art page, so a converted picture can be touched up by hand; Video is its own page. A file dropped on the wrong mode goes to the right one.
    /// </summary>
    public sealed class AsciiStudioView : ToolTabHub
    {
        private const int Pictures = 0, Video = 1, Draw = 2;

        /// <summary>The two pages, made when a mode first needs them.</summary>
        private sealed class Pages
        {
            public Action<int> Select = _ => { };
            private AsciiArtView? _art;
            private AsciiVideoView? _video;

            private AsciiArtView Art() => _art ??= new AsciiArtView
            {
                PageRequested = draw => Select(draw ? Draw : Pictures),
                VideosAdded = (files, only) =>
                {
                    VideoPage().AddSources(files);
                    if (only) Select(Video);
                },
            };

            private AsciiVideoView VideoPage() => _video ??= new AsciiVideoView
            {
                PicturesAdded = (files, only) =>
                {
                    if (only) Select(Pictures);
                    Art().AddSources(files);
                },
            };

            private HubTab ArtTab(string key, string fallback, PackIconKind icon, bool draw) =>
                new(key, fallback, icon, Art, v => ((AsciiArtView)v).CancelActiveRun(), v => ((AsciiArtView)v).ShowPage(draw));

            public HubTab[] Tabs() => new[]
            {
                ArtTab("Str_AsciiStudio_Picture", "Pictures", PackIconKind.ImageFilterBlackWhite, draw: false),
                new HubTab("Str_AsciiStudio_Video", "Video", PackIconKind.MovieFilterOutline, VideoPage, v => ((AsciiVideoView)v).CancelActiveRun()),
                ArtTab("Str_AsciiStudio_Draw", "Draw", PackIconKind.LeadPencil, draw: true),
            };
        }

        public AsciiStudioView() : this(new Pages()) { }

        private AsciiStudioView(Pages pages) : base("ascii-studio", "Str_Tour_AsciiStudio_Tabs", pages.Tabs(), "Str_AsciiStudio_Type") => pages.Select = Select;
    }
}
