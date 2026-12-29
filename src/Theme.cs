using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrcStreamServer
{
    // ライト／ダークの色。モードは "" = Windows の設定に合わせる、"light"、"dark"
    public static class Th
    {
        public static readonly string[] Modes = { "", "light", "dark" };
        public static string Mode { get; private set; } = "";
        public static bool Dark { get; private set; }

        public static void Set(string mode)
        {
            Mode = Array.IndexOf(Modes, mode ?? "") >= 0 ? (mode ?? "") : "";
            Dark = Mode == "dark" || (Mode == "" && WindowsIsDark());
        }

        // Windows の「アプリのモード」がダークかどうか（読めなければライト）
        // ダークのとき、押せないボタンの字は Windows が黒っぽく描いて読めないので、灰色で描き直す
        static void PaintDisabled(object sender, PaintEventArgs e)
        {
            var b = (Button)sender;
            if (b.Enabled) return;
            var r = Rectangle.Inflate(b.ClientRectangle, -2, -2);
            using (var bg = new SolidBrush(b.BackColor)) e.Graphics.FillRectangle(bg, r);
            TextRenderer.DrawText(e.Graphics, b.Text, b.Font, r, Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        public static bool WindowsIsDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        public static Color Back => Dark ? Color.FromArgb(32, 32, 32) : SystemColors.Control;
        public static Color Box => Dark ? Color.FromArgb(45, 45, 45) : Color.White;          // 文字欄・一覧の背景
        public static Color ButtonBack => Dark ? Color.FromArgb(55, 55, 55) : SystemColors.Control;
        public static Color Line => Dark ? Color.FromArgb(85, 85, 85) : SystemColors.ControlDark;
        public static Color Fore => Dark ? Color.FromArgb(230, 230, 230) : SystemColors.ControlText;
        public static Color Dim => Dark ? Color.FromArgb(160, 160, 160) : Color.FromArgb(90, 90, 90);
        public static Color Ok => Dark ? Color.FromArgb(80, 200, 120) : Color.FromArgb(0, 110, 50);
        public static Color Bad => Dark ? Color.FromArgb(255, 110, 110) : Color.FromArgb(190, 30, 30);
        public static Color Warn => Dark ? Color.FromArgb(240, 170, 60) : Color.FromArgb(150, 85, 0);
        public static Color Heart => Dark ? Color.FromArgb(255, 120, 150) : Color.FromArgb(180, 35, 80);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // タイトルバーを黒くする（Windows 10 20H1 以降は 20、それより前は 19）
        public static void TitleBar(Form f)
        {
            if (!f.IsHandleCreated) return;
            int on = Dark ? 1 : 0;
            try { if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4); } catch { }
        }

        // スクロールバーなどを Windows のダーク表示にする
        static void Native(Control c, string dark = "DarkMode_Explorer")
        {
            if (!Dark) return;   // ライトのときは今までどおり
            void apply() { try { SetWindowTheme(c.Handle, dark, null); } catch { } }
            if (c.IsHandleCreated) apply(); else c.HandleCreated += (s, e) => apply();
        }

        // 画面の部品にまとめて色を付ける（作った直後に 1 回呼ぶ）
        public static void Apply(Control root)
        {
            if (root is Form f) { f.BackColor = Back; f.ForeColor = Fore; if (f.IsHandleCreated) TitleBar(f); else f.HandleCreated += (s, e) => TitleBar(f); }
            foreach (Control c in root.Controls) One(c);
        }

        static void One(Control c)
        {
            switch (c)
            {
                case TextBox tb:
                    tb.BackColor = Box;
                    if (Dark) tb.BorderStyle = BorderStyle.FixedSingle;
                    if (tb.ForeColor == SystemColors.WindowText || tb.ForeColor == SystemColors.ControlText) tb.ForeColor = Fore;
                    if (tb.Multiline) Native(tb);
                    break;
                case NumericUpDown nu:
                    nu.BackColor = Box; nu.ForeColor = Fore;
                    break;
                case ComboBox cb:
                    cb.BackColor = Box; cb.ForeColor = Fore;
                    if (Dark) Native(cb, "DarkMode_CFD");   // Windows のダーク用の選択欄
                    break;
                case Button b:
                    if (Dark)
                    {
                        b.FlatStyle = FlatStyle.Flat;
                        b.FlatAppearance.BorderColor = Line;
                        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(70, 70, 70);
                        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(85, 85, 85);
                        b.BackColor = ButtonBack;
                        b.UseVisualStyleBackColor = false;
                        b.Paint -= PaintDisabled; b.Paint += PaintDisabled;
                    }
                    if (b.ForeColor == SystemColors.ControlText) b.ForeColor = Fore;
                    break;
                case ListView lv:
                    lv.BackColor = Box; lv.ForeColor = Fore;
                    if (Dark) DarkHeader(lv);
                    Native(lv);
                    // 見出しの、列が無い右端の部分もダークにする
                    if (Dark)
                    {
                        void hdr() { try { var h = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero); if (h != IntPtr.Zero) SetWindowTheme(h, "DarkMode_ItemsView", null); } catch { } }
                        if (lv.IsHandleCreated) hdr(); else lv.HandleCreated += (s, e) => hdr();
                    }
                    break;
                case TabControl tc:
                    if (tc is ThemedTabs tt) tt.Refresh();
                    break;
                default:
                    // 背景色と文字色は親から受け継ぐので、フォームに付ければよい。タブの中だけは Windows が白くするので付け直す
                    if (c is TabPage tp) { tp.UseVisualStyleBackColor = false; tp.BackColor = Back; }
                    if (c.ForeColor == SystemColors.ControlText) c.ForeColor = Fore;
                    if (c is ScrollableControl sc && sc.AutoScroll) Native(c);
                    break;
            }
            foreach (Control k in c.Controls) One(k);
        }

        // 枠の見出しは Windows が文字色を無視して暗い色で描くので、ダークのときは上から描き直す
        public static void PaintGroup(GroupBox gb, Graphics g)
        {
            g.Clear(gb.BackColor);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            var ts = TextRenderer.MeasureText(g, gb.Text, gb.Font, Size.Empty, flags);
            int top = ts.Height / 2;
            using (var pen = new Pen(Line))
            {
                g.DrawLine(pen, 0, top, 6, top);
                g.DrawLine(pen, 10 + ts.Width + 2, top, gb.Width - 1, top);
                g.DrawLine(pen, 0, top, 0, gb.Height - 1);
                g.DrawLine(pen, gb.Width - 1, top, gb.Width - 1, gb.Height - 1);
                g.DrawLine(pen, 0, gb.Height - 1, gb.Width - 1, gb.Height - 1);
            }
            TextRenderer.DrawText(g, gb.Text, gb.Font, new Point(10, 0), Fore, flags);
        }

        // 一覧の見出しは Windows が白で描くので、自分で描く
        static void DarkHeader(ListView lv)
        {
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var bg = new SolidBrush(ButtonBack)) e.Graphics.FillRectangle(bg, e.Bounds);
                using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 3, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                            (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
                var r = new Rectangle(e.Bounds.X + 5, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, r, Fore, flags);
            };
            lv.DrawItem += (s, e) => e.DrawDefault = true;
            lv.DrawSubItem += (s, e) => e.DrawDefault = true;
        }

        // 右クリックメニュー（支援先の選択）
        public static void Apply(ToolStrip m)
        {
            if (!Dark) return;
            m.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
            m.BackColor = Box; m.ForeColor = Fore;
            foreach (ToolStripItem it in m.Items) it.ForeColor = Fore;
        }

        class DarkMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Box;
            public override Color ImageMarginGradientBegin => Box;
            public override Color ImageMarginGradientMiddle => Box;
            public override Color ImageMarginGradientEnd => Box;
            public override Color MenuBorder => Line;
            public override Color MenuItemBorder => Line;
            public override Color MenuItemSelected => Color.FromArgb(70, 70, 70);
            public override Color MenuItemSelectedGradientBegin => Color.FromArgb(70, 70, 70);
            public override Color MenuItemSelectedGradientEnd => Color.FromArgb(70, 70, 70);
        }
    }

    // 枠。ダークのときは Windows の描画を使わず、枠と見出しを全部自分で描く
    // （Windows の描画が後から暗い見出しを描き直し、見出しが消えて見えることがあったため）
    public class ThemedGroup : GroupBox
    {
        public ThemedGroup()
        {
            if (Th.Dark) SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Th.Dark) Th.PaintGroup(this, e.Graphics); else base.OnPaint(e);
        }
    }

    // タブ。ダークのときは Windows の白いタブの代わりに自分で描く
    public class ThemedTabs : TabControl
    {
        public ThemedTabs()
        {
            if (Th.Dark) SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var bg = new SolidBrush(Th.Back)) g.FillRectangle(bg, ClientRectangle);
            if (TabCount == 0) return;
            var page = DisplayRectangle; page.Inflate(2, 2);
            using (var pen = new Pen(Th.Line)) g.DrawRectangle(pen, page.X, page.Y, page.Width - 1, page.Height - 1);
            for (int i = 0; i < TabCount; i++)
            {
                var r = GetTabRect(i);
                bool sel = i == SelectedIndex;
                if (sel) r = new Rectangle(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 3);
                using (var bg = new SolidBrush(sel ? Th.Back : Th.ButtonBack)) g.FillRectangle(bg, r);
                using (var pen = new Pen(Th.Line))
                {
                    g.DrawLine(pen, r.Left, r.Bottom - (sel ? 0 : 1), r.Left, r.Top);
                    g.DrawLine(pen, r.Left, r.Top, r.Right - 1, r.Top);
                    g.DrawLine(pen, r.Right - 1, r.Top, r.Right - 1, r.Bottom - (sel ? 0 : 1));
                }
                TextRenderer.DrawText(g, TabPages[i].Text, Font, r, sel ? Th.Fore : Th.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }
}
