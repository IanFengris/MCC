namespace MccDesktop.Core.AutoSell;

/// <summary>Called on the UI thread, including all process output dispatched to Consume.</summary>
public sealed class AutoSellController
{
    private static readonly Dictionary<AutoSellAction, string> Commands = new()
    {
        [AutoSellAction.Load] = "/script AutoSell.cs",
        [AutoSellAction.Preview] = "/autosell test",
        [AutoSellAction.Start] = "/autosell start",
        [AutoSellAction.Once] = "/autosell einmal",
        [AutoSellAction.Stop] = "/autosell stop",
        [AutoSellAction.Status] = "/autosell status"
    };

    private bool connected;
    private bool scriptExists;
    private AutoSellAction? pending;
    private string? requestedFilter;
    private string? confirmedFilter;
    private string? balanceRequest;
    private bool filterConfirmed;
    private int revision;
    public AutoSellSnapshot Snapshot { get; private set; } = Empty(AutoSellState.Unavailable, "Getrennt");
    public event Action? Changed;

    private static AutoSellSnapshot Empty(AutoSellState state, string description) =>
        new(state, null, null, 0, 0, false, description);

    public void Connected(bool scriptExists)
    {
        if (connected) return;
        connected = true;
        this.scriptExists = scriptExists;
        Update(scriptExists ? Empty(AutoSellState.NotLoaded, "Skript noch nicht geladen")
            : Empty(AutoSellState.Unavailable, "AutoSell.cs fehlt im MCC-Ordner."));
    }

    public void Reset()
    {
        connected = false;
        filterConfirmed = false;
        requestedFilter = null;
        confirmedFilter = null;
        balanceRequest = null;
        Update(Empty(AutoSellState.Unavailable, "Getrennt"));
    }

    private void Update(AutoSellSnapshot snapshot, AutoSellAction? action = null)
    {
        revision++;
        Snapshot = snapshot;
        pending = action;
        Changed?.Invoke();
    }

    public bool Consume(string line, string sessionId)
    {
        if (!line.StartsWith("[MCCGUI:", StringComparison.Ordinal)) return false;
        if (!connected || !line.StartsWith($"[MCCGUI:{sessionId}]", StringComparison.Ordinal)) return true;
        if (AutoSellEventParser.TryParse(line, sessionId, out var snapshot))
        {
            if (pending == AutoSellAction.Balance)
            {
                if (snapshot!.BalanceRequestId != balanceRequest ||
                    snapshot.BalanceRequestStatus is not ("success" or "timeout" or "denied")) return true;
                balanceRequest = null;
            }
            if (pending == AutoSellAction.BalanceInvalidate)
            {
                if (snapshot!.BalanceRequestId != balanceRequest || snapshot.BalanceRequestStatus != "invalidated") return true;
                balanceRequest = null;
            }
            if (pending == AutoSellAction.ItemFilter)
            {
                if (snapshot!.FilterMode == "selected" && snapshot.FilterItems is { Count: 0 } &&
                    snapshot.Status.StartsWith("Ungueltiger ItemType:", StringComparison.Ordinal))
                {
                    requestedFilter = null;
                    Update(snapshot with { State = AutoSellState.Error, PreviewValid = false });
                    return true;
                }
                if (!FilterMatches(snapshot!, requestedFilter)) return true;
                filterConfirmed = true;
                confirmedFilter = requestedFilter;
                requestedFilter = null;
            }
            else if (filterConfirmed && !FilterMatches(snapshot!, confirmedFilter))
            {
                filterConfirmed = false;
                confirmedFilter = null;
            }
            if (pending == AutoSellAction.Start && snapshot!.State is not (AutoSellState.Running or AutoSellState.Error)) return true;
            if (pending == AutoSellAction.Once && snapshot!.State is not (AutoSellState.SellingOnce or AutoSellState.Error)) return true;
            if (pending == AutoSellAction.Preview && snapshot!.State is not (AutoSellState.Previewing or AutoSellState.Error)) return true;
            if (pending == AutoSellAction.Stop && snapshot!.State is not (AutoSellState.Stopped or AutoSellState.Error)) return true;
            // A progress update may precede the stop acknowledgment.
            if (pending == AutoSellAction.Stop &&
                snapshot!.State is AutoSellState.Running or AutoSellState.SellingOnce or AutoSellState.Previewing)
                return true;
            Update(snapshot!);
        }
        else
            Uncertain("Ungültige Skriptmeldung. Bitte AutoSell-Version und Status prüfen.");
        return true;
    }

    private void Uncertain(string message)
    {
        filterConfirmed = false;
        requestedFilter = confirmedFilter = null;
        balanceRequest = null;
        Update(Snapshot with { State = AutoSellState.Unknown, PreviewValid = false, Status = message });
    }

    public bool CanExecute(AutoSellAction action)
    {
        var state = Snapshot.State;
        if (!connected || !scriptExists || state == AutoSellState.Unavailable) return false;
        if (action == AutoSellAction.Stop)
            return state is not (AutoSellState.NotLoaded or AutoSellState.Stopping);
        if (pending != null) return false;

        return action switch
        {
            AutoSellAction.Load => state is AutoSellState.NotLoaded or AutoSellState.Unknown,
            AutoSellAction.Preview => state is AutoSellState.Ready or AutoSellState.Stopped or AutoSellState.Error,
            AutoSellAction.Start or AutoSellAction.Once =>
                filterConfirmed && Snapshot.PreviewValid && state is AutoSellState.Ready or AutoSellState.Stopped,
            AutoSellAction.Status => state != AutoSellState.NotLoaded,
            _ => false
        };
    }

