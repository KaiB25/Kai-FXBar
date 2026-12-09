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
        bool caretOn = true;
        int filter;
        bool showHidden;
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

        public Popup(Bridge bridge)
        {
            this.bridge = bridge;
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
                if (down && !mouseWasDown && !Bounds.Contains(Cursor.Position)) HideAndReturn(false);
                mouseWasDown = down;
            };
            Deactivate += delegate { if (Visible && !previewMode) HideAndReturn(false); };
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
            glassMode = Glass.Apply(Handle, glassMode);
        }

        const float Radius = 16f;
        const int Columns = 3;

        void ApplyScale(float scale)
        {
            s = scale;
            Size = new Size((int)(546 * s), (int)(392 * s));
            using (var path = Glass.Round(new RectangleF(0, 0, Width, Height), Radius * s)) Region = new Region(path);
            string family = FontExists("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
            string text = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            fontQuery = new Font(family, 14f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontChip = new Font(text, 11f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontSection = new Font(family, 10f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            fontTile = new Font(text, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontSub = new Font(text, 9f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            fontStatus = new Font(text, 10.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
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
            float gap = 5 * s, tileH = 34 * s, headerH = 20 * s;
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
        public void Toggle()
        {
            if (Visible) { HideAndReturn(true); return; }
            ShowPopup();
        }

        void ShowPopup()
        {
            returnTo = Native.GetForegroundWindow();
            var screen = Screen.FromHandle(returnTo != IntPtr.Zero ? returnTo : Handle);
            float scale = 1f;
            try { uint dpi = Glass.GetDpiForWindow(returnTo != IntPtr.Zero ? returnTo : Handle); if (dpi > 0) scale = dpi / 96f; } catch { }
            if (Math.Abs(scale - s) > 0.01f) ApplyScale(scale);
            Location = PlaceNear(Cursor.Position, Screen.FromPoint(Cursor.Position).WorkingArea);
            if (Opening != null) Opening(returnTo);
            query = "";
            selectAll = false;
            scroll = 0;
            selected = rows.Count > 0 ? 0 : -1;
            SetStatus(bridge.IsConnected("uxp") ? "" : "Chưa nối được plugin trong Premiere (đang chờ…)", !bridge.IsConnected("uxp"));
            Show();
            Native.ForceForeground(Handle);
            Activate();
            caretOn = true;
            caretTimer.Start();
            mouseWasDown = true;
            outsideTimer.Start();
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
                { "type", "search" }, { "id", lastSearchId }, { "query", query }, { "kind", Filters[filter] }, { "showHidden", showHidden } }))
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
                mouseWasDown = true;
                outsideTimer.Start();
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

        // ------------------------------------------------------------ painting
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
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                PaintGlass(g);
                PaintSearch(g);
                PaintChips(g);
                PaintContent(g);
                PaintStatus(g);
            }
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.DrawImageUnscaled(buffer, 0, 0);
        }

        void PaintGlass(Graphics g)
        {
            var all = new RectangleF(0, 0, Width, Height);
            // Tint so text stays legible over any background.
            using (var tint = new LinearGradientBrush(all, Color.FromArgb(92, 34, 36, 46), Color.FromArgb(128, 12, 13, 18), 90f))
                g.FillRectangle(tint, all);
            // Specular light from the top edge.
            var sheen = new RectangleF(0, 0, Width, 100 * s);
            using (var light = new LinearGradientBrush(sheen, Color.FromArgb(42, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                g.FillRectangle(light, sheen);
            // Soft refraction glow in the lower corner (liquid look).
            using (var glowPath = new GraphicsPath())
            {
                var glow = new RectangleF(Width * 0.55f, Height * 0.62f, Width * 0.7f, Height * 0.7f);
                glowPath.AddEllipse(glow);
                using (var brush = new PathGradientBrush(glowPath) { CenterColor = Color.FromArgb(26, 120, 170, 255), SurroundColors = new[] { Color.FromArgb(0, 120, 170, 255) } })
                    g.FillEllipse(brush, glow);
            }
            // Rim: bright on top, fading down.
            var rim = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var path = Glass.Round(rim, Radius * s - 0.5f))
            using (var brush = new LinearGradientBrush(all, Color.FromArgb(150, 255, 255, 255), Color.FromArgb(28, 255, 255, 255), 90f))
            using (var pen = new Pen(brush, 1.2f * s))
                g.DrawPath(pen, path);
            // Inner rim, offset 1px, for the double-edge glass highlight.
            using (var path = Glass.Round(new RectangleF(1.8f * s, 1.8f * s, Width - 3.6f * s, Height - 3.6f * s), Radius * s - 1.8f * s))
            using (var brush = new LinearGradientBrush(all, Color.FromArgb(40, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            using (var pen = new Pen(brush, 1f))
                g.DrawPath(pen, path);
        }

        void GlassCapsule(Graphics g, RectangleF r, float radius, int fillAlpha, int rimTop, int rimBottom)
        {
            using (var path = Glass.Round(r, radius))
            {
                using (var fill = new LinearGradientBrush(r, Color.FromArgb(fillAlpha + 8, 255, 255, 255), Color.FromArgb(Math.Max(0, fillAlpha - 6), 255, 255, 255), 90f))
                    g.FillPath(fill, path);
                var rimRect = new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2);
                using (var brush = new LinearGradientBrush(rimRect, Color.FromArgb(rimTop, 255, 255, 255), Color.FromArgb(rimBottom, 255, 255, 255), 90f))
                using (var pen = new Pen(brush, 1f))
                    g.DrawPath(pen, path);
            }
        }

        void PaintSearch(Graphics g)
        {
            var r = SearchRect();
            GlassCapsule(g, r, r.Height / 2, 22, 90, 18);
            // magnifier
            float cx = r.X + 17 * s, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.8f * s))
            {
                g.DrawEllipse(pen, cx - 6 * s, cy - 6 * s, 9.5f * s, 9.5f * s);
                g.DrawLine(pen, cx + 2.5f * s, cy + 2.5f * s, cx + 6.5f * s, cy + 6.5f * s);
            }
            float textX = r.X + 32 * s;
            var format = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            var textRect = new RectangleF(textX, r.Y, r.Width - 32 * s - 70 * s, r.Height);
            if (query.Length == 0)
            {
                using (var brush = new SolidBrush(Color.FromArgb(105, 255, 255, 255)))
                    g.DrawString("Tìm transition, preset, effect…", fontQuery, brush, textRect, format);
            }
            else
            {
                SizeF size = g.MeasureString(query, fontQuery, PointF.Empty, StringFormat.GenericTypographic);
                if (selectAll)
                    using (var sel = new SolidBrush(Color.FromArgb(110, Accent)))
                        g.FillRectangle(sel, textX - 1, cy - 9 * s, size.Width + 2, 18 * s);
                using (var brush = new SolidBrush(Color.FromArgb(245, 255, 255, 255)))
                    g.DrawString(query, fontQuery, brush, new PointF(textX, cy - fontQuery.Height / 2f), StringFormat.GenericTypographic);
                if (caretOn && !selectAll)
                    using (var caret = new SolidBrush(Accent))
                        g.FillRectangle(caret, textX + size.Width + 1.5f * s, cy - 8 * s, 1.6f * s, 16 * s);
            }
            if (query.Length == 0 && caretOn)
                using (var caret = new SolidBrush(Accent))
                    g.FillRectangle(caret, textX - 3 * s, cy - 8 * s, 1.6f * s, 16 * s);
            // result count on the right
            string count = rows.Count > 0 ? rows.Count + " mục" : "";
            using (var brush = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
            {
                var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                g.DrawString(count, fontChip, brush, new RectangleF(r.Right - 80 * s, r.Y, 68 * s, r.Height), right);
            }
        }

        void PaintChips(Graphics g)
        {
            chipRects.Clear();
            float x = Pad, top = ChipsTop, h = ChipH;
            for (int i = 0; i < FilterNames.Length; i++)
            {
                SizeF size = g.MeasureString(FilterNames[i], fontChip);
                var r = new RectangleF(x, top, size.Width + 14 * s, h);
                chipRects.Add(r);
                bool on = i == filter;
                if (on) GlassCapsule(g, r, h / 2, 46, 120, 30);
                else GlassCapsule(g, r, h / 2, 8, 40, 8);
                using (var brush = new SolidBrush(Color.FromArgb(on ? 250 : 165, 255, 255, 255)))
                {
                    var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(FilterNames[i], fontChip, brush, r, center);
                }
                x = r.Right + 4 * s;
            }
            string label = showHidden ? "⊘ Hiện ẩn" : "⊘";
            SizeF hs = g.MeasureString(label, fontChip);
            hiddenChip = new RectangleF(Width - Pad - hs.Width - 14 * s, top, hs.Width + 14 * s, h);
            if (showHidden) GlassCapsule(g, hiddenChip, h / 2, 40, 110, 30);
            using (var brush = new SolidBrush(Color.FromArgb(showHidden ? 240 : 110, 255, 255, 255)))
            {
                var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(label, fontChip, brush, hiddenChip, center);
            }
        }

        static Color KindColor(string kind)
        {
            if (kind == "vtr") return Color.FromArgb(255, 196, 82);
            if (kind == "afx") return Color.FromArgb(110, 222, 150);
            if (kind == "preset") return Color.FromArgb(200, 150, 255);
            return Color.FromArgb(120, 178, 255);
        }

        void PaintContent(Graphics g)
        {
            var view = ContentRect();
            var state = g.Save();
            g.SetClip(view);
            g.TranslateTransform(view.X, view.Y - scroll);
            var center = new StringFormat { LineAlignment = StringAlignment.Center };
            if (rows.Count == 0)
            {
                string message = query.Trim().Length > 0 ? "Không tìm thấy mục nào." : "Đang tải danh sách…";
                using (var brush = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                    g.DrawString(message, fontTile, brush, new RectangleF(0, scroll, view.Width, view.Height),
                        new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            }
            foreach (var section in sections)
            {
                if (section.Y + 20 * s < scroll || section.Y > scroll + view.Height) continue;
                var r = new RectangleF(2 * s, section.Y, view.Width - 10 * s, 19 * s);
                string title = section.Title.ToUpperInvariant();
                using (var brush = new SolidBrush(Color.FromArgb(190, 255, 255, 255)))
                    g.DrawString(title, fontSection, brush, r, center);
                SizeF ts = g.MeasureString(title, fontSection);
                using (var brush = new SolidBrush(Color.FromArgb(95, 255, 255, 255)))
                    g.DrawString(section.Count.ToString(), fontSub, brush, new RectangleF(r.X + ts.Width + 4 * s, r.Y, 60 * s, r.Height), center);
                using (var pen = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
                    g.DrawLine(pen, r.X + ts.Width + 26 * s, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var r = row.Rect;
                if (r.Bottom < scroll || r.Top > scroll + view.Height) continue;
                bool isSelected = i == selected, isHover = i == hover;
                using (var path = Glass.Round(r, 10 * s))
                {
                    if (isSelected)
                    {
                        using (var glow = new SolidBrush(Color.FromArgb(70, Accent))) g.FillPath(glow, path);
                        using (var fill = new LinearGradientBrush(r, Color.FromArgb(70, 255, 255, 255), Color.FromArgb(14, 255, 255, 255), 90f)) g.FillPath(fill, path);
                        using (var pen = new Pen(Color.FromArgb(220, 120, 180, 255), 1.4f * s)) g.DrawPath(pen, path);
                    }
                    else
                    {
                        int a = isHover ? 30 : 15;
                        using (var fill = new LinearGradientBrush(r, Color.FromArgb(a + 8, 255, 255, 255), Color.FromArgb(Math.Max(2, a - 8), 255, 255, 255), 90f)) g.FillPath(fill, path);
                        using (var brush = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Color.FromArgb(isHover ? 90 : 58, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 90f))
                        using (var pen = new Pen(brush, 1f)) g.DrawPath(pen, path);
                    }
                }
                // kind dot
                using (var dot = new SolidBrush(KindColor(row.Kind)))
                    g.FillEllipse(dot, r.X + 8 * s, r.Y + r.Height / 2 - 3 * s, 6 * s, 6 * s);
                int alpha = row.Hidden ? 110 : 240;
                float textX = r.X + 19 * s, textW = r.Width - 19 * s - (row.Favorite ? 16 * s : 6 * s);
                var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                if (string.IsNullOrEmpty(row.Sub))
                {
                    using (var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
                        g.DrawString(row.Name, fontTile, brush, new RectangleF(textX, r.Y + 1 * s, textW, r.Height - 2 * s), fmt);
                }
                else
                {
                    var one = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                    using (var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
                        g.DrawString(row.Name, fontTile, brush, new RectangleF(textX, r.Y + 3 * s, textW, 15 * s), one);
                    using (var brush = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                        g.DrawString(row.Sub, fontSub, brush, new RectangleF(textX, r.Y + 18 * s, textW, 13 * s), one);
                }
                if (row.Favorite)
                    using (var star = new SolidBrush(Color.FromArgb(255, 214, 90)))
                        g.DrawString("★", fontSub, star, new PointF(r.Right - 14 * s, r.Y + 3 * s));
            }
            g.Restore(state);
            // scroll indicator
            if (contentHeight > view.Height)
            {
                float h = Math.Max(24 * s, view.Height * view.Height / contentHeight);
                float y = view.Y + (view.Height - h) * (scroll / (contentHeight - view.Height));
                using (var path = Glass.Round(new RectangleF(view.Right - 3.5f * s, y, 3 * s, h), 1.5f * s))
                using (var brush = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                    g.FillPath(brush, path);
            }
        }

        void PaintStatus(Graphics g)
        {
            var r = StatusRect();
            using (var pen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f))
                g.DrawLine(pen, r.X, r.Y - 2 * s, r.Right, r.Y - 2 * s);
            var left = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            string hints = "↵ áp · Tab nhóm · Alt+F ★ · Esc";
            SizeF hs = g.MeasureString(hints, fontStatus);
            using (var brush = new SolidBrush(Color.FromArgb(95, 255, 255, 255)))
                g.DrawString(hints, fontStatus, brush, new RectangleF(r.Right - hs.Width, r.Y, hs.Width, r.Height), left);
            string text = status;
            if (text.Length == 0 && selected >= 0 && selected < rows.Count) text = rows[selected].Section + "  ›  " + rows[selected].Name;
            using (var brush = new SolidBrush(status.Length == 0 ? Color.FromArgb(150, 255, 255, 255) : statusColor))
                g.DrawString(text, fontStatus, brush, new RectangleF(r.X, r.Y, r.Width - hs.Width - 10 * s, r.Height), left);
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
