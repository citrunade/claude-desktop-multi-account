using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// The settings window: your accounts (add, rename, icon, order, remove) and how the tracker behaves.
// Everything saves as you change it; there is no Save button.
class ManageForm : Form
{
    static readonly string[] Kinds = { "tint", "claude", "number", "file" };
    static readonly string[] KindNames = { "Claude icon in a colour", "Claude icon, unchanged", "Number in a colour", "My own picture…" };
    static readonly int[] CapChoices = { 50, 60, 70, 80, 90, 95, 100 };
    static readonly int[] NotePercents = { 90, 95, 98 };
    static int CapIndex(int v) { int i = 0; for (int k = 0; k < CapChoices.Length; k++) if (CapChoices[k] <= v) i = k; return i; }
    static readonly string[] AutoModes = { "off", "ask", "auto", "send" };
    static readonly string[] AutoNames = { "Do nothing", "Ask me before moving it", "Move it, I press Enter", "Move it and send it by itself" };
    static readonly KeyValuePair<int, string>[] HideChoices =
    {
        new KeyValuePair<int, string>(30, "30 minutes"), new KeyValuePair<int, string>(60, "1 hour"),
        new KeyValuePair<int, string>(180, "3 hours"), new KeyValuePair<int, string>(720, "12 hours"),
        new KeyValuePair<int, string>(1440, "1 day"), new KeyValuePair<int, string>(4320, "3 days"),
        new KeyValuePair<int, string>(10080, "1 week"),
    };

