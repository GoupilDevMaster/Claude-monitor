using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Forms;

namespace ClaudeMonitor;

public partial class App : System.Windows.Application
{
    private NotifyIcon? _trayIcon;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var store = new InstanceStore();

        // Start HookHub in background
        var hub = HookHub.Build(store);
        Task.Run(() => hub.RunAsync());

        // Configure hooks in settings.json
        ConfigureHooks();

        var vm = new ViewModels.MainViewModel(store);
        _mainWindow = new MainWindow(vm);
        _mainWindow.Show();

        SetupTrayIcon();
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = CreateGreenDotIcon(),
            Visible = true,
            Text = "Claude Monitor"
        };

        var menu = new ContextMenuStrip();
        var toggleItem = new ToolStripMenuItem("Afficher / Masquer");
        toggleItem.Click += (_, _) => ToggleWindow();
        menu.Items.Add(toggleItem);
        menu.Items.Add(new ToolStripSeparator());
        var quitItem = new ToolStripMenuItem("Quitter");
        quitItem.Click += (_, _) =>
        {
            _trayIcon.Visible = false;
            Shutdown();
        };
        menu.Items.Add(quitItem);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ToggleWindow();
    }

    private void ToggleWindow()
    {
        if (_mainWindow == null) return;
        if (_mainWindow.IsVisible)
            _mainWindow.Hide();
        else
        {
            _mainWindow.Show();
            _mainWindow.Activate();
        }
    }

    private static Icon CreateGreenDotIcon()
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.FillEllipse(Brushes.LimeGreen, 2, 2, 12, 12);
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static void ConfigureHooks()
    {
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string claudeDir = Path.Combine(userProfile, ".claude");
            string settingsPath = Path.Combine(claudeDir, "settings.json");

            var hooksBlock = BuildHooksBlock();

            if (!File.Exists(settingsPath))
            {
                Directory.CreateDirectory(claudeDir);
                var newRoot = new JsonObject { ["hooks"] = hooksBlock };
                File.WriteAllText(settingsPath,
                    newRoot.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine("[ClaudeMonitor] Hooks créés");
                return;
            }

            string existing = File.ReadAllText(settingsPath);
            var rootNode = JsonNode.Parse(existing);

            if (rootNode is not JsonObject rootObj)
            {
                Console.WriteLine("[ClaudeMonitor] settings.json invalide, abandon");
                return;
            }

            if (rootObj["hooks"] != null)
            {
                Console.WriteLine("[ClaudeMonitor] Hooks déjà présents, aucune modification");
                return;
            }

            rootObj["hooks"] = hooksBlock;
            File.WriteAllText(settingsPath,
                rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("[ClaudeMonitor] Hooks ajoutés");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ClaudeMonitor] Erreur ConfigureHooks: {ex.Message}");
        }
    }

    private static JsonObject BuildHooksBlock()
    {
        static JsonArray Async() => new()
        {
            new JsonObject
            {
                ["hooks"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "http",
                        ["url"] = "http://localhost:9731/hook",
                        ["async"] = true
                    }
                }
            }
        };

        static JsonArray Sync() => new()
        {
            new JsonObject
            {
                ["hooks"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "http",
                        ["url"] = "http://localhost:9731/hook"
                    }
                }
            }
        };

        return new JsonObject
        {
            ["SessionStart"]       = Sync(),
            ["UserPromptSubmit"]   = Sync(),
            ["PreToolUse"]         = Async(),
            ["PermissionRequest"]  = Sync(),
            ["PostToolUse"]        = Async(),
            ["PostToolUseFailure"] = Async(),
            ["Notification"]       = Sync(),
            ["SubagentStart"]      = Async(),
            ["SubagentStop"]       = Async(),
            ["Stop"]               = Sync(),
            ["PreCompact"]         = Async(),
            ["PostCompact"]        = Async(),
            ["ConfigChange"]       = Async(),
            ["SessionEnd"]         = Sync()
        };
    }
}
