using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Yuva;

internal sealed record QuizQuestion(string Text, string[] Options, int CorrectIndex);

internal sealed class QuizWindow : Form
{
    private static readonly Color Background = Color.FromArgb(43, 46, 56);
    private static readonly Color Card = Color.FromArgb(34, 38, 47);
    private static readonly Color Ink = Color.FromArgb(250, 246, 234);
    private static readonly Color Muted = Color.FromArgb(191, 198, 209);
    private static readonly Color Border = Color.FromArgb(75, 83, 99);
    private static readonly Color Mint = Color.FromArgb(185, 219, 195);
    private static readonly Color Amber = Color.FromArgb(242, 180, 81);
    private readonly List<Form> covers = [];
    private readonly HookProcedure keyboardHook;
    private nint hook;
    private bool closing;
    private bool answered;
    private readonly System.Windows.Forms.Timer feedbackTimer = new() { Interval = 900 };

    public event Action<bool>? Answer;
    public event Action? ParentRequested;

    public QuizWindow(QuizQuestion? question, bool parentLock = false)
    {
        Text = parentLock ? "Yuva ebeveyn kilidi" : question is null ? "Yuva günlük süre" : "Yuva öğrenme arası";
        BackColor = Background;
        ForeColor = Ink;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Bounds = primary.Bounds;
        keyboardHook = HandleKeyboard;

        var viewport = new ScrollSurface { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.Transparent };
        var card = new Panel { BackColor = Card };
        card.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, card.ClientRectangle, Border, ButtonBorderStyle.Solid);
        var body = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Card
        };
        var accent = question is null ? Amber : Mint;
        var header = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 1, BackColor = Card };
        var mark = new ActivityMark(question is null, parentLock, accent) { TabStop = false };
        var heading = Copy(parentLock ? "Ebeveyn kilidi" : question is null ? "Günlük kullanım" : "Öğrenme arası", 13, accent, bold: true);
        heading.Anchor = AnchorStyles.Left;
        header.Controls.Add(mark, 0, 0);
        header.Controls.Add(heading, 1, 0);
        var prompt = Copy(question?.Text ?? (parentLock ? "Bilgisayar kilitlendi." : "Bugünkü süren doldu."),
            question?.Text.Length > 180 ? 23 : 29, Ink, bold: true);
        var displayFont = prompt.Font;
        var compactFont = new Font("Segoe UI", 21, FontStyle.Bold);
        Disposed += (_, _) => { displayFont.Dispose(); compactFont.Dispose(); };
        body.Controls.AddRange([header, prompt]);

        var note = question is null
            ? Copy(parentLock ? "Ebeveynin erişimi yeniden açabilir."
                : "Yarın yeniden kullanabilirsin. Ebeveynin isterse erişimi bugün açabilir.", 16, Muted) : null;
        var options = question is null ? null : new Panel { BackColor = Card, TabIndex = 0 };
        var answers = (question?.Options ?? []).Select((option, index) => new OptionButton(option, index)).ToArray();
        var send = question is null ? null : ActionButton("Gönder", primary: true);
        var feedback = question is null ? null : Copy("", 13, Amber, bold: true);
        if (note is not null)
            body.Controls.Add(note);
        else
        {
            options!.Controls.AddRange(answers);
            body.Controls.AddRange([options, send!, feedback!]);
        }

        var divider = new Panel { BackColor = Border };
        var footer = new Panel { BackColor = Card, TabIndex = 2 };
        var parent = ActionButton("Ebeveyn girişi", primary: false);
        var info = Copy("Bu ekranı Yuva ebeveyn kontrol uygulaması gösteriyor.", 11, Muted);
        footer.Controls.AddRange([info, parent]);
        body.Controls.AddRange([divider, footer]);
        card.Controls.Add(body);
        viewport.Controls.Add(card);
        Controls.Add(viewport);

        var arranging = false;
        void Arrange()
        {
            if (arranging || viewport.ClientSize.Width == 0 || viewport.ClientSize.Height == 0)
                return;
            arranging = true;
            body.SuspendLayout();
            try
            {
                int Px(int pixels) => ScalePixels(pixels, DeviceDpi);
                var gutter = Px(20);
                var width = Math.Max(1, Math.Min(Px(752), viewport.Width - 2 * gutter - SystemInformation.VerticalScrollBarWidth));
                var padding = Math.Min(Px(width < Px(560) ? 22 : 36), width / 6);
                var contentWidth = Math.Max(1, width - padding * 2);
                body.Location = new Point(padding, padding);
                mark.Size = new Size(Px(42), Px(42));
                mark.Margin = new Padding(0, 0, Px(12), 0);
                header.Margin = new Padding(0, 0, 0, Px(20));
                prompt.Font = contentWidth < Px(510) ? compactFont : displayFont;
                prompt.MaximumSize = new Size(contentWidth, 0);
                prompt.Margin = new Padding(0, 0, 0, Px(question is null ? 12 : 22));
                if (note is not null)
                {
                    note.MaximumSize = new Size(contentWidth, 0);
                    note.Margin = new Padding(0, 0, 0, Px(30));
                }

                if (options is not null && send is not null && feedback is not null)
                {
                    var top = 0;
                    foreach (var answer in answers)
                    {
                        var height = answer.HeightForWidth(contentWidth);
                        answer.SetBounds(0, top, contentWidth, height);
                        top += height + Px(9);
                    }
                    options.Size = new Size(contentWidth, Math.Max(0, top - Px(9)));
                    options.Margin = new Padding(0, 0, 0, Px(18));
                    send.MinimumSize = new Size(Math.Min(contentWidth, Px(146)), Px(46));
                    send.Margin = new Padding(0, 0, 0, Px(8));
                    feedback.MaximumSize = new Size(contentWidth, 0);
                    feedback.MinimumSize = new Size(0, Px(24));
                    feedback.Margin = new Padding(0, 0, 0, Px(15));
                }

                divider.Size = new Size(contentWidth, 1);
                divider.Margin = new Padding(0, 0, 0, Px(14));
                var parentSize = parent.GetPreferredSize(Size.Empty);
                parent.Size = new Size(Math.Min(contentWidth, parentSize.Width), Math.Max(Px(34), parentSize.Height));
                var inline = contentWidth >= Px(490);
                info.MaximumSize = new Size(Math.Max(1, inline ? contentWidth - parent.Width - Px(14) : contentWidth), 0);
                info.Location = new Point(0, inline ? Math.Max(0, (parent.Height - info.Height) / 2) : 0);
                parent.Location = inline ? new Point(contentWidth - parent.Width, 0) : new Point(0, info.Height + Px(12));
                footer.Size = new Size(contentWidth, Math.Max(parent.Bottom, info.Bottom));
                footer.Margin = Padding.Empty;

                body.ResumeLayout(true);
                card.Size = new Size(width, body.GetPreferredSize(Size.Empty).Height + 2 * padding);
                viewport.AutoScrollMinSize = new Size(0, card.Height + 2 * gutter);
                var scroll = viewport.AutoScrollPosition;
                card.Location = new Point(Math.Max(0, (viewport.ClientSize.Width - card.Width) / 2) + scroll.X,
                    Math.Max(gutter, (viewport.ClientSize.Height - card.Height) / 2) + scroll.Y);
            }
            finally
            {
                body.ResumeLayout();
                arranging = false;
            }
        }
        viewport.ClientSizeChanged += (_, _) => Arrange();
        DpiChanged += (_, _) => Arrange();
        Arrange();

        ActiveControl = viewport;
        parent.Click += (_, _) => ParentRequested?.Invoke();
        if (question is not null && send is not null && options is not null && feedback is not null)
        {
            AcceptButton = send;
            feedback.TextChanged += (_, _) => Arrange();
            send.Click += (_, _) =>
            {
                if (answered)
                    return;
                var selected = Array.FindIndex(answers, radio => radio.Checked);
                if (selected < 0)
                {
                    feedback.Text = "Devam etmek için bir şık seç.";
                    return;
                }
                if (selected == question.CorrectIndex)
                {
                    answered = true;
                    send.Enabled = false;
                    options.Enabled = false;
                    feedback.ForeColor = Mint;
                    feedback.Text = "Harika, kilit açıldı!";
                    feedbackTimer.Start();
                    return;
                }
                feedback.Text = "Doğru cevap bu değildi, tekrar dene.";
                Answer?.Invoke(false);
            };
        }
        feedbackTimer.Tick += (_, _) =>
        {
            feedbackTimer.Stop();
            Answer?.Invoke(true);
        };

        Shown += (_, _) =>
        {
            foreach (var screen in Screen.AllScreens.Where(screen => !screen.Primary))
            {
                var cover = new Form
                {
                    BackColor = Background, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Bounds = screen.Bounds, ShowInTaskbar = false, TopMost = true
                };
                cover.FormClosing += (_, e) => e.Cancel = !closing && e.CloseReason == CloseReason.UserClosing;
                covers.Add(cover);
                cover.Show(this);
            }
            Arrange();
            Activate();
            hook = SetWindowsHookExW(13, keyboardHook, GetModuleHandleW(null), 0);
        };
        FormClosing += (_, e) => e.Cancel = !closing && e.CloseReason == CloseReason.UserClosing;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width == 0 || ClientSize.Height == 0)
            return;
        using var background = new LinearGradientBrush(ClientRectangle, Color.FromArgb(48, 61, 59), Background, 70f);
        e.Graphics.FillRectangle(background, e.ClipRectangle);
    }

    private static Label Copy(string text, float size, Color color, bool bold = false) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        ForeColor = color,
        UseMnemonic = false,
        Margin = Padding.Empty
    };

    private static Button ActionButton(string text, bool primary)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", primary ? 13 : 11, FontStyle.Bold),
            ForeColor = primary ? Color.FromArgb(43, 32, 20) : Ink,
            BackColor = primary ? Amber : Card,
            Padding = new Padding(primary ? 14 : 10, 2, primary ? 14 : 10, 2),
            TabIndex = 1,
            Cursor = Cursors.Hand,
            Margin = Padding.Empty,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Amber : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(255, 202, 115) : Background;
        return button;
    }

    private static int ScalePixels(int pixels, int dpi) => (pixels * dpi + 48) / 96;

    private sealed class ScrollSurface : Panel
    {
        public ScrollSurface() => SetStyle(ControlStyles.Selectable, true);
    }

    private sealed class OptionButton : RadioButton
    {
        private const TextFormatFlags WrapText = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private readonly string letter;
        private bool pointerInside;

        public OptionButton(string text, int index)
        {
            Text = text;
            letter = ((char)('A' + index)).ToString();
            AccessibleName = $"{letter}. {text}";
            AccessibleRole = AccessibleRole.RadioButton;
            Appearance = Appearance.Button;
            Font = new Font("Segoe UI", 14);
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
            TabIndex = index;
            TabStop = index == 0;
            UseMnemonic = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            CheckedChanged += (_, _) => Invalidate();
            GotFocus += (_, _) => Invalidate();
            LostFocus += (_, _) => Invalidate();
            MouseEnter += (_, _) => { pointerInside = true; Invalidate(); };
            MouseLeave += (_, _) => { pointerInside = false; Invalidate(); };
        }

        public int HeightForWidth(int width)
        {
            var textSize = TextRenderer.MeasureText(Text, Font,
                new Size(Math.Max(1, width - Px(74)), int.MaxValue), WrapText);
            return Math.Max(Px(56), textSize.Height + Px(24));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = Checked ? Color.FromArgb(55, 76, 68) : pointerInside ? Color.FromArgb(55, 63, 78) : Background;
            var outline = Focused ? Amber : Checked ? Mint : Border;
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(outline, Focused ? Px(2) : 1);
            var box = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            var corner = new Size(Px(10), Px(10));
            graphics.FillRoundedRectangle(brush, box, corner);
            graphics.DrawRoundedRectangle(pen, box, corner);

            var chip = new Rectangle(Px(13), (Height - Px(30)) / 2, Px(30), Px(30));
            using var chipBrush = new SolidBrush(Checked ? Mint : Color.FromArgb(62, 70, 86));
            graphics.FillRoundedRectangle(chipBrush, chip, new Size(Px(7), Px(7)));
            TextRenderer.DrawText(graphics, letter, Font, chip, Checked ? Card : Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            var textArea = new Rectangle(Px(58), Px(12), Math.Max(1, Width - Px(74)), Height - Px(24));
            var textHeight = TextRenderer.MeasureText(graphics, Text, Font, textArea.Size, WrapText).Height;
            textArea.Y = Math.Max(Px(12), (Height - textHeight) / 2);
            textArea.Height = Math.Max(1, Height - textArea.Y - Px(10));
            TextRenderer.DrawText(graphics, Text, Font, textArea, Ink, WrapText);
        }

        private int Px(int pixels) => ScalePixels(pixels, DeviceDpi);
    }

    private sealed class ActivityMark(bool timer, bool parentLock, Color accent) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            var scale = Math.Min(Width, Height) / 42f;
            graphics.ScaleTransform(scale, scale);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var background = new SolidBrush(timer ? Color.FromArgb(70, 58, 42) : Color.FromArgb(53, 72, 65));
            graphics.FillRoundedRectangle(background, new Rectangle(0, 0, 42, 42), new Size(12, 12));
            using var stroke = new Pen(accent, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            if (parentLock)
            {
                graphics.DrawRoundedRectangle(stroke, new Rectangle(12, 19, 18, 12), new Size(3, 3));
                graphics.DrawArc(stroke, 16, 11, 10, 12, 180, 180);
                graphics.DrawLine(stroke, 16, 17, 16, 19);
                graphics.DrawLine(stroke, 26, 17, 26, 19);
                graphics.DrawLine(stroke, 21, 24, 21, 26);
            }
            else if (timer)
            {
                graphics.DrawEllipse(stroke, 11, 11, 20, 20);
                graphics.DrawLines(stroke, [new Point(21, 15), new Point(21, 21), new Point(25, 23)]);
            }
            else
            {
                graphics.DrawPolygon(stroke, [new Point(11, 12), new Point(17, 12), new Point(21, 15), new Point(25, 12),
                    new Point(31, 12), new Point(31, 27), new Point(25, 27), new Point(21, 30), new Point(17, 27), new Point(11, 27)]);
                graphics.DrawLine(stroke, 21, 15, 21, 29);
            }
        }
    }

    public void Dismiss()
    {
        closing = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (hook != 0)
        {
            UnhookWindowsHookEx(hook);
            hook = 0;
        }
        if (disposing)
        {
            feedbackTimer.Dispose();
            foreach (var cover in covers)
                cover.Dispose();
        }
        base.Dispose(disposing);
    }

    private nint HandleKeyboard(int code, nint message, nint data)
    {
        if (code >= 0 && (message == 0x0100 || message == 0x0104))
        {
            var key = Marshal.ReadInt32(data, 0);
            var switchesApp = key is 0x5B or 0x5C ||
                (key == 0x09 && (Marshal.ReadInt32(data, 8) & 0x20) != 0) ||
                (key == 0x1B && (GetAsyncKeyState(0x11) & 0x8000) != 0);
            if (switchesApp && GetAncestor(GetForegroundWindow(), 3) == Handle)
                return 1;
        }
        return CallNextHookEx(hook, code, message, data);
    }

    private delegate nint HookProcedure(int code, nint message, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWindowsHookExW(int kind, HookProcedure hook, nint module, uint thread);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
