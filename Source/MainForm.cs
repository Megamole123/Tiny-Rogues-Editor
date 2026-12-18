using System.Diagnostics;
using System.Drawing;

namespace TinyRoguesEditor;

public class MainForm : Form
{
    readonly string gameFolder;
    GameData? data;

    readonly ListBox categoryList = new();
    readonly TextBox searchBox = new();
    readonly ListBox itemList = new();
    readonly Label categoryHelp = new();
    readonly Label titleLabel = new();
    readonly Label hintLabel = new();
    readonly DataGridView grid = new();
    readonly Button saveButton = new();
    readonly Button undoButton = new();
    readonly Button restoreButton = new();
    readonly Label statusLabel = new();

    public (string png, string category, string item)? SnapshotOnLoad;
    List<Row> currentRows = new();
    Entry? currentEntry;
    bool fillingGrid;

    // ---------- light / dark colors
    bool darkMode;
    readonly CheckBox darkModeBox = new();
    readonly PictureBox bulbIcon = new();
    TableLayoutPanel leftPanel = null!;
    Color RowBack => darkMode ? Color.FromArgb(37, 37, 38) : Color.White;
    Color RowFore => darkMode ? Color.FromArgb(230, 230, 230) : Color.Black;
    Color HeaderColor => darkMode ? Color.FromArgb(55, 60, 78) : Color.FromArgb(225, 230, 240);
    Color ChangedColor => darkMode ? Color.FromArgb(105, 85, 20) : Color.FromArgb(255, 243, 160);
    Color ChangedSelection => darkMode ? Color.FromArgb(140, 115, 30) : Color.FromArgb(240, 220, 110);
    Color Selection => darkMode ? Color.FromArgb(50, 75, 120) : Color.FromArgb(200, 220, 255);
    Color NoteFore => darkMode ? Color.FromArgb(160, 160, 160) : Color.DimGray;

    static string DarkModeSettingFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyRoguesEditor", "darkmode.txt");
    static string PictureSettingFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyRoguesEditor", "background.txt");

    // Background picture on/off.
    readonly CheckBox pictureBox = new();
    bool showPicture = false;
    bool ShowPicture => showPicture && backgroundSource != null;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public MainForm(string gameFolder)
    {
        this.gameFolder = gameFolder;
        Text = "Tiny Rogues Editor";
        Width = 1300; Height = 850;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f);

