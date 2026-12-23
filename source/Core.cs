// Everything that does not need a window: lobby files, invites, settings, finding the game.
// Written for the C# 5 compiler that ships with Windows, so no newer syntax.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace RdoLobby
{
    /// <summary>A problem worth showing to the user, already worded for them.</summary>
    public class LobbyException : Exception
    {
        public LobbyException(string message) : base(message) { }
    }

    public class Lobby
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Code { get; set; }
        public int Lines { get; set; }
        public string Notes { get; set; }

        public Lobby() { Id = Guid.NewGuid().ToString("N"); Name = ""; Code = ""; Notes = ""; Lines = 2; }
    }

    public class State
    {
        public List<Lobby> Lobbies { get; set; }
        public string GameFolder { get; set; }
        public bool AutoPublic { get; set; }
        public bool FirstRunDone { get; set; }
        // What this app last wrote, so changes made by something else can be noticed.
        public string ActiveName { get; set; }
        public string ActiveCode { get; set; }
        public int ActiveLines { get; set; }
        public string ActiveHash { get; set; }
        // Set once the game has been seen running privately; cleared when back to public.
        public bool PendingReturn { get; set; }
        public string GameStamp { get; set; }
        // A startup.meta that was not a lobby file, kept so it can be put back.
        public string OriginalFile { get; set; }
        public string OriginalDate { get; set; }
        public bool OriginalOutdated { get; set; }

        public State() { Lobbies = new List<Lobby>(); AutoPublic = true; }
    }

    public static class MetaFile
    {
        // Byte for byte what the original RDO Lobby Manager 1.2.12 writes.
        // Changing anything here stops players on the old tool from matching.
        static readonly string[][] Items =
        {
            new[] { "platform:/data/cdimages/scaleform_platform_pc.rpf", "RPF_FILE" },
            new[] { "platform:/data/ui/value_conversion.rpf", "RPF_FILE" },
            new[] { "platform:/data/ui/widgets.rpf", "RPF_FILE" },
            new[] { "platform:/textures/ui/ui_photo_stickers.rpf", "RPF_FILE" },
            new[] { "platform:/textures/ui/ui_platform.rpf", "RPF_FILE" },
            new[] { "platform:/data/ui/stylesCatalog", "aWeaponizeDisputants" },
            new[] { "platform:/data/cdimages/scaleform_frontend.rpf", "RPF_FILE_PRE_INSTALL" },
            new[] { "platform:/textures/ui/ui_startup_textures.rpf", "RPF_FILE" },
            new[] { "platform:/data/ui/startup_data.rpf", "RPF_FILE" }
        };

        public static readonly string Xml = BuildXml();
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static string BuildXml()
        {
            var l = new List<string>
            {
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>",
                "<CDataFileMgr__ContentsOfDataFileXml>",
                " <disabledFiles />",
                " <includedXmlFiles itemType=\"CDataFileMgr__DataFileArray\" />",
                " <includedDataFiles />",
                " <dataFiles itemType=\"CDataFileMgr__DataFile\">"
            };
            foreach (var i in Items)
            {
                l.Add("  <Item>");
                l.Add("   <filename>" + i[0] + "</filename>");
                l.Add("   <fileType>" + i[1] + "</fileType>" + (i[1] == "aWeaponizeDisputants" ? " <!-- collision -->" : ""));
                l.Add("  </Item>");
            }
            l.Add(" </dataFiles>");
            l.Add(" <contentChangeSets itemType=\"CDataFileMgr__ContentChangeSet\" />");
            l.Add(" <patchFiles />");
            l.Add("</CDataFileMgr__ContentsOfDataFileXml>");
            return string.Join("\r\n", l);
        }

        public static byte[] Build(string code, int lines)
        {
            var sb = new StringBuilder(Xml);
            for (int i = 0; i < lines; i++) sb.Append("\r\n");
            sb.Append(code);
            return Utf8.GetBytes(sb.ToString());
        }

        /// <summary>Reads code and line count back. False if this is not a standard lobby file.</summary>
        public static bool TryParse(byte[] data, out string code, out int lines)
        {
            code = null; lines = 0;
            if (data == null) return false;
            string rest = Utf8.GetString(data);
            if (!rest.StartsWith(Xml, StringComparison.Ordinal)) return false;
            rest = rest.Substring(Xml.Length);
            while (rest.StartsWith("\r\n", StringComparison.Ordinal)) { rest = rest.Substring(2); lines++; }
            if (rest.Length == 0) return false;
            code = rest;
            // Anything that does not survive the round trip would be a different lobby.
            return Build(code, lines).SequenceEqual(data);
        }

        public static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }
    }

    public static class Fingerprint
    {
        // 64 easily told apart words. Order matters: changing it changes everyone's match codes.
        static readonly string[] Words = (
            "WOLF BEAR ELK HAWK CROW BISON COUGAR FOX OTTER RAVEN EAGLE MOOSE BADGER VIPER HERON COYOTE " +
            "RIVER CANYON MESA PRAIRIE SWAMP RIDGE VALLEY FOREST DESERT CREEK HOLLOW BLUFF LAKE SUMMIT MEADOW CAVERN " +
            "SADDLE SPUR LASSO WAGON LANTERN ANVIL BARREL PISTOL HATCHET BANJO SALOON STIRRUP CAMPFIRE COMPASS KETTLE BUGLE " +
            "COPPER SILVER GOLDEN IRON AMBER CRIMSON COBALT IVORY DUSTY FROZEN LUCKY SILENT RUSTY MIDNIGHT THUNDER PAINTED").Split(' ');

        public static string Of(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                int number = ((h[2] << 8) | h[3]) % 100;
                return Words[h[0] % 64] + "-" + Words[h[1] % 64] + "-" + number.ToString("00");
            }
        }

        public static string Of(string code, int lines) { return Of(MetaFile.Build(code, lines)); }
        public static int WordCount { get { return Words.Distinct().Count(); } }
    }

    public static class Codes
    {
        const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789"; // no 0/O, 1/l/I
        public const int MaxLines = 99;

        public static string Generate(int length = 20)
        {
            var sb = new StringBuilder();
            var one = new byte[1];
            int limit = 256 - 256 % Alphabet.Length; // reject the uneven tail so every letter is equally likely
            using (var rng = RandomNumberGenerator.Create())
                while (sb.Length < length)
                {
                    rng.GetBytes(one);
                    if (one[0] < limit) sb.Append(Alphabet[one[0] % Alphabet.Length]);
                }
            return sb.ToString();
        }

        public static bool IsWeak(string code) { return code.Length < 12; }

        public static void Validate(string name, string code, int lines)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new LobbyException("Give the lobby a name.");
            if (name.Length > 60) throw new LobbyException("That name is too long. Use 60 characters or fewer.");
            if (string.IsNullOrEmpty(code)) throw new LobbyException("Enter a lobby code, or click Generate.");
            if (code.Length > 100) throw new LobbyException("That code is too long. Use 100 characters or fewer.");
            if (code != code.Trim()) throw new LobbyException("The code starts or ends with a space. Remove it, or your friends won't match.");
            if (code.Any(c => c < 32 || c > 126)) throw new LobbyException("Use only plain English letters, numbers and symbols in the code.");
            if (lines < 1 || lines > MaxLines) throw new LobbyException("Under Advanced, Lines must be between 1 and " + MaxLines + ".");
        }
    }

    public static class Invite
    {
        const string Prefix = "RDOLOBBY1-";

        public static string Create(Lobby l)
        {
            byte[] body = Encoding.UTF8.GetBytes(l.Lines + "\n" + l.Code + "\n" + l.Name);
            byte[] all = body.Concat(Check(body)).ToArray();
            return Prefix + Convert.ToBase64String(all).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static bool LooksLikeInvite(string text) { return text != null && text.Contains(Prefix); }

        public static Lobby Parse(string text)
        {
            var bad = new LobbyException("That invite is incomplete or damaged. Ask your friend to copy it again.");
            if (!LooksLikeInvite(text)) throw new LobbyException("No lobby invite found. An invite starts with " + Prefix);
            // Chat apps wrap long lines, so join pieces that follow directly after a line break.
            string t = Regex.Replace(text.Substring(text.IndexOf(Prefix, StringComparison.Ordinal) + Prefix.Length), @"\r?\n", "");
            string b64 = Regex.Match(t, "^[A-Za-z0-9_-]*").Value.Replace('-', '+').Replace('_', '/');
            byte[] all;
            try { all = Convert.FromBase64String(b64 + new string('=', (4 - b64.Length % 4) % 4)); }
            catch (FormatException) { throw bad; }
            if (all.Length < 8) throw bad;
            byte[] body = all.Take(all.Length - 4).ToArray();
            if (!Check(body).SequenceEqual(all.Skip(all.Length - 4))) throw bad;
            string[] parts = Encoding.UTF8.GetString(body).Split(new[] { '\n' }, 3);
            int lines;
            if (parts.Length != 3 || !int.TryParse(parts[0], out lines)) throw bad;
            Codes.Validate(parts[2], parts[1], lines);
            return new Lobby { Name = parts[2], Code = parts[1], Lines = lines };
        }

        static IEnumerable<byte> Check(byte[] body)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(body).Take(4).ToArray();
        }
    }

    public class GameInstall
    {
        public string Folder;
        public string Store;      // Steam, Epic, Rockstar
        public string LaunchUri;  // null: start PlayRDR2.exe / RDR2.exe directly
        public string Manifest;   // Steam manifest, used to notice updates
    }

    public static class GameFinder
    {
        public static bool IsGameFolder(string folder)
        {
            try { return !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "RDR2.exe")); }
            catch (ArgumentException) { return false; }
        }

        public static List<GameInstall> FindAll()
        {
            var found = new List<GameInstall>();
            foreach (Func<IEnumerable<GameInstall>> source in new Func<IEnumerable<GameInstall>>[] { () => Steam(SteamRoot()), () => Epic(EpicManifests()), Rockstar })
            {
                // One unreadable launcher must not hide the others.
                try { found.AddRange(source().ToList()); }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is System.Security.SecurityException || e is InvalidOperationException)) throw;
                }
            }
            return found.Where(g => IsGameFolder(g.Folder))
                        .GroupBy(g => Path.GetFullPath(g.Folder).TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
                        .Select(g => g.First()).ToList();
        }

        /// <summary>Matches a folder to its store so the game can be started the right way.</summary>
        public static GameInstall Describe(string folder)
        {
            string full = Path.GetFullPath(folder).TrimEnd('\\');
            return FindAll().FirstOrDefault(g => string.Equals(Path.GetFullPath(g.Folder).TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))
                   ?? new GameInstall { Folder = full, Store = "Rockstar" };
        }

        static string SteamRoot() { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string; }

        public static IEnumerable<GameInstall> Steam(string root)
        {
            if (string.IsNullOrEmpty(root)) yield break;
            var libraries = new List<string> { root };
            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            foreach (string lib in libraries)
                // 1174180 is Red Dead Redemption 2, 1404210 is standalone Red Dead Online.
                foreach (string app in new[] { "1174180", "1404210" })
                {
                    string manifest = Path.Combine(lib, "steamapps", "appmanifest_" + app + ".acf");
                    if (!File.Exists(manifest)) continue;
                    Match dir = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
                    if (dir.Success)
                        yield return new GameInstall { Folder = Path.GetFullPath(Path.Combine(lib, "steamapps", "common", dir.Groups[1].Value)), Store = "Steam", LaunchUri = "steam://rungameid/" + app, Manifest = manifest };
                }
        }

        static string EpicManifests()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        }

        public static IEnumerable<GameInstall> Epic(string folder)
        {
            if (!Directory.Exists(folder)) yield break;
            foreach (string item in Directory.GetFiles(folder, "*.item"))
            {
                IDictionary d;
                try { d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(item)) as IDictionary; }
                catch (ArgumentException) { continue; }
                if (d == null || !(d["InstallLocation"] is string)) continue;
                string location = (string)d["InstallLocation"];
                if (!IsGameFolder(location)) continue;
                string id = string.Join(":", new[] { "CatalogNamespace", "CatalogItemId", "AppName" }.Select(k => Uri.EscapeDataString((d[k] as string) ?? "")));
                yield return new GameInstall { Folder = location, Store = "Epic", LaunchUri = "com.epicgames.launcher://apps/" + id.Replace(":", "%3A") + "?action=launch&silent=true" };
            }
        }

        static IEnumerable<GameInstall> Rockstar()
        {
            foreach (string key in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Rockstar Games\Red Dead Redemption 2", @"HKEY_LOCAL_MACHINE\SOFTWARE\Rockstar Games\Red Dead Redemption 2" })
            {
                string folder = Registry.GetValue(key, "InstallFolder", null) as string;
                if (!string.IsNullOrEmpty(folder)) yield return new GameInstall { Folder = folder, Store = "Rockstar" };
            }
        }

        /// <summary>Changes whenever the game is updated.</summary>
        public static string Stamp(GameInstall g)
        {
            var exe = new FileInfo(Path.Combine(g.Folder, "RDR2.exe"));
            string stamp = exe.Exists ? exe.Length + "/" + exe.LastWriteTimeUtc.Ticks : "none";
            if (g.Manifest != null && File.Exists(g.Manifest))
                stamp += "/" + Regex.Match(File.ReadAllText(g.Manifest), "\"buildid\"\\s+\"(\\d+)\"").Groups[1].Value;
            return stamp;
        }
    }

    public class Store
    {
        public readonly string FilePath;
        public State State;
        public string LoadProblem;

        public Store(string path) { FilePath = path; Load(); }

        void Load()
        {
            State = new State();
            if (!File.Exists(FilePath)) return;
            try
            {
                State s = new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(FilePath));
                if (s == null) throw new InvalidOperationException();
                if (s.Lobbies == null) s.Lobbies = new List<Lobby>();
                State = s;
            }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is InvalidOperationException)) throw;
                // Keep the damaged file: it may hold codes the user has nowhere else.
                string kept = FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(FilePath, kept);
                LoadProblem = "Your saved lobbies could not be read, so the list starts empty. The old file was kept as " + Path.GetFileName(kept) + ".";
            }
        }

        public void Save() { SafeWrite(FilePath, new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(State))); }

        /// <summary>Writes beside the target, then swaps it in, so a crash never leaves half a file.</summary>
        public static void SafeWrite(string path, byte[] data)
        {
            string temp = path + ".rdolobby-tmp";
            try
            {
                File.WriteAllBytes(temp, data);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    public enum Mode { Public, Private, Unknown }

    public class Status
    {
        public Mode Mode;
        public string Name;
        public string LobbyId;
        public string Fingerprint;
        /// <summary>The lobby this app set is no longer in the game folder.</summary>
        public bool ChangedOutside;
    }

    /// <summary>Switches the game between private and public.</summary>
    public class Manager
    {
        public readonly Store Store;
        public State State { get { return Store.State; } }
        public Manager(Store store) { Store = store; }

        public string MetaPath
        {
            get
            {
                if (!GameFinder.IsGameFolder(State.GameFolder))
                    throw new LobbyException("Red Dead Redemption 2 was not found. Click \"Change folder\" and pick the folder that contains RDR2.exe.");
                return Path.Combine(State.GameFolder, @"x64\data\startup.meta");
            }
        }

        byte[] ReadMeta() { string p = MetaPath; return File.Exists(p) ? File.ReadAllBytes(p) : null; }

        public Status GetStatus()
        {
            byte[] data = Guard(() => ReadMeta());
            var s = new Status { Mode = Mode.Public };
            string hash = data == null ? null : MetaFile.Hash(data);
            s.ChangedOutside = State.ActiveHash != null && hash != State.ActiveHash;
            if (data == null) return s;
            s.Fingerprint = Fingerprint.Of(data);
            string code; int lines;
            if (!MetaFile.TryParse(data, out code, out lines)) { s.Mode = Mode.Unknown; return s; }
            s.Mode = Mode.Private;
            Lobby known = Match(code, lines);
            if (known != null) { s.Name = known.Name; s.LobbyId = known.Id; }
            else s.Name = hash == State.ActiveHash ? State.ActiveName : null;
            return s;
        }

        Lobby Match(string code, int lines) { return State.Lobbies.FirstOrDefault(l => l.Code == code && l.Lines == lines); }

        public void GoPrivate(Lobby lobby) { GoPrivate(lobby.Name, lobby.Code, lobby.Lines); }

        public void GoPrivate(string name, string code, int lines)
        {
            Guard(() =>
            {
                string path = MetaPath;
                KeepWhatIsThere();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                byte[] data = MetaFile.Build(code, lines);
                byte[] there = ReadMeta();
                // Already set: leave everything alone, including a pending return to public.
                if (there != null && there.SequenceEqual(data) && State.ActiveHash == MetaFile.Hash(data))
                {
                    if (State.ActiveName != name) { State.ActiveName = name; Store.Save(); }
                    return 0;
                }
                Store.SafeWrite(path, data);
                if (!File.ReadAllBytes(path).SequenceEqual(data))
                    throw new LobbyException("The lobby file did not save correctly. Something else may be changing it. Try again.");
                State.ActiveName = name; State.ActiveCode = code; State.ActiveLines = lines; State.ActiveHash = MetaFile.Hash(data);
                State.PendingReturn = false;
                Store.Save();
                return 0;
            });
        }

        public void GoPublic()
        {
            Guard(() =>
            {
                string path = MetaPath;
                KeepWhatIsThere();
                if (File.Exists(path)) File.Delete(path);
                ForgetActive();
                return 0;
            });
        }

        /// <summary>Accept whatever is in the game folder now and stop warning about it.</summary>
        public void ForgetActive()
        {
            State.ActiveName = State.ActiveCode = State.ActiveHash = null;
            State.ActiveLines = 0; State.PendingReturn = false;
            Store.Save();
        }

        public void Reapply() { GoPrivate(State.ActiveName, State.ActiveCode, State.ActiveLines); }

        /// <summary>Never lose something this app did not write: save it before replacing or deleting it.</summary>
        void KeepWhatIsThere()
        {
            byte[] data = ReadMeta();
            if (data == null || MetaFile.Hash(data) == State.ActiveHash) return;
            string code; int lines;
            if (MetaFile.TryParse(data, out code, out lines))
            {
                if (Match(code, lines) != null) return;
                State.Lobbies.Add(new Lobby { Name = FreeName("Recovered lobby"), Code = code, Lines = lines, Notes = "Found in the game folder on " + DateTime.Now.ToString("d MMM yyyy") + "." });
            }
            else
            {
                State.OriginalFile = Convert.ToBase64String(data);
                State.OriginalDate = DateTime.Now.ToString("d MMM yyyy, HH:mm");
                State.OriginalOutdated = false;
            }
            Store.Save(); // before the caller touches the game file
        }

        public void RestoreOriginal()
        {
            if (State.OriginalFile == null) throw new LobbyException("There is no saved original file.");
            Guard(() =>
            {
                string path = MetaPath;
                byte[] original = Convert.FromBase64String(State.OriginalFile);
                KeepWhatIsThere();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Store.SafeWrite(path, original);
                ForgetActive();
                return 0;
            });
        }

        public string FreeName(string wanted)
        {
            string name = wanted;
            for (int i = 2; State.Lobbies.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)); i++) name = wanted + " (" + i + ")";
            return name;
        }

        /// <summary>Adds a lobby unless the same code and lines are already saved. Returns the saved one.</summary>
        public Lobby Add(Lobby l, out bool isNew)
        {
            Lobby same = Match(l.Code, l.Lines);
            isNew = same == null;
            if (!isNew) return same;
            l.Name = FreeName(l.Name);
            State.Lobbies.Add(l);
            Store.Save();
            return l;
        }

        /// <summary>First start: list the lobby already active in the game, if any. True if one was added.</summary>
        public bool FirstRun()
        {
            bool isNew = false;
            if (GameFinder.IsGameFolder(State.GameFolder))
            {
                string code; int lines;
                byte[] data = Guard(() => ReadMeta());
                if (MetaFile.TryParse(data, out code, out lines))
                {
                    Lobby current = Add(new Lobby { Name = "Current lobby", Code = code, Lines = lines }, out isNew);
                    State.ActiveName = current.Name; State.ActiveCode = code; State.ActiveLines = lines; State.ActiveHash = MetaFile.Hash(data);
                }
            }
            State.FirstRunDone = true;
            Store.Save();
            return isNew;
        }

        /// <summary>True once after each game update.</summary>
        public bool CheckForUpdate(GameInstall game)
        {
            string now = Guard(() => GameFinder.Stamp(game)), before = State.GameStamp;
            if (now == before) return false;
            State.GameStamp = now;
            if (before != null && State.OriginalFile != null) State.OriginalOutdated = true;
            Store.Save();
            return before != null;
        }

        static T Guard<T>(Func<T> action)
        {
            try { return action(); }
            catch (UnauthorizedAccessException)
            {
                throw new LobbyException("Windows blocked access to the game folder. Close this app, right-click it, choose \"Run as administrator\", and try again.");
            }
            catch (IOException e)
            {
                throw new LobbyException("The lobby file could not be used. If the game is open, close it and try again.\n\nDetails: " + e.Message);
            }
        }
    }

    /// <summary>
    /// Decides when to switch back to public. RDR2 closes and reopens itself after some
    /// settings changes, so it must stay closed for a while before this says yes.
    /// </summary>
    public class ReturnWatcher
    {
        public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
        DateTime? closedAt;
        bool waitForRestart;

        /// <summary>
        /// Call after every switch. A lobby set while the game is open is meant for the next
        /// launch, so closing the game that is open now must not undo it.
        /// </summary>
        public void Switched(bool gameRunning) { waitForRestart = gameRunning; closedAt = null; }

        public bool Tick(bool running, bool isPrivate, State state, DateTime now, Action save)
        {
            if (running)
            {
                closedAt = null;
                if (waitForRestart) return false;
                if (isPrivate && !state.PendingReturn) { state.PendingReturn = true; save(); }
                return false;
            }
            waitForRestart = false;
            if (!state.PendingReturn || !isPrivate || !state.AutoPublic) { closedAt = null; return false; }
            if (closedAt == null) closedAt = now;
            return now - closedAt.Value >= Grace;
        }
    }
}
