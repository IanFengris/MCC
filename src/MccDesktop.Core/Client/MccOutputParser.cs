using System.Text.RegularExpressions;

namespace MccDesktop.Core;

public enum MccSignal { None, Joined, Disconnected, Authenticating, Password, Prompt }

public static partial class MccOutputParser
{
    // Restrict recognition to the prefixes MCC emits so "<player> ..." stays chat.
    [GeneratedRegex(@"^(?:(?:\[(?:\d\d:\d\d:\d\d|MCC|INFO|WARN|ERROR|Log)\]|MCC:)\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"\x1B\[[0-9;]*m|§[0-9a-fk-orx]", RegexOptions.IgnoreCase)]
    private static partial Regex Formatting();

    public static string Clean(string line) => Formatting().Replace(line, "");

    public static MccSignal Parse(string line)
    {
        string text = Prefix().Replace(Clean(line).Trim(), "");
        if (text.StartsWith("Server erfolgreich beigetreten.") ||
            text.StartsWith("Server was successfully joined."))
            return MccSignal.Joined;

        if (text.StartsWith("Mit keinem Server verbunden.") ||
            text.StartsWith("Not connected to any server.") ||
            text.StartsWith("Verbindung wurde verloren.") ||
            text.StartsWith("Server hat die Verbindung abgebrochen") ||
            text.StartsWith("Connection lost") ||
            text.StartsWith("Disconnected by server") ||
            text.StartsWith("Login fehlgeschlagen") ||
            text.StartsWith("Login failed"))
            return MccSignal.Disconnected;

        if (text.StartsWith("Um dich anzumelden, öffne ") || text.StartsWith("To sign in, open "))
            return MccSignal.Authenticating;
        if (text.StartsWith("Bitte gib das Passwort für ") || text.StartsWith("Please type the password for "))
            return MccSignal.Password;

        if (text is "Server-IP :" or "Server IP :" or "Serverversion:" or "Server version:" or
            "Fügen Sie Ihren Code hier ein:" or "Paste your code here:" ||
            text.StartsWith("Bitte gib einen Nutzernamen oder eine E-Mail") ||
            text.StartsWith("Please type the username or email") ||
            text.StartsWith("Select a login method:") ||
            text.Contains("[1] Offline") && text.Contains("[2] Online"))
            return MccSignal.Prompt;

        return MccSignal.None;
    }
}
