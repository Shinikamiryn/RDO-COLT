// The window, tray icon, shortcuts and start-up.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using IOPath = System.IO.Path;

[assembly: AssemblyTitle("RDO-COLT")]
[assembly: AssemblyProduct("RDO-COLT")]
[assembly: AssemblyDescription("Red Dead Online Custom Online Lobby Tool")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace RdoLobby
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // --test <folder>: throwaway settings and game folder, and the game is never started.
            int t = Array.IndexOf(args, "--test");
            string test = t >= 0 && t + 1 < args.Length ? IOPath.GetFullPath(args[t + 1]) : null;
            string id = "RdoLobbyManager2-" + Environment.UserName + (test == null ? "" : "-" + MetaFile.Hash(System.Text.Encoding.UTF8.GetBytes(test)).Substring(0, 8));
            string command = CommandFrom(args);

            bool first;
            using (var mutex = new Mutex(true, "Local\\" + id, out first))
            {
                if (!first)
                {
                    try
                    {
                        using (var pipe = new NamedPipeClientStream(".", id, PipeDirection.Out))
                        {
                            pipe.Connect(5000);
                            using (var w = new StreamWriter(pipe)) w.Write(command);
                        }
                    }
                    catch (Exception e)
                    {
                        if (!(e is TimeoutException || e is IOException || e is UnauthorizedAccessException)) throw;
                        MessageBox.Show("RDO-COLT is already open but not responding. Close it from the tray icon and try again.", "RDO-COLT");
                        return 1;
                    }
                    return 0;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add((ResourceDictionary)Ui.Load("Theme.xaml"));
                app.DispatcherUnhandledException += (s, e) =>
                {
                    e.Handled = true;
                    MessageBox.Show("Something unexpected went wrong. Your saved lobbies are safe.\n\nDetails: " + e.Exception.Message, "RDO-COLT", MessageBoxButton.OK, MessageBoxImage.Error);
                };
                MainUi ui;
                try { ui = new MainUi(test, id); }
                catch (Exception e)
                {
                    if (!(e is LobbyException || e is IOException || e is UnauthorizedAccessException)) throw;
                    MessageBox.Show("RDO-COLT could not start.\n\n" + e.Message, "RDO-COLT", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
                ui.Start(command);
                app.Run();
                return 0;
            }
        }

        static string CommandFrom(string[] args)
        {
            int p = Array.IndexOf(args, "--play");
            if (p >= 0 && p + 1 < args.Length) return "play:" + args[p + 1];
            return "show";
        }
    }

    static class Ui
    {
        public static object Load(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return XamlReader.Load(s);
        }
        public static Stream Icon() { return Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"); }
    }

    public enum Place { Public, Solo, Lobby }

    public class Row
    {
        public Place Place { get; set; }
        public Lobby Lobby { get; set; }
        public string Name { get; set; }
        public string Icon { get; set; }
        public string Tag { get; set; }
    }

    class MainUi
    {
        const string Title = "RDO-COLT", Solo = "Solo";
        readonly string test;
        readonly string pipeName;
        readonly Manager manager;
        readonly Window window;
        readonly Forms.NotifyIcon tray;
        readonly ReturnWatcher watcher = new ReturnWatcher();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        GameInstall game;
        bool showCode, exiting, refreshing, running, updated, trayHintShown;
        string notice;          // one-off message in the banner
        string lastSeen;        // what the window currently shows, to avoid needless redraws

        T Get<T>(string name) where T : class { return (T)window.FindName(name); }
        State State { get { return manager.State; } }

        public MainUi(string testFolder, string id)
        {
            test = testFolder; pipeName = id;
            manager = new Manager(new Store(SettingsPath()));
            notice = manager.Store.LoadProblem;
            window = (Window)Ui.Load("Main.xaml");
            using (Stream s = Ui.Icon()) window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            using (Stream s = Ui.Icon()) tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(s), Text = Title };
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) Show(); };
            tray.ContextMenuStrip = new Forms.ContextMenuStrip();
            tray.ContextMenuStrip.Opening += (s, e) => { BuildTrayMenu(); e.Cancel = false; };
            FindGame();
            if (!State.FirstRunDone)
            {
                if (manager.FirstRun() && notice == null) notice = "Welcome! The lobby already set in your game was added to your list. Click Edit to rename it.";
            }
            Wire();
        }

        // ---- Files and folders -------------------------------------------------------

        /// <summary>Beside the exe, so the app stays portable; Documents if that folder is read-only.</summary>
        string SettingsPath()
        {
            if (test != null) { Directory.CreateDirectory(test); return IOPath.Combine(test, "settings.json"); }
            const string name = "RDO-COLT.settings.json";
            string beside = IOPath.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (File.Exists(beside)) return beside;
            string documents = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name);
            if (File.Exists(documents)) return documents;
            try
            {
                string probe = beside + ".probe";
                File.WriteAllText(probe, ""); File.Delete(probe);
                return beside;
            }
            catch (UnauthorizedAccessException) { return documents; }
            catch (IOException) { return documents; }
        }

        void FindGame()
        {
            if (test != null) State.GameFolder = IOPath.Combine(test, "game");
            else if (!GameFinder.IsGameFolder(State.GameFolder))
            {
                GameInstall found = GameFinder.FindAll().FirstOrDefault();
                if (found != null) State.GameFolder = found.Folder;
            }
            game = GameFinder.IsGameFolder(State.GameFolder) ? GameFinder.Describe(State.GameFolder) : null;
        }

        bool GameRunning()
        {
            Process[] all = Process.GetProcessesByName(test == null ? "RDR2" : "RdoFakeGame");
            foreach (Process p in all) p.Dispose();
            return all.Length > 0;
        }

        // ---- Start, close, second copies ---------------------------------------------

        public void Start(string command)
        {
            tray.Visible = true;
            running = GameRunning();
            timer.Tick += (s, e) => Tick();
            timer.Start();
            new Thread(Listen) { IsBackground = true }.Start();
            Refresh();
            Do(command);
        }

        void Listen()
        {
            while (true)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In))
                    {
                        pipe.WaitForConnection();
                        string text;
                        using (var r = new StreamReader(pipe)) text = r.ReadToEnd();
                        window.Dispatcher.BeginInvoke(new Action(() => Do(text)));
                    }
                }
                catch (IOException) { Thread.Sleep(500); }
            }
        }

        void Do(string command)
        {
            if (!command.StartsWith("play:")) { Show(); return; }
            Lobby l = State.Lobbies.FirstOrDefault(x => x.Id == command.Substring(5));
            if (l == null) { notice = "That shortcut is for a lobby you have deleted."; Refresh(); Show(); return; }
            // Stay in the tray when all went well; open the window when there is something to say.
            if (!Play(() => manager.GoPrivate(l), l.Name) || notice != null) Show();
        }

        void Show()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        void Exit() { exiting = true; timer.Stop(); tray.Visible = false; tray.Dispose(); window.Close(); Application.Current.Shutdown(); }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (exiting) return;
            e.Cancel = true;
            // Closing the window must not break the promise to go back to public.
            if (State.AutoPublic && (running || State.PendingReturn) && State.ActiveHash != null)
            {
                window.Hide();
                if (!trayHintShown) tray.ShowBalloonTip(6000, Title, "Still here in the tray, so it can go back to public after you close the game.", Forms.ToolTipIcon.Info);
                trayHintShown = true;
            }
            else window.Dispatcher.BeginInvoke(new Action(Exit));
        }

        // ---- Watching the game ---------------------------------------------------------

        void Tick()
        {
            try
            {
                bool now = GameRunning();
                if (running && !now) notice = null; // "restart the game" is done
                running = now;
                Status s = game == null ? null : manager.GetStatus();
                bool isPrivate = s != null && s.Mode == Mode.Private;
                if (watcher.Tick(running, isPrivate, State, DateTime.Now, manager.Store.Save))
                {
                    manager.GoPublic();
                    tray.ShowBalloonTip(5000, Title, "Game closed. You're back to public lobbies.", Forms.ToolTipIcon.Info);
                }
                if (game != null && !running && manager.CheckForUpdate(game)) updated = true;
                Refresh();
            }
            catch (LobbyException e) { if (notice != e.Message) { notice = e.Message; Refresh(); } }
            catch (IOException) { }                 // settings or manifest busy; the next tick retries
            catch (UnauthorizedAccessException) { }
        }

        // ---- Actions -------------------------------------------------------------------

        /// <summary>Runs an action and shows any problem in plain words. False if it failed.</summary>
        bool Try(Action a)
        {
            try { a(); Refresh(); return true; }
            catch (LobbyException e) { Refresh(); Say(e.Message, MessageBoxImage.Warning); }
            catch (UnauthorizedAccessException e) { Say("Windows blocked that.\n\nDetails: " + e.Message, MessageBoxImage.Warning); }
            catch (IOException e) { Say("A file could not be used.\n\nDetails: " + e.Message, MessageBoxImage.Warning); }
            catch (ExternalException e) { Say("Windows could not finish that. Try again.\n\nDetails: " + e.Message, MessageBoxImage.Warning); }
            return false;
        }

        void Say(string text, MessageBoxImage image)
        {
            if (window.IsVisible) MessageBox.Show(window, text, Title, MessageBoxButton.OK, image);
            else MessageBox.Show(text, Title, MessageBoxButton.OK, image);
        }

        bool Ask(string text) { return MessageBox.Show(window, text, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK; }

        /// <summary>Switches lobby. A running game only notices after a restart, so say so.</summary>
        bool Switch(Action change, string what)
        {
            return Try(() =>
            {
                running = GameRunning();
                string before = State.ActiveHash;
                change();
                bool same = before == State.ActiveHash;
                if (!same) watcher.Switched(running);
                notice = running && same ? what + " was already set, so nothing changed." : running ? "Switched to " + what + ". Close and reopen the game for it to take effect." : null;
            });
        }

        bool Play(Action change, string what)
        {
            if (!Switch(change, what)) return false;
            if (running) return true;
            return Try(() =>
            {
                if (game == null) throw new LobbyException("Red Dead Redemption 2 was not found. Click \"Change folder\" first.");
                if (test != null) { File.AppendAllText(IOPath.Combine(test, "launched.txt"), what + "\n"); return; }
                if (game.LaunchUri != null) { using (Process.Start(game.LaunchUri)) { } return; }
                string exe = new[] { "PlayRDR2.exe", "RDR2.exe" }.Select(x => IOPath.Combine(game.Folder, x)).First(File.Exists);
                using (Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = game.Folder })) { }
            });
        }

        void GoSolo() { manager.GoPrivate(Solo, Codes.Generate(), 2); }

        Row Current { get { return Get<ListBox>("List").SelectedItem as Row; } }
        Lobby Selected { get { Row r = Current; return r == null ? null : r.Lobby; } }

        Action ChangeTo(Row r)
        {
            if (r.Place == Place.Public) return manager.GoPublic;
            if (r.Place == Place.Solo) return GoSolo;
            return () => manager.GoPrivate(r.Lobby);
        }

        void Click(string button, Action a) { Get<Button>(button).Click += (s, e) => a(); }
        void ClickLobby(string button, Action<Lobby> a) { Click(button, () => { Lobby l = Selected; if (l != null) a(l); }); }

        void Wire()
        {
            window.Closing += OnClosing;
            Click("Start", () => { Row r = Current; if (r != null) Play(ChangeTo(r), r.Name); });
            Click("Apply", () => { Row r = Current; if (r != null) Switch(ChangeTo(r), r.Name); });
            Click("NewLobby", () => { var l = new Lobby { Code = Codes.Generate() }; if (EditDialog("New lobby", "Create", l)) AddAndSelect(l); });
            Click("Join", JoinDialog);
            Click("Folder", ChangeFolder);
            Click("Restore", RestoreOriginal);
            Click("ShowCode", () => { showCode = !showCode; ShowDetails(); });
            ClickLobby("CopyInvite", l => Try(() =>
            {
                Clipboard.SetDataObject(Invite.Create(l), true);
                notice = "Invite copied. Send it only to people you want in, since it contains the lobby code.";
            }));
            ClickLobby("Shortcut", l => Try(() => { MakeShortcut(l); notice = "Shortcut added to your desktop. If you move this app, make the shortcut again."; }));
            ClickLobby("Edit", l => { string code = l.Code; int lines = l.Lines; if (EditDialog("Edit lobby", "Save", l)) SaveChanged(l, code, lines); });
            ClickLobby("NewCode", l =>
            {
                if (!Ask("Make a new code for \"" + l.Name + "\"?\n\nThe old code stops matching yours, so send a new invite to everyone you still want in.")) return;
                string code = l.Code;
                l.Code = Codes.Generate();
                SaveChanged(l, code, l.Lines);
            });
            ClickLobby("Delete", l =>
            {
                if (!Ask("Delete \"" + l.Name + "\"?\n\nYou'll need a new invite to get it back.")) return;
                Try(() => { State.Lobbies.Remove(l); manager.Store.Save(); });
            });
            Get<ListBox>("List").SelectionChanged += (s, e) => { if (!refreshing) { showCode = false; ShowDetails(); } };
            CheckBox auto = Get<CheckBox>("AutoPublic");
            auto.IsChecked = State.AutoPublic;
            auto.Click += (s, e) => Try(() => { State.AutoPublic = auto.IsChecked == true; manager.Store.Save(); });
        }

        /// <summary>After an edit: save, and if that lobby is the active one, update the game file too.</summary>
        void SaveChanged(Lobby l, string oldCode, int oldLines)
        {
            if (!Try(manager.Store.Save)) return;
            bool active = State.ActiveHash != null && State.ActiveCode == oldCode && State.ActiveLines == oldLines;
            if (active) Switch(() => manager.GoPrivate(l), l.Name);
            lastSeen = null; Refresh();
        }

        void AddAndSelect(Lobby l)
        {
            Try(() =>
            {
                bool isNew;
                Lobby saved = manager.Add(l, out isNew);
                if (!isNew) notice = "You already have this lobby. It's saved as \"" + saved.Name + "\".";
                Refresh();
                Select(saved);
            });
        }

        void Select(Lobby l)
        {
            var list = Get<ListBox>("List");
            list.SelectedItem = list.Items.Cast<Row>().FirstOrDefault(r => r.Lobby == l);
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        }

        void ChangeFolder()
        {
            using (var d = new Forms.FolderBrowserDialog { Description = "Pick the folder that contains RDR2.exe", ShowNewFolderButton = false, SelectedPath = State.GameFolder ?? "" })
            {
                if (d.ShowDialog() != Forms.DialogResult.OK) return;
                Try(() =>
                {
                    if (!GameFinder.IsGameFolder(d.SelectedPath)) throw new LobbyException("RDR2.exe isn't in that folder, so nothing was changed.");
                    if (string.Equals(d.SelectedPath, State.GameFolder, StringComparison.OrdinalIgnoreCase)) return;
                    State.GameFolder = d.SelectedPath;
                    State.GameStamp = null;
                    game = GameFinder.Describe(d.SelectedPath);
                    manager.ForgetActive();
                });
            }
        }

        void RestoreOriginal()
        {
            string text = "Put back the startup.meta that was in your game folder on " + State.OriginalDate + "?";
            if (State.OriginalOutdated) text += "\n\nThe game has been updated since then, so this file may be out of date. Playing public without it is safer.";
            if (Ask(text)) Switch(manager.RestoreOriginal, "the original file");
        }

        void MakeShortcut(Lobby l)
        {
            string safe = string.Concat(l.Name.Select(c => IOPath.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            string desktop = test ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string exe = Assembly.GetExecutingAssembly().Location;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(IOPath.Combine(desktop, "RDO - " + safe + ".lnk"));
            link.TargetPath = exe;
            link.Arguments = "--play " + l.Id + (test == null ? "" : " --test \"" + test + "\"");
            link.WorkingDirectory = IOPath.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Description = "Play Red Dead Online in this private lobby";
            link.Save();
        }

        // ---- Dialogs -------------------------------------------------------------------

        bool Dialog(string title, string ok, bool invite, Action<Window> fill, Action<Window> accept)
        {
            var d = (Window)Ui.Load("Dialog.xaml");
            d.Title = title; d.Owner = window; d.Icon = window.Icon;
            ((UIElement)d.FindName("InvitePanel")).Visibility = invite ? Visibility.Visible : Visibility.Collapsed;
            ((UIElement)d.FindName("EditPanel")).Visibility = invite ? Visibility.Collapsed : Visibility.Visible;
            var okButton = (Button)d.FindName("Ok");
            okButton.Content = ok;
            fill(d);
            var first = (TextBox)d.FindName(invite ? "InviteBox" : "NameBox");
            d.Loaded += (s, e) => { first.Focus(); first.SelectAll(); };
            okButton.Click += (s, e) =>
            {
                try { accept(d); d.DialogResult = true; }
                catch (LobbyException x)
                {
                    var error = (TextBlock)d.FindName("Error");
                    error.Text = x.Message; error.Visibility = Visibility.Visible;
                }
            };
            return d.ShowDialog() == true;
        }

        bool EditDialog(string title, string ok, Lobby l)
        {
            Func<Window, string, TextBox> box = (d, n) => (TextBox)d.FindName(n);
            return Dialog(title, ok, false, d =>
            {
                box(d, "NameBox").Text = l.Name; box(d, "CodeBox").Text = l.Code; box(d, "LinesBox").Text = l.Lines.ToString(); box(d, "NotesBox").Text = l.Notes ?? "";
                ((Expander)d.FindName("Advanced")).IsExpanded = l.Lines != 2;
                ((Button)d.FindName("Generate")).Click += (s, e) => box(d, "CodeBox").Text = Codes.Generate();
            }, d =>
            {
                int lines;
                if (!int.TryParse(box(d, "LinesBox").Text, out lines)) throw new LobbyException("Under Advanced, Lines must be a number. If you're not sure, use 2.");
                string name = box(d, "NameBox").Text.Trim(), code = box(d, "CodeBox").Text;
                // An old lobby's unusual code is left alone unless it is actually changed.
                Codes.Validate(name, code == l.Code && code.Length > 0 ? "unchanged" : code, lines);
                if (State.Lobbies.Any(x => x != l && x.Code == code && x.Lines == lines)) throw new LobbyException("You already have a lobby with this code.");
                l.Name = name; l.Code = code; l.Lines = lines; l.Notes = box(d, "NotesBox").Text.Trim();
            });
        }

        void JoinDialog()
        {
            Lobby joined = null;
            bool ok = Dialog("Join with an invite", "Add lobby", true, d =>
            {
                string clip = "";
                try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch (ExternalException) { }
                if (Invite.LooksLikeInvite(clip)) ((TextBox)d.FindName("InviteBox")).Text = clip;
            }, d => joined = Invite.Parse(((TextBox)d.FindName("InviteBox")).Text));
            if (ok) AddAndSelect(joined);
        }

        // ---- Drawing -------------------------------------------------------------------

        static Brush Colour(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        void Refresh()
        {
            Status s = null; string problem = null;
            if (game != null) { try { s = manager.GetStatus(); } catch (LobbyException e) { problem = e.Message; } }

            string seen = string.Join("|", new object[] { s == null ? problem ?? "none" : s.Mode + s.Name + s.LobbyId + s.Fingerprint + s.ChangedOutside, running, updated, notice, State.GameFolder, State.OriginalFile != null,
                string.Join(";", State.Lobbies.Select(l => l.Id + l.Name + l.Code + l.Lines + l.Notes)) });
            if (seen == lastSeen) return;
            lastSeen = seen;

            string title, sub, dot;
            if (s == null) { title = game == null ? "Game not found" : "Can't read the lobby file"; sub = problem ?? "Click \"Change folder\" and pick the folder that contains RDR2.exe."; dot = "#8A7D70"; }
            else if (s.Mode == Mode.Public) { title = "Public"; sub = "You'll play with everyone."; dot = "#6FBF73"; }
            else if (s.Mode == Mode.Private) { bool solo = IsSolo(s); title = solo ? Solo : "Private: " + (s.Name ?? "a lobby not in your list"); sub = solo ? "You'll play alone." : "Friend check: " + s.Fingerprint; dot = "#E3B96B"; }
            else { title = "Unknown startup file"; sub = "Something other than a lobby is changing how the game starts."; dot = "#FF9C8F"; }
            if (running) sub += "  •  Game is running";
            Get<TextBlock>("StatusTitle").Text = title;
            Get<TextBlock>("StatusSub").Text = sub;
            Get<Ellipse>("Dot").Fill = Colour(dot);
            string tip = Title + "\n" + title;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
            foreach (string b in new[] { "Start", "Apply" }) Get<Button>(b).IsEnabled = game != null;
            Get<TextBlock>("GamePath").Text = game == null ? "Game folder not set" : game.Folder + (test != null ? "" : "  (" + game.Store + ")");
            Get<Button>("Restore").Visibility = State.OriginalFile == null ? Visibility.Collapsed : Visibility.Visible;

            DrawBanner(s);
            DrawList(s);
            ShowDetails();
        }

        void DrawBanner(Status s)
        {
            if (s != null && s.ChangedOutside)
                Banner((updated ? "The game was updated and your lobby file changed." : "Something else changed your lobby file.") + " \"" + State.ActiveName + "\" is no longer set.",
                    "Set it again", () => { updated = false; Switch(manager.Reapply, State.ActiveName); }, "Leave it", () => { updated = false; Try(manager.ForgetActive); });
            else if (notice != null) Banner(notice, null, null, "OK", () => { notice = null; Refresh(); });
            else if (updated)
                Banner("The game was updated. " + (s != null && s.Mode == Mode.Private ? "Your lobby file is still in place, but check you can reach your friends." : "Your lobbies are unaffected."),
                    null, null, "OK", () => { updated = false; Refresh(); });
            else Get<Border>("Banner").Visibility = Visibility.Collapsed;
        }

        Action bannerYes, bannerNo;
        void Banner(string text, string yes, Action onYes, string no, Action onNo)
        {
            if (bannerNo == null) { Click("BannerYes", () => bannerYes()); Click("BannerNo", () => bannerNo()); }
            bannerYes = onYes; bannerNo = onNo;
            Get<TextBlock>("BannerText").Text = text;
            Get<Button>("BannerYes").Content = yes;
            Get<Button>("BannerYes").Visibility = yes == null ? Visibility.Collapsed : Visibility.Visible;
            Get<Button>("BannerNo").Content = no;
            Get<Border>("Banner").Visibility = Visibility.Visible;
        }

        static bool IsSolo(Status s) { return s != null && s.Mode == Mode.Private && s.LobbyId == null && s.Name == Solo; }

        void DrawList(Status s)
        {
            var list = Get<ListBox>("List");
            Row keep = Current;
            // Icons are from the Segoe MDL2 font in Windows: globe, person, padlock.
            var rows = new List<Row>
            {
                new Row { Place = Place.Public, Name = "Public", Icon = "\uE774", Tag = s != null && s.Mode == Mode.Public ? "Active" : "" },
                new Row { Place = Place.Solo, Name = Solo, Icon = "\uE77B", Tag = IsSolo(s) ? "Active" : "" }
            };
            rows.AddRange(State.Lobbies.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(l => new Row { Place = Place.Lobby, Lobby = l, Name = l.Name, Icon = "\uE72E", Tag = s != null && s.LobbyId == l.Id ? "Active" : "" }));
            refreshing = true;
            list.ItemsSource = rows;
            list.SelectedItem = (keep == null ? null : rows.FirstOrDefault(r => r.Place == keep.Place && r.Lobby == keep.Lobby))
                ?? rows.FirstOrDefault(r => r.Tag != "") ?? rows[0];
            list.ScrollIntoView(list.SelectedItem);
            refreshing = false;
        }

        void ShowDetails()
        {
            Row r = Current;
            if (r == null) return;
            Lobby l = r.Lobby;
            Get<TextBlock>("Name").Text = r.Name;
            Get<TextBlock>("About").Text = r.Place == Place.Public ? "Normal Red Dead Online with everyone else."
                : "Just you. A new random code is made every time, so nobody can join.";
            Get<UIElement>("About").Visibility = l == null ? Visibility.Visible : Visibility.Collapsed;
            Get<UIElement>("LobbyInfo").Visibility = Get<UIElement>("LobbyButtons").Visibility = l == null ? Visibility.Collapsed : Visibility.Visible;
            if (l == null) return;
            Get<TextBlock>("Match").Text = Fingerprint.Of(l.Code, l.Lines);
            Get<TextBlock>("Code").Text = showCode ? l.Code : new string('•', 12);
            Get<Button>("ShowCode").Content = showCode ? "Hide" : "Show";
            Get<UIElement>("Weak").Visibility = Codes.IsWeak(l.Code) ? Visibility.Visible : Visibility.Collapsed;
            Visibility notes = string.IsNullOrEmpty(l.Notes) ? Visibility.Collapsed : Visibility.Visible;
            Get<UIElement>("NotesLabel").Visibility = notes;
            Get<TextBlock>("Notes").Visibility = notes;
            Get<TextBlock>("Notes").Text = l.Notes;
        }

        void BuildTrayMenu()
        {
            var items = tray.ContextMenuStrip.Items;
            items.Clear();
            items.Add(new Forms.ToolStripMenuItem(Get<TextBlock>("StatusTitle").Text.Replace("&", "&&")) { Enabled = false });
            items.Add(new Forms.ToolStripSeparator());
            foreach (Lobby l in State.Lobbies.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Take(15))
            {
                Lobby lobby = l;
                items.Add("Start " + lobby.Name.Replace("&", "&&"), null, (s, e) => PlayFromTray(() => manager.GoPrivate(lobby), lobby.Name));
            }
            items.Add("Start Solo", null, (s, e) => PlayFromTray(GoSolo, Solo));
            items.Add("Start Public", null, (s, e) => PlayFromTray(manager.GoPublic, "Public"));
            items.Add("Go public without starting", null, (s, e) => { Switch(manager.GoPublic, "public"); if (notice != null) Show(); });
            items.Add(new Forms.ToolStripSeparator());
            items.Add("Open", null, (s, e) => Show());
            items.Add("Exit", null, (s, e) => Exit());
        }

        void PlayFromTray(Action change, string what) { Play(change, what); if (notice != null) Show(); }
    }
}
