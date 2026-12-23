using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

/// <summary>What went wrong, in the app's language and with what to do about it where that is known.</summary>
public static class ErrorText
{
    public static string Of(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => Loc.T("error.timeout"),
        _ when IsNetwork(error.HResult) => Loc.T("error.network"),
        _ => Failures.Of(error) switch
        {
            // The words for these speak of the item in a list, and here there may be none.
            ActionDetail.Missing => Loc.F("error.missing", error.Message),
            ActionDetail.AccessFailed => error.Message,
            ActionDetail.NoSpace => Loc.T("error.noSpace"),
            var why => Loc.T($"detail.{why}"),
        },
    };

    /// <summary>The outcome of one action, with the program or file it is about.</summary>
    public static string Of(ActionRecord action) =>
        string.Join(" ", new[] { Loc.T($"status.{action.Status}"), Loc.T($"detail.{action.Detail}"), action.Note ?? "" }.Where(s => s.Length > 0));

    /// <summary>WinINet and WinHTTP errors, and the ones Windows Update wraps them in.</summary>
    private static bool IsNetwork(int code) =>
        code is >= unchecked((int)0x80072EE0) and <= unchecked((int)0x80072F8F)
            or unchecked((int)0x8024402C) or unchecked((int)0x80244022) or unchecked((int)0x8024401C) or unchecked((int)0x80240438);
}
