using System.IO;
using Tomlyn;
using Tomlyn.Model;

namespace CosmicWin.Core.Configuration;

/// <summary>
/// Manages loading, parsing, and live-reloading of cosmicwin.toml configuration.
/// Config objects are immutable snapshots — a new instance is created on each reload.
/// </summary>
public sealed class ConfigManager : IDisposable
{
    private readonly string _configPath;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private volatile CosmicWinConfig _current;
    private bool _disposed;

    public CosmicWinConfig Current => _current;
    public string ConfigPath => _configPath;

    /// <summary>Fired when config is successfully reloaded. Passes the new config snapshot.</summary>
    public event Action<CosmicWinConfig>? ConfigChanged;

    /// <summary>Fired when an edited config file could not be read; the previous settings stay active.</summary>
    public event Action<string>? ConfigError;

    /// <summary>True when the last <see cref="Load"/> had to create the config file (first run).</summary>
    public bool CreatedDefault { get; private set; }

    /// <summary>Why the last <see cref="Load"/> fell back to built-in defaults, or null if it read the file.</summary>
    public string? LoadError { get; private set; }

    public ConfigManager(string? configPath = null)
    {
        _configPath = configPath ?? ResolveConfigPath();
        _current = new CosmicWinConfig();
    }

    /// <summary>
    /// Resolve the config path in priority order:
    /// 1. Explicit path passed as argument
    /// 2. COSMICWIN_CONFIG environment variable
    /// 3. cosmicwin.toml next to the executable
    /// 4. Default: %APPDATA%\CosmicWin\cosmicwin.toml
    /// </summary>
    private static string ResolveConfigPath() => ResolveConfigPath(Policy.Current);

    public static string ResolveConfigPath(Policy policy)
    {
        if (policy.DisableConfigOverride)
        {
            Logger.Instance.Info("Policy DisableConfigOverride: using the config file in %APPDATA% only");
            return GetDefaultConfigPath();
        }

        // Check environment variable
        var envPath = Environment.GetEnvironmentVariable("COSMICWIN_CONFIG");
        if (!string.IsNullOrWhiteSpace(envPath) && (File.Exists(envPath) || Directory.Exists(Path.GetDirectoryName(envPath))))
        {
            Logger.Instance.Info($"Using config from COSMICWIN_CONFIG: {envPath}");
            return envPath;
        }

        // Check for config next to executable (portable mode)
        var exeDir = AppContext.BaseDirectory;
        var portablePath = Path.Combine(exeDir, "cosmicwin.toml");
        if (File.Exists(portablePath))
        {
            Logger.Instance.Info($"Using portable config: {portablePath}");
            return portablePath;
        }

        // Default: %APPDATA%
        return GetDefaultConfigPath();
    }

