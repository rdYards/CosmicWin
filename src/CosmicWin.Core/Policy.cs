using Microsoft.Win32;

namespace CosmicWin.Core;

/// <summary>
/// Restrictions an administrator can place on CosmicWin through Group Policy or Intune.
/// They are DWORD values (1 = on) under <c>Software\Policies\CosmicWin</c>, in HKLM for the
/// whole PC or in HKCU for one user. Windows lets only administrators write to either key.
/// CosmicWin only ever reads them.
/// </summary>
/// <param name="DisableLaunch">No programs are started: the terminal shortcut and [[launch]] entries are ignored.</param>
/// <param name="DisableIpc">The command pipe is not opened, so <c>cosmicwinctl</c> cannot drive this instance.</param>
/// <param name="DisableAutostart">CosmicWin never registers itself to start at sign-in and removes its entry if present.</param>
/// <param name="DisableConfigOverride">
/// The config file is always <c>%APPDATA%\CosmicWin\cosmicwin.toml</c>: <c>--config</c>, the
/// COSMICWIN_CONFIG variable and a cosmicwin.toml next to the program are ignored.
/// </param>
public sealed record Policy(bool DisableLaunch, bool DisableIpc, bool DisableAutostart, bool DisableConfigOverride)
{
    public const string KeyPath = @"Software\Policies\CosmicWin";

    public static Policy None { get; } = new(false, false, false, false);

    /// <summary>The policy in force for this process, read once from the registry.</summary>
    public static Policy Current => _current.Value;
    private static readonly Lazy<Policy> _current = new(ReadFromRegistry);

    /// <summary>
    /// Build the policy from two value lookups (name to registry value, null when absent).
    /// As with every Windows policy, a value set for the machine wins over the user's.
    /// </summary>
    public static Policy Read(Func<string, object?> machine, Func<string, object?> user)
    {
        bool On(string name) => IsOn(machine(name)) ?? IsOn(user(name)) ?? false;
        return new Policy(
            On(nameof(DisableLaunch)), On(nameof(DisableIpc)),
            On(nameof(DisableAutostart)), On(nameof(DisableConfigOverride)));
    }

    // Only a DWORD counts; a value of another type is treated as not set.
    private static bool? IsOn(object? value) => value is int number ? number != 0 : null;

    /// <summary>The restrictions that are on, for the log; "none" when there are none.</summary>
    public string Describe()
    {
        var on = new List<string>();
        if (DisableLaunch) on.Add(nameof(DisableLaunch));
        if (DisableIpc) on.Add(nameof(DisableIpc));
        if (DisableAutostart) on.Add(nameof(DisableAutostart));
        if (DisableConfigOverride) on.Add(nameof(DisableConfigOverride));
        return on.Count == 0 ? "none" : string.Join(", ", on);
    }

    private static Policy ReadFromRegistry()
    {
        try
        {
            using var machine = Registry.LocalMachine.OpenSubKey(KeyPath, writable: false);
            using var user = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            return Read(name => machine?.GetValue(name), name => user?.GetValue(name));
        }
        catch (Exception ex)
        {
            // An unreadable policy must not be mistaken for "no restrictions" silently.
            Logger.Instance.Warn($"Could not read {KeyPath}: {ex.Message}. No administrator policy is applied.");
            return None;
        }
    }
}
