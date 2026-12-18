using System.IO;
using System.Security;
using Microsoft.Win32;

namespace AdAstra;

internal static class Program
{
    internal const string AppName = "Ad Astra";

    [STAThread]
    private static void Main(string[] args)
    {
        bool silent = args.Contains(StartupRegistration.LoginArgument);
        using var openSettings = new EventWaitHandle(false, EventResetMode.AutoReset,
            $@"Local\{AppName}.OpenSettings", out bool firstInstance);
        if (!firstInstance && silent) return;

        ApplicationConfiguration.Initialize();
        var startup = new StartupRegistration(Registry.CurrentUser, Application.ExecutablePath);
        if (!silent)
        {
            // The previous folder's tray instance may still be running when the new copy opens.
            try
            {
                startup.UpdatePathIfEnabled();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                MessageBox.Show("자동 실행 경로를 갱신하지 못했습니다.\n" + ex.Message, AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        if (!firstInstance)
        {
            openSettings.Set();
            return;
        }

        using var window = new SettingsWindow(openSettings, startup);
        if (!silent) window.Show();
        Application.Run();
    }
}

internal sealed class SettingsWindow : Form
{
    private readonly StartupRegistration startup;
    private readonly CheckBox autoStart = new() { Text = "Windows 로그인 시 자동 실행", AutoSize = true };
    private readonly ChatWindows chats = new();
    private readonly CheckBox restoreChat = new() { Text = "좌상단에 열린 채팅방을 이전 위치로 복원", AutoSize = true };
    private readonly Label status = new() { AutoSize = true };
    private readonly Label detail = new() { AutoSize = true, ForeColor = Color.FromArgb(82, 87, 95) };
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private KakaoWindow? target;
    private LayoutState? state;
    private bool queued, exiting;

    internal SettingsWindow(EventWaitHandle openSettings, StartupRegistration startup)
    {
        this.startup = startup;
        Text = Program.AppName;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(35, 37, 42);
        Font = new Font("맑은 고딕", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(362, 236);

        status.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
        status.Location = new Point(20, 18);
        detail.Location = new Point(21, 52);
        restoreChat.Location = new Point(24, 93);
        restoreChat.Checked = chats.Enabled;
        restoreChat.Click += (_, _) => ChangeChatRestore();
        autoStart.Location = new Point(24, 125);
        autoStart.Click += (_, _) => ChangeStartup(autoStart.Checked);
        var quit = MakeButton("종료 및 복원", 22, 128, Color.FromArgb(239, 240, 243));
        var hide = MakeButton("트레이로 숨기기", 160, 180, Color.FromArgb(255, 218, 52));
        quit.Click += (_, _) => Quit();
        hide.Click += (_, _) => Hide();
        Controls.AddRange([status, detail, restoreChat, autoStart, quit, hide]);
        AcceptButton = hide;

        menu.Items.Add("설정 열기", null, (_, _) => OpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료 및 복원", null, (_, _) => Quit());
        tray = new NotifyIcon { Icon = Icon, ContextMenuStrip = menu, Text = Text, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenSettings(); };

        // The hidden startup instance also needs an HWND for queued layout events.
        _ = Handle;
        ChangeStartup(null);
        RefreshLayout();
        timer.Tick += (_, _) =>
        {
            if (openSettings.WaitOne(0)) OpenSettings();
            RefreshLayout(); // Also discovers a later KakaoTalk launch or replacement WebView.
        };
        timer.Start();
    }

    private static Button MakeButton(string text, int x, int width, Color color) => new()
    {
        Text = text, Location = new Point(x, 175), Size = new Size(width, 40),
        BackColor = color, FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 }
    };

    private void ChangeChatRestore()
    {
        try
        {
            chats.Enabled = restoreChat.Checked;
            chats.Watch(target?.MainHandle ?? 0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            restoreChat.Checked = chats.Enabled;
            MessageBox.Show(this, "채팅방 위치 복원 설정을 바꾸지 못했습니다.\n" + ex.Message, Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ChangeStartup(bool? enabled)
    {
        try
        {
            if (enabled.HasValue) startup.Enabled = enabled.Value;
            autoStart.Checked = startup.Enabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            if (enabled.HasValue)
            {
                autoStart.Checked = !enabled.Value;
                MessageBox.Show(this, "자동 실행 설정을 바꾸지 못했습니다.\n" + ex.Message, Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                autoStart.Enabled = false;
                autoStart.Text = "자동 실행 설정을 읽을 수 없습니다.";
            }
        }
    }

    private void OpenSettings()
    {
        ChangeStartup(null);
        Show();
        // A launcher using STARTF_USESHOWWINDOW with SW_HIDE overrides the first ShowWindow.
        if (!Native.IsWindowVisible(Handle)) Native.SetVisible(Handle, true);
        Activate();
    }

    private void QueueRefresh()
    {
        if (queued || exiting || state == LayoutState.Unavailable) return;
        queued = true;
        BeginInvoke(() =>
        {
            queued = false;
            RefreshLayout();
        });
    }

    private void RefreshLayout()
    {
        if (exiting) return;
        if (target is not null && !target.Exists)
        {
            target.Dispose();
            target = null;
        }
        target ??= KakaoWindow.Find(QueueRefresh);
        chats.Watch(target?.MainHandle ?? 0);
        var next = target?.Update() ?? LayoutState.Waiting;
        if (state == next) return;
        state = next;
        (status.Text, detail.Text) = next switch
        {
            LayoutState.Filled => ("하단 광고를 숨겼습니다", "광고가 있던 자리까지 목록을 늘렸습니다."),
            LayoutState.Cropped => ("하단 광고를 숨겼습니다", "창 크기 제한으로 광고 영역만 잘랐습니다."),
            LayoutState.Unavailable => ("창을 조정할 수 없습니다", "창 상태와 실행 권한을 확인해 주세요."),
            _ => ("카카오톡 대기 중", "카카오톡 메인 창을 열면 자동으로 적용합니다.")
        };
        tray.Text = $"{Program.AppName} · {status.Text}";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    private void Quit()
    {
        exiting = true;
        Application.ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            exiting = true;
            timer.Dispose();
            chats.Dispose();
            target?.Dispose();
            tray.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
