using System.Runtime.InteropServices;

namespace DiskSteward.Core;

/// <summary>The power mode shown in Windows Settings, for when the PC is plugged in.</summary>
public interface IPowerModes
{
    string? Get();
    bool Set(string mode);
}

/// <summary>Through the functions Windows 11 documents for it. Earlier versions lack them.</summary>
public sealed class WindowsPowerModes : IPowerModes
{
    private static readonly (string Name, Guid Id)[] Modes =
    [
        ("efficiency", new("961cc777-2547-4f9d-8174-7d86181b8a7a")),
        ("balanced", Guid.Empty),
        ("performance", new("ded574b5-45a0-4f42-8737-46345c09c238")),
    ];

    public static IReadOnlyList<string> Names { get; } = Modes.Select(m => m.Name).ToList();

    public string? Get()
    {
        try { return PowerGetUserConfiguredACPowerMode(out var id) == 0 ? Modes.FirstOrDefault(m => m.Id == id).Name : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    public bool Set(string mode)
    {
        if (!Names.Contains(mode)) return false;
        var id = Modes.First(m => m.Name == mode).Id;
        try { return PowerSetUserConfiguredACPowerMode(in id) == 0; }
        catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetUserConfiguredACPowerMode(in Guid mode);
}
