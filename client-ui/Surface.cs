namespace Yuva;

internal static class Surface
{
    public static readonly Color Forest = Color.FromArgb(74, 107, 90);
    public static readonly Color Cream = Color.FromArgb(248, 244, 236);
    public static readonly Color Ink = Color.FromArgb(40, 47, 42);
    public static readonly Color Amber = Color.FromArgb(232, 163, 61);

    public static void Info(string message) => MessageBox.Show(message, "Yuva", MessageBoxButtons.OK,
        MessageBoxIcon.Information);

    public static Label Label(string text, float size = 11, bool bold = false) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(486, 0),
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(0, 0, 0, 10)
    };

    public static Button Button(string text, bool primary = false) => new()
    {
        Text = text,
        AutoSize = true,
        MinimumSize = new Size(110, 38),
        Padding = new Padding(10, 0, 10, 0),
        BackColor = primary ? Forest : Color.White,
        ForeColor = primary ? Color.White : Ink,
        FlatStyle = FlatStyle.Flat,
        Margin = new Padding(0, 0, 9, 9)
    };

    public static FlowLayoutPanel Column() => new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Padding = new Padding(28)
    };

    public static FlowLayoutPanel Row() => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        Margin = Padding.Empty
    };

    public static TextBox Field(int max, bool password = false) => new()
    {
        Width = 360,
        MaxLength = max,
        UseSystemPasswordChar = password,
        Margin = new Padding(0, 0, 0, 12)
    };

    public static void Style(Form form, string title, Size size)
    {
        form.Text = title;
        form.ClientSize = size;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Font = new Font("Segoe UI", 11);
        form.BackColor = Cream;
        form.ForeColor = Ink;
        form.MaximizeBox = false;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.AutoScaleMode = AutoScaleMode.Dpi;
    }

    public static bool CheckPassword(DeviceState state, string title, IWin32Window? owner = null)
    {
        using var dialog = new Form();
        Style(dialog, title, new Size(460, 203));
        dialog.TopMost = owner is Form { TopMost: true };
        var body = Column();
        var password = Field(128, true);
        var feedback = Label("");
        var check = Button("Onayla", true);
        check.Click += (_, _) =>
        {
            if (state.Allows(password.Text))
            {
                dialog.DialogResult = DialogResult.OK;
                return;
            }
            feedback.Text = "Parola uyuşmadı. Tekrar deneyebilirsin.";
            password.SelectAll();
            password.Focus();
        };
        dialog.AcceptButton = check;
        body.Controls.AddRange([Label("Yerel ebeveyn parolası", 14, true), password, check, feedback]);
        dialog.Controls.Add(body);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}

internal sealed class InstallerWindow : Form
{
    private readonly TextBox name = Surface.Field(80);
    private readonly TextBox password = Surface.Field(128, true);
    private readonly TextBox confirmation = Surface.Field(128, true);
    private readonly CheckBox startup = new() { AutoSize = true, Checked = true, Text = "Windows oturumu açıldığında Yuva’yı başlat" };
    private readonly CheckBox siteFilter = new() { AutoSize = true, Text = "Site filtresinin panelden yönetilmesine izin ver" };
    private readonly CheckBox screenshot = new() { AutoSize = true, Text = "İstek üzerine tek ekran karesine izin ver" };
    private readonly CheckBox history = new() { AutoSize = true, Text = "İstek üzerine yakın tarayıcı geçmişine izin ver" };
    private string? allowedFolder;

    public InstallerWindow()
    {
        Surface.Style(this, "Yuva kurulumu", new Size(560, 655));
        var body = Surface.Column();
        var feedback = Surface.Label("");
        var install = Surface.Button("Onayla ve kur", true);
        var cancel = Surface.Button("Vazgeç");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = install;
        CancelButton = cancel;
        var buttons = Surface.Row();
        buttons.Controls.AddRange([install, cancel]);
        name.Text = Environment.MachineName;
        name.AccessibleName = "Cihaz adı";
        password.AccessibleName = "Yerel ebeveyn parolası";
        confirmation.AccessibleName = "Parola tekrarı";
        var folderStatus = Surface.Label("Paylaşılan klasör yok.");
        var folderActions = Surface.Row();
        var documents = Surface.Button("Belgeler’e izin ver");
        var chooseFolder = Surface.Button("Özel klasör seç");
        var clearFolder = Surface.Button("İzni kaldır");
        clearFolder.Enabled = false;
        folderActions.Controls.AddRange([documents, chooseFolder, clearFolder]);
        void SelectFolder(string path)
        {
            try
            {
                allowedFolder = ScopedFileBrowser.ApproveRoot(path);
                folderStatus.Text = $"Paylaşılan klasör: {allowedFolder}";
                clearFolder.Enabled = true;
                feedback.Text = "";
            }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
            {
                feedback.Text = ex.Message;
            }
        }
        var documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        documents.Enabled = Directory.Exists(documentsPath);
        documents.Click += (_, _) => SelectFolder(documentsPath);
        chooseFolder.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            {
                Description = "Ebeveynin gezebileceği klasörü seç. Alt klasörler ve metin önizlemeleri izin kapsamına girer.",
                ShowNewFolderButton = false
            };
            if (picker.ShowDialog(this) == DialogResult.OK)
                SelectFolder(picker.SelectedPath);
        };
        clearFolder.Click += (_, _) =>
        {
            allowedFolder = null;
            folderStatus.Text = "Paylaşılan klasör yok.";
            clearFolder.Enabled = false;
            feedback.Text = "";
        };
        body.Controls.AddRange([
            Surface.Label("Yuva", 29, true),
            Surface.Label("Yuva Ebeveyn Kontrol uygulaması bu bilgisayara kurulacak, onaylıyor musunuz?", 14, true),
            Surface.Label("Yuva bu Windows hesabına kurulur ve bildirim alanında görünür. Yerel ebeveyn parolasıyla durdurabilir veya kaldırabilirsin."),
            Surface.Label("Cihaz adı"), name,
            Surface.Label("Yerel ebeveyn parolası (en az 8 karakter)"), password,
            Surface.Label("Parolayı tekrar gir"), confirmation,
            startup,
            Surface.Label("İsteğe bağlı izinler", 14, true),
            siteFilter, screenshot, history,
            Surface.Label("Dosya yöneticisi", 12, true), folderStatus, folderActions,
            feedback, buttons
        ]);
        Controls.Add(body);
        install.Click += (_, _) =>
        {
            if (name.Text.Trim().Length == 0 || password.Text.Length < 8 || password.Text != confirmation.Text)
            {
                feedback.Text = "Cihaz adını ve eşleşen iki parolayı kontrol et.";
                return;
            }
            DialogResult = DialogResult.OK;
        };
    }

    public DeviceState CreateState()
    {
        var state = new DeviceState
        {
            Name = name.Text.Trim(), StartWithWindows = startup.Checked,
            SiteFilterApproved = siteFilter.Checked, AllowScreenshot = screenshot.Checked, AllowHistory = history.Checked,
            AllowedFolder = allowedFolder
        };
        state.SetPassword(password.Text);
        return state;
    }
}