    public static string GetDefaultConfigPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "CosmicWin", "cosmicwin.toml");
    }

    /// <summary>
    /// Load config from disk. If the file doesn't exist, write the default config first.
    /// </summary>
    public CosmicWinConfig Load()
    {
        var dir = Path.GetDirectoryName(_configPath)!;
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        CreatedDefault = false;
        LoadError = null;

        if (!File.Exists(_configPath))
        {
            Logger.Instance.Info($"Config file not found, generating default at: {_configPath}");
            File.WriteAllText(_configPath, DefaultConfig.Content, System.Text.Encoding.UTF8);
            CreatedDefault = true;
        }

        try
        {
            _current = ParseConfig(_configPath);
            Logger.Instance.Info("Configuration loaded successfully");
        }
        catch (Exception ex)
        {
            // Never touch the user's file: run on built-in defaults until it is fixed.
            // Saving a corrected file is picked up by the watcher like any other edit.
            Logger.Instance.Error("Config file could not be read, using built-in defaults", ex);
            _current = new CosmicWinConfig();
            LoadError = ex.Message;
        }

        return _current;
    }

    /// <summary>
    /// Start watching the config file for changes. Calls ConfigChanged on successful reload.
    /// </summary>
    public void StartWatching()
    {
        var dir = Path.GetDirectoryName(_configPath)!;
        var file = Path.GetFileName(_configPath);

        _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);

        _watcher = new FileSystemWatcher(dir)
        {
            Filter = file,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true
        };
        _watcher.Changed += OnFileChanged;
        _watcher.Created += OnFileChanged;

        Logger.Instance.Info($"Watching config file: {_configPath}");
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        // Debounce — editors fire multiple change events per save
        _debounceTimer?.Change(300, Timeout.Infinite);
    }

    private void OnDebounceElapsed(object? state)
    {
        try
        {
            var newConfig = ParseConfig(_configPath);
            Interlocked.Exchange(ref _current, newConfig);
            Logger.Instance.Info("Configuration reloaded successfully");
            ConfigChanged?.Invoke(newConfig);
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Failed to reload config, keeping previous config", ex);
            try { ConfigError?.Invoke(ex.Message); } catch { /* a notification must not break the watcher */ }
        }
    }

    /// <summary>
    /// Parse a TOML config file into a CosmicWinConfig object.
    /// </summary>
    private static CosmicWinConfig ParseConfig(string path)
    {
        // Retry a few times in case the file is still being written
        string toml = "";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                toml = File.ReadAllText(path);
                break;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(100);
            }
        }

        var table = TomlSerializer.Deserialize<TomlTable>(toml) ?? new TomlTable();
        var config = new CosmicWinConfig
        {
            General = ParseGeneral(table),
            Keybinds = ParseKeybinds(table),
            WindowsKeysToSuppress = ParseSuppressedKeys(table),
            Animations = ParseAnimations(table),
            Layout = ParseLayout(table),
            Theme = ParseTheme(table),
            Exclude = ParseExclude(table),
            Launch = ParseLaunchEntries(table),
            WindowRules = ParseWindowRules(table),
            Beziers = ParseBeziers(table),
        };

        return config;
    }

    private static GeneralConfig ParseGeneral(TomlTable table)
    {
        if (!table.TryGetValue("general", out var obj) || obj is not TomlTable t)
            return new GeneralConfig();

        NoteRetired(t, "general", "workspace_count");

        return new GeneralConfig
        {
            TerminalCommand = GetString(t, "terminal_command", "wt.exe"),
            WorkspaceMode = GetString(t, "workspace_mode", "virtual"),
            Autostart = GetBool(t, "autostart", false),
        };
    }

    /// <summary>
    /// Settings from earlier versions that no longer do anything. They are not an error:
    /// the file loads as usual and the log says once which lines can be deleted.
    /// </summary>
    private static void NoteRetired(TomlTable section, string sectionName, params string[] keys)
    {
        var found = keys.Where(section.ContainsKey).ToList();
        if (found.Count > 0)
            Logger.Instance.Info($"Config: [{sectionName}] {string.Join(", ", found)} no longer exist and are ignored; the lines can be deleted.");
    }

    private static KeybindsConfig ParseKeybinds(TomlTable table)
    {
        if (!table.TryGetValue("keybinds", out var obj) || obj is not TomlTable t)
            return new KeybindsConfig();

        NoteRetired(t, "keybinds", "resize_left", "resize_right", "resize_up", "resize_down");

        return new KeybindsConfig
        {
            FocusLeft = GetString(t, "focus_left", "SUPER+LEFT"),
            FocusRight = GetString(t, "focus_right", "SUPER+RIGHT"),
            FocusUp = GetString(t, "focus_up", "SUPER+UP"),
            FocusDown = GetString(t, "focus_down", "SUPER+DOWN"),
            MoveLeft = GetString(t, "move_left", "SUPER+SHIFT+LEFT"),
            MoveRight = GetString(t, "move_right", "SUPER+SHIFT+RIGHT"),
            MoveUp = GetString(t, "move_up", "SUPER+SHIFT+UP"),
            MoveDown = GetString(t, "move_down", "SUPER+SHIFT+DOWN"),
            CloseWindow = GetString(t, "close_window", "SUPER+Q"),
            ToggleFloat = GetString(t, "toggle_float", "SUPER+T"),
            Fullscreen = GetString(t, "fullscreen", "SUPER+F"),
            Workspace1 = GetString(t, "workspace_1", "SUPER+1"),
            Workspace2 = GetString(t, "workspace_2", "SUPER+2"),
            Workspace3 = GetString(t, "workspace_3", "SUPER+3"),
            MoveToWs1 = GetString(t, "move_to_ws_1", "SUPER+SHIFT+1"),
            MoveToWs2 = GetString(t, "move_to_ws_2", "SUPER+SHIFT+2"),
            MoveToWs3 = GetString(t, "move_to_ws_3", "SUPER+SHIFT+3"),
            LaunchTerminal = GetString(t, "launch_terminal", "SUPER+RETURN"),
            ResizeOutward = GetString(t, "resize_outward", "SUPER+R"),
            ResizeInward = GetString(t, "resize_inward", "SUPER+SHIFT+R"),
            ToggleTiling = GetString(t, "toggle_tiling", "SUPER+Y"),
            ToggleOrientation = GetString(t, "toggle_orientation", "SUPER+O"),
            ToggleStack = GetString(t, "toggle_stack", "SUPER+S"),
            SwapWindow = GetString(t, "swap_window", "SUPER+X"),
            MinimizeAll = GetString(t, "minimize_all", "SUPER+D"),
            MinimizeWindow = GetString(t, "minimize_window", "SUPER+M"),
            RestoreMinimized = GetString(t, "restore_minimized", "SUPER+SHIFT+M"),
            ToggleSpecialWorkspace = GetString(t, "toggle_special_workspace", "SUPER+GRAVE"),
            MoveToSpecialWorkspace = GetString(t, "move_to_special_workspace", "SUPER+ALT+S"),
        };
    }

    private static WindowsKeysToSuppressConfig ParseSuppressedKeys(TomlTable table)
    {
        if (!table.TryGetValue("windows_keys_to_suppress", out var obj) || obj is not TomlTable t)
            return new WindowsKeysToSuppressConfig();

        if (t.TryGetValue("keys", out var keysObj) && keysObj is TomlArray arr)
        {
            var keys = new List<string>();
            foreach (var item in arr)
            {
                if (item is string s)
                    keys.Add(s);
            }
            if (keys.Count > 0)
                return new WindowsKeysToSuppressConfig { Keys = keys };
        }

        return new WindowsKeysToSuppressConfig();
    }

    private static AnimationsConfig ParseAnimations(TomlTable table)
    {
        if (!table.TryGetValue("animations", out var obj) || obj is not TomlTable t)
            return new AnimationsConfig();

        return new AnimationsConfig
        {
            Preset = GetString(t, "preset", "custom"),
            Enabled = GetBool(t, "enabled", false),
            WindowOpenDurationMs = GetInt(t, "window_open_duration_ms", 200),
            WindowCloseDurationMs = GetInt(t, "window_close_duration_ms", 150),
            WindowMoveDurationMs = GetInt(t, "window_move_duration_ms", 120),
            Easing = GetString(t, "easing", "ease_out_cubic"),
            WindowOpenStyle = GetString(t, "window_open_style", "popin"),
            PopinPercent = GetInt(t, "popin_percent", 80),
        };
    }

    private static LayoutConfig ParseLayout(TomlTable table)
    {
        if (!table.TryGetValue("layout", out var obj) || obj is not TomlTable t)
            return new LayoutConfig();

        return new LayoutConfig
        {
            AutoTiling = GetBool(t, "auto_tiling", true),
            GapsInner = GetInt(t, "gaps_inner", 4),
            GapsOuter = GetInt(t, "gaps_outer", 0),
            BorderSize = GetInt(t, "border_size", 2),
            Rounding = GetInt(t, "rounding", 8),
            StackTabHeight = GetInt(t, "stack_tab_height", 28),
        };
    }

    private static ThemeConfig ParseTheme(TomlTable table)
    {
        if (!table.TryGetValue("theme", out var obj) || obj is not TomlTable t)
            return new ThemeConfig();

        var gradient = new List<string>();
        if (t.TryGetValue("border_active_gradient", out var gObj) && gObj is TomlArray gArr)
        {
            foreach (var item in gArr)
            {
                if (item is string s)
                    gradient.Add(s);
            }
        }

        string borderActive = GetString(t, "border_active", ThemeConfig.Auto);
        if (IsOldDefaultBorder(borderActive, gradient))
        {
            borderActive = ThemeConfig.Auto;
            gradient.Clear();
        }

        return new ThemeConfig
        {
            BorderActive = borderActive,
            BorderActiveGradient = gradient,
            BorderAngle = GetDouble(t, "border_angle", 45.0),
            BorderAngleSpeed = GetDouble(t, "border_angle_speed", 0.0),
            BorderInactive = GetString(t, "border_inactive", "#45475a"),
            InactiveOpacity = GetDouble(t, "inactive_opacity", 1.0),
            RoundCorners = GetBool(t, "round_corners", true),
            Background = GetString(t, "background", "#1e1e2e"),
        };
    }

    /// <summary>
    /// Up to 2.0.0 every generated config file spelled out these colours, so finding exactly
    /// them means nobody chose them.
    /// </summary>
    private static bool IsOldDefaultBorder(string active, List<string> gradient) =>
        active.Equals("#f77a26", StringComparison.OrdinalIgnoreCase)
        && gradient.SequenceEqual(new[] { "#89b4fa", "#cba6f7" }, StringComparer.OrdinalIgnoreCase);

    // ──────────────── TOML helpers ────────────────

    private static List<LaunchEntry> ParseLaunchEntries(TomlTable table)
    {
        var entries = new List<LaunchEntry>();
        if (!table.TryGetValue("launch", out var obj))
            return entries;

        // [[launch]] is an array of tables in TOML
        if (obj is TomlTableArray tableArray)
        {
            foreach (var t in tableArray)
            {
                var shortcut = GetString(t, "shortcut", "");
                var command = GetString(t, "command", "");
                if (string.IsNullOrWhiteSpace(shortcut) || string.IsNullOrWhiteSpace(command))
                    continue;

                entries.Add(new LaunchEntry
                {
                    Shortcut = shortcut,
                    Command = command,
                    Args = GetString(t, "args", ""),
                });
            }
            Logger.Instance.Info($"Parsed {entries.Count} custom launch shortcut(s)");
        }

        return entries;
    }

    private static List<WindowRuleConfig> ParseWindowRules(TomlTable table)
    {
        var rules = new List<WindowRuleConfig>();
        if (!table.TryGetValue("window_rule", out var obj))
            return rules;

        if (obj is TomlTableArray tableArray)
        {
            foreach (var t in tableArray)
            {
                // At least one match criterion is required
                var matchProcess = GetStringOrNull(t, "match_process");
                var matchClass = GetStringOrNull(t, "match_class");
                var matchTitle = GetStringOrNull(t, "match_title");
                if (matchProcess == null && matchClass == null && matchTitle == null)
                    continue;

                rules.Add(new WindowRuleConfig
                {
                    MatchProcess = matchProcess,
                    MatchClass = matchClass,
                    MatchTitle = matchTitle,
                    Float = GetBoolOrNull(t, "float"),
                    Fullscreen = GetBoolOrNull(t, "fullscreen"),
                    Workspace = GetIntOrNull(t, "workspace"),
                    Pin = GetBoolOrNull(t, "pin"),
                    Center = GetBoolOrNull(t, "center"),
                    NoAnim = GetBoolOrNull(t, "no_anim"),
                    Opacity = GetDoubleOrNull(t, "opacity"),
                    BorderColor = GetStringOrNull(t, "border_color"),
                    BorderSize = GetIntOrNull(t, "border_size"),
                    Size = GetStringOrNull(t, "size"),
                    Move = GetStringOrNull(t, "move"),
                });
            }
            Logger.Instance.Info($"Parsed {rules.Count} window rule(s)");
        }

        return rules;
    }

    private static List<BezierConfig> ParseBeziers(TomlTable table)
    {
        var beziers = new List<BezierConfig>();
        if (!table.TryGetValue("bezier", out var obj))
            return beziers;

        if (obj is TomlTableArray tableArray)
        {
            foreach (var t in tableArray)
            {
                var name = GetString(t, "name", "");
                if (string.IsNullOrWhiteSpace(name)) continue;

                beziers.Add(new BezierConfig
                {
                    Name = name,
                    X0 = GetDouble(t, "x0", 0.0),
                    Y0 = GetDouble(t, "y0", 0.0),
                    X1 = GetDouble(t, "x1", 1.0),
                    Y1 = GetDouble(t, "y1", 1.0),
                });
            }
            Logger.Instance.Info($"Parsed {beziers.Count} bezier curve(s)");
        }

        return beziers;
    }

    private static ExcludeConfig ParseExclude(TomlTable table)
    {
        if (!table.TryGetValue("exclude", out var obj) || obj is not TomlTable t)
            return new ExcludeConfig();

        var processNames = new List<string>();
        var classNames = new List<string>();
        var allowPopupProcessNames = new List<string>();
        var allowPopupClassNames = new List<string>();

        if (t.TryGetValue("process_names", out var pObj) && pObj is TomlArray pArr)
            processNames = pArr.OfType<string>().ToList();

        if (t.TryGetValue("class_names", out var cObj) && cObj is TomlArray cArr)
            classNames = cArr.OfType<string>().ToList();

        if (t.TryGetValue("allow_popup_process_names", out var apObj) && apObj is TomlArray apArr)
            allowPopupProcessNames = apArr.OfType<string>().ToList();

        if (t.TryGetValue("allow_popup_class_names", out var acObj) && acObj is TomlArray acArr)
            allowPopupClassNames = acArr.OfType<string>().ToList();

        return new ExcludeConfig
        {
            ProcessNames = processNames,
            ClassNames = classNames,
            AllowPopupProcessNames = allowPopupProcessNames,
            AllowPopupClassNames = allowPopupClassNames,
        };
    }

    private static string GetString(TomlTable t, string key, string defaultValue)
    {
        if (t.TryGetValue(key, out var v) && v is string s)
            return s;
        return defaultValue;
    }

    private static string? GetStringOrNull(TomlTable t, string key)
    {
        if (t.TryGetValue(key, out var v) && v is string s && !string.IsNullOrWhiteSpace(s))
            return s;
        return null;
    }

    private static int GetInt(TomlTable t, string key, int defaultValue)
    {
        if (t.TryGetValue(key, out var v))
        {
            if (v is long l) return (int)l;
            if (v is int i) return i;
        }
        return defaultValue;
    }

    private static int? GetIntOrNull(TomlTable t, string key)
    {
        if (t.TryGetValue(key, out var v))
        {
            if (v is long l) return (int)l;
            if (v is int i) return i;
        }
        return null;
    }

    private static double GetDouble(TomlTable t, string key, double defaultValue)
    {
        if (t.TryGetValue(key, out var v))
        {
            if (v is double d) return d;
            if (v is long l) return l;
            if (v is int i) return i;
        }
        return defaultValue;
    }

    private static double? GetDoubleOrNull(TomlTable t, string key)
    {
        if (t.TryGetValue(key, out var v))
        {
            if (v is double d) return d;
            if (v is long l) return l;
        }
        return null;
    }

    private static bool GetBool(TomlTable t, string key, bool defaultValue)
    {
        if (t.TryGetValue(key, out var v) && v is bool b)
            return b;
        return defaultValue;
    }

    private static bool? GetBoolOrNull(TomlTable t, string key)
    {
        if (t.TryGetValue(key, out var v) && v is bool b)
            return b;
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        _debounceTimer?.Dispose();
    }
}