    readonly System.Windows.Forms.Panel body, settingsBox, footerBar;
    readonly FlowLayoutPanel list;
    readonly Label status;
    readonly Button addBtn;
    readonly float S;
    readonly ToolTip tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
    readonly Font fSmall, fHeading;
    bool busy;
    // Account names typed but not yet saved (they save when you leave the box or press Enter).
    readonly List<Func<AccountInfo>> pendingNames = new List<Func<AccountInfo>>();

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string idList);

    // Dark title bar and a thin dark border to match the panel, instead of Windows' light frame.
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    public static void DarkFrame(IntPtr handle, bool cloak)
    {
        Func<Color, int> cref = c => c.R | (c.G << 8) | (c.B << 16);
        int dark = 1, border = cref(Ui.Line), caption = cref(Ui.Bg), text = cref(Ui.Text), round = 2;
        try { DwmSetWindowAttribute(handle, 20, ref dark, 4); } catch { }
        try { DwmSetWindowAttribute(handle, 34, ref border, 4); } catch { }
        try { DwmSetWindowAttribute(handle, 35, ref caption, 4); } catch { }
        try { DwmSetWindowAttribute(handle, 36, ref text, 4); } catch { }
        try { DwmSetWindowAttribute(handle, 33, ref round, 4); } catch { }
        // Stay hidden until the window is fully drawn, so it doesn't flash white first.
        int c1 = 1;
        if (cloak) try { DwmSetWindowAttribute(handle, 13 /* DWMWA_CLOAK */, ref c1, 4); } catch { }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); DarkFrame(Handle, true); }

    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    public static void Uncloak(Control f)
    {
        f.Refresh();
        try { DwmFlush(); } catch { }
        int cloak = 0;
        try { DwmSetWindowAttribute(f.Handle, 13, ref cloak, 4); } catch { }
    }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Uncloak(this); }

    public ManageForm()
    {
        using (var g = CreateGraphics()) S = g.DpiX / 96f;
        Text = "Claude Tracker settings";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Ui.Bg; ForeColor = Ui.Text;
        Font = new Font("Segoe UI", 9.5f);
        fSmall = new Font("Segoe UI", 8f);
        fHeading = new Font("Segoe UI Semibold", 10.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;   // always above the panel, which is itself always on top
        KeyPreview = true;
        KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); } };
        FormClosing += (s, e) => SavePendingNames();
        ClientSize = new Size(P(620), P(700));
        // Keep the whole window on screen (Windows can place it so the bottom falls off).
        Shown += (s, e) =>
        {
            var wa = Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Max(wa.Left, Math.Min(Left, wa.Right - Width)), Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height)));
        };

        // The bottom strip stays put while the rest scrolls: add an account, and what just happened.
        footerBar = new System.Windows.Forms.Panel { Dock = DockStyle.Bottom, Height = P(58), BackColor = Ui.Bg };
        footerBar.Paint += (s, e) => { using (var pen = new Pen(Ui.Line)) e.Graphics.DrawLine(pen, 0, 0, footerBar.Width, 0); };
        addBtn = MakeButton("+ Add account", P(130));
        addBtn.Location = new Point(P(18), P(14));
        // Adding an account opens it straight away on Claude's sign-in screen.
        addBtn.Click += (s, e) =>
        {
            AllowSetForegroundWindow(-1);
            if (Accounts.Load().removedAccounts.Contains(1))
            {
                var r = DarkAsk.Show(this, "Add which account?",
                    "Account 1, the normal Claude app, was removed from the widget. Bring it back, or add a new account?",
                    "Bring back account 1", "Add a new account", "Cancel");
                if (r == 0) { Run("Bringing back account 1…", () => Accounts.ShortcutName(Accounts.RestoreFirst()) + " is back on the widget."); return; }
                if (r != 1) return;
            }
            Run("Adding an account…", () =>
            {
                var a = Accounts.AddNew();
                var exe = Accounts.LauncherPath(a.n);
                if (exe != null) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
                return Accounts.ShortcutName(a) + " added and opening: sign in to the new account there.";
            });
        };
        status = new Label { ForeColor = Ui.Dim, AutoSize = false, Location = new Point(P(162), P(9)), Size = new Size(P(440), P(40)), TextAlign = ContentAlignment.MiddleLeft };
        footerBar.Controls.AddRange(new Control[] { addBtn, status });

        body = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Ui.Bg };
        body.HandleCreated += (s, e) => { try { SetWindowTheme(body.Handle, "DarkMode_Explorer", null); } catch { } };   // dark scroll bar

        var title = new Label { Text = "Your Claude accounts", Font = new Font("Segoe UI Semibold", 12f), AutoSize = true, Location = new Point(P(18), P(16)) };
        var hint = new Label
        {
            Text = "Each account has its own shortcut and stays signed in by itself. Changes save as you make them.\n" +
                   "Account 1 is the normal Claude app: open it from its own shortcut to keep its taskbar icon.",
            ForeColor = Ui.Dim, Location = new Point(P(18), P(46)), AutoSize = true, MaximumSize = new Size(P(572), 0)
        };
        list = new FlowLayoutPanel
        {
            Location = new Point(P(12), P(100)), Size = new Size(P(584), P(70)),
            FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Ui.Bg
        };
        list.Top = hint.Top + hint.PreferredHeight + P(14);
        settingsBox = new System.Windows.Forms.Panel { Location = new Point(P(12), P(200)), Width = P(584), BackColor = Ui.Bg };
        BuildSettings();
        body.Controls.AddRange(new Control[] { title, hint, list, settingsBox });
        body.AutoScrollMargin = new Size(0, P(18));

        Controls.Add(body);
        Controls.Add(footerBar);
        Reload();
    }

    int P(float v) { return (int)Math.Round(v * S); }

    // ---- the settings below the accounts, in three headed groups, one aligned column of choices
    const int ColX = 248, ColW = 330;
    int sy;   // where the next settings row goes in settingsBox

    void Heading(string text)
    {
        if (sy > 0) sy += P(8);
        var h = new Label { Text = text, Font = fHeading, ForeColor = Ui.Text, AutoSize = true, Location = new Point(P(6), sy) };
        var rule = new System.Windows.Forms.Panel { BackColor = Ui.Line, Location = new Point(P(6), sy + P(24)), Size = new Size(P(572), 1) };
        settingsBox.Controls.AddRange(new Control[] { h, rule });
        sy += P(32);
    }

    // Tooltips don't wrap by themselves: break long text into lines of about this many characters.
    static string Wrap(string text, int width)
    {
        var sb = new System.Text.StringBuilder(); int col = 0;
        foreach (var word in text.Split(' '))
        {
            if (col > 0 && col + 1 + word.Length > width) { sb.AppendLine(); col = 0; }
            else if (col > 0) { sb.Append(' '); col++; }
            sb.Append(word); col += word.Length;
        }
        return sb.ToString();
    }

    Label Setting(string label, string help, params Control[] choices)
    {
        var l = new Label { Text = label, ForeColor = Ui.Text, AutoSize = true, Location = new Point(P(6), sy + P(5)) };
        settingsBox.Controls.Add(l);
        foreach (var c in choices) { c.Top = sy; settingsBox.Controls.Add(c); }
        // One compact row per setting; the explanation shows when you hover the setting's name or its choice.
        if (help != null)
        {
            help = Wrap(help, 72);
            tip.SetToolTip(l, help);
            foreach (var c in choices) tip.SetToolTip(c, help);
            l.Cursor = Cursors.Help;
        }
        sy += P(36);
        return l;
    }

    void BuildSettings()
    {
        var s0 = Accounts.Load();
        sy = 0;

        Heading("Panel");
        var modeNames = new[] { "Small bar, opens on hover", "Stays open" };
        var inClaude = MakeChoice(modeNames, s0.panelInClaude == "open" ? 1 : 0, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.panelInClaude = idx == 1 ? "open" : "hover"; st.panelInClaudeShrunk = false; Accounts.Save(st);
        });
        Setting("While a Claude window is in front", "The small bar sits on the taskbar and opens the panel when the mouse is over it. \"Stays open\" keeps the panel up; its – button shrinks it back to the bar.", inClaude);
        var outside = MakeChoice(modeNames, s0.panelElsewhere == "open" ? 1 : 0, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.panelElsewhere = idx == 1 ? "open" : "hover"; st.panelElsewhereShrunk = false; Accounts.Save(st);
        });
        Setting("While anything else is in front", "The same choice for when any other app is in front.", outside);
        var launch = MakeChoice(new[] { "Keep the bar showing", "Hide the bar" }, s0.hideOverGames ? 1 : 0, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.hideOverGames = idx == 1; Accounts.Save(st);
        });
        Setting("Over full-screen apps", "While a game or video fills the screen, the bar either stays still or steps aside until you leave it.", launch);
        int pick = 0;
        for (int i = 0; i < HideChoices.Length; i++) if (HideChoices[i].Key <= s0.hideAfterMinutes) pick = i;
        var hide = MakeChoice(HideChoices.Select(c => c.Value).ToArray(), pick, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.hideAfterMinutes = HideChoices[idx].Key; Accounts.Save(st);
        });
        Setting("Stop showing a waiting chat after", "Pinned chats always stay.", hide);

        Heading("Limits and hand-offs");
        // Declared first so the hand-off choice can grey out the skip choices when it is off.
        var pctNames = CapChoices.Select(c => c >= 100 ? "100%" : c + "%").ToArray();
        int half = (P(ColW) - P(28)) / 2;
        var capWeek = MakeChoice(pctNames.Select(x => x + " weekly").ToArray(), CapIndex(s0.handoffMaxWeekly), half, idx =>
        {
            var st = Accounts.Load(); st.handoffMaxWeekly = CapChoices[idx]; Accounts.Save(st);
        });
        var capFive = MakeChoice(pctNames.Select(x => x + " 5-hour").ToArray(), CapIndex(s0.handoffMaxFive), half, idx =>
        {
            var st = Accounts.Load(); st.handoffMaxFive = CapChoices[idx]; Accounts.Save(st);
        });
        var orLabel = new Label { Text = "or", ForeColor = Ui.Dim, AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Size = new Size(P(28), P(28)) };
        Label capLabel = null;
        Action<int> skipEnabled = idx =>
        {
            bool on = idx != 0;
            capWeek.Enabled = capFive.Enabled = on;
            if (capLabel != null) capLabel.ForeColor = on ? Ui.Text : DarkButton.DisabledText;
        };
        var mode = s0.autoHandoff ?? "ask";
        var auto = MakeChoice(AutoNames, Math.Max(0, Array.IndexOf(AutoModes, mode)), P(ColW), idx =>
        {
            var st = Accounts.Load(); st.autoHandoff = AutoModes[idx]; Accounts.Save(st);
            skipEnabled(idx);
        });
        Setting("When a chat hits its limit", "As soon as a chat saves its hand-off note near the 5-hour limit (or runs into the limit without one), it moves to the suggested account: one with room left in its 5 hours whose weekly allowance is most likely to go unused. Close calls go to the one that resets sooner.", auto);
        capWeek.Left = P(ColX); orLabel.Left = P(ColX) + half; capFive.Left = P(ColX) + half + P(28);
        capLabel = Setting("Skip an account once it has used", "An account past either amount isn't suggested.", capWeek, orLabel, capFive);
        skipEnabled(Math.Max(0, Array.IndexOf(AutoModes, mode)));
        int notePick = !s0.handoffNote ? 0 : Math.Max(1, Array.IndexOf(NotePercents, s0.handoffNotePercent) + 1);
        if (s0.handoffNote && Array.IndexOf(NotePercents, s0.handoffNotePercent) < 0) notePick = 2;
        var note = MakeChoice(new[] { "Keep going" }.Concat(NotePercents.Select(v => "At " + v + "%, write a hand-off note and stop")).ToArray(), notePick, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.handoffNote = idx > 0; if (idx > 0) st.handoffNotePercent = NotePercents[idx - 1]; Accounts.Save(st);
        });
        Setting("Near a chat's 5-hour limit", "Claude finishes the step it's on, writes a short note on where things stand, and stops, so moving the chat to another account loses nothing. It asks once per chat in each 5 hours; if you carry on, it lets you.", note);
        var quiet = MakeChoice(new[] { "Do nothing", "After 55 minutes, write a hand-off note" }, s0.noteBeforeForgotten ? 1 : 0, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.noteBeforeForgotten = idx == 1; Accounts.Save(st);
        });
        Setting("Before a quiet chat is forgotten", "Claude keeps a chat cheap to carry on for about an hour after its last message. Just before that, bigger open chats write their note while it still costs little (about 2% of a 5-hour limit).", quiet);

        Heading("5-hour clock");
        var clock = MakeChoice(new[] { "Off", "While I'm away from the PC", "Even while I'm using the PC" },
            !s0.keepClock ? 0 : s0.keepClockAnytime ? 2 : 1, P(ColW), idx =>
        {
            var st = Accounts.Load(); st.keepClock = idx > 0; st.keepClockAnytime = idx == 2; Accounts.Save(st);
        });
        Setting("Start each account's 5-hour clock", "When an account's 5 hours aren't counting down, a one-line chat starts them. \"Away\" waits for 2 minutes without mouse or keyboard; \"even while using\" pauses your mouse and keys for a moment. These chats don't show in the panel.", clock);

        settingsBox.Height = sy;
    }

    // A dark drop-down: shows the current choice, opens a small menu, and saves the pick straight away.
    ChoiceButton MakeChoice(string[] labels, int pick, int width, Action<int> save)
    {
        var b = new ChoiceButton(S) { Text = labels[pick], Width = width, Height = P(28), Left = P(ColX) };
        var menu = DarkMenuColors.NewMenu(Font);
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var item = new ToolStripMenuItem(labels[i]) { ForeColor = Ui.Text };
            item.Click += (s, e) =>
            {
                save(idx);
                b.Text = labels[idx];
                Say(Ui.Ok, "Saved.");
            };
            menu.Items.Add(item);
        }
        menu.MinimumSize = new Size(width, 0);
        b.Click += (s, e) => menu.Show(b, new Point(0, b.Height));
        return b;
    }

    void Say(Color c, string text) { status.ForeColor = c; status.Text = text; }

    Button MakeButton(string text, int width)
    {
        var b = new DarkButton { Text = text, Width = width, Height = P(30), FlatStyle = FlatStyle.Flat, BackColor = Ui.Card, ForeColor = Ui.Text, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderColor = Ui.Line; b.FlatAppearance.MouseOverBackColor = Ui.Hover;
        return b;
    }

    void Reload()
    {
        pendingNames.Clear();
        list.SuspendLayout();
        foreach (Control c in list.Controls) c.Dispose();
        list.Controls.Clear();
        foreach (var a in Accounts.All()) list.Controls.Add(MakeRow(a));
        list.ResumeLayout();
        FitAll();
    }

    // The account list is as tall as its rows; the settings sit under it; the window is as tall as all that,
    // but never taller than the screen (then the middle scrolls and the bottom strip stays in view).
    void FitAll()
    {
        int want = 0;
        foreach (Control c in list.Controls) want += c.Height + c.Margin.Vertical;
        int scroll = -body.AutoScrollPosition.Y;
        list.Height = Math.Max(want, P(10));
        settingsBox.Top = list.Bottom + P(14);
        int content = settingsBox.Bottom + scroll + P(18);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int chrome = Height - ClientSize.Height;
        int h = Math.Min(content + footerBar.Height, wa.Height - chrome - P(16));
        ClientSize = new Size(P(620), h);
    }

    // Long jobs (building a launcher) run off this window's thread.
    // A job asked for while another runs waits its turn (say a name saved by clicking an icon).
    readonly Queue<KeyValuePair<string, Func<string>>> queued = new Queue<KeyValuePair<string, Func<string>>>();
    void Run(string doing, Func<string> work)
    {
        if (busy) { queued.Enqueue(new KeyValuePair<string, Func<string>>(doing, work)); return; }
        busy = true; UseWaitCursor = true; Say(Ui.Dim, doing);
        body.Enabled = false; addBtn.Enabled = false;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string msg; bool ok = true;
            try { msg = work(); } catch (Exception e) { msg = e.Message; ok = false; }
            try
            {
                if (IsDisposed) return;
                BeginInvoke((Action)(() =>
                {
                    busy = false;
                    if (queued.Count > 0) { var next = queued.Dequeue(); Run(next.Key, next.Value); return; }
                    UseWaitCursor = false;
                    body.Enabled = true; addBtn.Enabled = true;
                    Say(ok ? Ui.Ok : Ui.Bad, msg);
                    Reload();
                }));
            }
            catch { }
        });
    }

    // A name typed and not yet saved when the window closes is saved now.
    void SavePendingNames()
    {
        var todo = pendingNames.Select(f => f()).Where(a => a != null).ToList();
        if (todo.Count == 0) return;
        UseWaitCursor = true;
        foreach (var a in todo) try { Accounts.Apply(a); } catch { }
    }

    Control MakeRow(AccountInfo saved)
    {
        var a = new AccountInfo { n = saved.n, name = saved.name, icon = saved.icon ?? "tint", color = saved.color, file = saved.file, appId = saved.appId };
        string savedName = a.name;
        var row = new System.Windows.Forms.Panel { Width = P(576), Height = P(64), BackColor = Ui.Card, Margin = new Padding(P(4), P(3), P(4), P(3)) };

        var pic = new PictureBox { Location = new Point(P(24), P(10)), Size = new Size(P(44), P(44)), SizeMode = PictureBoxSizeMode.Zoom };
        // The name box: a borderless text box in a dark frame that lights up while you type.
        var nameFrame = new System.Windows.Forms.Panel { Location = new Point(P(76), P(8)), Size = new Size(P(144), P(26)), BackColor = Ui.Bg };
        var name = new TextBox
        {
            Location = new Point(P(6), P(5)), Width = P(132), BackColor = Ui.Bg, ForeColor = Ui.Text, BorderStyle = BorderStyle.None,
            Text = string.IsNullOrWhiteSpace(a.name) ? "Account " + a.n : a.name
        };
        nameFrame.Controls.Add(name);
        nameFrame.Paint += (s, e) => { using (var pen = new Pen(name.Focused ? Ui.Accent : Ui.Line)) e.Graphics.DrawRectangle(pen, 0, 0, nameFrame.Width - 1, nameFrame.Height - 1); };
        nameFrame.Click += (s, e) => name.Focus();
        name.GotFocus += (s, e) => nameFrame.Invalidate();
        var num = new Label { Text = a.n == 1 ? "Account 1 · normal Claude app" : "Account " + a.n, ForeColor = Ui.Dim, Location = new Point(P(76), P(40)), AutoSize = true, Font = fSmall };
        // Icon style: four small previews of this account's icon, click one to pick it.
        var tiles = new List<IconTile>();
        for (int i = 0; i < Kinds.Length; i++)
        {
            var t = new IconTile { Kind = Kinds[i], Location = new Point(P(228) + i * P(36), P(4)), Size = new Size(P(32), P(28)), AccessibleName = KindNames[i] };
            tip.SetToolTip(t, KindNames[i]);
            tiles.Add(t);
        }
        var colour = MakeButton("Colour", P(80)); colour.Location = new Point(P(228), P(34)); colour.Height = P(24);
        var picture = MakeButton("Choose…", P(80)); picture.Location = new Point(P(312), P(34)); picture.Height = P(24);
        // Open this account by itself right after you sign in to Windows. Saved straight away.
        var startup = new CheckBox
        {
            Text = "Open when Windows starts", ForeColor = Ui.Dim, AutoSize = true, Location = new Point(P(410), P(9)),
            Font = fSmall, Checked = (Accounts.Load().autoLaunchAccounts ?? new List<int>()).Contains(a.n)
        };
        var remove = MakeButton("Remove", P(80)); remove.Location = new Point(P(412), P(34)); remove.Height = P(24);
        remove.ForeColor = Ui.Bad;
        startup.CheckedChanged += (s, e) =>
        {
            var st = Accounts.Load();
            if (st.autoLaunchAccounts == null) st.autoLaunchAccounts = new List<int>();
            st.autoLaunchAccounts.Remove(a.n);
            if (startup.Checked) st.autoLaunchAccounts.Add(a.n);
            Accounts.Save(st);
            Say(Ui.Ok, Accounts.ShortcutName(a) + (startup.Checked ? " will open when Windows starts." : " won't open by itself."));
        };

        // Order: arrows move this account up or down in the panel and in this list.
        var all = Accounts.All();
        int at = all.FindIndex(x => x.n == a.n);
        var up = MakeArrow("", at > 0, "Move up"); up.Location = new Point(P(2), P(8));
        var down = MakeArrow("", at >= 0 && at < all.Count - 1, "Move down"); down.Location = new Point(P(2), P(34));
        up.Click += (s, e) => Reorder(a, -1);
        down.Click += (s, e) => Reorder(a, 1);

        Action refresh = () =>
        {
            var old = pic.Image; pic.Image = Accounts.Render(a, P(44)); if (old != null) old.Dispose();
            colour.Enabled = a.icon == "tint" || a.icon == "number";
            var cc = Accounts.ParseColor(a.color, a.n);
            colour.BackColor = colour.Enabled ? cc : Ui.Card;
            // Dark text on light colours, white on dark ones, so the label stays readable.
            colour.ForeColor = (0.299 * cc.R + 0.587 * cc.G + 0.114 * cc.B) / 255 > 0.6 ? Color.FromArgb(20, 20, 19) : Color.White;
            picture.Enabled = a.icon == "file";
            foreach (var t in tiles)
            {
                var v = new AccountInfo { n = a.n, icon = t.Kind, color = a.color, file = a.file };
                t.SetImage(t.Kind == "file" && string.IsNullOrEmpty(a.file) ? null : Accounts.Render(v, P(22)));
                t.Selected = t.Kind == a.icon;
            }
        };
        // Any change to the icon saves at once (it rebuilds the shortcuts and taskbar icon).
        Action apply = () =>
        {
            refresh();
            var copy = new AccountInfo { n = a.n, name = a.name, icon = a.icon, color = a.color, file = a.file, appId = a.appId };
            savedName = a.name;
            Run("Saving " + Accounts.ShortcutName(copy) + "…", () => { Accounts.Apply(copy); return "Saved. Shortcuts and taskbar icon updated."; });
        };

        name.TextChanged += (s, e) => { a.name = name.Text.Trim() == "Account " + a.n || name.Text.Trim() == "" ? null : name.Text.Trim(); };
        Action commitName = () => { nameFrame.Invalidate(); if (a.name != savedName) apply(); };
        name.Leave += (s, e) => commitName();
        name.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commitName(); } };
        pendingNames.Add(() => a.name != savedName ? a : null);
        foreach (var t in tiles)
        {
            var tt = t;
            tt.Click += (s, e) =>
            {
                if (tt.Kind == "file" && string.IsNullOrEmpty(a.file) && !PickPicture(a)) return;
                if (a.icon == tt.Kind) return;
                a.icon = tt.Kind;
                apply();
            };
        }
        colour.Click += (s, e) =>
        {
            using (var cd = new ColorDialog { Color = Accounts.ParseColor(a.color, a.n), FullOpen = true, CustomColors = Accounts.Palette.Select(h => { var c = ColorTranslator.FromHtml(h); return c.R | (c.G << 8) | (c.B << 16); }).ToArray() })
                if (cd.ShowDialog(this) == DialogResult.OK) { a.color = ColorTranslator.ToHtml(cd.Color); apply(); }
        };
        picture.Click += (s, e) => { if (PickPicture(a)) apply(); };
        remove.Click += (s, e) =>
        {
            if (a.n == 1)
            {
                var r1 = DarkAsk.Show(this, "Remove " + Accounts.ShortcutName(a) + "?",
                    "It leaves the panel, hand-offs and its shortcuts here. The normal Claude app itself stays installed and signed in, and isn't closed. You can bring it back with + Add account.",
                    "Remove", "Cancel");
                if (r1 != 0) return;
                Run("Removing…", () => { Accounts.Remove(a, false); return Accounts.ShortcutName(a) + " removed from the widget."; });
                return;
            }
            var r = DarkAsk.Show(this, "Remove " + Accounts.ShortcutName(a) + "?",
                "If it's open, it closes first. Removing and signing out also deletes its saved sign-in and settings. Keeping the sign-in means adding it back later finds it still signed in.",
                "Remove and sign out", "Remove, keep sign-in", "Cancel");
            if (r == 2 || r < 0) return;
            bool signOut = r == 0;
            Run("Removing…", () => { Accounts.Remove(a, signOut); return Accounts.ShortcutName(a) + " removed" + (signOut ? " and signed out." : "; its sign-in is kept."); });
        };

        row.Controls.AddRange(new Control[] { up, down, pic, nameFrame, num });
        row.Controls.AddRange(tiles.ToArray());
        row.Controls.AddRange(new Control[] { colour, picture, startup, remove });
        refresh();
        return row;
    }

    Button MakeArrow(string glyph, bool enabled, string label)
    {
        var b = new DarkButton
        {
            Text = glyph, Font = new Font("Segoe MDL2 Assets", 7.5f), Size = new Size(P(20), P(22)), FlatStyle = FlatStyle.Flat,
            BackColor = Ui.Card, ForeColor = Ui.Dim, Visible = enabled, Cursor = Cursors.Hand, AccessibleName = label,   // no arrow where it can't move
        };
        b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Ui.Hover;
        tip.SetToolTip(b, label);
        return b;
    }

    void Reorder(AccountInfo a, int step)
    {
        if (busy) { Say(Ui.Dim, "One moment, still saving…"); return; }
        Accounts.MoveInOrder(a.n, step);
        int scroll = -body.AutoScrollPosition.Y;
        Reload();
        try { body.AutoScrollPosition = new Point(0, scroll); } catch { }
        Say(Ui.Ok, "Order saved.");
    }

    bool PickPicture(AccountInfo a)
    {
        using (var fd = new OpenFileDialog { Title = "Choose a picture for this account", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico|All files|*.*" })
        {
            if (fd.ShowDialog(this) != DialogResult.OK) return false;
            // Keep a copy next to the account, so the icon survives the original being moved.
            try
            {
                var dir = Accounts.AccountDir(a.n);
                System.IO.Directory.CreateDirectory(dir);
                var copy = System.IO.Path.Combine(dir, "picture" + System.IO.Path.GetExtension(fd.FileName).ToLowerInvariant());
                if (!string.Equals(copy, fd.FileName, StringComparison.OrdinalIgnoreCase)) System.IO.File.Copy(fd.FileName, copy, true);
                a.file = copy;
            }
            catch { a.file = fd.FileName; }
            return true;
        }
    }
}

// A dark question box whose buttons say what they do. Returns the index of the button pressed, or -1.
class DarkAsk : Form
{
    int result = -1;
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ManageForm.DarkFrame(Handle, true); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); ManageForm.Uncloak(this); }

    DarkAsk(string title, string message, string[] buttons)
    {
        float S; using (var g = CreateGraphics()) S = g.DpiX / 96f;
        Func<float, int> P = v => (int)Math.Round(v * S);
        Text = title; BackColor = Ui.Bg; ForeColor = Ui.Text; Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; TopMost = true; KeyPreview = true;
        var head = new Label { Text = title, Font = new Font("Segoe UI Semibold", 11f), AutoSize = true, Location = new Point(P(20), P(18)) };
        var msg = new Label { Text = message, ForeColor = Ui.Dim, AutoSize = true, MaximumSize = new Size(P(420), 0), Location = new Point(P(20), P(50)) };
        Controls.AddRange(new Control[] { head, msg });
        int y = msg.Top + msg.PreferredHeight + P(22), x = P(460);
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            int idx = i;
            var b = new DarkButton { Text = buttons[i], FlatStyle = FlatStyle.Flat, BackColor = Ui.Card, ForeColor = i == 0 ? Ui.Bad : Ui.Text, Height = P(30), Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = Ui.Line; b.FlatAppearance.MouseOverBackColor = Ui.Hover;
            b.Width = TextRenderer.MeasureText(buttons[i], Font).Width + P(28);
            x -= b.Width; b.Location = new Point(x, y); x -= P(8);
            b.Click += (s, e) => { result = idx; Close(); };
            Controls.Add(b);
            if (i == buttons.Length - 1) { CancelButton = b; ActiveControl = b; }   // the safe choice is the default
        }
        ClientSize = new Size(P(480), y + P(30) + P(18));
    }

    public static int Show(IWin32Window owner, string title, string message, params string[] buttons)
    {
        using (var f = new DarkAsk(title, message, buttons)) { f.ShowDialog(owner); return f.result; }
    }
}

