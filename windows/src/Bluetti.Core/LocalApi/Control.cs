// SPDX-License-Identifier: GPL-2.0-or-later
// Switching the AC and DC outputs from other apps (the local API) and from Home
// Assistant (MQTT): what an attempt came to, and control.log, which keeps every switch
// with where it came from and when. New in the Windows port.

namespace Bluetti.Core.LocalApi;

/// <param name="Code">ok, or why not: remote_control_off, not_connected, not_switchable, busy, failed.</param>
/// <param name="On">The output's state the station reported afterwards, if it was read.</param>
/// <param name="Confirmed">The station reported the asked-for state.</param>
public sealed record SwitchResult(string Code, bool? On, bool Confirmed, string Message)
{
    public bool Done => Code == "ok";

    public static SwitchResult Refused(string code, string message) => new(code, null, false, message);
}

/// <summary>control.log in the data folder. Written for every switch, whatever the Debug log setting.</summary>
public static class ControlLog
{
    const long Limit = 256 * 1024;
    static readonly object Gate = new();

    public static string Path => System.IO.Path.Combine(Files.Folder, "control.log");

    /// <param name="source">Who asked: the window, an app on this PC or the network, Home Assistant.</param>
    public static void Write(string source, Output output, bool on, SwitchResult result, DateTimeOffset? at = null, string? path = null)
    {
        var line = $"{at ?? DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {source}: {(output == Output.Ac ? "AC" : "DC")} {(on ? "on" : "off")}, " +
                   (result.Done ? result.Confirmed ? "confirmed" : "not confirmed" : $"{result.Code} ({result.Message})");
        try
        {
            lock (Gate)
            {
                path ??= Path;
                if (File.Exists(path) && new FileInfo(path).Length > Limit)
                    File.Move(path, System.IO.Path.ChangeExtension(path, ".old.log"), overwrite: true);
                File.AppendAllText(path, line + "\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never stop the switch.
        }
    }
}
