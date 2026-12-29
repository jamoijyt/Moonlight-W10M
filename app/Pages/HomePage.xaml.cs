using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moonlight.Controls;
using Moonlight.Core;
using Moonlight.Input;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.UI;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace Moonlight.Pages
{
    public sealed partial class HomePage : Page, IHandlesBack
    {
        private readonly DispatcherTimer flipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        private readonly DispatcherTimer refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        private readonly Random random = new Random();
        private Pc current;
        private bool leaving, refreshing, started;

        public HomePage()
        {
            InitializeComponent();
            // Tiles slide to their new places when one is added, removed or resized.
            PcTiles.ChildrenTransitions = new TransitionCollection { new RepositionThemeTransition() };
            GameTiles.ChildrenTransitions = new TransitionCollection { new RepositionThemeTransition() };
            flipTimer.Tick += (s, e) => FlipOne();
            LastScreens.Changed += () => { var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => { ShowPcs(); ShowGames(); }); };
            refreshTimer.Tick += async (s, e) => await RefreshAsync(false);
            BuildSettings();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.None;
            Phone.ShowStatusBar(true);
            Sky.Visibility = Settings.Sky ? Visibility.Visible : Visibility.Collapsed;
            leaving = false;
            flipTimer.Start();
            refreshTimer.Start();
            if (e.NavigationMode == NavigationMode.Back)
            {
                BuildSettings();
                ShowPcs();
                ShowGames();
                await Task.Yield();
                Turnstile.In(Visible(), false);
                await RefreshAsync(false);
                return;
            }
            try
            {
                await Library.LoadAsync();
                await Layouts.LoadAsync();
                await LastScreens.LoadAsync();
            }
            catch (Exception ex) { await TellAsync("Moonlight couldn't start properly", ex.Message); }
            started = true;
            current = Library.Find(Settings.LastPc) ?? Library.Pcs.FirstOrDefault(p => p.IsPaired);
            ShowPcs();
            ShowGames();
            var target = e.Parameter as TileTarget;
            if (target != null) Open(target);
            else { await Task.Yield(); Turnstile.In(Visible()); }
            await RefreshAsync(true);
            await Tiles.UpdateAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            flipTimer.Stop();
            refreshTimer.Stop();
        }

        public bool GoBack()
        {
            if (Sections.SelectedIndex == 0) return false;
            Sections.SelectedIndex = 0;
            return true;
        }

        // Opens whatever a Start tile points at.
        public async void Open(TileTarget target)
        {
            await Library.LoadAsync();
            var pc = Library.Find(target.PcKey);
            if (pc == null) { await TellAsync("That PC isn't here any more", "It was removed from Moonlight, so this tile no longer works. You can unpin it from Start."); return; }
            if (target.AppId == 0) await OpenPcAsync(pc, null);
            else Frame.Navigate(typeof(StreamPage), new Stream.Session(pc, target.AppId, target.Name));
        }

        // ---- Tiles ----

        private IEnumerable<UIElement> Visible()
        {
            var panel = Sections.SelectedIndex == 0 ? PcTiles : Sections.SelectedIndex == 1 ? GameTiles : null;
            return panel == null ? new List<UIElement>() : panel.Children.Take(16).ToList();
        }

        private void FlipOne()
        {
            var tiles = Visible().OfType<LiveTile>().Where(t => t.BackBody.Length > 0).ToList();
            if (tiles.Count > 0) tiles[random.Next(tiles.Count)].Flip();
        }

        private static readonly Brush offBrush = new SolidColorBrush(Color.FromArgb(255, 0x30, 0x30, 0x30));

        private void ShowPcs()
        {
            // Reuse the tiles that are already there, so a refresh doesn't make the page flicker.
            var old = PcTiles.Children.OfType<LiveTile>().Where(t => t.Tag is Pc).ToDictionary(t => (Pc)t.Tag);
            foreach (var gone in old.Where(o => !Library.Pcs.Contains(o.Key))) PcTiles.Children.Remove(gone.Value);
            int at = 0;
            foreach (var pc in Library.Pcs)
            {
                LiveTile tile;
                if (!old.TryGetValue(pc, out tile))
                {
                    tile = new LiveTile { Tag = pc, Size = TileSize.Wide, Glyph = "\uE977" };
                    tile.Clicked += async (s, e) => await OpenPcAsync(pc, (LiveTile)s);
                    tile.Held += (s, where) => PcMenu(pc, (LiveTile)s, where);
                    PcTiles.Children.Insert(at, tile);
                }
                at++;
                bool on = pc.State == PcState.Online;
                tile.Title = pc.Name.Length > 0 ? pc.Name : pc.Address;
                tile.Heading = pc.State == PcState.Unknown ? "checking" : !on ? "offline" : !pc.IsPaired ? "tap to pair" : pc.RunningAppId != 0 ? "running" : "online";
                tile.Light = pc.State == PcState.Unknown ? (Color?)null : !on ? Color.FromArgb(255, 0x80, 0x80, 0x80) : pc.IsPaired ? Color.FromArgb(255, 0x7C, 0xFF, 0x9B) : Color.FromArgb(255, 0xFF, 0xC4, 0x2E);
                tile.Face = on ? Look.Brush("AccentBrush") : offBrush;
                var screen = LastScreens.For(pc);
                tile.Drifts = true;
                tile.Art = screen == null ? null : screen.Picture;
                tile.Glyph = screen == null ? "\uE977" : "";
                var running = pc.RunningAppId == 0 || pc.Games == null ? null : pc.Games.FirstOrDefault(g => g.Id == pc.RunningAppId);
                tile.BackBody = running != null ? running.Name + " is running" : on && pc.Gpu.Length > 0 ? pc.Gpu : on ? "ready to stream" : Wake.CanWake(pc) ? "hold this tile to wake it" : "";
                tile.BackTitle = pc.Address;
            }
            if (!PcTiles.Children.OfType<LiveTile>().Any(t => (t.Tag as string) == "add"))
            {
                var add = new LiveTile { Tag = "add", Size = TileSize.Medium, Glyph = "\uE710", Title = "add pc", Face = offBrush };
                add.Clicked += (s, e) => OnAdd(s, null);
                PcTiles.Children.Add(add);
            }
            NoPcs.Visibility = started && Library.Pcs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowGames()
        {
            var games = current == null ? null : current.Games;
            if (current == null) GameNote.Text = "Pick a PC first. Its games will be here.";
            else if (!current.IsPaired) GameNote.Text = "Pair with " + current.Name + " to see its games.";
            else if (games == null) GameNote.Text = current.State == PcState.Offline ? current.Name + " is offline." : "Loading games from " + current.Name;
            else if (games.Count == 0) GameNote.Text = "Sunshine on " + current.Name + " has no games yet. Add them on its Applications page.";
            else GameNote.Text = "on " + current.Name;

            var wanted = new List<string>();
            var list = new List<LiveTile>();
            var old = GameTiles.Children.OfType<LiveTile>().ToDictionary(t => (string)t.Tag);
            if (games != null && current.IsPaired)
            {
                var pc = current;
                foreach (var game in games.OrderBy(g => g.Id != pc.RunningAppId))
                {
                    bool running = game.Id == pc.RunningAppId;
                    string key = pc.Key + "/" + game.Id;
                    LiveTile tile;
                    if (!old.TryGetValue(key, out tile))
                    {
                        tile = new LiveTile { Tag = key, Title = game.Name, Face = Look.Brush("AccentBrush") };
                        tile.Clicked += (s, e) => PlayGame(pc, game, (LiveTile)s);
                        tile.Held += (s, where) => GameMenu(pc, game, (LiveTile)s, where);
                    }
                    ShowArt(tile, pc, game);
                    tile.Size = running ? TileSize.Wide : (TileSize)Settings.TileSize(pc, game.Id, (int)TileSize.Medium);
                    tile.Heading = running ? "running, tap to resume" : "";
                    tile.BackBody = game.Name;
                    tile.BackTitle = LastPlayed.Describe(key);
                    list.Add(tile);
                    if (running)
                    {
                        LiveTile quit;
                        if (!old.TryGetValue("quit", out quit))
                        {
                            quit = new LiveTile { Tag = "quit", Size = TileSize.Medium, Glyph = "\uE711", Title = "quit game", Face = offBrush };
                            quit.Clicked += async (s, e) => await QuitAsync(current);
                        }
                        list.Add(quit);
                    }
                }
            }
            if (list.SequenceEqual(GameTiles.Children.OfType<LiveTile>())) return;
            GameTiles.Children.Clear();
            foreach (var tile in list) GameTiles.Children.Add(tile);
        }

        // The last screen if there is one, otherwise the box art.
        private static async void ShowArt(LiveTile tile, Pc pc, Game game)
        {
            var screen = LastScreens.For(pc, game.Id);
            var art = screen != null ? screen.Picture : await Art.GetAsync(pc, game.Id);
            tile.Drifts = screen != null;
            tile.Art = art;
            tile.Initial = art != null || game.Name.Length == 0 ? "" : game.Name.Substring(0, 1).ToLower();
        }

        // ---- PCs ----

        private async Task RefreshAsync(bool search)
        {
            if (refreshing || !started) return;
            refreshing = true;
            Busy.IsIndeterminate = search;
            try
            {
                var finding = search || Library.Pcs.Count == 0 ? Discovery.FindAsync() : Task.FromResult(new List<Pc>());
                await Task.WhenAll(Library.Pcs.ToList().Select(RefreshPcAsync));
                foreach (var found in await finding)
                {
                    int before = Library.Pcs.Count;
                    if (Library.Pcs.Any(p => p.Address == found.Address && p.HttpPort == found.HttpPort && p.State == PcState.Online)) continue;
                    // Ask it who it is before deciding whether it's one we know at a new address.
                    if (!await new HostClient(found).RefreshAsync()) continue;
                    var pc = Library.Merge(found);
                    await RefreshPcAsync(pc);
                }
                if (search) await Library.SaveAsync();
            }
            finally
            {
                refreshing = false;
                Busy.IsIndeterminate = false;
            }
        }

        private async Task RefreshPcAsync(Pc pc)
        {
            await new HostClient(pc).RefreshAsync();
            if (current == null && pc.IsPaired) current = pc;
            if (pc == current && pc.State == PcState.Online && pc.IsPaired && pc.Games == null) await LoadGamesAsync(pc);
            if (leaving) return;
            ShowPcs();
            ShowGames();
        }

        private async Task LoadGamesAsync(Pc pc)
        {
            try { await new HostClient(pc).GamesAsync(); }
            catch (MoonlightException ex) { if (pc == current) GameNote.Text = ex.Message; }
        }

        private async Task OpenPcAsync(Pc pc, LiveTile tile)
        {
            if (leaving) return;
            Busy.IsIndeterminate = true;
            bool on = await new HostClient(pc).RefreshAsync();
            Busy.IsIndeterminate = false;
            ShowPcs();
            if (!on)
            {
                if (!Wake.CanWake(pc)) { await TellAsync(pc.Name + " isn't answering", "Check that it's on, that Sunshine is running, and that the phone is on the same network."); return; }
                if (await AskAsync(pc.Name + " isn't answering", "It may be asleep. Send it a wake-up signal?", "wake it", "cancel")) await WakeAsync(pc);
                return;
            }
            if (!pc.IsPaired) { await LeaveAsync(tile); Frame.Navigate(typeof(PairPage), pc); return; }
            if (current != pc) GameTiles.Children.Clear();
            current = pc;
            Settings.LastPc = pc.Key;
            ShowGames();
            Sections.SelectedIndex = 1;
            await LoadGamesAsync(pc);
            ShowGames();
            Turnstile.In(Visible());
        }

        private async Task WakeAsync(Pc pc)
        {
            Busy.IsIndeterminate = true;
            await Wake.SendAsync(pc);
            for (int i = 0; i < 15 && !await new HostClient(pc).RefreshAsync(2000); i++) await Task.Delay(1000);
            Busy.IsIndeterminate = false;
            ShowPcs();
            if (pc.State != PcState.Online) await TellAsync(pc.Name + " didn't wake up", "Wake-on-LAN has to be switched on in the PC's BIOS and in its network adapter's settings.");
        }

        private void PcMenu(Pc pc, LiveTile tile, Point where)
        {
            Phone.Tick();
            var menu = new MenuFlyout();
            bool pinned = Tiles.IsPinned(pc, 0);
            Add(menu, pinned ? "unpin from Start" : "pin to Start", async () => { if (pinned) await Tiles.UnpinAsync(pc, 0); else await Tiles.PinAsync(pc, 0, pc.Name); });
            if (pc.State != PcState.Online && Wake.CanWake(pc)) Add(menu, "wake up", () => WakeAsync(pc));
            if (pc.State == PcState.Online) Add(menu, pc.IsPaired ? "pair again" : "pair", async () => { pc.Certificate = ""; await LeaveAsync(tile); Frame.Navigate(typeof(PairPage), pc); });
            var monitors = new MenuFlyoutSubItem { Text = "monitor" };
            for (int i = 0; i <= 4; i++)
            {
                int number = i;
                var item = new ToggleMenuFlyoutItem { Text = i == 0 ? "Sunshine's choice" : "monitor " + i, IsChecked = Settings.MonitorOf(pc) == i };
                item.Click += (s, e) => Settings.SetMonitorOf(pc, number);
                monitors.Items.Add(item);
            }
            menu.Items.Add(monitors);
            Add(menu, "remove", async () =>
            {
                if (!await AskAsync("Remove " + pc.Name + "?", "You'll have to pair with it again to use it.", "remove", "keep")) return;
                Library.Pcs.Remove(pc);
                await LastScreens.ForgetAsync(screen => screen.PcKey == pc.Key);
                if (current == pc) current = null;
                await Library.SaveAsync();
                ShowPcs();
                ShowGames();
            });
            menu.ShowAt(tile, where);
        }

        private async void OnAdd(object sender, RoutedEventArgs e)
        {
            var box = new TextBox { PlaceholderText = "192.168.1.20", Margin = new Thickness(0, 12, 0, 0) };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Type the PC's name or IP address.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(box);
            var dialog = new ContentDialog { Title = "add a pc", Content = panel, PrimaryButtonText = "add", SecondaryButtonText = "cancel" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            string address = box.Text.Trim();
            if (address.Length == 0) return;
            var pc = new Pc { Address = address, Name = address };
            int colon = address.LastIndexOf(':'), port;
            if (colon > 0 && address.IndexOf(':') == colon && int.TryParse(address.Substring(colon + 1), out port) && port > 5 && port < 65536)
            {
                pc.Address = address.Substring(0, colon);
                pc.HttpPort = port;
                pc.HttpsPort = port - 5;
            }
            Busy.IsIndeterminate = true;
            bool on = await new HostClient(pc).RefreshAsync(6000);
            Busy.IsIndeterminate = false;
            if (!on) { await TellAsync("Nothing answered at " + address, "Check the address, and that Sunshine is running on that PC."); return; }
            Library.Merge(pc);
            await Library.SaveAsync();
            ShowPcs();
            await RefreshAsync(false);
        }

        private async void OnRefresh(object sender, RoutedEventArgs e)
        {
            if (current != null) current.Games = null;
            await RefreshAsync(true);
        }

        // ---- Games ----

        private async void PlayGame(Pc pc, Game game, LiveTile tile)
        {
            if (leaving) return;
            if (pc.RunningAppId != 0 && pc.RunningAppId != game.Id)
            {
                var running = pc.Games.FirstOrDefault(g => g.Id == pc.RunningAppId);
                if (!await AskAsync("Close " + (running == null ? "the running game" : running.Name) + "?", "Your PC can only stream one at a time. Anything you haven't saved will be lost.", "close it", "cancel")) return;
            }
            LastPlayed.Now(pc.Key + "/" + game.Id);
            await LeaveAsync(tile);
            Frame.Navigate(typeof(StreamPage), new Stream.Session(pc, game.Id, game.Name));
        }

        private void GameMenu(Pc pc, Game game, LiveTile tile, Point where)
        {
            Phone.Tick();
            var menu = new MenuFlyout();
            bool pinned = Tiles.IsPinned(pc, game.Id);
            Add(menu, pinned ? "unpin from Start" : "pin to Start", async () => { if (pinned) await Tiles.UnpinAsync(pc, game.Id); else await Tiles.PinAsync(pc, game.Id, game.Name); });
            var size = new MenuFlyoutSubItem { Text = "tile size" };
            foreach (TileSize option in Enum.GetValues(typeof(TileSize)))
            {
                var item = new ToggleMenuFlyoutItem { Text = option.ToString().ToLower(), IsChecked = tile.Size == option };
                item.Click += (s, e) => { Settings.SetTileSize(pc, game.Id, (int)option); tile.Size = option; };
                size.Items.Add(item);
            }
            menu.Items.Add(size);
            var pads = new MenuFlyoutSubItem { Text = "controller layout" };
            string key = pc.Key + "/" + game.Id;
            foreach (var layout in Layouts.All)
            {
                var item = new ToggleMenuFlyoutItem { Text = layout.Name, IsChecked = Layouts.For(key) == layout };
                item.Click += (s, e) => Settings.SetLayoutFor(key, layout.Name);
                pads.Items.Add(item);
            }
            menu.Items.Add(pads);
            if (pc.RunningAppId == game.Id) Add(menu, "quit game", () => QuitAsync(pc));
            menu.ShowAt(tile, where);
        }

        private async Task QuitAsync(Pc pc)
        {
            if (!await AskAsync("Quit the running game?", "Anything you haven't saved will be lost.", "quit", "cancel")) return;
            Busy.IsIndeterminate = true;
            string problem = null;
            try { await new HostClient(pc).QuitAsync(); }
            catch (MoonlightException ex) { problem = ex.Message; }
            Busy.IsIndeterminate = false;
            ShowPcs();
            ShowGames();
            if (problem != null) await TellAsync("Couldn't quit it", problem);
        }

        // ---- Bits and pieces ----

        private async Task LeaveAsync(UIElement chosen)
        {
            leaving = true;
            await Turnstile.OutAsync(Visible(), chosen);
        }

        private static void Add(MenuFlyout menu, string text, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (s, e) => await action();
            menu.Items.Add(item);
        }

        public static async Task TellAsync(string title, string text)
        {
            var dialog = new MessageDialog(text, title);
            try { await dialog.ShowAsync(); }
            catch (Exception) { /* Windows only allows one dialog at a time. */ }
        }

        private static async Task<bool> AskAsync(string title, string text, string yes, string no)
        {
            var dialog = new MessageDialog(text, title);
            dialog.Commands.Add(new UICommand(yes) { Id = true });
            dialog.Commands.Add(new UICommand(no) { Id = false });
            dialog.DefaultCommandIndex = 0;
            dialog.CancelCommandIndex = 1;
            try { var answer = await dialog.ShowAsync(); return answer != null && answer.Id is bool && (bool)answer.Id; }
            catch (Exception) { return false; }
        }

        private void OnSection(object sender, SelectionChangedEventArgs e)
        {
            Bar.Visibility = Sections.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
            AddButton.Visibility = Sections.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            Follow();
        }

        private void OnScroll(object sender, ScrollViewerViewChangedEventArgs e) { Follow(); }

        private void Follow()
        {
            var scroll = Sections.SelectedIndex == 0 ? PcScroll : Sections.SelectedIndex == 1 ? GameScroll : SettingsScroll;
            Sky.Follow(Sections.SelectedIndex, scroll.VerticalOffset);
        }
    }

    internal static class LastPlayed
    {
        private static Windows.Foundation.Collections.IPropertySet Store { get { return Windows.Storage.ApplicationData.Current.LocalSettings.Values; } }
        public static void Now(string key) { Store["played/" + key] = DateTimeOffset.Now; }
        public static string Describe(string key)
        {
            object when;
            if (!Store.TryGetValue("played/" + key, out when) || !(when is DateTimeOffset)) return "not played yet";
            int days = (DateTime.Today - ((DateTimeOffset)when).LocalDateTime.Date).Days;
            return days <= 0 ? "played today" : days == 1 ? "played yesterday" : "played " + days + " days ago";
        }
    }
}