// A dark drop-down button: the choice on the left, a chevron on the right, same look in every row.
class ChoiceButton : Button
{
    readonly float S;
    bool hover;
    public ChoiceButton(float scale)
    {
        S = scale;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand; BackColor = Ui.Card; ForeColor = Ui.Text;
    }
    int P(float v) { return (int)Math.Round(v * S); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var b = new SolidBrush(hover && Enabled ? Ui.Hover : Ui.Card)) g.FillRectangle(b, ClientRectangle);
        using (var pen = new Pen(Focused && ShowFocusCues ? Ui.Accent : Ui.Line)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        var ink = Enabled ? Ui.Text : DarkButton.DisabledText;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(P(10), 0, Width - P(36), Height), ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        using (var f = new Font("Segoe MDL2 Assets", 7.5f))
            TextRenderer.DrawText(g, "", f, new Rectangle(Width - P(28), 0, P(20), Height), Enabled ? Ui.Dim : DarkButton.DisabledText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

// A flat dark button whose greyed-out text stays readable. Windows draws a disabled button's text in
// its own near-black grey, which disappears on the dark background, so that case is drawn here.
class DarkButton : Button
{
    public static readonly Color DisabledText = Color.FromArgb(128, 125, 117);
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Enabled) { base.OnPaint(e); return; }
        var g = e.Graphics;
        using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
        if (FlatAppearance.BorderSize > 0)
            using (var pen = new Pen(FlatAppearance.BorderColor.IsEmpty ? Ui.Line : FlatAppearance.BorderColor))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, DisabledText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

// One clickable icon preview: highlighted when it's the chosen style. Reachable with Tab; Space or Enter picks it.
class IconTile : Control
{
    public string Kind;
    Image img;
    bool selected, hover;
    public bool Selected { get { return selected; } set { if (selected != value) { selected = value; Invalidate(); } } }

    public IconTile()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.RadioButton;
        Cursor = Cursors.Hand;
        BackColor = Ui.Card;
    }
    public void SetImage(Image i) { var old = img; img = i; if (old != null) old.Dispose(); Invalidate(); }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); }
        base.OnKeyDown(e);
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || base.IsInputKey(k); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var p = Accounts.Rounded(r, 6))
        {
            if (selected || hover) using (var b = new SolidBrush(selected ? Color.FromArgb(52, 51, 47) : Ui.Hover)) g.FillPath(b, p);
            bool ring = Focused && ShowFocusCues;
            using (var pen = new Pen(selected ? Ui.Accent : ring ? Ui.Text : (hover ? Color.FromArgb(70, 69, 64) : Ui.Line), selected || ring ? 1.8f : 1f)) g.DrawPath(pen, p);
        }
        int s = Math.Min(Width, Height) - 8;
        var dst = new Rectangle((Width - s) / 2, (Height - s) / 2, s, s);
        if (img != null) g.DrawImage(img, dst);
        else using (var f = new Font("Segoe MDL2 Assets", 10f))
            TextRenderer.DrawText(g, "", f, dst, Ui.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);   // picture glyph
    }
}

// Dark colours for the small drop-down menus (settings choices and the tray icon's menu).
class DarkMenuColors : ProfessionalColorTable
{
    public static ContextMenuStrip NewMenu(Font font)
    {
        return new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()), ShowImageMargin = false, BackColor = Ui.Card, ForeColor = Ui.Text, Font = font };
    }
    public override Color ToolStripDropDownBackground { get { return Ui.Card; } }
    public override Color MenuBorder { get { return Ui.Line; } }
    public override Color MenuItemBorder { get { return Ui.Hover; } }
    public override Color MenuItemSelected { get { return Ui.Hover; } }
    public override Color ImageMarginGradientBegin { get { return Ui.Card; } }
    public override Color ImageMarginGradientMiddle { get { return Ui.Card; } }
    public override Color ImageMarginGradientEnd { get { return Ui.Card; } }
    public override Color SeparatorDark { get { return Ui.Line; } }
    public override Color SeparatorLight { get { return Ui.Card; } }
}
