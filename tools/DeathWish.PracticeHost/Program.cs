using System.Diagnostics;
using DeathWish.Protocol;
using DeathWish.Server;

namespace DeathWish.PracticeHost;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? playerPath = args.Length == 2 && args[0] == "--play" ? args[1] : null;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset,
            @"Local\DeathWish.FfaKda.17781.Ready", out bool isFirstHost);
        if (!isFirstHost)
        {
            if (playerPath is not null && ready.WaitOne(TimeSpan.FromSeconds(5)))
            {
                PracticeHostForm.LaunchPlayer(playerPath);
            }
            else
            {
                MessageBox.Show("이미 열린 개인전 서버 창에서 게임 입장을 눌러주세요.", "DeathWish");
            }
            return;
        }
        using var host = new PracticeHostForm(ready, playerPath);
        Application.Run(host);
    }
}

internal sealed class PracticeHostForm : Form
{
    private const int LOCAL_PORT = 17781;
    private const int PRACTICE_ROOM = 2;
    private readonly CancellationTokenSource _stop = new();
    private readonly Label _status = new() { AutoSize = true, Text = "서버를 시작하고 있습니다…" };
    private readonly Button _join = new() { AutoSize = true, Text = "게임 입장", Enabled = false };
    private readonly string _playerPath;
    private readonly bool _launchOnStart;
    private readonly EventWaitHandle _ready;
    private bool _isRunning;

    public PracticeHostForm(EventWaitHandle ready, string? playerPath)
    {
        _ready = ready;
        Text = "DeathWish · 9봇 개인전";
        string siblingPlayer = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            @"..\ffa-practice-client\deathwish-client.exe"));
        _playerPath = playerPath ?? (File.Exists(siblingPlayer) ? siblingPlayer :
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                @"..\..\..\..\..\.local\ffa-practice-client\deathwish-client.exe")));
        _launchOnStart = playerPath is not null || File.Exists(_playerPath);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(16)
        };
        layout.Controls.Add(_status);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 12, 3, 0),
            Text = $"{ServerOptions.DefaultAddress}:{LOCAL_PORT}   ·   {PRACTICE_ROOM}번 방   ·   Atrium"
        });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 8, 3, 3),
            Text = "게임에 입장한 뒤 Capture input을 누르면 조작할 수 있습니다.\n이 창을 닫으면 봇전이 종료됩니다."
        });
        _join.Click += (_, _) => LaunchPlayer(_playerPath);
        layout.Controls.Add(_join);
        Controls.Add(layout);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _isRunning = true;
        try
        {
            var options = new ServerOptions(port: LOCAL_PORT, roomMaps: [GameMaps.PHYSICS_LAB, GameMaps.ATRIUM],
                practiceRoomId: PRACTICE_ROOM);
            var server = new GameServer(options);
            await Task.Run(() => server.RunAsync(_stop.Token, OnListening));
            _status.Text = "서버가 중지되었습니다.";
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _status.Text = "서버가 중지되었습니다.";
            MessageBox.Show(this, error.GetBaseException().Message, "로컬 봇전 서버 오류",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _ready.Reset();
            _join.Enabled = false;
            _isRunning = false;
            if (_stop.IsCancellationRequested)
            {
                Close();
            }
        }
    }

    private void OnListening()
    {
        BeginInvoke(() =>
        {
            if (!_stop.IsCancellationRequested)
            {
                _status.Text = "접속 가능 · 연습 봇 9명";
                _ready.Set();
                _join.Enabled = true;
                if (_launchOnStart)
                {
                    LaunchPlayer(_playerPath);
                }
            }
        });
    }

    internal static void LaunchPlayer(string playerPath)
    {
        if (!File.Exists(playerPath))
        {
            MessageBox.Show($"Windows 게임 빌드를 찾을 수 없습니다.\n{playerPath}", "DeathWish");
            return;
        }
        try
        {
            var startInfo = new ProcessStartInfo(playerPath)
            {
                WorkingDirectory = Path.GetDirectoryName(playerPath)!,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("-practice-ffa");
            using var player = Process.Start(startInfo);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(error.Message, "DeathWish", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_isRunning)
        {
            e.Cancel = true;
            _status.Text = "서버 연결을 종료하고 있습니다…";
            _stop.Cancel();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