        // ---------- left side: categories and items
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 300));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        left.Controls.Add(StepLabel("1.  Pick a category"));
        categoryList.Dock = DockStyle.Fill;
        categoryList.IntegralHeight = false;
        categoryList.Font = new Font("Segoe UI", 11f);
        categoryList.SelectedIndexChanged += (_, _) => ShowCategory();
        left.Controls.Add(categoryList);

        left.Controls.Add(StepLabel("2.  Pick something to edit"));
        categoryHelp.AutoSize = true;
        categoryHelp.UseMnemonic = false;
        categoryHelp.MaximumSize = new Size(330, 0);
        categoryHelp.ForeColor = Color.DimGray;
        categoryHelp.Margin = new Padding(3, 0, 3, 6);
        left.Controls.Add(categoryHelp);

        searchBox.Dock = DockStyle.Fill;
        searchBox.PlaceholderText = "Type here to search...";
        searchBox.TextChanged += (_, _) => FillItems();
        left.Controls.Add(searchBox);

        itemList.Dock = DockStyle.Fill;
        itemList.IntegralHeight = false;
        itemList.SelectedIndexChanged += (_, _) => ShowEntry(itemList.SelectedItem as Entry);
        left.Controls.Add(itemList);

        // ---------- right side: the values
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        titleLabel.AutoSize = true;
        titleLabel.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
        titleLabel.Text = "3.  Change values";
        right.Controls.Add(titleLabel);

        hintLabel.AutoSize = true;
        hintLabel.MaximumSize = new Size(900, 0);
        hintLabel.ForeColor = Color.DimGray;
        hintLabel.Text = "Click a value to change it. Changed values turn yellow. Nothing touches the game until you press \"Save Changes to Game\".";
        hintLabel.Margin = new Padding(3, 0, 3, 8);
        right.Controls.Add(hintLabel);

        SetupGrid();
        right.Controls.Add(grid);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        split.Controls.Add(left, 0, 0);
        split.Controls.Add(right, 1, 0);

        // ---------- bottom bar
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, Padding = new Padding(8), FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        StyleButton(saveButton, "Save Changes to Game", Color.FromArgb(46, 125, 50), Color.White);
        saveButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        saveButton.Width = 230;
        saveButton.Click += (_, _) => Save();
        StyleButton(undoButton, "Undo Unsaved Changes", SystemColors.Control, Color.Black);
        undoButton.Click += (_, _) => UndoAll();
        StyleButton(restoreButton, "Restore Original Game Files", SystemColors.Control, Color.Black);
        restoreButton.Width = 240;
        restoreButton.Click += (_, _) => Restore();
        statusLabel.AutoSize = true;
        statusLabel.Margin = new Padding(16, 12, 3, 3);
        darkModeBox.Text = "Dark mode";
        darkModeBox.AutoSize = true;
        darkModeBox.Margin = new Padding(2, 13, 3, 3);
        bulbIcon.Size = new Size(22, 24);
        bulbIcon.Margin = new Padding(16, 11, 0, 3);
        bulbIcon.BackColor = Color.Transparent;
        bulbIcon.Cursor = Cursors.Hand;
        bulbIcon.Click += (_, _) => darkModeBox.Checked = !darkModeBox.Checked;
        darkModeBox.CheckedChanged += (_, _) => { darkMode = darkModeBox.Checked; SaveSetting(DarkModeSettingFile, darkMode); ApplyTheme(); };
        pictureBox.Text = "Background picture";
        pictureBox.AutoSize = true;
        pictureBox.Margin = new Padding(8, 13, 3, 3);
        pictureBox.CheckedChanged += (_, _) => { showPicture = pictureBox.Checked; SaveSetting(PictureSettingFile, showPicture); ApplyTheme(); };
        bottom.Controls.AddRange(new Control[] { saveButton, undoButton, restoreButton, bulbIcon, darkModeBox, pictureBox, statusLabel });

        Controls.Add(split);
        Controls.Add(bottom);

        // ---------- background picture
        LoadBackground();
        if (backgroundSource != null)
        {
            // See-through panels so the picture (or the plain window color) shows behind them.
            foreach (var c in new Control[] { split, left, right, bottom, titleLabel, hintLabel, categoryHelp, statusLabel, darkModeBox, pictureBox, bulbIcon })
                c.BackColor = Color.Transparent;
            foreach (Control c in left.Controls)
                if (c is Label) c.BackColor = Color.Transparent;
        }
        else
        {
            pictureBox.Visible = false; // no background.png next to the program
        }

        leftPanel = left;
        // Defaults: dark mode on, background picture off.
        darkMode = ReadSetting(DarkModeSettingFile, true);
        showPicture = ReadSetting(PictureSettingFile, false);
        darkModeBox.Checked = darkMode;
        pictureBox.Checked = showPicture;
        ApplyTheme();

        Shown += (_, _) => { _ = LoadAsync(); };
        FormClosing += OnClosing;
        SetBusy(true, "Loading...");
    }

    /// <summary>Draws the little lightbulb next to "Dark mode": lit in light mode, switched off in dark mode.</summary>
    static Bitmap DrawBulb(bool lit)
    {
        var bmp = new Bitmap(22, 24);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var glass = lit ? Color.FromArgb(250, 250, 252) : Color.FromArgb(125, 125, 135);
        var outline = lit ? Color.FromArgb(120, 120, 128) : Color.FromArgb(80, 80, 88);

        if (lit)
        {
            // Soft white/grey glow around the bulb.
            using var outer = new SolidBrush(Color.FromArgb(60, 190, 190, 198));
            g.FillEllipse(outer, 0, 0, 22, 19);
            using var inner = new SolidBrush(Color.FromArgb(110, 235, 235, 240));
            g.FillEllipse(inner, 2, 0.5f, 18, 16.5f);
        }
        using (var b = new SolidBrush(glass))
        using (var p = new Pen(outline, 1f))
        {
            // Round glass top and the narrowing neck.
            g.FillEllipse(b, 4, 2, 14, 13);
            g.DrawEllipse(p, 4, 2, 14, 13);
            var neck = new PointF[] { new(7, 12), new(15, 12), new(13.5f, 16), new(8.5f, 16) };
            g.FillPolygon(b, neck);
            g.DrawLine(p, 7.3f, 12.6f, 8.5f, 16);
            g.DrawLine(p, 14.7f, 12.6f, 13.5f, 16);
        }
        // Shine on the glass.
        using (var shine = new SolidBrush(Color.FromArgb(lit ? 200 : 90, 255, 255, 255)))
            g.FillEllipse(shine, 7, 4.5f, 3.5f, 4.5f);
        // Screw base.
        using (var metal = new SolidBrush(Color.FromArgb(185, 185, 190)))
        using (var groove = new Pen(Color.FromArgb(105, 105, 110), 1f))
        {
            g.FillRectangle(metal, 8, 16, 6, 5);
            g.DrawLine(groove, 8, 17.7f, 14, 17.7f);
            g.DrawLine(groove, 8, 19.4f, 14, 19.4f);
            g.FillEllipse(metal, 9.5f, 20, 3, 2.5f);
        }
        return bmp;
    }

    static bool ReadSetting(string file, bool fallback)
    {
        try { if (File.Exists(file)) return File.ReadAllText(file).Trim() == "1"; } catch { }
        return fallback;
    }

    static void SaveSetting(string file, bool on)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, on ? "1" : "0");
        }
        catch { }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBar();
    }

    void ApplyTitleBar()
    {
        if (!IsHandleCreated) return;
        try
        {
            int on = darkMode ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); // dark title bar (Windows 10/11)
        }
        catch { }
    }

    /// <summary>Switches every part of the window between light and dark colors.</summary>
    void ApplyTheme()
    {
        var box = darkMode ? Color.FromArgb(37, 37, 38) : SystemColors.Window;
        var boxText = darkMode ? Color.FromArgb(230, 230, 230) : SystemColors.WindowText;
        foreach (Control c in new Control[] { categoryList, itemList, searchBox })
        {
            c.BackColor = box;
            c.ForeColor = boxText;
        }

        var buttonBack = darkMode ? Color.FromArgb(60, 60, 64) : SystemColors.Control;
        var buttonText = darkMode ? Color.White : Color.Black;
        foreach (var b in new[] { undoButton, restoreButton })
        {
            b.BackColor = buttonBack;
            b.ForeColor = buttonText;
            b.FlatAppearance.BorderColor = darkMode ? Color.FromArgb(100, 100, 100) : Color.Gray;
        }

        grid.BackgroundColor = darkMode ? Color.FromArgb(30, 30, 30) : Color.White;
        grid.GridColor = darkMode ? Color.FromArgb(70, 70, 70) : SystemColors.ControlDark;
        grid.DefaultCellStyle.BackColor = RowBack;
        grid.DefaultCellStyle.ForeColor = RowFore;
        grid.DefaultCellStyle.SelectionBackColor = Selection;
        grid.DefaultCellStyle.SelectionForeColor = RowFore;
        grid.ColumnHeadersDefaultCellStyle.BackColor = darkMode ? Color.FromArgb(45, 45, 48) : SystemColors.Control;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = RowFore;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = grid.ColumnHeadersDefaultCellStyle.BackColor;
        grid.Columns[2].DefaultCellStyle.ForeColor = NoteFore;

        // The window itself. On the (darkened) picture the text is always light.
        BackColor = darkMode ? Color.FromArgb(30, 30, 30) : SystemColors.Control;
        bool lightText = darkMode || ShowPicture;
        var text = lightText ? Color.White : SystemColors.ControlText;
        var soft = ShowPicture ? Color.Gainsboro : darkMode ? Color.FromArgb(170, 170, 170) : Color.DimGray;
        foreach (Control c in leftPanel.Controls)
            if (c is Label) c.ForeColor = text;
        titleLabel.ForeColor = text;
        darkModeBox.ForeColor = pictureBox.ForeColor = text;
        var oldBulb = bulbIcon.Image;
        bulbIcon.Image = DrawBulb(lit: !darkMode);
        oldBulb?.Dispose();
        hintLabel.ForeColor = categoryHelp.ForeColor = soft;

        ApplyTitleBar();
        UpdateStatus();

        // Redraw the table in the new colors, keeping the scroll position.
        if (currentEntry != null && data != null)
        {
            int top = grid.FirstDisplayedScrollingRowIndex;
            ShowEntry(currentEntry);
            if (top >= 0 && top < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = top;
        }
        Invalidate(true);
    }

    // The picture behind the editor. Replace "background.png" next to the program to change it.
    Image? backgroundSource;
    Bitmap? backgroundScaled;

    void LoadBackground()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "background.png");
            if (!File.Exists(path)) return;
            // Load a copy so the file isn't kept locked.
            using (var fromFile = Image.FromFile(path)) backgroundSource = new Bitmap(fromFile);
            DoubleBuffered = true;
            Resize += (_, _) => { backgroundScaled?.Dispose(); backgroundScaled = null; Invalidate(true); };
        }
        catch { backgroundSource = null; }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (!ShowPicture) { base.OnPaintBackground(e); return; }
        var size = ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        if (backgroundScaled == null || backgroundScaled.Size != size)
        {
            backgroundScaled?.Dispose();
            backgroundScaled = new Bitmap(size.Width, size.Height);
            using var g = Graphics.FromImage(backgroundScaled);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            // Fill the whole window (like a wallpaper), cropping whatever sticks out.
            float scale = Math.Max((float)size.Width / backgroundSource.Width, (float)size.Height / backgroundSource.Height);
            float w = backgroundSource.Width * scale, h = backgroundSource.Height * scale;
            g.DrawImage(backgroundSource, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
            // Darken a little so the text on top stays readable.
            using var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            g.FillRectangle(shade, 0, 0, size.Width, size.Height);
        }
        e.Graphics.DrawImageUnscaled(backgroundScaled, 0, 0);
    }

    static Label StepLabel(string text) => new()
    {
        Text = text, AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(3, 6, 3, 4)
    };

    static void StyleButton(Button b, string text, Color back, Color fore)
    {
        b.Text = text; b.Height = 42; b.Width = 210; b.BackColor = back; b.ForeColor = fore;
        b.FlatStyle = FlatStyle.Flat; b.Margin = new Padding(4);
    }

    void SetupGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        grid.MultiSelect = false;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = 28;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        grid.EnableHeadersVisualStyles = false;

        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Setting", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 45, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Value", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 25, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Notes", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 30, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns[2].DefaultCellStyle.ForeColor = Color.DimGray;

        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell or DataGridViewComboBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValidating += OnCellValidating;
        grid.CellValueChanged += OnCellValueChanged;
        grid.DataError += (_, e) => { e.ThrowException = false; };
    }

    // ---------------------------------------------------------------- loading

    async Task LoadAsync()
    {
        try
        {
            data = new GameData(gameFolder);
            await Task.Run(() => data.Load(Progress));
            var state = SnapshotOnLoad == null ? await Task.Run(() => data.CheckGameFiles(Progress)) : GameFilesState.Unchanged;
            FillCategories();
            SetBusy(false, "Ready.");
            if (state == GameFilesState.Replaced) await OfferToReapply();
            if (SnapshotOnLoad is var (png, cat, item))
            {
                SnapshotOnLoad = null;
                for (int i = 0; i < categoryList.Items.Count; i++)
                    if (categoryList.Items[i] is Category c && c.Name == cat) categoryList.SelectedIndex = i;
                foreach (var it in itemList.Items)
                    if (it is Entry en && en.Display.StartsWith(item)) { itemList.SelectedItem = it; break; }
                Application.DoEvents();
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(png);
                Close();
            }
        }
        catch (Exception ex)
        {
            SetBusy(true, "Could not load the game data.");
            MessageBox.Show(this, "The editor could not read the game files:\n\n" + ex.Message +
                "\n\nIf the game was just updated, this editor may need to be rebuilt.", "Tiny Rogues Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>After a game update (or Steam "verify files"), offers to put the user's saved changes back.</summary>
    async Task OfferToReapply()
    {
        int n = data!.MyChanges.Changes.Count;
        var answer = MessageBox.Show(this,
            $"Tiny Rogues was updated (or Steam repaired its files), so your {n} saved change{(n == 1 ? "" : "s")} " +
            "are no longer in the game.\n\nPut them back now?\n\n" +
            "Yes  =  put my changes back\n" +
            "No  =  forget them and use the game as it is now\n" +
            "Cancel  =  not now, ask me next time",
            "Game was updated", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return;
        if (answer == DialogResult.No)
        {
            data.ForgetMyChanges("forgotten after update");
            MessageBox.Show(this, "OK. Your old list of changes was put aside (a copy was kept, just in case).", "Tiny Rogues Editor");
            return;
        }
        if (GameIsRunning())
        {
            MessageBox.Show(this, "Tiny Rogues is running. Please close the game, then open the editor again to put your changes back.", "Close the game first");
            return;
        }
        SetBusy(true, "Putting your changes back...");
        try
        {
            string report = await Task.Run(() => data.ReapplyMyChanges(Progress));
            AfterReload((categoryList.SelectedIndex, null));
            MessageBox.Show(this, report, "Changes put back", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not put your changes back: " + ex.Message + "\n\nYour list of changes is still kept; you'll be asked again next time.", "Tiny Rogues Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        SetBusy(false, "Ready.");
    }

    void Progress(string msg)
    {
        if (InvokeRequired) BeginInvoke(() => statusLabel.Text = msg);
        else { statusLabel.Text = msg; statusLabel.Refresh(); }
    }

    void SetBusy(bool busy, string status)
    {
        UseWaitCursor = busy;
        categoryList.Enabled = itemList.Enabled = searchBox.Enabled = grid.Enabled = !busy;
        saveButton.Enabled = undoButton.Enabled = restoreButton.Enabled = !busy;
        statusLabel.Text = status;
        if (!busy) UpdateStatus();
    }

    void FillCategories()
    {
        int sel = Math.Max(0, categoryList.SelectedIndex);
        categoryList.Items.Clear();
        foreach (var c in data!.Categories) categoryList.Items.Add(c);
        if (categoryList.Items.Count > 0) categoryList.SelectedIndex = Math.Min(sel, categoryList.Items.Count - 1);
    }

    void ShowCategory()
    {
        if (categoryList.SelectedItem is not Category c) return;
        categoryHelp.Text = c.Help;
        FillItems();
    }

    void FillItems()
    {
        if (categoryList.SelectedItem is not Category c) return;
        string q = searchBox.Text.Trim();
        itemList.BeginUpdate();
        itemList.Items.Clear();
        foreach (var e in c.Entries)
            if (q.Length == 0 || e.Display.Contains(q, StringComparison.OrdinalIgnoreCase))
                itemList.Items.Add(e);
        itemList.EndUpdate();
    }

    // ---------------------------------------------------------------- the value table

    void ShowEntry(Entry? e)
    {
        if (e == null || data == null) return;
        grid.EndEdit();
        currentEntry = e;
        titleLabel.Text = e.Display;
        try { currentRows = data.BuildRows(e); }
        catch (Exception ex)
        {
            currentRows = new();
            MessageBox.Show(this, "Could not show this item: " + ex.Message, "Tiny Rogues Editor");
        }

        fillingGrid = true;
        grid.SuspendLayout();
        grid.Rows.Clear();
        foreach (var row in currentRows)
        {
            int i = grid.Rows.Add();
            var gr = grid.Rows[i];
            gr.Tag = row;
            if (row.Kind == RowKind.Header)
            {
                gr.Cells[0].Value = row.Label;
                gr.ReadOnly = true;
                gr.DefaultCellStyle.BackColor = HeaderColor;
                gr.DefaultCellStyle.SelectionBackColor = HeaderColor;
                gr.DefaultCellStyle.ForeColor = RowFore;
                gr.DefaultCellStyle.SelectionForeColor = RowFore;
                gr.DefaultCellStyle.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
                continue;
            }
            gr.Cells[0].Value = row.Label;
            if (IsKeySetting(row)) gr.Cells[0].Style.Font = KeyFont;
            SetCellFromField(gr, row);
            PaintChanged(gr, row);
        }
        grid.ResumeLayout();
        fillingGrid = false;
    }

    static readonly Font KeyFont = new("Segoe UI", 10f, FontStyle.Bold);

    // The settings most people want to change are shown in bold.
    static readonly HashSet<string> KeyFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "health", "armor", "movementSpeed", "x", "y", "attackSpeed", "rarity", "weakness", "resistance",
        "maxHearts", "maxArmor", "maxMana", "maxEvades", "maxBlock", "maxRevives", "maxFlasks", "value",
        "healthPoints", "soulHearts", "staminaPoints", "manaPoints", "strength", "dexterity", "intelligence", "luck",
        "criticalHitChance", "criticalHitMultiplier", "manaRegen", "inherentArmor", "damageEffectiveness",
        "duration", "radius", "rotationSpeed", "repeats", "delay", "shotDelay", "speed", "damage", "cooldown",
        "strengthScaling", "dexterityScaling", "intelligenceScaling", "tickRate", "projectileSpeed",
        "manaCost", "manaRecoveryRate", "castTime", "skillName", "jumpPower",
        "masteryXpMultiplier", "paragonXpStep", "masteryLevelCount"
    };

    static bool IsKeySetting(Row row)
    {
        if (row.Kind == RowKind.Link) return true;
        string last = row.Path;
        int dot = last.LastIndexOf('.');
        if (dot >= 0) last = last[(dot + 1)..];
        if (last is "x" or "y")
            return row.Label.Contains("(min)") || row.Label.Contains("(max)");
        return KeyFields.Contains(last);
    }

    void SetCellFromField(DataGridViewRow gr, Row row)
    {
        var f = row.Field!;
        switch (row.Kind)
        {
            case RowKind.Bool:
                gr.Cells[1] = new DataGridViewCheckBoxCell();
                gr.Cells[1].Value = GameData.IntValue(f) != 0;
                break;
            case RowKind.Choice:
                var combo = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton };
                foreach (var (n, _) in row.Enum!.Values) combo.Items.Add(Pretty.Words(n));
                long v = GameData.IntValue(f);
                string cur = row.Enum.Values.Any(x => x.Value == v) ? Pretty.Words(row.Enum.NameOf(v)) : $"Unknown (#{v})";
                if (!combo.Items.Contains(cur)) combo.Items.Add(cur);
                gr.Cells[1] = combo;
                gr.Cells[1].Value = cur;
                break;
            case RowKind.Link:
                var links = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton };
                foreach (var (n, _) in row.Choices!) links.Items.Add(n);
                string curLink = row.ChoiceName(GameData.IntValue(f));
                if (!links.Items.Contains(curLink)) links.Items.Add(curLink);
                gr.Cells[1] = links;
                gr.Cells[1].Value = curLink;
                break;
            case RowKind.Flags:
                gr.Cells[1].Value = GameData.ValueText(f);
                break;
            default:
                gr.Cells[1].Value = GameData.ValueText(f);
                break;
        }
        UpdateNote(gr, row);
    }

    void UpdateNote(DataGridViewRow gr, Row row)
    {
        string note = row.Note;
        if (row.Kind == RowKind.Flags)
        {
            string names = row.Enum!.DescribeFlags(GameData.IntValue(row.Field!));
            note = "Combination (add numbers together)" + (names.Length > 0 ? " — now: " + names : "") +
                   ".  Options: " + string.Join(", ", row.Enum.Values.Where(x => x.Value != 0).Select(x => $"{x.Value} = {Pretty.Words(x.Name)}"));
        }
        string? orig = data!.OriginalText(row);
        if (orig != null) note = "Changed. Original value: " + DescribeOriginal(row, orig);
        gr.Cells[2].Value = note;
        gr.Cells[2].ToolTipText = note;
    }

    static string DescribeOriginal(Row row, string orig)
    {
        if (row.Kind == RowKind.Bool) return orig == "0" ? "No" : "Yes";
        if (row.Kind == RowKind.Choice && long.TryParse(orig, out var l)) return Pretty.Words(row.Enum!.NameOf(l));
        if (row.Kind == RowKind.Link && long.TryParse(orig, out var id)) return row.ChoiceName(id);
        return orig.Length == 0 ? "(empty)" : orig;
    }

    void PaintChanged(DataGridViewRow gr, Row row)
    {
        bool changed = data!.OriginalText(row) != null;
        gr.DefaultCellStyle.BackColor = changed ? ChangedColor : RowBack;
        gr.DefaultCellStyle.SelectionBackColor = changed ? ChangedSelection : Selection;
        gr.DefaultCellStyle.SelectionForeColor = RowFore;
    }

    void OnCellValidating(object? sender, DataGridViewCellValidatingEventArgs e)
    {
        if (fillingGrid || e.ColumnIndex != 1 || e.RowIndex < 0) return;
        if (grid.Rows[e.RowIndex].Tag is not Row row) return;
        if (row.Kind is RowKind.Number or RowKind.Decimal or RowKind.Flags)
        {
            string text = e.FormattedValue?.ToString() ?? "";
            if (!GameData.TryParseNumber(text, out double d))
            {
                MessageBox.Show(this, $"\"{text}\" is not a number. Please type a number like 10 or 2.5.", "Not a number", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
            else if (row.Kind != RowKind.Decimal && d != Math.Floor(d))
            {
                MessageBox.Show(this, "This setting only accepts whole numbers (no decimals).", "Whole numbers only", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        }
    }

    void OnCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (fillingGrid || e.ColumnIndex != 1 || e.RowIndex < 0 || data == null) return;
        var gr = grid.Rows[e.RowIndex];
        if (gr.Tag is not Row row || row.Field == null) return;

        string text;
        object? v = gr.Cells[1].Value;
        switch (row.Kind)
        {
            case RowKind.Bool:
                text = v is true ? "1" : "0";
                break;
            case RowKind.Choice:
                string picked = v?.ToString() ?? "";
                var match = row.Enum!.Values.FirstOrDefault(x => Pretty.Words(x.Name) == picked);
                if (match.Name == null) return; // "Unknown" item left as is
                text = match.Value.ToString();
                break;
            case RowKind.Link:
                string pickedLink = v?.ToString() ?? "";
                var link = row.Choices!.FirstOrDefault(x => x.Name == pickedLink);
                if (link.Name == null) return;
                text = link.Id.ToString();
                break;
            default:
                text = v?.ToString() ?? "";
                break;
        }

        string? err = data.SetValue(row, text);
        fillingGrid = true;
        if (err != null)
        {
            MessageBox.Show(this, err, "Can't use that value", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        // Show the value as it is now stored (for example 2.50 becomes 2.5).
        if (row.Kind is RowKind.Number or RowKind.Decimal or RowKind.Flags or RowKind.Text)
            gr.Cells[1].Value = GameData.ValueText(row.Field);
        UpdateNote(gr, row);
        PaintChanged(gr, row);
        fillingGrid = false;

        // The same value may appear twice on screen (for example a shared effect); refresh the others.
        foreach (DataGridViewRow other in grid.Rows)
        {
            if (other == gr || other.Tag is not Row r2 || r2.Field != row.Field) continue;
            fillingGrid = true;
            SetCellFromField(other, r2);
            PaintChanged(other, r2);
            fillingGrid = false;
        }
        UpdateStatus();

        // A different skill/ability was picked: redraw so its settings appear below.
        if ((row.Kind == RowKind.Link || row.RedrawAfterChange) && err == null)
        {
            var entry = currentEntry;
            BeginInvoke(() =>
            {
                int top = grid.FirstDisplayedScrollingRowIndex;
                ShowEntry(entry);
                if (top >= 0 && top < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = top;
            });
        }
    }

    void UpdateStatus()
    {
        if (data == null) return;
        int n = data.Changes.Count;
        statusLabel.Text = n == 0 ? "No unsaved changes." : $"{n} unsaved change{(n == 1 ? "" : "s")}. Press \"Save Changes to Game\" to apply.";
        bool dark = ShowPicture || darkMode;
        statusLabel.ForeColor = n == 0 ? (dark ? Color.Gainsboro : Color.DimGray) : (dark ? Color.Gold : Color.DarkOrange);
    }

    // ---------------------------------------------------------------- buttons

    bool GameIsRunning() => Process.GetProcessesByName("Tiny Rogues").Length > 0;

    async void Save()
    {
        if (data == null) return;
        grid.EndEdit();
        if (data.Changes.Count == 0) { MessageBox.Show(this, "You haven't changed anything yet.", "Nothing to save"); return; }
        if (GameIsRunning())
        {
            MessageBox.Show(this, "Tiny Rogues is running. Please close the game first, then press Save again.", "Close the game first", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var reselect = (categoryList.SelectedIndex, itemList.SelectedItem as Entry);
        SetBusy(true, "Saving...");
        try
        {
            string report = await Task.Run(() => data.Save(Progress));
            AfterReload(reselect);
            MessageBox.Show(this, report + "\n\nStart the game to try your changes.\n\nThe editor also remembers your changes, so after a game update it can put them back for you.\n\nA copy of the original files was kept, so \"Restore Original Game Files\" can undo everything.", "Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Saving failed: " + ex.Message + "\n\nIf the game files are damaged, use \"Restore Original Game Files\" or verify the game files in Steam.", "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            await LoadAsync();
        }
        SetBusy(false, "Ready.");
    }

    void UndoAll()
    {
        if (data == null || data.Changes.Count == 0) return;
        if (MessageBox.Show(this, $"Throw away your {data.Changes.Count} unsaved change(s)?", "Undo unsaved changes", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        data.DiscardChanges();
        ShowEntry(currentEntry);
        UpdateStatus();
    }

    async void Restore()
    {
        if (data == null) return;
        if (!data.HasBackup)
        {
            MessageBox.Show(this, "There is nothing to restore: the editor hasn't saved any changes to the game yet.\n\n(You can also use Steam: right-click Tiny Rogues > Properties > Installed Files > Verify integrity of game files.)", "Nothing to restore");
            return;
        }
        if (GameIsRunning())
        {
            MessageBox.Show(this, "Tiny Rogues is running. Please close the game first.", "Close the game first");
            return;
        }
        if (MessageBox.Show(this, "Put back the original game files? This removes ALL changes you have saved with this editor, and the editor stops remembering them (a copy of the list is kept, just in case).", "Restore original game files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var reselect = (categoryList.SelectedIndex, itemList.SelectedItem as Entry);
        SetBusy(true, "Restoring...");
        try
        {
            string report = await Task.Run(() => data.RestoreBackup(Progress));
            AfterReload(reselect);
            MessageBox.Show(this, report, "Restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Restoring failed: " + ex.Message, "Restore failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        SetBusy(false, "Ready.");
    }

    void AfterReload((int cat, Entry? entry) reselect)
    {
        FillCategories();
        if (reselect.cat >= 0 && reselect.cat < categoryList.Items.Count) categoryList.SelectedIndex = reselect.cat;
        FillItems();
        if (reselect.entry != null)
        {
            foreach (var item in itemList.Items)
                if (item is Entry e && e.Key == reselect.entry.Key) { itemList.SelectedItem = item; return; }
        }
        grid.Rows.Clear();
        titleLabel.Text = "3.  Change values";
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (data == null || data.Changes.Count == 0) return;
        var r = MessageBox.Show(this, $"You have {data.Changes.Count} unsaved change(s). Close anyway and lose them?", "Unsaved changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) e.Cancel = true;
    }
}