    public bool CanApplyItemFilter => connected && scriptExists && pending == null &&
        Snapshot.State is AutoSellState.Ready or AutoSellState.Stopped or AutoSellState.Error;

    public bool CanRequestBalance => CanApplyItemFilter;
    public bool BalanceRequestPending => pending == AutoSellAction.Balance;

    public async Task RequestBalanceAsync(string requestId, Func<string, Task> send)
    {
        if (!CanRequestBalance) throw new InvalidOperationException("AutoSell muss geladen und gestoppt sein.");
        if (string.IsNullOrEmpty(requestId) || requestId.Length > 64 || requestId.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("Ungültige Kontostand-Anfrage.", nameof(requestId));
        balanceRequest = requestId;
        Update(Snapshot with { Status = "Kontostand wird abgefragt …", Balance = null }, AutoSellAction.Balance);
        var sentAt = revision;
        try
        {
            await send("/autosell balance " + requestId);
            _ = CheckResponseAsync(sentAt);
        }
        catch
        {
            if (revision == sentAt) Uncertain("Kontostand konnte nicht abgefragt werden.");
            throw;
        }
    }

    public async Task InvalidateBalanceAsync(string requestId, Func<string, Task> send)
    {
        if (!CanRequestBalance) throw new InvalidOperationException("AutoSell muss geladen und gestoppt sein.");
        if (string.IsNullOrEmpty(requestId) || requestId.Length > 64 || requestId.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("Ungültige Kontostand-Anfrage.", nameof(requestId));
        balanceRequest = requestId;
        Update(Snapshot with { Status = "Kontostand wird zurückgesetzt …", Balance = null }, AutoSellAction.BalanceInvalidate);
        var sentAt = revision;
        try
        {
            await send("/autosell balanceinvalidate " + requestId);
            _ = CheckResponseAsync(sentAt);
        }
        catch
        {
            if (revision == sentAt) Uncertain("Kontostand konnte nicht zurückgesetzt werden.");
            throw;
        }
    }

    public void InvalidateItemFilter()
    {
        filterConfirmed = false;
        requestedFilter = null;
        confirmedFilter = null;
        if (pending == AutoSellAction.ItemFilter)
            Update(Snapshot with { PreviewValid = false, Status = "Auswahl geändert. Filter erneut übernehmen." });
        else Changed?.Invoke();
    }

    private static bool FilterMatches(AutoSellSnapshot snapshot, string? argument)
    {
        if (argument is null) return false;
        var items = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (items.Length == 1 && items[0].Equals("all", StringComparison.OrdinalIgnoreCase))
            return snapshot.FilterMode == "all";
        return snapshot.FilterMode == "selected" && snapshot.FilterItems is { Count: > 0 } &&
            new HashSet<string>(items, StringComparer.OrdinalIgnoreCase).SetEquals(snapshot.FilterItems);
    }

    public async Task ApplyItemFilterAsync(string argument, Func<string, Task> send)
    {
        if (!CanApplyItemFilter) throw new InvalidOperationException("AutoSell muss geladen und gestoppt sein.");
        var items = argument.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (argument.Length > 1024 || items.Length == 0 || items.Length > 256 || items.Any(item => item.Length > 128 ||
            item.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) ||
            (items.Length > 1 && items.Any(item => item.Equals("all", StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("Bitte gültige Item-IDs angeben.", nameof(argument));

        filterConfirmed = false;
        requestedFilter = string.Join(' ', items);
        Update(Snapshot with { PreviewValid = false, Status = "Warte auf Itemfilter …" }, AutoSellAction.ItemFilter);
        var sentAt = revision;
        try
        {
            await send("/autosell items " + string.Join(' ', items));
            _ = CheckResponseAsync(sentAt);
        }
        catch
        {
            if (revision == sentAt) Uncertain("Itemfilter konnte nicht gesendet werden.");
            throw;
        }
    }

    public static bool TryParseCommand(string input, out AutoSellAction action)
    {
        var normalized = string.Join(' ', input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (var pair in Commands)
        {
            if (!normalized.Equals(pair.Value, StringComparison.OrdinalIgnoreCase)) continue;
            action = pair.Key;
            return true;
        }
        action = default;
        return false;
    }

    public async Task ExecuteAsync(AutoSellAction action, Func<string, Task> send,
        Func<AutoSellAction, bool> confirm)
    {
        if (!CanExecute(action)) return;
        var before = revision;
        if (action is AutoSellAction.Start or AutoSellAction.Once &&
            (!confirm(action) || revision != before || !CanExecute(action))) return;
        var state = action switch
        {
            AutoSellAction.Load => AutoSellState.Loading,
            AutoSellAction.Stop => AutoSellState.Stopping,
            _ => Snapshot.State
        };
        Update(Snapshot with { State = state, Status = "Warte auf Skriptantwort …" }, action);
        var sentAt = revision;
        try
        {
            await send(Commands[action]);
            _ = CheckResponseAsync(sentAt);
        }
        catch
        {
            if (revision == sentAt) Uncertain("Befehl konnte nicht gesendet werden.");
            throw;
        }
    }

    private async Task CheckResponseAsync(int sentAt)
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        if (revision == sentAt)
            Uncertain("Keine Skriptantwort. Bitte MCC-Ausgabe prüfen und Status abfragen.");
    }
}
