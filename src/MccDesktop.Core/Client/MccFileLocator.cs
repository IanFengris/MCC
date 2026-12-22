namespace MccDesktop.Core;

public static class MccFileLocator
{
    public const string Configuration = "MinecraftClient.ini";
    public const string PreferredExecutable = "MinecraftClient-20260929-519-win-x64.exe";

    public static string FindExecutable(string directory, string? selected = null)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"MCC-Ordner fehlt: {directory}");
        if (!File.Exists(Path.Combine(directory, Configuration)))
            throw new FileNotFoundException($"MinecraftClient.ini fehlt in {directory}.");

        if (!string.IsNullOrEmpty(selected))
        {
            string path = Path.GetFullPath(selected, directory);
            if (!File.Exists(path))
                throw new FileNotFoundException($"MCC-Datei fehlt: {path}");
            return path;
        }

        string preferred = Path.Combine(directory, PreferredExecutable);
        if (File.Exists(preferred)) return preferred;
        var matches = Directory.EnumerateFiles(directory, "MinecraftClient*.exe").Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new FileNotFoundException($"Keine MinecraftClient*.exe in {directory} gefunden."),
            _ => throw new InvalidOperationException("Mehrere MCC-Versionen gefunden. Bitte die gewünschte EXE auswählen.")
        };
    }
}
