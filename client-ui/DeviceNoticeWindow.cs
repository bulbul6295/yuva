namespace Yuva;

internal sealed class DeviceNoticeWindow : Form
{
    private readonly System.Windows.Forms.Timer? dismissTimer;
    private readonly TextBox text;
    public string Detail => text.Text;

    public DeviceNoticeWindow(string title, string detail, bool automatic)
    {
        Surface.Style(this, title, new Size(388, automatic ? 96 : 236));
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        MinimizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16, 10, 16, 8), ColumnCount = 1, RowCount = 2
        };
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        text = new TextBox
        {
            Text = detail, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = automatic ? ScrollBars.None : ScrollBars.Vertical,
            BackColor = BackColor, BorderStyle = BorderStyle.None, AccessibleName = title, Margin = Padding.Empty
        };
        var close = Surface.Button("Kapat");
        close.Anchor = AnchorStyles.Right;
        close.Margin = Padding.Empty;
        close.Click += (_, _) => Close();
        body.Controls.Add(text, 0, 0);
        body.Controls.Add(close, 0, 1);
        Controls.Add(body);

        if (automatic)
        {
            dismissTimer = new System.Windows.Forms.Timer { Interval = 10_000 };
            dismissTimer.Tick += (_, _) => Close();
            Shown += (_, _) => dismissTimer.Start();
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void AppendMessage(string detail)
    {
        var start = text.SelectionStart;
        var count = text.SelectionLength;
        text.AppendText(Environment.NewLine + Environment.NewLine + detail);
        text.Select(start, count);
        text.ScrollToCaret();
    }

    public void ShowNear(Screen screen, bool atBottom, Form? owner = null)
    {
        var working = screen.WorkingArea;
        const int inset = 12;
        Location = new Point(Math.Max(working.Left, working.Right - Width - inset),
            atBottom ? Math.Max(working.Top, working.Bottom - Height - inset) : working.Top + inset);
        if (owner is { Visible: true, IsDisposed: false })
            Show(owner);
        else
            Show();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            dismissTimer?.Dispose();
        base.Dispose(disposing);
    }
}
