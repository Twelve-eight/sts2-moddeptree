using System;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;

namespace ModDepTree;

internal static class ModDepLog
{
    public static Logger Logger { get; } = new(MainFile.ModId, LogType.Generic);

    public static void Info(string message) => Logger.Info(message);
    public static void Warn(string message) => Logger.Warn(message);
    public static void Error(string message) => Logger.Error(message);

    public static bool IsChinese()
    {
        try
        {
            string? lang = LocManager.Instance?.Language;
            return string.Equals(lang, "zhs", StringComparison.OrdinalIgnoreCase)
                || string.Equals(lang, "zht", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
