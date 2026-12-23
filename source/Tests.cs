// Runs against throwaway folders only. Usage: Tests.exe <empty work folder> [startup.meta made by the old tool, code, lines]...
using System;
using System.IO;
using System.Linq;
using System.Text;
using RdoLobby;

static class Tests
{
    static int passed, failed;
    static string root;

    static void Check(string what, bool ok) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL: " + what); } }
    static void Throws(string what, Action a) { try { a(); Check(what + " (no error raised)", false); } catch (LobbyException) { Check(what, true); } }

    static Manager NewManager(string name)
    {
        string game = Path.Combine(root, name, "game");
        Directory.CreateDirectory(Path.Combine(game, @"x64\data"));
        File.WriteAllText(Path.Combine(game, "RDR2.exe"), "fake");
        var m = new Manager(new Store(Path.Combine(root, name, "settings.json")));
        m.State.GameFolder = game;
        return m;
    }

    static int Main(string[] args)
    {
        root = args[0];
        for (int i = 1; i + 2 < args.Length; i += 3)
            Check("identical to old tool, lines=" + args[i + 2], File.ReadAllBytes(args[i]).SequenceEqual(MetaFile.Build(args[i + 1], int.Parse(args[i + 2]))));

        // File format
        string code; int lines;
        Check("parse round trip", MetaFile.TryParse(MetaFile.Build("abc", 4), out code, out lines) && code == "abc" && lines == 4);
        Check("no code is not a lobby", !MetaFile.TryParse(Encoding.UTF8.GetBytes(MetaFile.Xml + "\r\n"), out code, out lines));
        Check("other file is not a lobby", !MetaFile.TryParse(Encoding.UTF8.GetBytes("<x/>"), out code, out lines));
        Check("missing file is not a lobby", !MetaFile.TryParse(null, out code, out lines));

        // Fingerprint and codes
        Check("64 distinct words", Fingerprint.WordCount == 64);
        Check("lines change fingerprint", Fingerprint.Of("abc", 2) != Fingerprint.Of("abc", 3));
        Check("codes are 20 long and unique", Enumerable.Range(0, 500).Select(_ => Codes.Generate()).Distinct().Count(c => c.Length == 20) == 500);
        Throws("space at end of code", () => Codes.Validate("a", "abc ", 2));
        Throws("empty name", () => Codes.Validate(" ", "abc", 2));
        Throws("zero lines", () => Codes.Validate("a", "abc", 0));

        // Invites
        var lobby = new Lobby { Name = "Café Posse \u2605", Code = Codes.Generate(), Lines = 7 };
        string inv = Invite.Create(lobby);
        Lobby back = Invite.Parse("join me! " + inv + " see you");
        Check("invite round trip", back.Name == lobby.Name && back.Code == lobby.Code && back.Lines == 7);
        Check("invite wrapped by chat", Invite.Parse(inv.Insert(30, "\r\n")).Code == lobby.Code);
        Throws("cut invite", () => Invite.Parse(inv.Substring(0, inv.Length - 3)));
        Throws("changed invite", () => Invite.Parse(inv.Substring(0, 20) + (inv[20] == 'A' ? 'B' : 'A') + inv.Substring(21)));
        Throws("no invite", () => Invite.Parse("hello"));

        // Private / public
        Manager m = NewManager("switch");
        Check("starts public", m.GetStatus().Mode == Mode.Public);
        bool isNew; m.Add(lobby, out isNew);
        m.GoPrivate(lobby);
        Status s = m.GetStatus();
        Check("private with name", s.Mode == Mode.Private && s.LobbyId == lobby.Id && !s.ChangedOutside);
        Check("fingerprint matches the lobby's", s.Fingerprint == Fingerprint.Of(lobby.Code, lobby.Lines));
        Check("only the lobby file left behind", Directory.GetFiles(Path.GetDirectoryName(m.MetaPath)).Length == 1);
        m.State.PendingReturn = true;
        m.GoPrivate(lobby);
        Check("setting the same lobby keeps the pending return", m.State.PendingReturn && m.GetStatus().LobbyId == lobby.Id);
        File.Delete(m.MetaPath);
        Check("notices outside change", m.GetStatus().ChangedOutside);
        m.Reapply();
        Check("reapply", m.GetStatus().Mode == Mode.Private && !m.GetStatus().ChangedOutside);
        m.GoPublic();
        Check("public removes file", !File.Exists(m.MetaPath) && m.GetStatus().Mode == Mode.Public && !m.GetStatus().ChangedOutside);
        m.GoPublic();
        Check("public twice is fine", m.GetStatus().Mode == Mode.Public);
        m.GoPrivate("Solo", "solocode", 3);
        Check("solo shows its name", m.GetStatus().Name == "Solo" && m.State.Lobbies.Count == 1);
        m.GoPrivate(lobby);
        Check("solo is not kept as a lobby", m.State.Lobbies.Count == 1);

        // Never lose foreign files
        m = NewManager("foreign");
        File.WriteAllText(m.MetaPath, "SOMETHING ELSE");
        Check("unknown file reported", m.GetStatus().Mode == Mode.Unknown);
        m.GoPrivate(lobby);
        m.GoPublic();
        m.RestoreOriginal();
        Check("original restored", File.ReadAllText(m.MetaPath) == "SOMETHING ELSE");
        File.WriteAllBytes(m.MetaPath, MetaFile.Build("friendcode", 2));
        m.GoPublic();
        Check("unlisted lobby recovered", m.State.Lobbies.Any(l => l.Code == "friendcode"));

        // Settings
        var again = new Store(m.Store.FilePath);
        Check("settings reload", again.State.Lobbies.Any(l => l.Code == "friendcode") && again.State.GameFolder == m.State.GameFolder);
        File.WriteAllText(m.Store.FilePath, "{broken");
        again = new Store(m.Store.FilePath);
        Check("damaged settings kept aside", again.LoadProblem != null && Directory.GetFiles(Path.GetDirectoryName(m.Store.FilePath), "*.damaged-*").Length == 1);

        // First run
        m = NewManager("first");
        Check("nothing to add when public", !m.FirstRun() && m.State.Lobbies.Count == 0);
        File.WriteAllBytes(m.MetaPath, MetaFile.Build("oldcode", 2));
        Check("active lobby added", m.FirstRun());
        s = m.GetStatus();
        Check("active lobby recognised", s.Name == "Current lobby" && !s.ChangedOutside);
        m.Add(new Lobby { Name = "Copy", Code = "oldcode", Lines = 2 }, out isNew);
        Check("no duplicates", !isNew && m.State.Lobbies.Count == 1);
        Check("same name gets a number", m.Add(new Lobby { Name = "current lobby", Code = "x", Lines = 2 }, out isNew).Name == "current lobby (2)");

        // Game updates
        var game = new GameInstall { Folder = m.State.GameFolder };
        Check("first look is not an update", !m.CheckForUpdate(game));
        File.WriteAllText(Path.Combine(m.State.GameFolder, "RDR2.exe"), "newer build");
        Check("update noticed once", m.CheckForUpdate(game) && !m.CheckForUpdate(game));
        m.State.GameFolder = @"Z:\nope";
        Throws("missing game folder", () => m.GoPrivate(lobby));

        // Finding the game
        string steam = Path.Combine(root, "steam"), lib = Path.Combine(root, "lib2");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps")); Directory.CreateDirectory(Path.Combine(lib, "steamapps"));
        File.WriteAllText(Path.Combine(steam, @"steamapps\libraryfolders.vdf"), "\"libraryfolders\"{\"0\"{\"path\"\t\t\"" + lib.Replace(@"\", @"\\") + "\"}}");
        File.WriteAllText(Path.Combine(lib, @"steamapps\appmanifest_1404210.acf"), "\"installdir\"\t\t\"RDR\"\n\"buildid\"\t\t\"5\"");
        var hits = GameFinder.Steam(steam).ToList();
        Check("steam second library", hits.Count == 1 && hits[0].LaunchUri.EndsWith("/1404210") && hits[0].Folder == Path.Combine(lib, @"steamapps\common\RDR"));
        string epic = Path.Combine(root, "epic"); Directory.CreateDirectory(epic);
        string epicGame = Path.Combine(root, @"switch\game");
        File.WriteAllText(Path.Combine(epic, "a.item"), "{\"InstallLocation\":\"" + epicGame.Replace(@"\", @"\\") + "\",\"CatalogNamespace\":\"ns\",\"CatalogItemId\":\"it\",\"AppName\":\"Heather\"}");
        File.WriteAllText(Path.Combine(epic, "b.item"), "not json");
        hits = GameFinder.Epic(epic).ToList();
        Check("epic", hits.Count == 1 && hits[0].LaunchUri == "com.epicgames.launcher://apps/ns%3Ait%3AHeather?action=launch&silent=true");

        // Going back to public after play
        var st = new State(); var w = new ReturnWatcher(); var t = new DateTime(2026, 1, 1); Action none = () => { };
        Check("no return before playing", !w.Tick(false, true, st, t, none) && !w.Tick(false, true, st, t.AddHours(1), none));
        w.Tick(true, true, st, t, none);
        Check("waits after closing", !w.Tick(false, true, st, t.AddSeconds(5), none) && !w.Tick(false, true, st, t.AddSeconds(50), none));
        Check("restart cancels", !w.Tick(true, true, st, t.AddSeconds(55), none) && !w.Tick(false, true, st, t.AddSeconds(80), none));
        Check("returns after a minute closed", w.Tick(false, true, st, t.AddSeconds(141), none));
        var st2 = new State(); var w2 = new ReturnWatcher();
        w2.Switched(true);
        w2.Tick(true, true, st2, t, none); w2.Tick(false, true, st2, t.AddMinutes(1), none);
        Check("switch made mid-game survives closing it", !w2.Tick(false, true, st2, t.AddMinutes(30), none));
        w2.Tick(true, true, st2, t.AddMinutes(31), none); w2.Tick(false, true, st2, t.AddMinutes(40), none);
        Check("and returns after the next session", w2.Tick(false, true, st2, t.AddMinutes(42), none));
        st.AutoPublic = false;
        Check("can be turned off", !w.Tick(false, true, st, t.AddHours(1), none));

        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
