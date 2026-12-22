namespace MccDesktop.Core;

public sealed class CommandHistory
{
    private readonly List<string> entries = [];
    private int position;
    private string draft = "";

    public void Add(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return;
        if (entries.Count == 100) entries.RemoveAt(0);
        entries.Add(input);
        position = entries.Count;
        draft = "";
    }

    public string Previous(string current)
    {
        if (position == entries.Count) draft = current;
        if (position > 0) position--;
        return position == entries.Count ? draft : entries[position];
    }

    public string Next()
    {
        if (position < entries.Count) position++;
        return position == entries.Count ? draft : entries[position];
    }
}
