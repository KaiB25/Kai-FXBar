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
[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]

namespace KaiFXBar
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--selftest") { SelfTest(args[1]); return; }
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

        // Bridge check without UI: wait for a client, send one search, write the reply to outPath.
        static void SelfTest(string outPath)
        {
            var bridge = new Bridge();
            var done = new ManualResetEvent(false);
            string result = "timeout";
            bridge.ConnectionChanged += connected =>
            {
                if (connected) bridge.Send(new Dictionary<string, object> { { "type", "search" }, { "id", 1 }, { "query", "gb ✓ " + new string('x', 300) }, { "kind", "" } });
            };
            bridge.Message += map =>
            {
                if (Json.Str(map, "type") == "results") { result = Json.Write(map); done.Set(); }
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

    // ---------------------------------------------------------------- WebSocket server (single client)
    class Bridge
    {
        public const int Port = 47321;
        public event Action<Dictionary<string, object>> Message;
        public event Action<bool> ConnectionChanged;
        TcpListener listener;
        TcpClient client;
        NetworkStream stream;
        readonly object writeLock = new object();

        public bool Connected { get { return stream != null; } }

        public void Start()
        {
            listener = new TcpListener(IPAddress.Loopback, Port);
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
            NetworkStream s = null;
            try
            {
                incoming.NoDelay = true;
                s = incoming.GetStream();
                if (!Handshake(s)) { incoming.Close(); return; }
                // Newest client wins (Premiere restarted, panel reloaded...).
                var old = client;
                lock (writeLock) { client = incoming; stream = s; }
                if (old != null) { try { old.Close(); } catch { } }
                if (ConnectionChanged != null) ConnectionChanged(true);
                ReadLoop(s);
            }
            catch { }
            finally
            {
                bool wasCurrent = false;
                lock (writeLock) { if (stream == s) { stream = null; client = null; wasCurrent = true; } }
                try { incoming.Close(); } catch { }
                if (wasCurrent && ConnectionChanged != null) ConnectionChanged(false);
            }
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

        void ReadLoop(NetworkStream s)
        {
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

                if (opcode == 8) { SendFrame(s, 8, new byte[0]); return; }
                if (opcode == 9) { SendFrame(s, 10, payload); continue; }
                if (opcode == 10) continue;
                if (opcode == 1 || opcode == 0) message.Write(payload, 0, payload.Length);
                if (fin && (opcode == 1 || opcode == 0))
                {
                    string text = Encoding.UTF8.GetString(message.ToArray());
                    message.SetLength(0);
                    var map = Json.Read(text);
                    if (map != null && Message != null) Message(map);
                }
            }
        }

        void SendFrame(NetworkStream s, int opcode, byte[] payload)
        {
            var frame = new MemoryStream();
            frame.WriteByte((byte)(0x80 | opcode));
            if (payload.Length < 126) frame.WriteByte((byte)payload.Length);
            else if (payload.Length <= 0xFFFF) { frame.WriteByte(126); frame.WriteByte((byte)(payload.Length >> 8)); frame.WriteByte((byte)payload.Length); }
            else { frame.WriteByte(127); for (int i = 7; i >= 0; i--) frame.WriteByte((byte)((long)payload.Length >> (8 * i))); }
            frame.Write(payload, 0, payload.Length);
            var bytes = frame.ToArray();
            lock (writeLock) { s.Write(bytes, 0, bytes.Length); }
        }

        public bool Send(object value)
        {
            NetworkStream s;
            lock (writeLock) { s = stream; }
            if (s == null) return false;
            try { SendFrame(s, 1, Encoding.UTF8.GetBytes(Json.Write(value))); return true; }
            catch { return false; }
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
        public Func<bool> Wanted;   // true when the hotkey should fire now (Premiere or the popup in front)
        public Action Pressed;

        public Hotkey()
        {
            proc = Callback;
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        }

        public bool Installed { get { return hook != IntPtr.Zero; } }

        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam);
                int msg = wParam.ToInt32();
                if (vk == VK_SPACE)
                {
                    if ((msg == WM_KEYUP || msg == WM_SYSKEYUP) && swallowUp) { swallowUp = false; return (IntPtr)1; }
                    if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) && Down(VK_CONTROL) && !Down(VK_MENU) && !Down(VK_SHIFT) && !Down(VK_LWIN) && !Down(VK_RWIN))
                    {
                        bool wanted = false;
                        try { wanted = Wanted != null && Wanted(); } catch { }
                        if (wanted)
                        {
                            swallowUp = true;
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

    // ---------------------------------------------------------------- Result row model
    class Row
    {
        public string Key, Name, Kind, Sub;
        public bool Favorite, Hidden;
    }

    // ---------------------------------------------------------------- Popup window
    class Popup : Form
    {
        static readonly Color Back = Color.FromArgb(30, 30, 30), Field = Color.FromArgb(43, 43, 43), Border = Color.FromArgb(61, 142, 240);
        static readonly Color Text1 = Color.FromArgb(235, 235, 235), Text2 = Color.FromArgb(130, 130, 130), Current = Color.FromArgb(47, 79, 120);
        static readonly string[] Filters = { "", "vfx", "afx", "vtr" };
        static readonly string[] FilterNames = { "Tất cả", "Video FX", "Audio FX", "Transition" };

        readonly Bridge bridge;
        readonly TextBox input;
        readonly ListBox list;
        readonly Label status, filterLabel;
        readonly List<Row> rows = new List<Row>();
        int filter;
        bool showHidden;
        int requestId;
        int lastSearchId;
        int pendingApplyId;
        IntPtr returnTo = IntPtr.Zero;
        readonly Font nameFont = new Font("Segoe UI", 10.5f);
        readonly Font subFont = new Font("Segoe UI", 8f);
        readonly Font badgeFont = new Font("Segoe UI", 7.5f, FontStyle.Bold);

        public Popup(Bridge bridge)
        {
            this.bridge = bridge;
            Text = "Kai-FXBar";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Border;
            Padding = new Padding(1);
            Size = new Size(560, 380);
            KeyPreview = true;

            var inner = new Panel { Dock = DockStyle.Fill, BackColor = Back, Padding = new Padding(10) };
            Controls.Add(inner);

            input = new TextBox
            {
                Dock = DockStyle.Top, BorderStyle = BorderStyle.None, BackColor = Field, ForeColor = Text1,
                Font = new Font("Segoe UI", 14f)
            };
            var inputHost = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Field, Padding = new Padding(10, 6, 10, 4) };
            inputHost.Controls.Add(input);

            filterLabel = new Label { Dock = DockStyle.Top, Height = 22, ForeColor = Text2, Font = new Font("Segoe UI", 8.5f), TextAlign = ContentAlignment.MiddleLeft };
            status = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Text2, Font = new Font("Segoe UI", 9f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

            list = new ListBox
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Back, ForeColor = Text1,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 28, IntegralHeight = false
            };
            list.DrawItem += DrawRow;
            list.DoubleClick += delegate { ApplyCurrent(); };
            list.Click += delegate { input.Focus(); };

            inner.Controls.Add(list);
            inner.Controls.Add(status);
            inner.Controls.Add(filterLabel);
            inner.Controls.Add(inputHost);

            input.TextChanged += delegate { Search(); };
            KeyDown += OnKey;
            Deactivate += delegate { if (Visible) HideAndReturn(false); };
            UpdateFilterLabel();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;      // WS_EX_TOOLWINDOW: not in Alt+Tab
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            // Keep Tab / arrows / Enter / Esc for ourselves.
            if (keyData == Keys.Tab || keyData == (Keys.Tab | Keys.Shift) || keyData == Keys.Up || keyData == Keys.Down ||
                keyData == Keys.Enter || keyData == Keys.Escape || keyData == Keys.PageUp || keyData == Keys.PageDown)
            {
                OnKey(this, new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        void UpdateFilterLabel()
        {
            filterLabel.Text = "  " + FilterNames[filter] + (showHidden ? "  ·  hiện mục ẩn" : "") +
                "      Tab: đổi nhóm   Alt+F: ★   Alt+H: ẩn   Enter: áp   Esc: đóng";
        }

        public void Toggle()
        {
            if (Visible) { HideAndReturn(true); return; }
            ShowPopup();
        }

        void ShowPopup()
        {
            returnTo = Native.GetForegroundWindow();
            var screen = Screen.FromHandle(returnTo != IntPtr.Zero ? returnTo : Handle);
            var area = screen.WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + area.Height / 4);
            input.Text = "";
            SetStatus(bridge.Connected ? "" : "Chưa nối được plugin trong Premiere (đang chờ…)", !bridge.Connected);
            Show();
            Native.ForceForeground(Handle);
            Activate();
            input.Focus();
            Search();
        }

        void HideAndReturn(bool refocus)
        {
            Hide();
            if (refocus && returnTo != IntPtr.Zero) Native.ForceForeground(returnTo);
        }

        void SetStatus(string text, bool error)
        {
            status.Text = text;
            status.ForeColor = error ? Color.FromArgb(255, 138, 128) : (text.StartsWith("✓") ? Color.FromArgb(143, 224, 166) : Text2);
        }

        void Search()
        {
            lastSearchId = ++requestId;
            if (!bridge.Send(new Dictionary<string, object> {
                { "type", "search" }, { "id", lastSearchId }, { "query", input.Text }, { "kind", Filters[filter] }, { "showHidden", showHidden } }))
            {
                rows.Clear();
                list.Items.Clear();
                SetStatus("Chưa nối được plugin trong Premiere. Mở Premiere và đợi vài giây.", true);
            }
        }

        public void OnResults(Dictionary<string, object> map)
        {
            int id = Convert.ToInt32(map["id"]);
            if (id != lastSearchId) return;
            rows.Clear();
            object raw;
            if (map.TryGetValue("items", out raw) && raw is System.Collections.ArrayList)
            {
                foreach (var entry in (System.Collections.ArrayList)raw)
                {
                    var item = entry as Dictionary<string, object>;
                    if (item == null) continue;
                    rows.Add(new Row
                    {
                        Key = Json.Str(item, "key"), Name = Json.Str(item, "name"), Kind = Json.Str(item, "kind"),
                        Sub = Json.Str(item, "sub"), Favorite = Json.Bool(item, "favorite"), Hidden = Json.Bool(item, "hidden")
                    });
                }
            }
            int keep = list.SelectedIndex;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var row in rows) list.Items.Add(row.Name);
            list.EndUpdate();
            if (rows.Count > 0) list.SelectedIndex = keep >= 0 && keep < rows.Count && pendingKeepSelection ? keep : 0;
            pendingKeepSelection = false;
            if (status.ForeColor != Color.FromArgb(255, 138, 128) || bridge.Connected)
            {
                if (rows.Count == 0)
                    SetStatus(input.Text.Trim().Length > 0 ? "Không tìm thấy." : "Gõ tên effect / transition. Mục ★ và dùng gần đây hiện ở đây.", false);
                else if (!status.Text.StartsWith("✓")) SetStatus("", false);
            }
        }

        bool pendingKeepSelection;

        public void OnApplied(Dictionary<string, object> map)
        {
            int id = Convert.ToInt32(map["id"]);
            if (id != pendingApplyId) return;
            pendingApplyId = 0;
            bool ok = Json.Bool(map, "ok");
            string message = Json.Str(map, "message");
            if (ok)
            {
                if (OnAppliedOk != null) OnAppliedOk(message);
                if (Visible) HideAndReturn(true);
            }
            else
            {
                if (!Visible) { Show(); Native.ForceForeground(Handle); }
                SetStatus(message, true);
            }
        }

        public Action<string> OnAppliedOk;

        public void OnConnection(bool connected)
        {
            if (!Visible) return;
            if (connected) { SetStatus("", false); Search(); }
            else SetStatus("Mất kết nối với plugin trong Premiere.", true);
        }

        void ApplyCurrent()
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Count) return;
            var row = rows[index];
            pendingApplyId = ++requestId;
            SetStatus("Đang áp " + row.Name + "…", false);
            if (!bridge.Send(new Dictionary<string, object> { { "type", "apply" }, { "id", pendingApplyId }, { "key", row.Key } }))
                SetStatus("Chưa nối được plugin trong Premiere.", true);
            else
            {
                // Hand focus back to Premiere right away; errors re-open the popup.
                HideAndReturn(true);
            }
        }

        void Toggle(string what)
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Count) return;
            pendingKeepSelection = true;
            bridge.Send(new Dictionary<string, object> { { "type", "toggle" }, { "id", ++requestId }, { "what", what }, { "key", rows[index].Key } });
            Search();
        }

        void MoveCursor(int delta)
        {
            if (rows.Count == 0) return;
            int next = list.SelectedIndex + delta;
            if (delta == 1 || delta == -1) next = (next + rows.Count) % rows.Count;
            else next = Math.Max(0, Math.Min(rows.Count - 1, next));
            list.SelectedIndex = next;
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            Keys key = e.KeyCode;
            if (key == Keys.Escape) { HideAndReturn(true); e.Handled = true; }
            else if (key == Keys.Enter) { ApplyCurrent(); e.Handled = true; }
            else if (key == Keys.Down) { MoveCursor(1); e.Handled = true; }
            else if (key == Keys.Up) { MoveCursor(-1); e.Handled = true; }
            else if (key == Keys.PageDown) { MoveCursor(8); e.Handled = true; }
            else if (key == Keys.PageUp) { MoveCursor(-8); e.Handled = true; }
            else if (key == Keys.Tab)
            {
                filter = (filter + (e.Shift ? Filters.Length - 1 : 1)) % Filters.Length;
                UpdateFilterLabel(); Search(); e.Handled = true;
            }
            else if (e.Alt && key == Keys.F) { Toggle("fav"); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Alt && key == Keys.H) { Toggle("hide"); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Alt && key == Keys.A) { showHidden = !showHidden; UpdateFilterLabel(); Search(); e.Handled = true; e.SuppressKeyPress = true; }
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= rows.Count) return;
            var row = rows[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(selected ? Current : Back)) g.FillRectangle(bg, e.Bounds);

            Color badgeColor = row.Kind == "vfx" ? Color.FromArgb(143, 184, 255) : row.Kind == "afx" ? Color.FromArgb(143, 224, 166) : Color.FromArgb(243, 197, 107);
            string badge = row.Kind == "vfx" ? "V" : row.Kind == "afx" ? "A" : "T";
            var badgeRect = new Rectangle(e.Bounds.Left + 6, e.Bounds.Top + 6, 16, 16);
            using (var b = new SolidBrush(badgeColor)) g.FillRectangle(b, badgeRect);
            TextRenderer.DrawText(g, badge, badgeFont, badgeRect, Color.FromArgb(20, 20, 20), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int x = badgeRect.Right + 10;
            Color nameColor = row.Hidden ? Text2 : Text1;
            var nameSize = TextRenderer.MeasureText(g, row.Name, nameFont);
            TextRenderer.DrawText(g, row.Name, nameFont, new Point(x, e.Bounds.Top + (e.Bounds.Height - nameSize.Height) / 2), nameColor);
            if (!string.IsNullOrEmpty(row.Sub))
            {
                var subSize = TextRenderer.MeasureText(g, row.Sub, subFont);
                TextRenderer.DrawText(g, row.Sub, subFont, new Point(x + nameSize.Width + 6, e.Bounds.Top + (e.Bounds.Height - subSize.Height) / 2), Text2);
            }
            string marks = (row.Favorite ? "★" : "") + (row.Hidden ? " ⊘" : "");
            if (marks.Length > 0)
            {
                var size = TextRenderer.MeasureText(g, marks, nameFont);
                TextRenderer.DrawText(g, marks, nameFont, new Point(e.Bounds.Right - size.Width - 8, e.Bounds.Top + (e.Bounds.Height - size.Height) / 2),
                    row.Favorite ? Color.FromArgb(255, 207, 64) : Color.FromArgb(224, 108, 108));
            }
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

        public HelperContext()
        {
            invoker = new Control();
            invoker.CreateControl();
            popup = new Popup(bridge);
            popup.CreateControl();
            var unused = popup.Handle;

            tray = new NotifyIcon { Icon = MakeIcon(), Visible = true, Text = "Kai-FXBar: chờ Premiere" };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Mở popup (Ctrl+Space trong Premiere)", null, delegate { popup.Toggle(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Thoát Kai-FXBar Helper", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { popup.Toggle(); };

            popup.OnAppliedOk = delegate(string message) { };

            bridge.Message += map => invoker.BeginInvoke((Action)(() => OnMessage(map)));
            bridge.ConnectionChanged += connected => invoker.BeginInvoke((Action)(() =>
            {
                tray.Text = connected ? "Kai-FXBar: đã nối Premiere" : "Kai-FXBar: chờ Premiere";
                popup.OnConnection(connected);
            }));
            try { bridge.Start(); }
            catch (Exception error)
            {
                MessageBox.Show("Không mở được cổng " + Bridge.Port + ": " + error.Message, "Kai-FXBar Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            hotkey = new Hotkey();
            hotkey.Wanted = () =>
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == popup.Handle) return true;
                return Native.ProcessNameOf(fg).StartsWith("Adobe Premiere Pro", StringComparison.OrdinalIgnoreCase);
            };
            hotkey.Pressed = () => invoker.BeginInvoke((Action)(() => popup.Toggle()));
            if (!hotkey.Installed)
                MessageBox.Show("Không cài được bắt phím Ctrl+Space.", "Kai-FXBar Helper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void OnMessage(Dictionary<string, object> map)
        {
            string type = Json.Str(map, "type");
            if (type == "results") popup.OnResults(map);
            else if (type == "applied")
            {
                popup.OnApplied(map);
                tray.Text = Truncate("Kai-FXBar: " + Json.Str(map, "message"), 63);
            }
            else if (type == "hello") tray.Text = "Kai-FXBar: đã nối Premiere";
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
