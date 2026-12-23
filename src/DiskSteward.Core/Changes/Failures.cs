using System.ComponentModel;

namespace DiskSteward.Core;

/// <summary>Turns what Windows says went wrong into a reason the app can explain.</summary>
public static class Failures
{
    /// <summary>The Win32 error code behind an exception, or 0 when it carries none.</summary>
    public static int Code(Exception error) => error switch
    {
        Win32Exception { NativeErrorCode: not 0 } e => e.NativeErrorCode,
        UnauthorizedAccessException => 5,
        FileNotFoundException => 2,
        DirectoryNotFoundException => 3,
        // Win32 codes travel in an HRESULT as 0x8007xxxx.
        _ => (error.HResult & 0xFFFF0000) == 0x80070000 ? error.HResult & 0xFFFF : 0,
    };

    /// <summary><see cref="ActionDetail.AccessFailed"/> when the code is not one of the known ones.</summary>
    public static ActionDetail Of(Exception error) => Code(error) switch
    {
        2 or 3 => ActionDetail.Missing,
        5 or 1314 => ActionDetail.AccessDenied,
        19 => ActionDetail.WriteProtected,
        32 or 33 or 1224 => ActionDetail.InUse, // 1224: open as a memory-mapped file.
        39 or 112 => ActionDetail.NoSpace,
        206 => ActionDetail.PathTooLong,
        21 or 55 or 433 or 1167 => ActionDetail.DriveGone,
        23 or 483 or 1117 or 1392 or 1393 => ActionDetail.DriveError,
        225 or 226 => ActionDetail.BlockedByAntivirus,
        >= 358 and <= 404 => ActionDetail.CloudUnavailable,
        _ => ActionDetail.AccessFailed,
    };
}
