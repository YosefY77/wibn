using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinPlus
{
    /// <summary>
    /// The search box at the top of the side menu: as you type, the side menu shows only what matches, the pages
    /// (by their name, or because options on them match) and under each page its matching options. A click on an
    /// option opens its page, scrolls to it and lights it up for a moment (like a favorite option does). Empty
    /// again, the side menu is back as it was.
    /// Titles and descriptions are searched in the language the app is shown in. The option pages are built when
    /// the search first needs them (they're built when first opened otherwise); the tool pages that scan or watch
    /// something (big files, RAM…) are found by their name only.
    /// </summary>
    public partial class MainWindow
    {
        private sealed record SearchHit(string Page, string Title, string Desc, Border? Row);

        private readonly DispatcherTimer _searchSoon = new() { Interval = TimeSpan.FromMilliseconds(140) };
        private List<SearchHit>? _searchIndex;
        private bool _searching;           // the side menu shows search results now
        private Action? _searchFirst;      // what Enter opens: the first result

        // Pages built for the search: the ones with options. Not the ones that scan, measure or watch as they open.
        private static readonly string[] SearchPages =
        {
            "hotkeys", "desktop", "startmenu", "wibnbar", "deskwidgets", "theme", "lock", "downloads", "convert", "resize", "compress", "audiovideo", "videoedit", "video", "capture",
            "game", "anim", "wallpapers", "discord",
        };

        private void SetupSearch()
        {
            SettingsSearch.TextChanged += (_, _) =>
            {
                bool any = SettingsSearch.Text.Length > 0;
                SettingsSearchHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
                SettingsSearchClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                _searchSoon.Stop();
                _searchSoon.Start();
            };
            _searchSoon.Tick += (_, _) => { _searchSoon.Stop(); RunSearch(); };
            SettingsSearchClear.Click += (_, _) => { SettingsSearch.Clear(); SettingsSearch.Focus(); };
            // Back in the box: the index again (pages may have rebuilt their options meanwhile).
            SettingsSearch.GotKeyboardFocus += (_, _) => _searchIndex = null;
            SettingsSearch.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && SettingsSearch.Text.Length > 0) { e.Handled = true; SettingsSearch.Clear(); }
                else if (e.Key == Key.Enter && _searchFirst != null) { e.Handled = true; _searchFirst(); }
            };
            // Ctrl + F anywhere in the window: to the search box.
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    SettingsSearch.Focus();
                    SettingsSearch.SelectAll();
                }
            };
        }

        private void RunSearch()
        {
            var words = Fold(SettingsSearch.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _searchFirst = null;
            if (words.Length == 0)
            {
                if (_searching) { _searching = false; ArrangeSideList(); }   // the side menu as it was
                return;
            }
            _searching = true;

            // What matches, page by page (in the side menu's order), the best first on each page.
            var pages = new Dictionary<string, (bool Page, List<(SearchHit Hit, int Score)> Options)>();
            foreach (var hit in SearchIndex())
            {
                if (!Features.IsNavOn(hit.Page) || SidePrefs.IsHidden(hit.Page)) continue;
                if (!NavOn(NavKey(hit.Page)) || SidePrefs.IsHidden(NavKey(hit.Page))) continue;   // its side-menu page (a group) is off or hidden
                if (hit.Row != null && RowId(hit.Row) is { } id && SidePrefs.IsHidden(id)) continue;
                int score = Score(words, hit);
                if (score == 0) continue;
                string nav = NavKey(hit.Page);   // a part of a group is found under the group
                if (!pages.TryGetValue(nav, out var p)) p = (false, new List<(SearchHit, int)>());
                if (hit.Row == null) p.Page = true; else p.Options.Add((hit, score));
                pages[nav] = p;
            }

            SideList.Children.Clear();
            var order = _navOrder.OfType<RadioButton>().Append(NavGeneral)
                .Select(r => r.CommandParameter as string).Where(k => k != null).Cast<string>().ToList();
            foreach (var key in order)
            {
                if (!pages.TryGetValue(key, out var found)) continue;
                var nav = NavOf(key);
                if (nav != null)
                {
                    nav.Visibility = Visibility.Visible;
                    SideList.Children.Add(nav);
                    string k = key;
                    _searchFirst ??= () => OpenPage(k);
                }
                else   // the general settings (at the bottom of the side menu): an item for it here
                {
                    string k = key;
                    var general = new RadioButton { Style = (Style)FindResource("SideItem"), Tag = NavGeneral.Tag, Content = NavGeneral.Content };
                    general.Click += (_, _) => OpenPage(k);
                    SideList.Children.Add(general);
                    _searchFirst ??= () => OpenPage(k);
                }
                foreach (var (hit, _) in found.Options.OrderByDescending(o => o.Score))
                {
                    var item = OptionItem(hit);
                    SideList.Children.Add(item);
                    _searchFirst ??= () => OpenHit(hit);
                }
            }
            if (SideList.Children.Count == 0)
                SideList.Children.Add(new TextBlock
                {
                    Text = Lang.T("ما لقيت شي"), Style = (Style)FindResource("RowDesc"), Margin = new Thickness(14, 8, 10, 8),
                    TextWrapping = TextWrapping.Wrap,
                });
            SideScroll.ScrollToTop();
        }

        /// <summary>How well it matches every word (0 = not all of them): the title counts most, then the page's name, then the description.</summary>
        private int Score(string[] words, SearchHit hit)
        {
            string title = Fold(hit.Title), desc = Fold(hit.Desc), page = Fold(PageName(hit.Page));
            int score = 0;
            foreach (var w in words)
            {
                if (title.Contains(w)) score += title.StartsWith(w) ? 6 : 4;
                else if (desc.Contains(w)) score += 1;
                else if (hit.Row != null && page.Contains(w)) continue;   // e.g. "taskbar color": the page's name and the option's
                else return 0;
            }
            return score;   // 0: only the page's name matched (the page shows, not all its options)
        }

        /// <summary>An option found, under its page in the side menu: opens it.</summary>
        private RadioButton OptionItem(SearchHit hit)
        {
            var item = new RadioButton
            {
                Style = (Style)FindResource("SideItem"),
                Tag = "",   // a small arrow: it's inside the page above it
                Content = hit.Title,
                ToolTip = hit.Desc.Length > 0 ? hit.Desc.Trim() : null,
                Margin = Lang.English ? new Thickness(14, 0, 0, 0) : new Thickness(0, 0, 14, 0),
                FontSize = 12.5,
            };
            item.Click += (_, _) => OpenHit(hit);
            return item;
        }

        private void OpenHit(SearchHit hit)
        {
            OpenPage(hit.Page);
            if (hit.Row is not { } row) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                row.BringIntoView();
                Flash(row);
            }));
        }

        /// <summary>Every page (by its name) and every option on the option pages (its title and description).</summary>
        private List<SearchHit> SearchIndex()
        {
            if (_searchIndex != null) return _searchIndex;
            var list = new List<SearchHit>();
            foreach (var nav in _navOrder.OfType<RadioButton>().Append(NavGeneral))
                if (nav.CommandParameter is string key)
                    list.Add(new SearchHit(key, nav.Content?.ToString() ?? key, "", null));
            foreach (var (_, parts) in PageGroups)   // the parts of a group, by their own names too
                foreach (var (part, name) in parts)
                    list.Add(new SearchHit(part, Lang.T(name), "", null));

            // The option pages, built now if they weren't yet (hidden: the page shown stays the same).
            foreach (var key in SearchPages)
            {
                if (!Features.IsNavOn(key)) continue;
                try { BuildForSearch(key); }
                catch (Exception ex) { CrashLog.Write("search: page " + key, ex); }
            }
            foreach (var (page, key) in PageKeys)
            {
                foreach (var row in RowsIn(page))
                {
                    string? title = TitleOf(row);
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    list.Add(new SearchHit(key, title.Trim(), DescOf(row), row));
                }
            }
            return _searchIndex = list;
        }

        /// <summary>Builds a page's content (as opening it does) without showing it.</summary>
        private void BuildForSearch(string key)
        {
            var shown = AllPages.FirstOrDefault(p => p.Visibility == Visibility.Visible);
            ShowPage(key, quiet: true);
            foreach (var p in AllPages) p.Visibility = p == shown ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The option's description: its other texts (not its title, not the options inside it).</summary>
        private static string DescOf(DependencyObject root)
        {
            var sb = new StringBuilder();
            void Walk(DependencyObject d)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                {
                    if (child is Border b && _rowStyle != null && ReferenceEquals(b.Style, _rowStyle)) continue;
                    if (child is TextBlock t && !(_rowTitleStyle != null && ReferenceEquals(t.Style, _rowTitleStyle)) && t.Text.Length > 0)
                        sb.Append(t.Text).Append(' ');
                    Walk(child);
                }
            }
            Walk(root);
            return sb.ToString();
        }

        /// <summary>Lower case, no Arabic marks (tashkeel, tatweel), and the letters people write either way made one
        /// (أ إ آ → ا، ة → ه، ى → ي), so "اعدادات" finds "إعدادات".</summary>
        private static string Fold(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c0 in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c0);
                if (cat == UnicodeCategory.NonSpacingMark || c0 == 'ـ') continue;
                char c = c0 switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ة' => 'ه', 'ى' => 'ي', 'ؤ' => 'و', 'ئ' => 'ي', _ => c0 };
                sb.Append(char.IsWhiteSpace(c) ? ' ' : c);
            }
            return sb.ToString();
        }
    }
}
