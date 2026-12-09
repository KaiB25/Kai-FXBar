// Kai-FXBar popup: a dark "Liquid Glass" window (Windows 11 acrylic backdrop + painted glass layers),
// capsule search field, filter chips and the catalog as a grid of tiles grouped by Effects-panel folder.
// Everything is painted by hand (no child controls) so the glass stays see-through.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KaiFXBar
{
    class Row
    {
        public string Key, Name, Kind, Sub, Section;
        public bool Favorite, Hidden;
        public RectangleF Rect;   // in content coordinates (before scrolling)
    }

    class SectionBlock
    {
        public string Title;
        public int Count;
        public float Y;
    }

    // ---------------------------------------------------------------- DWM glass
    static class Glass
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }
        [StructLayout(LayoutKind.Sequential)] struct CompositionData { public int Attribute; public IntPtr Data; public int SizeOfData; }

        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_SYSTEMBACKDROP_TYPE = 38;

        // mode: "dwm" (Windows 11 acrylic system backdrop) or "accent" (blur-behind accent, also Windows 10).
        public static string Apply(IntPtr hwnd, string mode)
        {
            int on = 1, round = 1;   // DWMWCP_DONOTROUND: the window region gives the large radius
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            if (mode != "accent")
            {
                int acrylic = 3;   // DWMSBT_TRANSIENTWINDOW
                if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref acrylic, 4) == 0) return "dwm";
            }
            var accent = new AccentPolicy { AccentState = 4, AccentFlags = 2, GradientColor = unchecked((int)0x66181818) };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new CompositionData { Attribute = 19, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return "accent";
        }

        // Pixel-art skin: plain opaque window, dark title colours, no DWM rounding or backdrop.
        public static string ApplyPixel(IntPtr hwnd)
        {
            int on = 1, square = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref square, 4);
            return "pixel";
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // ---------------------------------------------------------------- Popup window
    class Popup : Form
    {
        static readonly string[] Filters = { "", "vtr", "preset", "vfx", "afx" };
        static readonly string[] FilterNames = { "Tất cả", "Transition", "Preset", "Video FX", "Audio FX" };
        static readonly Color Accent = Color.FromArgb(10, 132, 255);
        static readonly Color ErrorColor = Color.FromArgb(255, 125, 115);
        static readonly Color OkColor = Color.FromArgb(120, 225, 160);

        readonly Bridge bridge;
        readonly List<Row> rows = new List<Row>();
        readonly List<SectionBlock> sections = new List<SectionBlock>();
        readonly Timer caretTimer = new Timer { Interval = 530 };
        string query = "";
        bool selectAll;
        DateTime shownAt = DateTime.MinValue;
        bool caretOn = true;
        int filter;
        bool showHidden;
        // Selection context from the plugin: "video" / "audio" hides the other kind; "auto" = ask on next search.
        string contextMode = "";
        RectangleF contextChip;
        int selected = -1, hover = -1;
        float scroll, contentHeight;
        int requestId, lastSearchId;
        bool keepSelection;
        string status = "";
        Color statusColor = Color.FromArgb(150, 255, 255, 255);
        IntPtr returnTo = IntPtr.Zero;
        float s = 1f;   // DPI scale
        string glassMode = "dwm";
        Bitmap buffer;
        readonly List<RectangleF> chipRects = new List<RectangleF>();
        RectangleF hiddenChip;

        Font fontQuery, fontChip, fontSection, fontTile, fontSub, fontStatus;

        public Action<string> OnAppliedOk;
        public Action<string, string, string, IntPtr> ApplyRequested;   // key, kind, name, Premiere window
        public Action<IntPtr> Opening;                                   // popup about to show (Premiere window)
        readonly Timer outsideTimer = new Timer { Interval = 40 };
        bool mouseWasDown = true;
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        readonly Settings settings;

        public Popup(Bridge bridge, Settings settings)
        {
            this.bridge = bridge;
            this.settings = settings ?? new Settings();
            Text = "Kai-FXBar";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Color.Black;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            string env = Environment.GetEnvironmentVariable("KAI_FXBAR_GLASS");
            if (!string.IsNullOrEmpty(env)) glassMode = env;
            ApplyScale(1f);
            caretTimer.Tick += delegate { caretOn = !caretOn; Invalidate(Rectangle.Ceiling(SearchRect())); };
            // A click anywhere outside the popup closes it (the click still reaches the app below).
            outsideTimer.Tick += delegate
            {
                if (!Visible) { outsideTimer.Stop(); return; }
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
                if (down && !mouseWasDown && !Bounds.Contains(Cursor.Position) && (DateTime.UtcNow - shownAt).TotalMilliseconds > 300) { Log("outside click"); HideAndReturn(false); }
                mouseWasDown = down;
            };
            Deactivate += delegate
            {
                Log("deactivate visible=" + Visible + " fg=" + Describe(Native.GetForegroundWindow()));
                if (!Visible || previewMode) return;
                // Premiere grabs focus back for its floating panel right after the popup appears: during
                // the first moments take focus back instead of closing (otherwise it takes two presses).
                if ((DateTime.UtcNow - shownAt).TotalMilliseconds < 700)
                {
                    BeginInvoke((Action)(() => { if (Visible) { Native.ForceForeground(Handle); Activate(); } }));
                    return;
                }
                HideAndReturn(false);
            };
            Activated += delegate { Log("activated"); };
            MouseWheel += OnWheel;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;   // WS_EX_TOOLWINDOW: not in Alt+Tab
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            glassMode = Glass.ApplyPixel(Handle);
        }

        const float Radius = 16f;
        const int Columns = 2;

        void ApplyScale(float scale)
        {
            s = scale;
            MinimumSize = new Size((int)(360 * s), (int)(220 * s));
            Size = new Size((int)(settings.PopupWidth * s), (int)(settings.PopupHeight * s));
            UpdateRegion();
            string family = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            string text = family;
            fontQuery = new Font(family, 15f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontChip = new Font(text, 12f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fontSection = new Font(family, 10f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fontTile = new Font(text, 13.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fontSub = new Font(text, 11f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontStatus = new Font(text, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        void UpdateRegion()
        {
            int u0 = Math.Max(2, (int)Math.Round(2 * s));
            var region = new Region(new Rectangle(u0, 0, Width - 2 * u0, Height));
            region.Union(new Rectangle(0, u0, Width, Height - 2 * u0));
            Region = region;
        }

        // ------------------------------------------------------------ resizing (drag any edge / corner)
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84;
            if (m.Msg == WM_NCHITTEST && !previewMode)
            {
                int lp = m.LParam.ToInt32();
                var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                int edge = (int)(7 * s);
                bool left = p.X < edge, right = p.X >= Width - edge, top = p.Y < edge, bottom = p.Y >= Height - edge;
                int hit = 0;
                if (top && left) hit = 13; else if (top && right) hit = 14; else if (bottom && left) hit = 16; else if (bottom && right) hit = 17;
                else if (left) hit = 10; else if (right) hit = 11; else if (top) hit = 12; else if (bottom) hit = 15;
                if (hit != 0) { m.Result = (IntPtr)hit; return; }
            }
            base.WndProc(ref m);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (fontTile == null) return;
            UpdateRegion();
            Relayout();
            EnsureVisible(selected);
            Invalidate();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            settings.PopupWidth = (int)Math.Round(Width / s);
            settings.PopupHeight = (int)Math.Round(Height / s);
            settings.Save();
        }

        static bool FontExists(string name)
        {
            using (var f = new Font(name, 10f)) return f.Name == name;
        }

        // ------------------------------------------------------------ geometry
        float Pad { get { return 10 * s; } }
        float SearchH { get { return 34 * s; } }
        float ChipH { get { return 21 * s; } }
        RectangleF SearchRect() { return new RectangleF(Pad, Pad, Width - 2 * Pad, SearchH); }
        float ChipsTop { get { return Pad + SearchH + 7 * s; } }
        RectangleF ContentRect()
        {
            float top = ChipsTop + ChipH + 6 * s;
            return new RectangleF(Pad, top, Width - 2 * Pad, Height - top - 26 * s);
        }
        RectangleF StatusRect() { return new RectangleF(Pad + 2 * s, Height - 24 * s, Width - 2 * Pad - 4 * s, 20 * s); }

        void Relayout()
        {
            var content = ContentRect();
            int columns = Columns;
            float gap = 4 * s, tileH = 42 * s, headerH = 22 * s;
            float tileW = (content.Width - 7 * s - gap * (columns - 1)) / columns;
            sections.Clear();
            float y = 0;
            int col = 0;
            string current = null;
            foreach (var row in rows)
            {
                if (row.Section != current)
                {
                    if (current != null && col != 0) { y += tileH + gap; col = 0; }
                    current = row.Section;
                    y += sections.Count > 0 ? 3 * s : 0;
                    sections.Add(new SectionBlock { Title = current, Y = y });
                    y += headerH;
                }
                sections[sections.Count - 1].Count++;
                row.Rect = new RectangleF(col * (tileW + gap), y, tileW, tileH);
                col++;
                if (col == columns) { col = 0; y += tileH + gap; }
            }
            if (col != 0) y += tileH + gap;
            contentHeight = y;
            ClampScroll();
        }

        void ClampScroll()
        {
            float max = Math.Max(0, contentHeight - ContentRect().Height);
            if (scroll > max) scroll = max;
            if (scroll < 0) scroll = 0;
        }

        void EnsureVisible(int index)
        {
            if (index < 0 || index >= rows.Count) return;
            var view = ContentRect();
            var r = rows[index].Rect;
            float top = r.Top;
            // keep the section title visible for the first row of a section
            foreach (var section in sections) if (section.Y + 20 * s >= r.Top - 1 && section.Y <= r.Top) top = section.Y;
            if (top < scroll) scroll = top;
            else if (r.Bottom > scroll + view.Height) scroll = r.Bottom - view.Height + 2 * s;
            ClampScroll();
        }

        // ------------------------------------------------------------ show / hide
        // Dev log: %LOCALAPPDATA%Kai-FXBarhelper.log
        public static void Log(string text)
        {
            try
            {
                string path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kai-FXBar", "helper.log");
                var info = new System.IO.FileInfo(path);
                if (info.Exists && info.Length > 256 * 1024) info.Delete();   // keep the log small
                System.IO.File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine);
            }
            catch { }
        }

        static string Describe(IntPtr hwnd)
        {
            var sb = new System.Text.StringBuilder(128);
            GetClassName(hwnd, sb, 128);
            return hwnd.ToString("X") + "/" + sb + "/" + Native.ProcessNameOf(hwnd);
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

        public void Toggle()
        {
            Log("toggle visible=" + Visible + " fg=" + Describe(Native.GetForegroundWindow()));
            if (Visible) { HideAndReturn(true); return; }
            ShowPopup();
        }

        void ShowPopup()
        {
            returnTo = Native.GetForegroundWindow();
            // Talk to the Premiere in front (2026 and 2027 can both be open).
            uint frontPid;
            Native.GetWindowThreadProcessId(returnTo, out frontPid);
            if (Native.ProcessNameOf(returnTo).StartsWith("Adobe Premiere Pro", StringComparison.OrdinalIgnoreCase)) bridge.TargetPid = frontPid;
            var screen = Screen.FromHandle(returnTo != IntPtr.Zero ? returnTo : Handle);
            float scale = 1f;
            try { uint dpi = Glass.GetDpiForWindow(returnTo != IntPtr.Zero ? returnTo : Handle); if (dpi > 0) scale = dpi / 96f; } catch { }
            if (Math.Abs(scale - s) > 0.01f) ApplyScale(scale);
            Location = PlaceNear(Cursor.Position, Screen.FromPoint(Cursor.Position).WorkingArea);
            if (Opening != null) Opening(returnTo);
            query = "";
            selectAll = false;
            scroll = 0;
            contextMode = "auto";
            selected = rows.Count > 0 ? 0 : -1;
            SetStatus(bridge.IsConnected("uxp") ? "" : "Chưa nối được plugin trong Premiere (đang chờ…)", !bridge.IsConnected("uxp"));
            shownAt = DateTime.UtcNow;
            Show();
            Native.ForceForeground(Handle);
            Activate();
            Log("shown fg=" + Describe(Native.GetForegroundWindow()) + " me=" + Handle.ToString("X") + " at=" + Bounds + " visible=" + Visible + " cursor=" + Cursor.Position);
            caretOn = true;
            caretTimer.Start();
            Search();
            Invalidate();
        }

        // Beside the pointer (the clip / edit point the user just clicked): above it when there is room,
        // otherwise below, left edge a little left of the pointer; never over the pointer row itself.
        Point PlaceNear(Point anchor, Rectangle area)
        {
            int gap = (int)(18 * s);
            int x = anchor.X - (int)(40 * s);
            int y = anchor.Y - gap - Height;
            if (y < area.Top) y = anchor.Y + gap;
            if (y + Height > area.Bottom)
            {
                // Not enough room above or below: put it beside the pointer instead.
                y = Math.Max(area.Top, Math.Min(area.Bottom - Height, anchor.Y - Height / 2));
                x = anchor.X + gap;
                if (x + Width > area.Right) x = anchor.X - gap - Width;
            }
            x = Math.Max(area.Left, Math.Min(area.Right - Width, x));
            return new Point(x, y);
        }

        void HideAndReturn(bool refocus)
        {
            Log("hide refocus=" + refocus);
            caretTimer.Stop();
            outsideTimer.Stop();
            Hide();
            if (refocus && returnTo != IntPtr.Zero) Native.ForceForeground(returnTo);
        }

        void SetStatus(string text, bool error)
        {
            status = text ?? "";
            statusColor = error ? ErrorColor : (status.StartsWith("✓") ? OkColor : Color.FromArgb(150, 255, 255, 255));
            Invalidate(Rectangle.Ceiling(StatusRect()));
        }

        // ------------------------------------------------------------ bridge
        void Search()
        {
            lastSearchId = ++requestId;
            if (!bridge.Send("uxp", new Dictionary<string, object> {
                { "type", "search" }, { "id", lastSearchId }, { "query", query }, { "kind", Filters[filter] }, { "showHidden", showHidden }, { "context", contextMode } }))
            {
                rows.Clear();
                Relayout();
                SetStatus("Chưa nối được plugin trong Premiere. Mở Premiere và đợi vài giây.", true);
                Invalidate();
            }
        }

        public void OnResults(Dictionary<string, object> map)
        {
            int id = Convert.ToInt32(map["id"]);
            if (id != lastSearchId) return;
            string keepKey = keepSelection && selected >= 0 && selected < rows.Count ? rows[selected].Key : null;
            if (contextMode == "auto") contextMode = Json.Str(map, "context");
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
                        Sub = Json.Str(item, "sub"), Section = Json.Str(item, "section"),
                        Favorite = Json.Bool(item, "favorite"), Hidden = Json.Bool(item, "hidden")
                    });
                }
            }
            Relayout();
            selected = rows.Count > 0 ? 0 : -1;
            if (keepKey != null) for (int i = 0; i < rows.Count; i++) if (rows[i].Key == keepKey) { selected = i; break; }
            if (!keepSelection) scroll = 0;
            keepSelection = false;
            EnsureVisible(selected);
            if (statusColor != ErrorColor || bridge.IsConnected("uxp"))
            {
                if (rows.Count == 0) SetStatus(query.Trim().Length > 0 ? "Không tìm thấy." : "", false);
                else if (!status.StartsWith("✓")) SetStatus("", false);
            }
            Invalidate();
        }

        public void ShowOutcome(bool ok, string message)
        {
            if (ok) { if (OnAppliedOk != null) OnAppliedOk(message); return; }
            if (!Visible)
            {
                Show();
                Native.ForceForeground(Handle);
                Activate();
                caretTimer.Start();
            }
            SetStatus(message, true);
        }

        public void OnConnection(bool connected)
        {
            if (!Visible) return;
            if (connected) { SetStatus("", false); Search(); }
            else SetStatus("Mất kết nối với plugin trong Premiere.", true);
        }

        void ApplyCurrent()
        {
            if (selected < 0 || selected >= rows.Count) return;
            var row = rows[selected];
            if (!bridge.IsConnected("uxp")) { SetStatus("Chưa nối được plugin trong Premiere.", true); return; }
            IntPtr premiere = returnTo;
            HideAndReturn(true);
            if (ApplyRequested != null) ApplyRequested(row.Key, row.Kind, row.Name, premiere);
        }

        void ToggleMark(string what)
        {
            if (selected < 0 || selected >= rows.Count) return;
            keepSelection = true;
            bridge.Send("uxp", new Dictionary<string, object> { { "type", "toggle" }, { "id", ++requestId }, { "what", what }, { "key", rows[selected].Key } });
            Search();
        }

        // ------------------------------------------------------------ keyboard
        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Tab || key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right) return true;
            return base.IsInputKey(keyData);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Tab || key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right ||
                key == Keys.Enter || key == Keys.Escape || key == Keys.PageUp || key == Keys.PageDown)
            {
                HandleKey(new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            HandleKey(e);
            base.OnKeyDown(e);
        }

        void HandleKey(KeyEventArgs e)
        {
            Keys key = e.KeyCode;
            caretOn = true;
            if (key == Keys.Escape) { if (query.Length > 0) { SetQuery(""); } else HideAndReturn(true); e.Handled = true; }
            else if (key == Keys.Enter) { ApplyCurrent(); e.Handled = true; }
            else if (key == Keys.Right) { Step(1); e.Handled = true; }
            else if (key == Keys.Left) { Step(-1); e.Handled = true; }
            else if (key == Keys.Down) { Vertical(1); e.Handled = true; }
            else if (key == Keys.Up) { Vertical(-1); e.Handled = true; }
            else if (key == Keys.PageDown) { for (int i = 0; i < 4; i++) Vertical(1); e.Handled = true; }
            else if (key == Keys.PageUp) { for (int i = 0; i < 4; i++) Vertical(-1); e.Handled = true; }
            else if (key == Keys.Tab)
            {
                filter = (filter + (e.Shift ? Filters.Length - 1 : 1)) % Filters.Length;
                Search(); Invalidate(); e.Handled = true;
            }
            else if (key == Keys.Back)
            {
                if (selectAll || e.Control) SetQuery(selectAll ? "" : TrimWord(query));
                else if (query.Length > 0) SetQuery(query.Substring(0, query.Length - 1));
                e.Handled = true; e.SuppressKeyPress = true;
            }
            else if (e.Control && key == Keys.A) { selectAll = query.Length > 0; Invalidate(Rectangle.Ceiling(SearchRect())); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Control && key == Keys.V)
            {
                string text = Clipboard.ContainsText() ? Clipboard.GetText().Replace("\r", " ").Replace("\n", " ") : "";
                SetQuery((selectAll ? "" : query) + text);
                e.Handled = true; e.SuppressKeyPress = true;
            }
            else if (e.Alt && key == Keys.F) { ToggleMark("fav"); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Alt && key == Keys.H) { ToggleMark("hide"); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.Alt && key == Keys.A) { showHidden = !showHidden; Search(); Invalidate(); e.Handled = true; e.SuppressKeyPress = true; }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (e.KeyChar >= ' ' && !char.IsControl(e.KeyChar) && (ModifierKeys & (Keys.Control | Keys.Alt)) == 0)
            {
                SetQuery((selectAll ? "" : query) + e.KeyChar);
                e.Handled = true;
            }
            base.OnKeyPress(e);
        }

        static string TrimWord(string text)
        {
            string t = text.TrimEnd();
            int cut = t.LastIndexOf(' ');
            return cut < 0 ? "" : t.Substring(0, cut + 1);
        }

        void SetQuery(string text)
        {
            query = text;
            selectAll = false;
            caretOn = true;
            Search();
            Invalidate();
        }

        void Step(int delta)
        {
            if (rows.Count == 0) return;
            selected = Math.Max(0, Math.Min(rows.Count - 1, selected + delta));
            EnsureVisible(selected);
            Invalidate();
        }

        // Up/down: the tile in the previous/next visual row closest in x.
        void Vertical(int direction)
        {
            if (rows.Count == 0) return;
            if (selected < 0) { selected = 0; Invalidate(); return; }
            var current = rows[selected].Rect;
            float cx = current.X + current.Width / 2;
            float targetY = float.NaN;
            int best = -1;
            float bestDx = float.MaxValue;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i].Rect;
                bool candidate = direction > 0 ? r.Y > current.Y + 1 : r.Y < current.Y - 1;
                if (!candidate) continue;
                if (float.IsNaN(targetY) || (direction > 0 ? r.Y < targetY - 1 : r.Y > targetY + 1)) { targetY = r.Y; best = -1; bestDx = float.MaxValue; }
                if (Math.Abs(r.Y - targetY) > 1) continue;
                float dx = Math.Abs(r.X + r.Width / 2 - cx);
                if (dx < bestDx) { bestDx = dx; best = i; }
            }
            if (best >= 0) selected = best;
            else if (direction < 0) scroll = 0;
            EnsureVisible(selected);
            Invalidate();
        }

        // ------------------------------------------------------------ mouse
        int HitTile(Point p)
        {
            var view = ContentRect();
            if (!view.Contains(p)) return -1;
            float x = p.X - view.X, y = p.Y - view.Y + scroll;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Rect.Contains(x, y)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int hit = HitTile(e.Location);
            if (hit != hover) { hover = hit; Invalidate(Rectangle.Ceiling(ContentRect())); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hover != -1) { hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            for (int i = 0; i < chipRects.Count; i++)
                if (chipRects[i].Contains(e.Location)) { filter = i; Search(); Invalidate(); return; }
            if (hiddenChip.Contains(e.Location)) { showHidden = !showHidden; Search(); Invalidate(); return; }
            if (contextChip.Contains(e.Location)) { contextMode = ""; Search(); Invalidate(); return; }
            int hit = HitTile(e.Location);
            if (hit >= 0)
            {
                selected = hit;
                if (e.Button == MouseButtons.Right) ToggleMark("fav");
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && HitTile(e.Location) >= 0) ApplyCurrent();
            base.OnMouseDoubleClick(e);
        }

        void OnWheel(object sender, MouseEventArgs e)
        {
            scroll -= e.Delta / 120f * 64 * s;
            ClampScroll();
            Invalidate();
        }

        // ------------------------------------------------------------ painting (pixel art)
        // Sweetie-16 palette, 2 px "pixel" unit, stepped corners, bevelled buttons, a 5x7 bitmap font for
        // headings and crisp (non anti-aliased) monospace text for names.
        static readonly Color PxBg = ColorTranslator.FromHtml("#1a1c2c");
        static readonly Color PxPanel = ColorTranslator.FromHtml("#29366f");
        static readonly Color PxTile = ColorTranslator.FromHtml("#333c57");
        static readonly Color PxTileHover = ColorTranslator.FromHtml("#3e4a6b");
        static readonly Color PxEdge = ColorTranslator.FromHtml("#566c86");
        static readonly Color PxLight = ColorTranslator.FromHtml("#94b0c2");
        static readonly Color PxText = ColorTranslator.FromHtml("#f4f4f4");
        static readonly Color PxSelect = ColorTranslator.FromHtml("#3b5dc9");
        static readonly Color PxYellow = ColorTranslator.FromHtml("#ffcd75");
        static readonly Color PxRed = ColorTranslator.FromHtml("#b13e53");
        static readonly Color PxInk = ColorTranslator.FromHtml("#0d0e17");

        int U { get { return Math.Max(2, (int)Math.Round(2 * s)); } }   // one "pixel" of the art

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (buffer == null || buffer.Width != Width || buffer.Height != Height)
            {
                if (buffer != null) buffer.Dispose();
                buffer = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
            }
            using (var g = Graphics.FromImage(buffer))
            {
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                PaintFrame(g);
                PaintSearch(g);
                PaintChips(g);
                PaintContent(g);
                PaintStatus(g);
            }
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.DrawImageUnscaled(buffer, 0, 0);
        }

        void Fill(Graphics g, Color c, float x, float y, float w, float h)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b, (int)x, (int)y, (int)Math.Ceiling(w), (int)Math.Ceiling(h));
        }

        // A box with stepped (cut) corners, optional 1-unit border and bevel.
        void PixelBox(Graphics g, RectangleF r, Color fill, Color border, Color light, Color dark)
        {
            int u = U;
            int x = (int)r.X, y = (int)r.Y, w = (int)r.Width, h = (int)r.Height;
            // border = the box itself, fill inset by one unit, corners cut by one unit
            Fill(g, border, x + u, y, w - 2 * u, h);
            Fill(g, border, x, y + u, w, h - 2 * u);
            Fill(g, fill, x + u, y + u, w - 2 * u, h - 2 * u);
            if (light != Color.Empty) { Fill(g, light, x + u, y + u, w - 2 * u, u); Fill(g, light, x + u, y + u, u, h - 2 * u); }
            if (dark != Color.Empty) { Fill(g, dark, x + u, y + h - 2 * u, w - 2 * u, u); Fill(g, dark, x + w - 2 * u, y + u, u, h - 2 * u); }
        }

        void PaintFrame(Graphics g)
        {
            int u = U;
            Fill(g, PxInk, 0, 0, Width, Height);
            // outer frame: ink outline, edge colour, panel
            PixelBox(g, new RectangleF(0, 0, Width, Height), PxBg, PxEdge, Color.Empty, Color.Empty);
            Fill(g, PxLight, 2 * u, u, Width - 4 * u, u);                       // top highlight line
            Fill(g, PxPanel, u, Height - 2 * u, Width - 2 * u, u);              // bottom shade
        }

        void PaintSearch(Graphics g)
        {
            var r = SearchRect();
            int u = U;
            PixelBox(g, r, PxInk, PxEdge, Color.Empty, Color.Empty);
            Fill(g, PxPanel, r.X + u, r.Y + u, r.Width - 2 * u, u);             // inset shadow
            // ">" prompt in the pixel font
            float cy = r.Y + r.Height / 2;
            PixelText(g, ">", r.X + 4 * u, cy - 3.5f * u, u, PxYellow);
            float textX = r.X + 9 * u;
            var format = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            if (query.Length == 0)
            {
                using (var brush = new SolidBrush(PxLight))
                    g.DrawString("tìm transition, preset, effect…", fontQuery, brush, new RectangleF(textX + 3 * u, r.Y, r.Width - 30 * u, r.Height), format);
            }
            float caretX = textX;
            if (query.Length > 0)
            {
                SizeF size = g.MeasureString(query, fontQuery, PointF.Empty, StringFormat.GenericTypographic);
                if (selectAll) Fill(g, PxSelect, textX, cy - 6 * u, size.Width + u, 12 * u);
                using (var brush = new SolidBrush(PxText))
                    g.DrawString(query, fontQuery, brush, new PointF(textX, cy - fontQuery.Height / 2f), StringFormat.GenericTypographic);
                caretX = textX + size.Width + u;
            }
            if (caretOn && !selectAll) Fill(g, PxYellow, caretX, cy - 5 * u, 3 * u, 10 * u);   // block caret
            string count = rows.Count > 0 ? rows.Count.ToString() : "";
            if (count.Length > 0)
            {
                float w = PixelTextWidth(count, u);
                PixelText(g, count, r.Right - w - 5 * u, cy - 3.5f * u, u, PxLight);
            }
        }

        void PaintChips(Graphics g)
        {
            chipRects.Clear();
            int u = U;
            float x = Pad, top = ChipsTop, h = ChipH;
            var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < FilterNames.Length; i++)
            {
                SizeF size = g.MeasureString(FilterNames[i], fontChip);
                var r = new RectangleF(x, top, (int)(size.Width + 8 * u), h);
                chipRects.Add(r);
                bool on = i == filter;
                if (on) PixelBox(g, r, PxYellow, PxInk, ColorTranslator.FromHtml("#fff1c2"), ColorTranslator.FromHtml("#c99a4a"));
                else PixelBox(g, r, PxTile, PxInk, PxEdge, PxBg);
                using (var brush = new SolidBrush(on ? PxInk : PxText))
                    g.DrawString(FilterNames[i], fontChip, brush, r, center);
                x = r.Right + 2 * u;
            }
            contextChip = RectangleF.Empty;
            if (contextMode == "video" || contextMode == "audio")
            {
                string ctx = (contextMode == "video" ? "Clip hình" : "Clip tiếng") + " ×";
                SizeF cs = g.MeasureString(ctx, fontChip);
                contextChip = new RectangleF(x + 4 * u, top, (int)(cs.Width + 8 * u), h);
                PixelBox(g, contextChip, contextMode == "video" ? ColorTranslator.FromHtml("#41a6f6") : ColorTranslator.FromHtml("#a7f070"), PxInk, Color.Empty, Color.Empty);
                using (var brush = new SolidBrush(PxInk))
                    g.DrawString(ctx, fontChip, brush, contextChip, center);
            }
            string label = showHidden ? "ẩn ✓" : "ẩn";
            SizeF hs = g.MeasureString(label, fontChip);
            hiddenChip = new RectangleF(Width - Pad - (int)(hs.Width + 8 * u), top, (int)(hs.Width + 8 * u), h);
            if (showHidden) PixelBox(g, hiddenChip, PxRed, PxInk, Color.Empty, Color.Empty);
            using (var brush = new SolidBrush(showHidden ? PxText : PxLight))
                g.DrawString(label, fontChip, brush, hiddenChip, center);
        }

        static Color KindColor(string kind)
        {
            if (kind == "vtr") return ColorTranslator.FromHtml("#ef7d57");
            if (kind == "afx") return ColorTranslator.FromHtml("#a7f070");
            if (kind == "preset") return ColorTranslator.FromHtml("#ff77a8");
            return ColorTranslator.FromHtml("#41a6f6");
        }

        void PaintContent(Graphics g)
        {
            var view = ContentRect();
            int u = U;
            var state = g.Save();
            g.SetClip(view);
            g.TranslateTransform(view.X, view.Y - scroll);
            if (rows.Count == 0)
            {
                string message = query.Trim().Length > 0 ? "Không tìm thấy mục nào." : "Đang tải danh sách…";
                using (var brush = new SolidBrush(PxLight))
                    g.DrawString(message, fontTile, brush, new RectangleF(0, scroll, view.Width, view.Height),
                        new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            }
            foreach (var section in sections)
            {
                if (section.Y + 20 * s < scroll || section.Y > scroll + view.Height) continue;
                float y = section.Y + 5 * s;
                string title = Ascii(section.Title.ToUpperInvariant());
                Fill(g, KindColorForSection(section.Title), 0, y, u * 2, 7 * u);
                PixelText(g, title, 4 * u, y, u, PxYellow);
                float tw = PixelTextWidth(title, u);
                string count = section.Count.ToString();
                PixelText(g, count, 4 * u + tw + 4 * u, y, u, PxEdge);
                float lineX = 4 * u + tw + 4 * u + PixelTextWidth(count, u) + 4 * u;
                for (float lx = lineX; lx < view.Width - 6 * u; lx += 2 * u) Fill(g, PxPanel, lx, y + 3 * u, u, u);   // dotted rule
            }
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var r = row.Rect;
                if (r.Bottom < scroll || r.Top > scroll + view.Height) continue;
                bool isSelected = i == selected, isHover = i == hover;
                if (isSelected) PixelBox(g, r, PxSelect, PxYellow, ColorTranslator.FromHtml("#5b7fe6"), ColorTranslator.FromHtml("#29366f"));
                else PixelBox(g, r, isHover ? PxTileHover : PxTile, PxInk, PxEdge, PxBg);
                // kind block
                Fill(g, KindColor(row.Kind), r.X + 4 * u, r.Y + 4 * u, 3 * u, 3 * u);
                float textX = r.X + 10 * u, textW = r.Width - 10 * u - (row.Favorite ? 9 * u : 4 * u);
                var one = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                Color nameColor = row.Hidden ? PxEdge : PxText;
                using (var brush = new SolidBrush(nameColor))
                    g.DrawString(row.Name, fontTile, brush, new RectangleF(textX, r.Y + 2 * u, textW, fontTile.Height + 2), one);
                string sub = string.IsNullOrEmpty(row.Sub) ? KindLabel(row.Kind) : row.Sub;
                using (var brush = new SolidBrush(isSelected ? ColorTranslator.FromHtml("#c4d3ff") : PxLight))
                    g.DrawString(sub, fontSub, brush, new RectangleF(textX, r.Y + 2 * u + fontTile.Height, textW, fontSub.Height + 2), one);
                if (row.Favorite) PixelStar(g, r.Right - 8 * u, r.Y + 3 * u, u);
            }
            g.Restore(state);
            if (contentHeight > view.Height)
            {
                float h = Math.Max(12 * u, view.Height * view.Height / contentHeight);
                float y = view.Y + (view.Height - h) * (scroll / (contentHeight - view.Height));
                Fill(g, PxPanel, view.Right - 2 * u, view.Y, 2 * u, view.Height);
                Fill(g, PxLight, view.Right - 2 * u, y, 2 * u, h);
            }
        }

        static string KindLabel(string kind)
        {
            if (kind == "vtr") return "Transition";
            if (kind == "afx") return "Audio effect";
            if (kind == "preset") return "Preset";
            return "Video effect";
        }

        static Color KindColorForSection(string title)
        {
            if (title.StartsWith("Transition")) return KindColor("vtr");
            if (title.StartsWith("Preset")) return KindColor("preset");
            if (title.StartsWith("Audio")) return KindColor("afx");
            if (title.StartsWith("Video")) return KindColor("vfx");
            return PxYellow;
        }

        void PaintStatus(Graphics g)
        {
            var r = StatusRect();
            int u = U;
            for (float lx = r.X; lx < r.Right; lx += 2 * u) Fill(g, PxPanel, lx, r.Y - u, u, u);
            var left = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            string hints = "↵ áp · Tab nhóm · Alt+F ★ · Esc";
            float hw = g.MeasureString(hints, fontSub).Width;
            using (var brush = new SolidBrush(PxEdge))
                g.DrawString(hints, fontSub, brush, new RectangleF(r.Right - hw, r.Y, hw + 2, r.Height), left);
            string text = status;
            if (text.Length == 0 && selected >= 0 && selected < rows.Count) text = rows[selected].Section + "  ›  " + rows[selected].Name;
            using (var brush = new SolidBrush(status.Length == 0 ? PxLight : (statusColor == ErrorColor ? ColorTranslator.FromHtml("#ff6b6b") : statusColor == OkColor ? ColorTranslator.FromHtml("#a7f070") : PxLight)))
                g.DrawString(text, fontStatus, brush, new RectangleF(r.X, r.Y, r.Width - hw - 8 * u, r.Height), left);
        }

        void PixelStar(Graphics g, float x, float y, int u)
        {
            string[] star = { "00100", "00100", "11111", "01110", "01010" };
            for (int row = 0; row < star.Length; row++)
                for (int col = 0; col < 5; col++)
                    if (star[row][col] == '1') Fill(g, PxYellow, x + col * u, y + row * u, u, u);
        }

        // ---- 5x7 bitmap font (caps, digits, a few signs) ----
        static readonly Dictionary<char, string[]> Glyphs = BuildGlyphs();

        static Dictionary<char, string[]> BuildGlyphs()
        {
            var d = new Dictionary<char, string[]>();
            string data =
                "A:01110,10001,10001,11111,10001,10001,10001|B:11110,10001,10001,11110,10001,10001,11110|" +
                "C:01110,10001,10000,10000,10000,10001,01110|D:11110,10001,10001,10001,10001,10001,11110|" +
                "E:11111,10000,10000,11110,10000,10000,11111|F:11111,10000,10000,11110,10000,10000,10000|" +
                "G:01110,10001,10000,10111,10001,10001,01111|H:10001,10001,10001,11111,10001,10001,10001|" +
                "I:01110,00100,00100,00100,00100,00100,01110|J:00111,00010,00010,00010,00010,10010,01100|" +
                "K:10001,10010,10100,11000,10100,10010,10001|L:10000,10000,10000,10000,10000,10000,11111|" +
                "M:10001,11011,10101,10101,10001,10001,10001|N:10001,10001,11001,10101,10011,10001,10001|" +
                "O:01110,10001,10001,10001,10001,10001,01110|P:11110,10001,10001,11110,10000,10000,10000|" +
                "Q:01110,10001,10001,10001,10101,10010,01101|R:11110,10001,10001,11110,10100,10010,10001|" +
                "S:01111,10000,10000,01110,00001,00001,11110|T:11111,00100,00100,00100,00100,00100,00100|" +
                "U:10001,10001,10001,10001,10001,10001,01110|V:10001,10001,10001,10001,10001,01010,00100|" +
                "W:10001,10001,10001,10101,10101,10101,01010|X:10001,10001,01010,00100,01010,10001,10001|" +
                "Y:10001,10001,01010,00100,00100,00100,00100|Z:11111,00001,00010,00100,01000,10000,11111|" +
                "0:01110,10001,10011,10101,11001,10001,01110|1:00100,01100,00100,00100,00100,00100,01110|" +
                "2:01110,10001,00001,00010,00100,01000,11111|3:11110,00001,00001,01110,00001,00001,11110|" +
                "4:00010,00110,01010,10010,11111,00010,00010|5:11111,10000,11110,00001,00001,10001,01110|" +
                "6:00110,01000,10000,11110,10001,10001,01110|7:11111,00001,00010,00100,01000,01000,01000|" +
                "8:01110,10001,10001,01110,10001,10001,01110|9:01110,10001,10001,01111,00001,00010,01100|" +
                "&:01100,10010,10100,01000,10101,10010,01101|/:00001,00010,00010,00100,01000,01000,10000|" +
                "-:00000,00000,00000,11111,00000,00000,00000|.:00000,00000,00000,00000,00000,01100,01100|" +
                "(:00010,00100,01000,01000,01000,00100,00010|):01000,00100,00010,00010,00010,00100,01000|" +
                "+:00000,00100,00100,11111,00100,00100,00000|::00000,01100,01100,00000,01100,01100,00000|" +
                ">:01000,00100,00010,00001,00010,00100,01000|*:00000,10101,01110,11111,01110,10101,00000|" +
                "·:00000,00000,00000,01100,01100,00000,00000|_:00000,00000,00000,00000,00000,00000,11111";
            foreach (var entry in data.Split('|'))
            {
                char c = entry[0];
                d[c] = entry.Substring(2).Split(',');
            }
            return d;
        }

        // Strip accents for the bitmap font (it only has ASCII caps).
        static string Ascii(string text)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in text.Normalize(System.Text.NormalizationForm.FormD))
            {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                char c = char.ToUpperInvariant(ch == 'đ' || ch == 'Đ' ? 'D' : ch);
                if (c == '★') c = '*';
                sb.Append(c);
            }
            return sb.ToString();
        }

        float PixelTextWidth(string text, int u)
        {
            return text.Length * 6 * u - u;
        }

        void PixelText(Graphics g, string text, float x, float y, int u, Color color)
        {
            using (var brush = new SolidBrush(color))
            {
                float cx = x;
                foreach (char raw in text)
                {
                    char c = char.ToUpperInvariant(raw);
                    string[] glyph;
                    if (Glyphs.TryGetValue(c, out glyph))
                        for (int row = 0; row < 7; row++)
                            for (int col = 0; col < 5; col++)
                                if (glyph[row][col] == '1') g.FillRectangle(brush, (int)(cx + col * u), (int)(y + row * u), u, u);
                    cx += 6 * u;
                }
            }
        }

        // ------------------------------------------------------------ preview (dev): fake data, screenshot
        public void LoadPreview(List<Row> fake, string fakeQuery, int fakeSelected)
        {
            rows.Clear();
            rows.AddRange(fake);
            query = fakeQuery;
            Relayout();
            selected = fakeSelected;
            EnsureVisible(selected);
            Invalidate();
        }

        bool previewMode;

        public void ShowForPreview()
        {
            previewMode = true;
            TopMost = true;
            var area = Screen.PrimaryScreen.WorkingArea;
            float scale = 1f;
            Show();
            try { uint dpi = Glass.GetDpiForWindow(Handle); if (dpi > 0) scale = dpi / 96f; } catch { }
            ApplyScale(scale);
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 3);
            Relayout();
            Invalidate();
        }

        public string GlassMode { get { return glassMode; } }
    }
}
