using MaterialDesignThemes.Wpf;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using UserControl = System.Windows.Controls.UserControl;
using Panel = System.Windows.Controls.Panel;
using Rectangle = System.Windows.Shapes.Rectangle;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// Makes the whole page of a tool accept files and folders dropped anywhere on it, and hands them to the
    /// <see cref="InputFolderCard"/> on that page, with the same dimmed "Drop to add" cover the other tools have.
    /// A page that already takes drops itself (its root has AllowDrop) is left alone, and so is a page with
    /// more than one visible input card (it could not tell which one is meant). Every card registers itself.
    /// </summary>
    internal static class InputCardPageDrop
    {
        private sealed class PageState
        {
            public bool Skip;
            public readonly List<InputFolderCard> Cards = new();
            public Border? Cover;
            public bool OwnCover;   // the page already draws its own drop cover
            public DispatcherTimer? HideTimer;
        }

        private static readonly ConditionalWeakTable<UserControl, PageState> Pages = new();
        private static readonly List<WeakReference<InputFolderCard>> AllCards = new();

        public static void Register(InputFolderCard card)
        {
            var view = PageOf(card);
            if (view == null) return;

            if (!Pages.TryGetValue(view, out var state))
            {
                state = new PageState { Skip = view.AllowDrop };
                Pages.Add(view, state);
                Attach(view, state);
            }
            if (!state.Cards.Contains(card)) state.Cards.Add(card);
            AllCards.RemoveAll(w => !w.TryGetTarget(out var c) || c == card);
            AllCards.Add(new WeakReference<InputFolderCard>(card));
        }

        public static void Unregister(InputFolderCard card)
        {
            var view = PageOf(card);
            if (view != null && Pages.TryGetValue(view, out var state)) state.Cards.Remove(card);
            AllCards.RemoveAll(w => !w.TryGetTarget(out var c) || c == card);
        }

        /// <summary>
        /// A drop that came in as the old file-drop message (the way into an app running as administrator): the one
        /// visible, unlocked input card takes it; with several, the one under <paramref name="at"/>.
        /// </summary>
        public static void DropOnVisibleCard(string[] paths, UIElement? window, System.Windows.Point at)
        {
            var open = AllCards.Select(w => w.TryGetTarget(out var c) ? c : null)
                .Where(c => c != null && c.IsVisible && c.IsLoaded && !c.IsLocked).Select(c => c!).ToList();
            if (open.Count > 1 && window != null)
            {
                var under = open.Where(c =>
                {
                    try { return new Rect(c.TranslatePoint(new System.Windows.Point(0, 0), window), c.RenderSize).Contains(at); }
                    catch (InvalidOperationException) { return false; }
                }).ToList();
                open = under;
            }
            if (open.Count == 1) open[0].AcceptDropped(paths);
        }

        /// <summary>The nearest tool page above the card (the card itself is a UserControl too).</summary>
        private static UserControl? PageOf(InputFolderCard card)
        {
            for (DependencyObject? d = VisualTreeHelper.GetParent(card); d != null; d = VisualTreeHelper.GetParent(d))
                if (d is UserControl page) return page;
            return null;
        }

        private static void Attach(UserControl view, PageState state)
        {
            if (!state.Skip)
            {
                view.AllowDrop = true;
                // A page with no background is not hit-tested in its empty parts, so drags would never reach it.
                view.Background ??= System.Windows.Media.Brushes.Transparent;
                view.DragOver += (_, e) => OnOver(view, state, e);
                view.Drop += (_, e) => OnDrop(state, e);
            }
            else
            {
                // The page takes the drop itself: only add the cover, without touching the drag.
                view.PreviewDragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop) && Target(state) != null) Show(view, state); };
                view.PreviewDrop += (_, _) => Hide(state);
            }
            view.DragLeave += (_, e) =>
            {
                var p = e.GetPosition(view);
                if (p.X <= 0 || p.Y <= 0 || p.X >= view.ActualWidth || p.Y >= view.ActualHeight) Hide(state);
            };
        }

        /// <summary>The one card that takes the drop, or null (none can take it, or the page is ambiguous).</summary>
        private static InputFolderCard? Target(PageState state)
        {
            var open = state.Cards.Where(c => c.IsVisible).ToList();
            return open.Count == 1 && !open[0].IsLocked ? open[0] : null;
        }

        private static void OnOver(UserControl view, PageState state, DragEventArgs e)
        {
            var card = Target(state);
            bool ok = card != null && e.Data.GetDataPresent(DataFormats.FileDrop);
            if (!ok) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            Show(view, state);
        }

        private static void OnDrop(PageState state, DragEventArgs e)
        {
            Hide(state);
            var card = Target(state);
            if (card == null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            card.AcceptDropped(paths);
        }

        private static void Show(UserControl view, PageState state)
        {
            if (!state.OwnCover && state.Cover == null) state.OwnCover = HasOwnCover(view.Content as DependencyObject);
            if (!state.OwnCover && view.Content is Grid root)
            {
                state.Cover ??= BuildCover(root);
                state.Cover.Visibility = Visibility.Visible;
            }
            state.HideTimer ??= MakeTimer(state);
            state.HideTimer.Stop();
            state.HideTimer.Start();   // DragOver keeps coming while the pointer is over the page
        }

        /// <summary>True when the page already has a drop cover of its own (a border in the shared drop-zone style).</summary>
        private static bool HasOwnCover(DependencyObject? node)
        {
            if (node == null) return false;
            var zone = System.Windows.Application.Current?.TryFindResource("DropZoneStyle");
            if (node is Border b && zone != null && ReferenceEquals(b.Style, zone)) return true;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject d && HasOwnCover(d)) return true;
            return false;
        }

        private static DispatcherTimer MakeTimer(PageState state)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) => Hide(state);
            return timer;
        }

        private static void Hide(PageState state)
        {
            state.HideTimer?.Stop();
            if (state.Cover != null) state.Cover.Visibility = Visibility.Collapsed;
        }

        private static Border BuildCover(Grid root)
        {
            var cover = new Border { Margin = new Thickness(16, 8, 16, 16), Visibility = Visibility.Collapsed };
            cover.SetResourceReference(FrameworkElement.StyleProperty, "DropZoneStyle");
            Panel.SetZIndex(cover, 1000);
            Grid.SetRowSpan(cover, Math.Max(1, root.RowDefinitions.Count));
            Grid.SetColumnSpan(cover, Math.Max(1, root.ColumnDefinitions.Count));

            var inner = new Grid();
            var dash = new Rectangle { RadiusX = 14, RadiusY = 14, StrokeDashArray = new DoubleCollection { 6, 4 }, StrokeThickness = 2 };
            dash.SetResourceReference(Shape.StrokeProperty, "AccentColor");
            inner.Children.Add(dash);

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var badge = new ContentControl { Tag = PackIconKind.TrayArrowDown };
            badge.SetResourceReference(FrameworkElement.StyleProperty, "EmptyStateBadge");
            stack.Children.Add(badge);
            var title = new TextBlock { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 15, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.TextProperty, "Str_InputFolderCard_PageDropTitle");
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            stack.Children.Add(title);
            var hint = new TextBlock { Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
            hint.SetResourceReference(TextBlock.TextProperty, "Str_InputFolderCard_PageDropHint");
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            stack.Children.Add(hint);
            inner.Children.Add(stack);
            cover.Child = inner;

            root.Children.Add(cover);
            return cover;
        }
    }
}
