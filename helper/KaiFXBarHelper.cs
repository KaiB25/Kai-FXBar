// Kai-FXBar Helper: Ctrl+Space popup for Premiere Pro.
// - A low-level keyboard hook reacts to Ctrl+Space only while Adobe Premiere Pro is the foreground app.
// - A tiny WebSocket server on 127.0.0.1:47321 talks to the Kai-FXBar UXP plugin inside Premiere,
//   which does the searching and applies effects/transitions.
// Build: csc.exe (C# 5, .NET Framework 4.x) - see scripts/build-helper.ps1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Kai-FXBar Helper")]
[assembly: System.Reflection.AssemblyProduct("Kai-FXBar")]
[assembly: System.Reflection.AssemblyVersion("0.9.4.0")]

namespace KaiFXBar
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }
            if (args.Length == 3 && args[0] == "--selftest") { SelfTest(args[1], int.Parse(args[2])); return; }
            if (args.Length == 2 && args[0] == "--hotkey-test")
            {
                var lines = new List<string>();
                foreach (var text in new[] { "Ctrl+Space", "ctrl+shift+k", "F9", "Alt+`", "Shift+A", "Ctrl+", "Ctrl+Alt+F12", "Win+Space", "Ctrl+X+Y" })
                {
                    HotkeySpec spec; string error;
                    bool ok = HotkeySpec.TryParse(text, out spec, out error);
                    lines.Add(text + " => " + (ok ? "OK " + spec + " vk=" + spec.Vk : "ERR " + error));
                }
                File.WriteAllLines(args[1], lines.ToArray(), Encoding.UTF8);
                return;
            }
            if (args.Length >= 2 && args[0] == "--preview") { Preview(args[1], args.Length > 2 ? args[2] : ""); return; }
            bool created;
            using (var mutex = new Mutex(true, "Kai-FXBar-Helper-Singleton", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var app = new HelperContext();
                Application.Run(app);
            }
        }

        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        // Dev: show the popup with fake rows and save a screenshot of it (glass included) to outPath.
        static void Preview(string outPath, string query)
        {
            Application.EnableVisualStyles();
            var popup = new Popup(new Bridge(47398), new Settings());
            var fake = new List<Row>();
            string[][] data = {
                new[] { "vtr", "Transition · Dissolve", "Cross Dissolve" }, new[] { "vtr", "Transition · Dissolve", "Dip to Black" },
                new[] { "vtr", "Transition · Dissolve", "Film Dissolve" }, new[] { "vtr", "Transition · Dissolve", "Blur Dissolve" },
                new[] { "vtr", "Transition · Dissolve", "Additive Dissolve" }, new[] { "vtr", "Transition · Lights & Blurs", "Light Leak" },
                new[] { "vtr", "Transition · Lights & Blurs", "Zoom Blur" }, new[] { "vtr", "Transition · Lights & Blurs", "Flash" },
                new[] { "vtr", "Transition · Lights & Blurs", "Cross Zoom" }, new[] { "vtr", "Transition · Lights & Blurs", "Directional Blur" },
                new[] { "preset", "Preset · Presets", "Kai-ZIn105" }, new[] { "preset", "Preset · Presets", "Kai-Glass Frame" },
                new[] { "vfx", "Video · Blur & Sharpen", "Gaussian Blur" }, new[] { "vfx", "Video · Blur & Sharpen", "Bokeh Blur" },
                new[] { "vfx", "Video · Blur & Sharpen", "Camera Blur" }, new[] { "vfx", "Video · Lights & Glows", "Light Leaks" },
                new[] { "vfx", "Video · Lights & Glows", "Volumetric Rays" }, new[] { "afx", "Audio · Noise Reduction/Restoration", "DeNoise" }
            };
            foreach (var d in data) fake.Add(new Row { Key = d[2], Kind = d[0], Section = d[1], Name = d[2], Sub = "", Favorite = d[2] == "Light Leak" });
            fake[8].Sub = "ADBE Cross Zoom";
            fake[10].Sub = "Transform"; fake[11].Sub = "Gaussian Blur, Rounded Crop, Stroke, Drop Shadow";
            popup.LoadPreview(fake, query, 5);
            popup.ShowForPreview();
            var timer = new System.Windows.Forms.Timer { Interval = 1200 };
            timer.Tick += delegate
            {
                timer.Stop();
                var bounds = new Rectangle(popup.Left - 20, popup.Top - 20, popup.Width + 40, popup.Height + 40);
                using (var shot = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    shot.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(outPath + ".txt", "glass=" + popup.GlassMode);
                Application.Exit();
            };
            timer.Start();
            Application.Run(popup);
        }

        // Bridge check without UI: wait for a client, send one search, write the reply to outPath.
        static void SelfTest(string outPath, int port)
        {
            var bridge = new Bridge(port);
            var done = new ManualResetEvent(false);
            string result = "timeout";
            bridge.ConnectionChanged += (role, connected) =>
            {
                if (connected && role == "selftest") bridge.Send("selftest", new Dictionary<string, object> { { "type", "search" }, { "id", 1 }, { "query", "gb ✓ " + new string('x', 300) }, { "kind", "" } });
            };
            bridge.Message += (role, map) =>
            {
                if (role == "selftest" && Json.Str(map, "type") == "results") { result = Json.Write(map); done.Set(); }
            };
            bridge.Start();
            done.WaitOne(15000);
            File.WriteAllText(outPath, result, Encoding.UTF8);
        }
    }

    // ---------------------------------------------------------------- JSON helpers
    static class Json
    {
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        public static string Write(object value) { return serializer.Serialize(value); }
        public static Dictionary<string, object> Read(string text)
        {
            try { return serializer.Deserialize<Dictionary<string, object>>(text); } catch { return null; }
        }
        public static string Str(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
        }
        public static bool Bool(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) && value is bool && (bool)value;
        }
    }

    // ---------------------------------------------------------------- Which process owns a loopback connection
    static class ProcInfo
    {
        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 entry);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        static int Port(uint raw) { return (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)); }

        // Pid of the process whose socket has local port clientPort connected to serverPort.
        public static uint TcpOwner(int clientPort, int serverPort)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);   // AF_INET, TCP_TABLE_OWNER_PID_ALL
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0) != 0) return 0;
                int count = Marshal.ReadInt32(buffer);
                for (int i = 0; i < count; i++)
                {
                    IntPtr row = buffer + 4 + i * 24;
                    int local = Port((uint)Marshal.ReadInt32(row, 8)), remote = Port((uint)Marshal.ReadInt32(row, 16));
                    if (local == clientPort && remote == serverPort) return (uint)Marshal.ReadInt32(row, 20);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return 0;
        }

        // Premiere's pid for a pid that is Premiere itself or a CEP engine / helper it started.
        public static uint PremiereOf(uint pid)
        {
            var parents = new Dictionary<uint, uint>();
            var names = new Dictionary<uint, string>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            try
            {
                var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                for (bool ok = Process32FirstW(snap, ref entry); ok; ok = Process32NextW(snap, ref entry))
                {
                    parents[entry.th32ProcessID] = entry.th32ParentProcessID;
                    names[entry.th32ProcessID] = entry.szExeFile;
                }
            }
            finally { CloseHandle(snap); }
            uint current = pid;
            for (int depth = 0; depth < 4 && current != 0; depth++)
            {
                string name;
                if (names.TryGetValue(current, out name) && name.StartsWith("Adobe Premiere Pro", StringComparison.OrdinalIgnoreCase)) return current;
                uint parent;
                if (!parents.TryGetValue(current, out parent)) break;
                current = parent;
            }
            return pid;
        }
    }

    // ---------------------------------------------------------------- WebSocket server
    // Clients say who they are in their first message: {"type":"hello","role":"uxp"|"cep"}.
    // "uxp" = Kai-FXBar UXP plugin (search + apply), "cep" = Kai-FXBar Companion (ExtendScript reads).
    class Bridge
    {
        public const int DefaultPort = 47321;
        readonly int port;
        public Bridge() : this(DefaultPort) { }
        public Bridge(int port) { this.port = port; }
        public int Port { get { return port; } }
        public event Action<string, Dictionary<string, object>> Message;   // role, message
        public event Action<string, bool> ConnectionChanged;               // role, connected
        TcpListener listener;
        readonly object gate = new object();
        // One connection per role per Premiere process ("uxp#40756"), so Premiere 2026 and 2027 can both be
        // open; requests go to the Premiere in front (TargetPid) or else the latest one connected.
        readonly Dictionary<string, Conn> byRole = new Dictionary<string, Conn>();
        readonly Dictionary<string, Conn> latest = new Dictionary<string, Conn>();
        public volatile uint TargetPid;
        readonly Dictionary<int, PendingReply> pending = new Dictionary<int, PendingReply>();
        int nextRequestId = 1000000;

        class Conn
        {
            public TcpClient Client;
            public NetworkStream Stream;
            public string Role;
            public uint Pid;   // owning Premiere process (CEP engine -> its parent)
            public string Key { get { return Role + "#" + Pid; } }
            public readonly object WriteLock = new object();
        }

        class PendingReply
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public Dictionary<string, object> Reply;
        }

        Conn Resolve(string role)
        {
            lock (gate)
            {
                Conn conn;
                if (TargetPid != 0 && byRole.TryGetValue(role + "#" + TargetPid, out conn)) return conn;
                return latest.TryGetValue(role, out conn) ? conn : null;
            }
        }

        public bool IsConnected(string role) { return Resolve(role) != null; }

        public void Start()
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "bridge-accept" };
            thread.Start();
        }

        void AcceptLoop()
        {
            while (true)
            {
                TcpClient incoming;
                try { incoming = listener.AcceptTcpClient(); } catch { return; }
                var thread = new Thread(() => Serve(incoming)) { IsBackground = true, Name = "bridge-client" };
                thread.Start();
            }
        }

        void Serve(TcpClient incoming)
        {
            var conn = new Conn { Client = incoming };
            try
            {
                incoming.NoDelay = true;
                conn.Stream = incoming.GetStream();
                if (!Handshake(conn.Stream)) { incoming.Close(); return; }
                try { conn.Pid = ProcInfo.PremiereOf(ProcInfo.TcpOwner(((IPEndPoint)incoming.Client.RemoteEndPoint).Port, port)); } catch { }
                ReadLoop(conn);
            }
            catch { }
            finally
            {
                bool wasCurrent = false;
                lock (gate)
                {
                    Conn current;
                    if (conn.Role != null && byRole.TryGetValue(conn.Key, out current) && current == conn) { byRole.Remove(conn.Key); wasCurrent = true; }
                    if (conn.Role != null && latest.TryGetValue(conn.Role, out current) && current == conn)
                    {
                        latest.Remove(conn.Role);
                        foreach (var other in byRole.Values) if (other.Role == conn.Role) { latest[conn.Role] = other; break; }
                    }
                }
                try { incoming.Close(); } catch { }
                if (wasCurrent && ConnectionChanged != null) ConnectionChanged(conn.Role, false);
            }
        }

        void Register(Conn conn, string role)
        {
            Conn old = null;
            lock (gate)
            {
                conn.Role = role;
                byRole.TryGetValue(conn.Key, out old);
                byRole[conn.Key] = conn;   // same Premiere reconnecting (plugin reloaded...) replaces its old link
                latest[role] = conn;
            }
            if (old != null && old != conn) { try { old.Client.Close(); } catch { } }
            Popup.Log("connected " + conn.Key + (old != null && old != conn ? " (replaced old link)" : ""));
            if (ConnectionChanged != null) ConnectionChanged(role, true);
        }

        static bool Handshake(NetworkStream s)
        {
            var header = new StringBuilder();
            var buffer = new byte[1];
            while (header.Length < 16384)
            {
                int read = s.Read(buffer, 0, 1);
                if (read <= 0) return false;
                header.Append((char)buffer[0]);
                if (header.Length >= 4 && header.ToString(header.Length - 4, 4) == "\r\n\r\n") break;
            }
            string request = header.ToString();
            if (!request.StartsWith("GET /kai-fxbar")) return false;
            string key = null;
            foreach (var line in request.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                    key = line.Substring(colon + 1).Trim();
            }
            if (key == null) return false;
            string accept;
            using (var sha = SHA1.Create())
                accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            s.Write(bytes, 0, bytes.Length);
            return true;
        }

        static void ReadExactly(NetworkStream s, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = s.Read(buffer, offset, count - offset);
                if (read <= 0) throw new IOException("closed");
                offset += read;
            }
        }

        void ReadLoop(Conn conn)
        {
            var s = conn.Stream;
            var message = new MemoryStream();
            var head = new byte[2];
            while (true)
            {
                ReadExactly(s, head, 2);
                bool fin = (head[0] & 0x80) != 0;
                int opcode = head[0] & 0x0F;
                bool masked = (head[1] & 0x80) != 0;
                long length = head[1] & 0x7F;
                if (length == 126) { var ext = new byte[2]; ReadExactly(s, ext, 2); length = (ext[0] << 8) | ext[1]; }
                else if (length == 127)
                {
                    var ext = new byte[8]; ReadExactly(s, ext, 8);
                    length = 0; for (int i = 0; i < 8; i++) length = (length << 8) | ext[i];
                }
                if (length > 16 * 1024 * 1024) throw new IOException("frame too large");
                var mask = new byte[4];
                if (masked) ReadExactly(s, mask, 4);
                var payload = new byte[length];
                ReadExactly(s, payload, (int)length);
                if (masked) for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];

                if (opcode == 8) { SendFrame(conn, 8, new byte[0]); return; }
                if (opcode == 9) { SendFrame(conn, 10, payload); continue; }
                if (opcode == 10) continue;
                if (opcode == 1 || opcode == 0) message.Write(payload, 0, payload.Length);
                if (fin && (opcode == 1 || opcode == 0))
                {
                    string text = Encoding.UTF8.GetString(message.ToArray());
                    message.SetLength(0);
                    var map = Json.Read(text);
                    if (map == null) continue;
                    if (Json.Str(map, "type") == "hello")
                    {
                        string role = Json.Str(map, "role");
                        Register(conn, role.Length > 0 ? role : "uxp");
                    }
                    if (conn.Role == null) continue;
                    if (Deliver(map)) continue;
                    if (Message != null) Message(conn.Role, map);
                }
            }
        }

        // Replies to Request() go to the waiting caller instead of the Message event.
        bool Deliver(Dictionary<string, object> map)
        {
            object raw;
            if (!map.TryGetValue("id", out raw) || raw == null) return false;
            int id;
            try { id = Convert.ToInt32(raw); } catch { return false; }
            PendingReply waiter;
            lock (gate)
            {
                if (!pending.TryGetValue(id, out waiter)) return false;
                pending.Remove(id);
            }
            waiter.Reply = map;
            waiter.Done.Set();
            return true;
        }

        static void SendFrame(Conn conn, int opcode, byte[] payload)
        {
            var frame = new MemoryStream();
            frame.WriteByte((byte)(0x80 | opcode));
            if (payload.Length < 126) frame.WriteByte((byte)payload.Length);
            else if (payload.Length <= 0xFFFF) { frame.WriteByte(126); frame.WriteByte((byte)(payload.Length >> 8)); frame.WriteByte((byte)payload.Length); }
            else { frame.WriteByte(127); for (int i = 7; i >= 0; i--) frame.WriteByte((byte)((long)payload.Length >> (8 * i))); }
            frame.Write(payload, 0, payload.Length);
            var bytes = frame.ToArray();
            lock (conn.WriteLock) { conn.Stream.Write(bytes, 0, bytes.Length); }
        }

        public bool Send(string role, object value)
        {
            Conn conn = Resolve(role);
            if (conn == null) return false;
            try { SendFrame(conn, 1, Encoding.UTF8.GetBytes(Json.Write(value))); return true; }
            catch { return false; }
        }

        // Blocking request/reply (call off the UI thread). Returns null on timeout or when not connected.
        public Dictionary<string, object> Request(string role, Dictionary<string, object> message, int timeoutMs)
        {
            var waiter = new PendingReply();
            int id;
            lock (gate) { id = ++nextRequestId; pending[id] = waiter; }
            message["id"] = id;
            if (!Send(role, message)) { lock (gate) pending.Remove(id); return null; }
            if (!waiter.Done.WaitOne(timeoutMs)) { lock (gate) pending.Remove(id); return null; }
            return waiter.Reply;
        }
    }

    // ---------------------------------------------------------------- Hotkey spec ("Ctrl+Space", "Ctrl+Shift+K", "F9")
    class HotkeySpec
    {
        public int Vk;
        public bool Ctrl, Alt, Shift, Win;
        public static readonly HotkeySpec Default = new HotkeySpec { Vk = 0x20, Ctrl = true };

        public static bool TryParse(string text, out HotkeySpec spec, out string error)
        {
            spec = null; error = null;
            var result = new HotkeySpec();
            string key = null;
            foreach (var raw in (text ?? "").Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                string lower = part.ToLowerInvariant();
                if (lower == "ctrl" || lower == "control") result.Ctrl = true;
                else if (lower == "alt") result.Alt = true;
                else if (lower == "shift") result.Shift = true;
                else if (lower == "win" || lower == "meta" || lower == "cmd") result.Win = true;
                else if (key == null) key = part;
                else { error = "Chỉ được một phím chính (ngoài Ctrl/Alt/Shift/Win)."; return false; }
            }
            if (key == null) { error = "Thiếu phím chính, ví dụ Ctrl+Space."; return false; }
            int vk = KeyCode(key);
            if (vk == 0) { error = "Không hiểu phím \"" + key + "\"."; return false; }
            bool function = vk >= 0x70 && vk <= 0x87;
            if (!result.Ctrl && !result.Alt && !result.Win && !function) { error = "Cần Ctrl, Alt hoặc Win (trừ phím F1–F24) để không vướng lúc gõ chữ."; return false; }
            result.Vk = vk;
            spec = result;
            return true;
        }

        static int KeyCode(string key)
        {
            if (key.Length == 1)
            {
                char c = char.ToUpperInvariant(key[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
                switch (c) { case '`': return 0xC0; case '-': return 0xBD; case '=': return 0xBB; case '[': return 0xDB; case ']': return 0xDD;
                    case '\\': return 0xDC; case ';': return 0xBA; case '\'': return 0xDE; case ',': return 0xBC; case '.': return 0xBE; case '/': return 0xBF; case ' ': return 0x20; }
                return 0;
            }
            string k = key.ToLowerInvariant();
            if (k == "space") return 0x20;
            if (k == "enter" || k == "return") return 0x0D;
            if (k == "tab") return 0x09;
            if (k == "esc" || k == "escape") return 0x1B;
            if (k == "backquote" || k == "grave") return 0xC0;
            if (k.Length >= 2 && k[0] == 'f')
            {
                int n;
                if (int.TryParse(k.Substring(1), out n) && n >= 1 && n <= 24) return 0x70 + n - 1;
            }
            Keys parsed;
            if (Enum.TryParse(key, true, out parsed)) return (int)(parsed & Keys.KeyCode);
            return 0;
        }

        public override string ToString()
        {
            var parts = new List<string>();
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            string key;
            if (Vk == 0x20) key = "Space";
            else if (Vk >= 0x70 && Vk <= 0x87) key = "F" + (Vk - 0x70 + 1);
            else if ((Vk >= 'A' && Vk <= 'Z') || (Vk >= '0' && Vk <= '9')) key = ((char)Vk).ToString();
            else if (Vk == 0xC0) key = "`";
            else key = ((Keys)Vk).ToString();
            parts.Add(key);
            return string.Join("+", parts.ToArray());
        }
    }

    // ---------------------------------------------------------------- Settings (%LOCALAPPDATA%\Kai-FXBar\settings.json)
    class Settings
    {
        public string Hotkey = "Ctrl+Space";
        public int PopupWidth = 546, PopupHeight = 392;   // logical pixels (96 dpi)

        static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kai-FXBar", "settings.json"); } }

        public static Settings Load()
        {
            var settings = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return settings;
                var map = Json.Read(File.ReadAllText(FilePath, Encoding.UTF8));
                if (map == null) return settings;
                string hotkey = Json.Str(map, "hotkey");
                if (hotkey.Length > 0) settings.Hotkey = hotkey;
                object value;
                if (map.TryGetValue("popupWidth", out value)) settings.PopupWidth = Math.Max(360, Convert.ToInt32(value));
                if (map.TryGetValue("popupHeight", out value)) settings.PopupHeight = Math.Max(220, Convert.ToInt32(value));
            }
            catch { }
            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, Json.Write(new Dictionary<string, object> {
                    { "hotkey", Hotkey }, { "popupWidth", PopupWidth }, { "popupHeight", PopupHeight } }), Encoding.UTF8);
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- Keyboard hook (Ctrl+Space in Premiere)
    class Hotkey : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int VK_SPACE = 0x20, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SHIFT = 0x10, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        readonly HookProc proc;
        IntPtr hook;
        bool swallowUp;
        int swallowVk;
        public volatile HotkeySpec Spec = HotkeySpec.Default;
        // Set while the Kai-FXBar panel records a new shortcut, so the combo reaches the panel.
        public DateTime SuspendedUntil = DateTime.MinValue;
        // Record mode: the next non-modifier key pressed in Premiere becomes the candidate shortcut.
        public DateTime RecordUntil = DateTime.MinValue;
        public Action<HotkeySpec> Recorded;   // null = cancelled (Esc)
        public Func<bool> Wanted;   // true when the hotkey should fire now (Premiere or the popup in front)
        public Action Pressed;

        // The low-level hook runs on its own thread with nothing else to do: a hook that answers late gets
        // skipped by Windows (the key reaches Premiere) and is eventually removed without notice. It is
        // also re-installed every 20 s in case Windows dropped it.
        readonly ManualResetEvent ready = new ManualResetEvent(false);

        public Hotkey()
        {
            proc = Callback;
            var thread = new Thread(() =>
            {
                hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
                ready.Set();
                var rehook = new System.Windows.Forms.Timer { Interval = 20000 };
                rehook.Tick += delegate
                {
                    IntPtr fresh = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
                    if (fresh != IntPtr.Zero) { IntPtr old = hook; hook = fresh; if (old != IntPtr.Zero) UnhookWindowsHookEx(old); }
                };
                rehook.Start();
                Application.Run();
            }) { IsBackground = true, Name = "hotkey-hook" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne(3000);
        }

        public bool Installed { get { return hook != IntPtr.Zero; } }

        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        static bool IsModifier(int vk)
        {
            return vk == 0x10 || vk == 0x11 || vk == 0x12 || (vk >= 0xA0 && vk <= 0xA5) || vk == VK_LWIN || vk == VK_RWIN || vk == 0x14;
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam);
                int msg = wParam.ToInt32();
                var spec = Spec;
                if ((msg == WM_KEYUP || msg == WM_SYSKEYUP) && swallowUp && vk == swallowVk) { swallowUp = false; return (IntPtr)1; }
                if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) && DateTime.UtcNow < RecordUntil && !IsModifier(vk))
                {
                    bool wantedNow = false;
                    try { wantedNow = Wanted != null && Wanted(); } catch { }
                    if (wantedNow)
                    {
                        RecordUntil = DateTime.MinValue;
                        swallowUp = true;
                        swallowVk = vk;
                        HotkeySpec recorded = vk == 0x1B ? null : new HotkeySpec
                        {
                            Vk = vk, Ctrl = Down(VK_CONTROL), Alt = Down(VK_MENU), Shift = Down(VK_SHIFT), Win = Down(VK_LWIN) || Down(VK_RWIN)
                        };
                        if (Recorded != null) Recorded(recorded);
                        return (IntPtr)1;
                    }
                }
                if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) && swallowUp && vk == swallowVk) return (IntPtr)1;   // auto-repeat while held
                if (vk == spec.Vk && DateTime.UtcNow >= SuspendedUntil)
                {
                    bool win = Down(VK_LWIN) || Down(VK_RWIN);
                    if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) && Down(VK_CONTROL) == spec.Ctrl && Down(VK_MENU) == spec.Alt && Down(VK_SHIFT) == spec.Shift && win == spec.Win)
                    {
                        bool wanted = false;
                        try { wanted = Wanted != null && Wanted(); } catch { }
                        if (wanted)
                        {
                            swallowUp = true;
                            swallowVk = vk;
                            if (Pressed != null) Pressed();
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        static uint cachedPid;
        static string cachedName = "";

        public static string ProcessNameOf(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return "";
            if (pid == cachedPid) return cachedName;
            string name = "";
            try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; } catch { }
            cachedPid = pid; cachedName = name;
            return name;
        }

        // Windows only lets the foreground app hand focus over; attach to its input queue first.
        public static void ForceForeground(IntPtr hwnd)
        {
            IntPtr fg = GetForegroundWindow();
            uint pid;
            uint fgThread = GetWindowThreadProcessId(fg, out pid);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            if (attached) AttachThreadInput(me, fgThread, false);
        }
    }

    // ---------------------------------------------------------------- Keep the floating panel on top
    // The Kai-FXBar UXP panel, when undocked, lives in an owned "DroverLord" window of Premiere and can end
    // up under other floating panels. Find it (its shortcut field shows the current hotkey) and make it
    // topmost while Premiere is in front; drop topmost when another app is active.
    class PanelPinner
    {
        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, StringBuilder lParam, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        readonly Func<string> marker;
        readonly Func<IntPtr> popup;
        volatile IntPtr panel = IntPtr.Zero;
        volatile bool topmost;
        volatile bool scanning;
        DateTime nextScan = DateTime.MinValue;

        public PanelPinner(Func<string> marker, Func<IntPtr> popup) { this.marker = marker; this.popup = popup; }

        static string ClassOf(IntPtr hwnd) { var sb = new StringBuilder(128); GetClassName(hwnd, sb, 128); return sb.ToString(); }

        static string TextOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            IntPtr result;
            SendMessageTimeout(hwnd, 0x000D, (IntPtr)256, sb, 0x0002, 100, out result);   // WM_GETTEXT, SMTO_ABORTIFHUNG
            return sb.ToString();
        }

        IntPtr Find(uint pid, string text)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, l) =>
            {
                uint owner;
                Native.GetWindowThreadProcessId(hwnd, out owner);
                if (owner != pid || !IsWindowVisible(hwnd) || GetWindow(hwnd, 4) == IntPtr.Zero) return true;   // GW_OWNER
                if (!ClassOf(hwnd).StartsWith("DroverLord")) return true;
                bool match = false;
                EnumChildWindows(hwnd, (child, l2) =>
                {
                    if (ClassOf(child) == "Edit" && TextOf(child) == text) { match = true; return false; }
                    return true;
                }, IntPtr.Zero);
                if (match) { found = hwnd; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public void Tick()
        {
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                uint fgPid;
                Native.GetWindowThreadProcessId(fg, out fgPid);
                bool premiereFront = fg == popup() || Native.ProcessNameOf(fg).StartsWith("Adobe Premiere Pro", StringComparison.OrdinalIgnoreCase);
                if (premiereFront && ClassOf(fg) == "#32770") premiereFront = false;   // Premiere dialogs stay above the panel

                if (panel != IntPtr.Zero && !IsWindow(panel)) { panel = IntPtr.Zero; topmost = false; }
                if (panel == IntPtr.Zero && premiereFront && DateTime.UtcNow >= nextScan && fg != popup() && !scanning)
                {
                    // Window enumeration and WM_GETTEXT can wait on Premiere: never on the UI thread.
                    nextScan = DateTime.UtcNow.AddSeconds(2);
                    scanning = true;
                    string text = marker();
                    uint pid = fgPid;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { var found = Find(pid, text); if (found != IntPtr.Zero) { panel = found; topmost = false; } }
                        finally { scanning = false; }
                    });
                }
                if (panel == IntPtr.Zero) return;
                if (!IsWindowVisible(panel)) { panel = IntPtr.Zero; return; }   // docked again or closed
                if (premiereFront != topmost)
                {
                    SetWindowPos(panel, premiereFront ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
                    topmost = premiereFront;
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- Apply orchestration
    // Effects and transitions on selected clips: one request to the UXP plugin.
    // Transition with nothing selected (edit points selected in the timeline): the companion reads the
    // transitions, we press Premiere's "Apply Default Transitions to Selection" shortcut, the companion
    // finds the new ones and the plugin swaps them for the chosen transition. If nothing new appears
    // (no edit point selected) the plugin falls back to the cut under the playhead.
    class Orchestrator
    {
        readonly Bridge bridge;
        public Orchestrator(Bridge bridge) { this.bridge = bridge; }

        static Dictionary<string, object> Msg(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }

        // Calls a kaiFxbar* ExtendScript function in the companion; returns its result object or null.
        Dictionary<string, object> Jsx(string fn, object args, int timeoutMs)
        {
            var reply = bridge.Request("cep", Msg("type", "jsx", "fn", fn, "args", args), timeoutMs);
            if (reply == null || reply.ContainsKey("error")) return null;
            object result;
            return reply.TryGetValue("result", out result) ? result as Dictionary<string, object> : null;
        }

        static System.Collections.ArrayList List(Dictionary<string, object> map, string key)
        {
            object raw;
            return map != null && map.TryGetValue(key, out raw) ? raw as System.Collections.ArrayList : null;
        }

        // All transitions [{kind:"v"|"a", track, start, end}] (falls back to the old video-only snapshot).
        System.Collections.ArrayList Transitions()
        {
            var all = List(Jsx("kaiFxbarAllTransitions", null, 4000), "transitions");
            if (all != null) return all;
            var reply = bridge.Request("cep", Msg("type", "snapshot"), 4000);
            if (reply == null || reply.ContainsKey("error")) return null;
            var video = List(reply, "transitions");
            if (video == null) return null;
            foreach (var entry in video) { var map = entry as Dictionary<string, object>; if (map != null) map["kind"] = "v"; }
            return video;
        }

        static string Kind(object entry) { var map = entry as Dictionary<string, object>; return map != null && map.ContainsKey("kind") ? Convert.ToString(map["kind"]) : "v"; }

        static string SpanKey(object entry)
        {
            var map = entry as Dictionary<string, object>;
            if (map == null) return "";
            return Kind(entry) + ":" + Convert.ToString(map["track"]) + ":" + Convert.ToString(map["start"]) + ":" + Convert.ToString(map["end"]);
        }

        static bool Outcome(Dictionary<string, object> reply, out string message)
        {
            if (reply == null) { message = "Plugin trong Premiere không phản hồi."; return false; }
            message = Json.Str(reply, "message");
            return Json.Bool(reply, "ok");
        }

        // Presses a Premiere command's shortcut and returns the transitions that appeared, or null.
        System.Collections.ArrayList PressAndDiff(IntPtr premiere, string command, Shortcut fallback, System.Collections.ArrayList before, out string error)
        {
            error = null;
            Shortcut shortcut = Shortcut.ForCommand(premiere, command, fallback);
            if (shortcut == null) { error = "Chưa gán phím cho lệnh Premiere " + command + "."; return null; }
            Thread.Sleep(120);
            if (Native.GetForegroundWindow() != premiere) { Native.ForceForeground(premiere); Thread.Sleep(150); }
            var seen = new HashSet<string>();
            foreach (var entry in before) seen.Add(SpanKey(entry));
            shortcut.Press();
            var added = new System.Collections.ArrayList();
            for (int attempt = 0; attempt < 14 && added.Count == 0; attempt++)
            {
                Thread.Sleep(attempt == 0 ? 200 : 150);
                var after = Transitions();
                if (after == null) continue;
                foreach (var entry in after) if (!seen.Contains(SpanKey(entry))) added.Add(entry);
            }
            return added;
        }

        public bool Apply(string key, string kind, IntPtr premiere, out string message)
        {
            if (kind == "atr") return ApplyAudioTransition(key, premiere, out message);
            bool transition = kind == "vtr";
            bool companion = transition && bridge.IsConnected("cep");
            var before = companion ? Transitions() : null;
            System.Collections.ArrayList beforeVideo = null;
            if (before != null) { beforeVideo = new System.Collections.ArrayList(); foreach (var e in before) if (Kind(e) == "v") beforeVideo.Add(e); }
            var reply = bridge.Request("uxp", Msg("type", "apply", "key", key, "editPoint", before != null, "existing", beforeVideo), 20000);
            if (reply == null || !Json.Bool(reply, "needEditPoint"))
            {
                bool ok = Outcome(reply, out message);
                if (!ok && transition && before == null)
                    message += " (Kai-FXBar Companion chưa chạy, nên chưa áp được vào edit point đã chọn: khởi động lại Premiere.)";
                return ok;
            }

            // Edit-point flow: Premiere's "Apply Default Transitions to Selection" on the selected edit points.
            string error;
            var added = PressAndDiff(premiere, "cmd.sequence.applydefaulttransitions", new Shortcut { Vk = 0x44, Shift = true }, before, out error);
            if (added == null) { message = error; return false; }
            var video = new System.Collections.ArrayList();
            var audio = new System.Collections.ArrayList();
            foreach (var entry in added) (Kind(entry) == "a" ? audio : video).Add(entry);
            // Linked audio edit points get Premiere's default audio transition too: take those back out.
            if (audio.Count > 0) Jsx("kaiFxbarRemoveTransitions", Msg("spans", audio), 8000);
            if (video.Count == 0)
            {
                reply = bridge.Request("uxp", Msg("type", "apply", "key", key, "editPoint", false, "existing", beforeVideo), 20000);
                return Outcome(reply, out message);
            }
            reply = bridge.Request("uxp", Msg("type", "replace", "key", key, "spans", video), 20000);
            return Outcome(reply, out message);
        }

        // Audio transitions (Constant Gain / Power, Exponential Fade) go through the companion (QE).
        // Selected audio clips: both edges. Otherwise Premiere's "Apply Default Audio Transition" picks the
        // selected edit point or the cut under the playhead, and the default is swapped for the chosen one.
        bool ApplyAudioTransition(string key, IntPtr premiere, out string message)
        {
            string name = key.StartsWith("atr:") ? key.Substring(4) : key;
            if (!bridge.IsConnected("cep")) { message = "Audio transition cần Kai-FXBar Companion: khởi động lại Premiere."; return false; }
            var forSelection = Jsx("kaiFxbarAudioEdgesForSelection", Msg("durationTicks", 0), 8000);
            if (forSelection == null) { message = "Companion chưa có lệnh audio transition: khởi động lại Premiere để nạp bản mới."; return false; }
            var edges = List(forSelection, "edges");
            int selectedClips = Convert.ToInt32(forSelection.ContainsKey("selected") ? forSelection["selected"] : 0);
            if (selectedClips > 0)
            {
                if (edges == null || edges.Count == 0) { message = "Các clip tiếng đã chọn đều có transition ở hai đầu rồi."; return false; }
                return AddAudio(name, edges, "đầu clip", out message);
            }
            var before = Transitions();
            if (before == null) { message = "Không đọc được transition hiện có."; return false; }
            string error;
            var added = PressAndDiff(premiere, "cmd.sequence.applydefaultaudiotransition", new Shortcut { Vk = 0x44, Ctrl = true, Shift = true }, before, out error);
            if (added == null) { message = error; return false; }
            var audio = new System.Collections.ArrayList();
            foreach (var entry in added) if (Kind(entry) == "a") audio.Add(entry);
            if (audio.Count == 0) { message = "Không có điểm cắt audio: chọn clip tiếng, chọn edit point, hoặc đặt playhead đúng điểm cắt (track đang target)."; return false; }
            var mapped = List(Jsx("kaiFxbarAudioEdgesForSpans", Msg("spans", audio), 8000), "edges");
            Jsx("kaiFxbarRemoveTransitions", Msg("spans", audio), 8000);
            if (mapped == null || mapped.Count == 0) { message = "Không xác định được điểm cắt audio vừa áp."; return false; }
            return AddAudio(name, mapped, "điểm cắt", out message);
        }

        bool AddAudio(string name, System.Collections.ArrayList edges, string where, out string message)
        {
            var result = Jsx("kaiFxbarAddAudioTransitions", Msg("name", name, "edges", edges), 15000);
            if (result == null) { message = "Companion không phản hồi khi thêm audio transition."; return false; }
            if (result.ContainsKey("error")) { message = Json.Str(result, "error"); return false; }
            int count = Convert.ToInt32(result["added"]);
            var errors = List(result, "errors");
            message = count > 0 ? "✓ " + name + ": " + count + " " + where + (errors != null && errors.Count > 0 ? " · lỗi " + errors.Count : "") :
                "Không thêm được " + name + (errors != null && errors.Count > 0 ? ": " + Convert.ToString(errors[0]) : ".");
            return count > 0;
        }
    }

    // Premiere's per-user profile folder: DocumentsAdobePremiere Pro<major>.0Profile-<user>.
    static class PremiereProfile
    {
        public static string Find(IntPtr premiereWindow)
        {
            string version = null;
            try
            {
                Process process = null;
                if (premiereWindow != IntPtr.Zero)
                {
                    uint pid;
                    Native.GetWindowThreadProcessId(premiereWindow, out pid);
                    process = Process.GetProcessById((int)pid);
                }
                if (process == null || !process.ProcessName.StartsWith("Adobe Premiere Pro", StringComparison.OrdinalIgnoreCase))
                {
                    var all = Process.GetProcessesByName("Adobe Premiere Pro");
                    process = all.Length > 0 ? all[0] : null;
                }
                if (process != null)
                    using (process) version = FileVersionInfo.GetVersionInfo(process.MainModule.FileName).FileMajorPart + ".0";
            }
            catch { }
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Adobe", "Premiere Pro", version ?? "26.0");
            if (!Directory.Exists(root)) return null;
            var profiles = Directory.GetDirectories(root, "Profile-*");
            return profiles.Length > 0 ? profiles[0] : null;
        }

        public static string PresetsFile(IntPtr premiereWindow)
        {
            string profile = Find(premiereWindow);
            if (profile == null) return null;
            string file = Path.Combine(profile, "Effect Presets and Custom Items.prfpset");
            return File.Exists(file) ? file : null;
        }
    }

    // A Premiere keyboard shortcut read from the active .kys layout, pressed with SendInput.
    class Shortcut
    {
        public int Vk;
        public bool Ctrl, Alt, Shift;

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        const uint KEYUP = 0x2;

        public void Press()
        {
            if (Ctrl) keybd_event(0x11, 0, 0, UIntPtr.Zero);
            if (Alt) keybd_event(0x12, 0, 0, UIntPtr.Zero);
            if (Shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
            keybd_event((byte)Vk, 0, 0, UIntPtr.Zero);
            keybd_event((byte)Vk, 0, KEYUP, UIntPtr.Zero);
            if (Shift) keybd_event(0x10, 0, KEYUP, UIntPtr.Zero);
            if (Alt) keybd_event(0x12, 0, KEYUP, UIntPtr.Zero);
            if (Ctrl) keybd_event(0x11, 0, KEYUP, UIntPtr.Zero);
        }

        // Premiere stores layouts in Documents\Adobe\Premiere Pro\<major>.0\Profile-*\Win\<name>.kys and
        // names the active one in "Adobe Premiere Pro Prefs" (FE.Prefs.Shortcuts.Filename).
        // Returns null when the command has no shortcut; the Premiere default when the files are missing.
        public static Shortcut ForCommand(IntPtr premiereWindow, string command, Shortcut fallback)
        {
            try
            {
                string found = PremiereProfile.Find(premiereWindow);
                if (found == null) return fallback;
                foreach (var profile in new[] { found })
                {
                    string prefs = Path.Combine(profile, "Adobe Premiere Pro Prefs");
                    if (!File.Exists(prefs)) continue;
                    var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(prefs), "<FE.Prefs.Shortcuts.Filename>([^<]+)</FE.Prefs.Shortcuts.Filename>");
                    if (!match.Success) return fallback;
                    string kys = Path.Combine(profile, "Win", match.Groups[1].Value);
                    if (!File.Exists(kys)) return fallback;
                    return Parse(File.ReadAllText(kys), command);
                }
            }
            catch { }
            return fallback;
        }

        static Shortcut Parse(string kys, string command)
        {
            int at = kys.IndexOf("<commandname>" + command + "</commandname>", StringComparison.Ordinal);
            if (at < 0) return null;
            int start = kys.LastIndexOf("<item.", at, StringComparison.Ordinal);
            if (start < 0) return null;
            string block = kys.Substring(start, at - start);
            var vk = System.Text.RegularExpressions.Regex.Match(block, "<virtualkey>(\\d+)</virtualkey>");
            if (!vk.Success) return null;
            long value = long.Parse(vk.Groups[1].Value);
            return new Shortcut
            {
                Vk = (int)(value & 0xFFFF),
                Ctrl = block.Contains("<modifier.ctrl>true</modifier.ctrl>"),
                Alt = block.Contains("<modifier.alt>true</modifier.alt>"),
                Shift = block.Contains("<modifier.shift>true</modifier.shift>")
            };
        }
    }

    // ---------------------------------------------------------------- App context: tray + wiring
    class HelperContext : ApplicationContext
    {
        readonly Bridge bridge = new Bridge();
        readonly Popup popup;
        readonly Hotkey hotkey;
        readonly NotifyIcon tray;
        readonly Control invoker;
        readonly Settings settings;
        ToolStripMenuItem openItem;
        System.Windows.Forms.Timer pidTimer;
        volatile HashSet<uint> premierePids = new HashSet<uint>();

        void RefreshPremierePids()
        {
            var set = new HashSet<uint>();
            try { foreach (var p in Process.GetProcessesByName("Adobe Premiere Pro")) { set.Add((uint)p.Id); p.Dispose(); } } catch { }
            premierePids = set;
        }
        System.Windows.Forms.Timer pinTimer;

        public HelperContext()
        {
            invoker = new Control();
            invoker.CreateControl();
            settings = Settings.Load();
            popup = new Popup(bridge, settings);
            popup.CreateControl();
            var unused = popup.Handle;

            tray = new NotifyIcon { Icon = MakeIcon(), Visible = true, Text = "Kai-FXBar: chờ Premiere" };
            var menu = new ContextMenuStrip();
            openItem = (ToolStripMenuItem)menu.Items.Add("Mở popup", null, delegate { popup.Toggle(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Thoát Kai-FXBar Helper", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { popup.Toggle(); };

            popup.OnAppliedOk = delegate(string message) { };

            bridge.Message += (role, map) => invoker.BeginInvoke((Action)(() => OnMessage(role, map)));
            bridge.ConnectionChanged += (role, connected) => invoker.BeginInvoke((Action)(() =>
            {
                UpdateTray();
                if (role == "uxp") popup.OnConnection(connected);
                if (role == "uxp" && connected) SendConfig(IntPtr.Zero);
            }));
            popup.Opening = premiere => SendConfig(premiere);
            var orchestrator = new Orchestrator(bridge);
            popup.ApplyRequested = (key, kind, name, premiere) => ThreadPool.QueueUserWorkItem(delegate
            {
                string message;
                bool ok = orchestrator.Apply(key, kind, premiere, out message);
                invoker.BeginInvoke((Action)(() =>
                {
                    tray.Text = Truncate("Kai-FXBar: " + message, 63);
                    popup.ShowOutcome(ok, message);
                }));
            });
            try { bridge.Start(); }
            catch (Exception error)
            {
                MessageBox.Show("Không mở được cổng " + bridge.Port + ": " + error.Message, "Kai-FXBar Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            hotkey = new Hotkey();
            HotkeySpec spec; string parseError;
            if (HotkeySpec.TryParse(settings.Hotkey, out spec, out parseError)) hotkey.Spec = spec;
            IntPtr popupHandle = popup.Handle;
            hotkey.Wanted = () =>
            {
                // Called on the hook thread: no process lookups here, only cached ids.
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == popupHandle) return true;
                uint pid;
                Native.GetWindowThreadProcessId(fg, out pid);
                return premierePids.Contains(pid);
            };
            RefreshPremierePids();
            pidTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pidTimer.Tick += delegate { RefreshPremierePids(); };
            pidTimer.Start();
            hotkey.Pressed = () => invoker.BeginInvoke((Action)(() => popup.Toggle()));
            hotkey.Recorded = recorded => invoker.BeginInvoke((Action)(() =>
            {
                var reply = new Dictionary<string, object> { { "type", "hotkeyRecorded" } };
                if (recorded == null) { reply["ok"] = false; reply["error"] = "Đã huỷ ghi phím."; }
                else
                {
                    HotkeySpec check; string error;
                    bool ok = HotkeySpec.TryParse(recorded.ToString(), out check, out error);
                    reply["ok"] = ok;
                    reply["spec"] = recorded.ToString();
                    reply["error"] = error ?? "";
                }
                bridge.Send("uxp", reply);
            }));
            UpdateTray();
            var pinner = new PanelPinner(() => hotkey.Spec.ToString(), () => popup.Handle);
            pinTimer = new System.Windows.Forms.Timer { Interval = 400 };
            pinTimer.Tick += delegate { pinner.Tick(); };
            pinTimer.Start();
            if (!hotkey.Installed)
                MessageBox.Show("Không cài được bắt phím Ctrl+Space.", "Kai-FXBar Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // Tells the plugin where Premiere keeps the effect presets (it re-reads them each time).
        void SendConfig(IntPtr premiere)
        {
            string hotkeyText = hotkey.Spec.ToString();
            ThreadPool.QueueUserWorkItem(delegate
            {
                var message = new Dictionary<string, object> { { "type", "config" }, { "hotkey", hotkeyText } };
                string presets = PremiereProfile.PresetsFile(premiere);
                if (presets != null) message["presetsPath"] = presets;
                bridge.Send("uxp", message);
            });
        }

        void OnMessage(string role, Dictionary<string, object> map)
        {
            string type = Json.Str(map, "type");
            if (role == "uxp" && type == "results") popup.OnResults(map);
            else if (role == "uxp" && type == "recordHotkey")
            {
                bool on = !map.ContainsKey("on") || Json.Bool(map, "on");
                hotkey.RecordUntil = on ? DateTime.UtcNow.AddSeconds(15) : DateTime.MinValue;
                if (on)
                {
                    var stamp = hotkey.RecordUntil;
                    var timer = new System.Windows.Forms.Timer { Interval = 15200 };
                    timer.Tick += delegate
                    {
                        timer.Stop(); timer.Dispose();
                        if (hotkey.RecordUntil == stamp)
                        {
                            hotkey.RecordUntil = DateTime.MinValue;
                            bridge.Send("uxp", new Dictionary<string, object> { { "type", "hotkeyRecorded" }, { "ok", false }, { "error", "Hết thời gian chờ, bấm Ghi phím để thử lại." } });
                        }
                    };
                    timer.Start();
                }
            }
            else if (role == "uxp" && type == "hotkeyCapture")
                hotkey.SuspendedUntil = Json.Bool(map, "on") ? DateTime.UtcNow.AddSeconds(60) : DateTime.MinValue;
            else if (role == "uxp" && type == "setHotkey")
            {
                HotkeySpec spec; string error;
                bool ok = HotkeySpec.TryParse(Json.Str(map, "spec"), out spec, out error);
                if (ok)
                {
                    hotkey.SuspendedUntil = DateTime.MinValue;
                    hotkey.Spec = spec;
                    settings.Hotkey = spec.ToString();
                    settings.Save();
                    UpdateTray();
                }
                bridge.Send("uxp", new Dictionary<string, object> {
                    { "type", "hotkeySet" }, { "replyTo", map.ContainsKey("id") ? map["id"] : null }, { "ok", ok },
                    { "spec", hotkey.Spec.ToString() }, { "error", error ?? "" } });
            }
        }

        void UpdateTray()
        {
            tray.Text = Truncate("Kai-FXBar (" + hotkey.Spec + ") · plugin " + (bridge.IsConnected("uxp") ? "✓" : "✗") + " · companion " + (bridge.IsConnected("cep") ? "✓" : "✗"), 63);
            if (openItem != null) openItem.Text = "Mở popup (" + hotkey.Spec + " trong Premiere)";
        }

        static string Truncate(string text, int max) { return text.Length <= max ? text : text.Substring(0, max - 1) + "…"; }

        static Icon MakeIcon()
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var path = new GraphicsPath())
                {
                    int r = 14;
                    path.AddArc(0, 0, r, r, 180, 90); path.AddArc(31 - r, 0, r, r, 270, 90);
                    path.AddArc(31 - r, 31 - r, r, r, 0, 90); path.AddArc(0, 31 - r, r, r, 90, 90); path.CloseFigure();
                    using (var b = new SolidBrush(Color.FromArgb(61, 142, 240))) g.FillPath(b, path);
                }
                float s = 32f / 48f;
                var pts = new[] { new PointF(27 * s, 6 * s), new PointF(12 * s, 27 * s), new PointF(23 * s, 27 * s), new PointF(19 * s, 42 * s),
                                  new PointF(36 * s, 19 * s), new PointF(25 * s, 19 * s), new PointF(29 * s, 6 * s) };
                g.FillPolygon(Brushes.White, pts);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        protected override void ExitThreadCore()
        {
            hotkey.Dispose();
            tray.Visible = false;
            tray.Dispose();
            base.ExitThreadCore();
        }
    }
}
