using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DiskSteward.Core;

/// <summary>Settings that can be read, and for some changed, by a short key.</summary>
public interface ISettingStore
{
    string? Read(string key);
    bool Write(string key, string value);
}

/// <summary>Windows visual effects that take effect at once, for this user.</summary>
public interface IEffects
{
    bool Get(string effect);
    bool Set(string effect, bool on);
}

public sealed record SettingChoice(string Value, string Name);

public sealed record SettingInfo(string Key, string? Value, bool CanChange, bool Managed, bool ThisPc,
    bool NeedsRestorePoint, IReadOnlyList<SettingChoice>? Choices = null);

/// <summary>
/// The allowlist of Windows settings the app knows. Power values go through powercfg, effects
/// through SystemParametersInfo. Most privacy values are only shown: Windows Settings changes them.
/// </summary>
public sealed partial class SystemSettings(IToolRunner runner, string powercfg, RegistryKey user, RegistryKey machine,
    IEffects effects) : ISettingStore
{
    private const string Advertising = @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Privacy = @"Software\Microsoft\Windows\CurrentVersion\Privacy";
    private const string GameBar = @"Software\Microsoft\GameBar";
    public const string GameMode = "gaming.gameMode";
    private const string AdvertisingPolicy = @"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo";
    private const string CollectionPolicy = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection";
    private const int MaxMinutes = 24 * 60;
    private const string Hibernate = "power.hibernate";
    // HiberFileType: 1 reduced, 2 full. Not documented; seen on Windows 11 and checked again after every change.
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";

    private static readonly Dictionary<string, (string Group, string Setting, int Index, string Change)> Timeouts = new()
    {
        ["power.screen.ac"] = ("SUB_VIDEO", "VIDEOIDLE", 2, "monitor-timeout-ac"),
        ["power.screen.dc"] = ("SUB_VIDEO", "VIDEOIDLE", 1, "monitor-timeout-dc"),
        ["power.sleep.ac"] = ("SUB_SLEEP", "STANDBYIDLE", 2, "standby-timeout-ac"),
        ["power.sleep.dc"] = ("SUB_SLEEP", "STANDBYIDLE", 1, "standby-timeout-dc"),
    };

    public static IReadOnlyList<string> Keys { get; } =
    [
        "power.plan", "power.screen.ac", "power.screen.dc", "power.sleep.ac", "power.sleep.dc", "power.hibernate",
        "effects.animations", "effects.minimize", "effects.transparency",
        "privacy.advertisingId", "privacy.tailored", "privacy.diagnostics",
    ];

    public static SystemSettings ForThisPc() => new(new ProcessToolRunner(),
        Path.Combine(Environment.SystemDirectory, "powercfg.exe"), Registry.CurrentUser, Registry.LocalMachine,
        new WindowsEffects()) { Elevated = IsAdministrator() };

    /// <summary>powercfg changes the hibernation file only for an administrator.</summary>
    public bool Elevated { get; init; }

    private static bool IsAdministrator() => new System.Security.Principal.WindowsPrincipal(
        System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    public SettingInfo Describe(string key)
    {
        var managed = IsManaged(key);
        if (key == "power.plan")
        {
            var plans = Plans();
            // This app puts power values back itself, so they need no restore point (REC-02).
            return new(key, plans.FirstOrDefault(p => p.Active).Id, !managed && plans.Count > 1, managed, true, false,
                plans.Select(p => new SettingChoice(p.Id, p.Name)).ToList());
        }
        if (Timeouts.ContainsKey(key))
        {
            var value = Read(key);
            return new(key, value, !managed && value is not null, managed, true, false);
        }
        if (key == Hibernate)
        {
            // Reduced keeps fast startup but removes Hibernate from the power menu; full brings both back.
            var value = Read(key);
            return new(key, value, Elevated && value is "reduced" or "full", false, true, false,
                [new("reduced", "reduced"), new("full", "full")]);
        }
        var readOnly = key is "privacy.tailored" or "privacy.diagnostics";
        return new(key, Read(key), !managed && !readOnly, managed, key == "privacy.diagnostics", false);
    }

    public string? Read(string key)
    {
        if (key == "power.plan") return Plans().FirstOrDefault(p => p.Active).Id;
        if (key == Hibernate)
            return Number(machine, PowerKey, "HibernateEnabled") == 0 ? "off"
                : Number(machine, PowerKey, "HiberFileType") switch { 1 => "reduced", 2 => "full", _ => null };
        if (Timeouts.TryGetValue(key, out var timeout))
        {
            var result = Run("/query", "SCHEME_CURRENT", timeout.Group, timeout.Setting);
            var values = Hex().Matches(result?.Output ?? "");
            // The last two numbers are the values on mains and on battery, in any language.
            return result is { ExitCode: 0 } && values.Count >= 2
                ? (long.Parse(values[^timeout.Index].Groups[1].Value, NumberStyles.HexNumber) / 60).ToString(CultureInfo.InvariantCulture)
                : null;
        }
        return key switch
        {
            "effects.animations" or "effects.minimize" => OnOff(effects.Get(key)),
            "effects.transparency" => OnOff(Number(user, Personalize, "EnableTransparency") != 0),
            "privacy.advertisingId" => OnOff(Number(user, Advertising, "Enabled") == 1),
            "privacy.tailored" => OnOff(Number(user, Privacy, "TailoredExperiencesWithDiagnosticDataEnabled") == 1),
            "privacy.diagnostics" => Number(machine, CollectionPolicy, "AllowTelemetry")?.ToString(CultureInfo.InvariantCulture),
            GameMode => OnOff(Number(user, GameBar, "AutoGameModeEnabled") != 0),
            _ => null,
        };
    }

    public bool Write(string key, string value)
    {
        if (IsManaged(key)) return false;
        if (key == Hibernate)
            return value is "reduced" or "full" && Run("/hibernate", "/type", value) is { ExitCode: 0 };
        if (key == "power.plan")
            return Plans().Any(p => p.Id == value) && Run("/setactive", value) is { ExitCode: 0 };
        if (Timeouts.TryGetValue(key, out var timeout))
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes <= MaxMinutes
                && Run("/change", timeout.Change, minutes.ToString(CultureInfo.InvariantCulture)) is { ExitCode: 0 };

        if (value is not ("on" or "off")) return false;
        var on = value == "on";
        switch (key)
        {
            case "effects.animations" or "effects.minimize": return effects.Set(key, on);
            case "effects.transparency": return SetNumber(Personalize, "EnableTransparency", on);
            case "privacy.advertisingId": return SetNumber(Advertising, "Enabled", on);
            case GameMode: return SetNumber(GameBar, "AutoGameModeEnabled", on);
            default: return false;
        }
    }

    private bool IsManaged(string key) => key switch
    {
        "privacy.advertisingId" => Number(machine, AdvertisingPolicy, "DisabledByGroupPolicy") == 1,
        "privacy.diagnostics" => Number(machine, CollectionPolicy, "AllowTelemetry") is not null,
        _ => false,
    };

    private List<(string Id, string Name, bool Active)> Plans() => PlanLine().Matches(Run("/list")?.Output ?? "")
        .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Contains('*')))
        .ToList();

    private ToolResult? Run(params string[] arguments)
    {
        try { return runner.Run(powercfg, arguments, CancellationToken.None); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException) { return null; }
    }

    private bool SetNumber(string path, string name, bool on)
    {
        using var key = user.CreateSubKey(path);
        key.SetValue(name, on ? 1 : 0, RegistryValueKind.DWord);
        return true;
    }

    private static int? Number(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name) as int?;
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    [GeneratedRegex(@"([0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12})\s+\((.+)\)([ \t]*\*)?")]
    private static partial Regex PlanLine();

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex Hex();
}
