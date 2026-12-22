//MCCScript 1.0
//using MinecraftClient.Inventory
MCC.LoadBot(new AutoSellBot());

//MCCScript Extensions

// /script AutoSell.cs: Vorschau, ohne Klick. /autosell start: fortlaufend.
// ACHTUNG: Hauptinventar und Hotbar werden komplett zum Verkauf angeboten.
// /autosell einmal: bis zum ersten vollen Menue. /autosell stop: Verkaufsmenue schliessen.
// /balance vor dem ersten /sell. Nur bestaetigte Erloese im Arbeitsspeicher addieren.
public class AutoSellBot : ChatBot
{
    private const int Confirm = 35, FirstPlayer = 36, LastPlayer = 71;
    private const string Help = "/autosell start | stop | status | test | einmal | balance";
    private enum Mode { Off, Preview, Once, Run }
    private Mode mode;
    private Container menu;
    private int window, nextSlot, rejected;
    private long nextOpen, nextClick, waitingSince, saleSent;
    private bool awaitingSale;
    private Item predictedButton;
    private string button = "", status = "Inaktiv";
    private int lastSource = -1, lastCount, lastTotal;
    private ItemType lastType;
    private decimal? balance;
    private readonly System.Collections.Generic.HashSet<string> allowedItems =
        new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private bool sellAll = true;
    private bool requestBalance = true, receiptPending;
    private long balanceDeadline;
    private string balanceRequestId = "", balanceRequestStatus = "";
    private bool balanceUncertain;

    // Optional MCC Desktop reporting. No GUI means no extra console output.
    private readonly string guiSession = Environment.GetEnvironmentVariable("MCC_GUI_SESSION");
    private string idleState = "Stopped", lastReport = "";
    private int? occupiedSlots;
    private int sales;
    private decimal revenue;

    private void Report(bool force = false)
    {
        if (string.IsNullOrEmpty(guiSession)) return;
        try
        {
            string state = mode == Mode.Preview ? "Previewing" : mode == Mode.Once ? "SellingOnce" :
                           mode == Mode.Run ? "Running" : idleState;
            // MCC compiles this script separately. Use only its existing framework references.
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            string message = Regex.Replace(status, "[\"\\\\\\x00-\\x1f]",
                m => "\\u" + ((int)m.Value[0]).ToString("x4", culture));
            string json = "{\"version\":1,\"state\":\"" + state +
                "\",\"filled\":" + (occupiedSlots?.ToString(culture) ?? "null") +
                ",\"capacity\":35,\"balance\":" + (balance?.ToString(culture) ?? "null") +
                ",\"sessionRevenue\":" + revenue.ToString(culture) +
                ",\"sales\":" + sales.ToString(culture) +
                ",\"balanceRequestId\":\"" + balanceRequestId + "\"" +
                ",\"balanceRequestStatus\":\"" + balanceRequestStatus + "\"" +
                ",\"filterMode\":\"" + (sellAll ? "all" : "selected") + "\"" +
                ",\"filterItems\":[" + string.Join(",", allowedItems.OrderBy(x => x, StringComparer.Ordinal).Select(x => "\"" + x + "\"")) + "]" +
                ",\"previewValid\":" + (button != "" && state != "Error" ? "true" : "false") +
                ",\"status\":\"" + message + "\"}";
            if (!force && json == lastReport) return;
            System.Console.WriteLine("[MCCGUI:" + guiSession + "]" + json);
            lastReport = json;
        }
        catch (Exception)
        {
            // A broken reporting stream must never trigger the trading error handler.
            lastReport = "";
        }
    }

    private const string Amount = @"(?:[0-9]{1,3}(?:\.[0-9]{3})+|[0-9]+)(?:,[0-9]{1,2})?";
    private const string Prefix = @"^(?:\[HugoSMP\]\s*)?";
    private static readonly Regex BalanceLine = new Regex(
        Prefix + @"Dein\s+Kontostand\s*:\s*\$\s*(" + Amount + @")\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex SaleLine = new Regex(
        Prefix + @"\+\s*\$\s*(" + Amount + @")\s*\(\s*Basis\s*:", RegexOptions.IgnoreCase);

    private static string Money(decimal amount)
    {
        string value = amount.ToString("N2", System.Globalization.CultureInfo.InvariantCulture);
        return "$" + value.Replace(',', '_').Replace('.', ',').Replace('_', '.');
    }

    public override void GetText(string text)
    {
        if (balanceDeadline == 0 && !receiptPending) return;
        string line = GetVerbatim(text).Trim();
        bool initial = balanceDeadline != 0;
        var match = (initial ? BalanceLine : SaleLine).Match(line);
        if (!match.Success) return;
        string value = match.Groups[1].Value.Replace(".", "").Replace(',', '.');
        if (!decimal.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint,
                              System.Globalization.CultureInfo.InvariantCulture, out decimal amount)) return;
        if (initial)
        {
            balanceDeadline = 0;
            balance = amount;
            if (balanceRequestStatus == "pending") balanceRequestStatus = "success";
            status = "Kontostand aktualisiert: " + Money(amount);
            LogToConsole("Startguthaben: " + Money(amount));
            Report();
            return;
        }

        // Der erste Betrag enthaelt bereits den Bonus. Nur eine Meldung pro Klick.
        receiptPending = false;
        if (balance.HasValue)
        {
            balance += amount;
            LogToConsole("Verkauf +" + Money(amount) + " | Kontostand: " + Money(balance.Value));
        }
        else LogToConsole("Verkauf +" + Money(amount) + " | Kontostand unbekannt.");
        if (!string.IsNullOrEmpty(guiSession))
        {
            revenue += amount;
            sales++;
            Report();
        }
    }

    public override void Initialize()
    {
        if (GetLoadedChatBots().Any(b => b != this && b.GetType().Name == GetType().Name))
        {
            LogToConsole("AutoSell ist bereits geladen.");
            UnloadBot();
            return;
        }
        if (!GetInventoryEnabled())
        {
            idleState = "Unavailable";
            LogToConsole(status = "InventoryHandling = true in MinecraftClient.ini setzen und MCC neu starten.");
            Report();
            UnloadBot();
            return;
        }
        RegisterChatBotCommand("autosell", "Verkaufen bei 35 belegten Plaetzen", Help, Control);
        LogToConsole(Control("autosell test", new[] { "test" }));
    }

    private string Control(string command, string[] args)
    {
        try { return ApplyControl(args); }
        finally { Report(true); }
    }

    private string ApplyControl(string[] args)
    {
        if (args.Length == 2 && args[0].Equals("balanceinvalidate", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(args[1], @"^[A-Za-z0-9]{1,64}$"))
        {
            if (balanceDeadline != 0 || receiptPending || awaitingSale)
            {
                balanceUncertain = true;
                balanceDeadline = 0;
            }
            balance = null;
            requestBalance = false;
            balanceRequestId = args[1];
            balanceRequestStatus = "invalidated";
            return status = "Kontostand verworfen. Bitte erneut abfragen.";
        }
        if (args.Length == 2 && args[0].Equals("balance", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(args[1], @"^[A-Za-z0-9]{1,64}$"))
        {
            if (balanceRequestStatus == "pending") return status = "Kontostand wird bereits abgefragt.";
            balanceRequestId = args[1];
            if (mode != Mode.Off || receiptPending || awaitingSale || balanceDeadline != 0 || balanceUncertain)
            {
                balanceRequestStatus = "denied";
                return status = balanceUncertain
                    ? "Kontostand unsicher. Bitte trennen und erneut verbinden."
                    : "Kontostand derzeit nicht sicher abrufbar.";
            }
            balanceRequestStatus = "pending";
            balance = null;
            requestBalance = false;
            balanceDeadline = Environment.TickCount64 + 10000;
            status = "Warte auf /balance ...";
            SendText("/balance");
            return status;
        }
        if (args.Length >= 2 && args[0].Equals("items", StringComparison.OrdinalIgnoreCase))
        {
            if (mode != Mode.Off) return status = "Zuerst /autosell stop ausfuehren.";
            if (args.Length == 2 && args[1].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (!sellAll) button = "";
                allowedItems.Clear();
                sellAll = true;
                return status = "Itemfilter: Alle Items.";
            }
            var selected = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < args.Length; i++)
            {
                ItemType parsed;
                if (!Regex.IsMatch(args[i], @"^[A-Za-z0-9_]+$") ||
                    !Enum.TryParse<ItemType>(args[i], true, out parsed) || !Enum.IsDefined(typeof(ItemType), parsed) ||
                    !string.Equals(Enum.GetName(typeof(ItemType), parsed), args[i], StringComparison.OrdinalIgnoreCase))
                {
                    allowedItems.Clear();
                    sellAll = false;
                    button = "";
                    return status = "Ungueltiger ItemType: " + args[i];
                }
                selected.Add(parsed.ToString());
            }
            if (sellAll || !allowedItems.SetEquals(selected)) button = "";
            allowedItems.Clear();
            foreach (string selectedItem in selected) allowedItems.Add(selectedItem);
            sellAll = false;
            return status = "Itemfilter: " + string.Join(", ", allowedItems);
        }
        if (args.Length != 1) return Help;
        string action = args[0].ToLowerInvariant();
        if (action == "status") return status + (balance.HasValue ? " | Kontostand: " + Money(balance.Value) : "");
        if (action == "stop") return StopAndCloseShop();
        if (action != "test" && action != "einmal" && action != "start") return Help;
        if (mode != Mode.Off) return "Schon aktiv. " + status + " | /autosell stop";
        if (balanceDeadline != 0) return status = "Warte zuerst auf den Kontostand.";
        if (!sellAll && allowedItems.Count == 0) return status = "Itemauswahl ist leer oder ungueltig.";
        if (action != "test" && button == "") return "Zuerst /autosell test ausfuehren.";
        if (action == "test") button = "";
        mode = action == "test" ? Mode.Preview : action == "einmal" ? Mode.Once : Mode.Run;
        nextSlot = FirstPlayer;
        nextClick = 0;
        rejected = 0;
        return status = mode == Mode.Preview ? "Vorschau ohne Klick. Warte auf Items verkaufen." :
            "Aktiv. Gesamtes Hauptinventar und Hotbar, Verkauf bei 35/35.";
    }

    private string StopAndCloseShop()
    {
        // Erst stoppen, damit OnInventoryClose das Menue nicht erneut anfordert.
        Stop("Kein Verkaufsmenue offen.", false);
        int id = 0;
        foreach (var entry in GetInventories())
        {
            if (entry.Key <= 0) continue;
            if (id != 0 || !IsShop(entry.Value))
                return status = "Gestoppt. Anderes Fenster bleibt offen.";
            id = entry.Key;
        }
        if (id == 0) return status;
        return status = CloseInventory(id)
            ? "Gestoppt. Verkaufsmenue geschlossen."
            : "Gestoppt. Verkaufsmenue konnte nicht geschlossen werden.";
    }

    private string Stop(string reason, bool error = true)
    {
        mode = Mode.Off;
        idleState = error ? "Error" : "Stopped";
        occupiedSlots = null;
        menu = null;
        lastSource = -1;
        awaitingSale = false;
        if (balanceDeadline != 0 || receiptPending)
        {
            if (receiptPending || balanceDeadline != 0) balanceUncertain = true;
            if (balanceDeadline != 0 && balanceRequestStatus == "pending")
            {
                balanceRequestStatus = "timeout";
                balanceUncertain = true;
            }
            balanceDeadline = 0;
            receiptPending = false;
            requestBalance = true;
            balance = null;
        }
        return status = "Gestoppt. " + reason;
    }

    private static bool IsShop(Container c) => c.Type == ContainerType.Generic_9x4 &&
        string.Equals(GetVerbatim(c.Title).Trim(), "Items verkaufen", StringComparison.OrdinalIgnoreCase);

    private static Item At(Container c, int slot) =>
        c.Items.TryGetValue(slot, out var item) && item != null && !item.IsEmpty ? item : null;

    private bool IsAllowed(Item item) => sellAll || allowedItems.Contains(item.Type.ToString());

    // Das aktive Fenster enthaelt oben 36 Felder, darunter 27 Inventar- und 9 Hotbarfelder.
    private int Occupied(out int total)
    {
        int count = 0;
        total = 0;
        for (int i = 0; i < Confirm; i++)
        {
            var item = At(menu, i);
            if (item == null) continue;
            count++;
            total += item.Count;
        }
        return count;
    }

    public override void OnInventoryClose(int id)
    {
        if (window == id) occupiedSlots = null;
        if (mode == Mode.Off && window == id) Report();
        if (mode == Mode.Off || menu == null || window != id) return;
        menu = null;
        lastSource = -1;
        nextOpen = Environment.TickCount64 + 1000;
        status = "Verkaufsmenue geschlossen. Warte auf Wiedereroeffnung.";
        Report();
    }

    public override void Update()
    {
        if (mode == Mode.Off)
        {
            if (balanceDeadline != 0 && Environment.TickCount64 >= balanceDeadline)
            {
                balanceDeadline = 0;
                balance = null;
                requestBalance = true;
                balanceUncertain = true;
                balanceRequestStatus = "timeout";
                status = "Keine Antwort auf /balance.";
                Report();
            }
            return;
        }
        try { Tick(Environment.TickCount64); }
        catch (Exception e) { LogToConsole(Stop(e.Message)); }
        Report();
    }

    private void Tick(long now)
    {
        if (!GetInventoryEnabled()) { LogToConsole(Stop("Inventar deaktiviert.")); return; }
        if (requestBalance)
        {
            requestBalance = false;
            balanceDeadline = now + 10000;
            status = "Warte auf /balance ...";
            SendText("/balance");
            return;
        }
        if (balanceDeadline != 0)
        {
            if (now < balanceDeadline) return;
            balanceDeadline = 0;
            balanceUncertain = true;
            LogToConsole("Keine Antwort auf /balance. Zeige nur Verkaufserloese an.");
        }
        if (receiptPending && now - saleSent >= 10000)
        {
            receiptPending = false;
            balanceUncertain = true;
            balance = null;
            requestBalance = true;
            LogToConsole("Verkaufsmeldung fehlt. Frage den Kontostand erneut ab.");
            return;
        }
        var inventories = GetInventories();
        int id = 0;
        foreach (var entry in inventories)
        {
            if (entry.Key <= 0) continue;
            if (id != 0 || !IsShop(entry.Value))
            {
                menu = null;
                occupiedSlots = null;
                lastSource = -1;
                status = "Pausiert. Anderes Fenster offen.";
                return;
            }
            id = entry.Key;
        }
        if (id == 0)
        {
            menu = null;
            occupiedSlots = null;
            lastSource = -1;
            if (now < nextOpen) return;
            // Auch bei langsamer Antwort kein /sell pro Tick.
            nextOpen = now + 10000;
            status = "Warte auf /sell ...";
            SendText("/sell");
            return;
        }

        if (menu != inventories[id] || window != id)
        {
            window = id;
            menu = inventories[id];
            occupiedSlots = null;
            lastSource = -1;
            waitingSince = now;
            nextClick = now + 500;
            nextOpen = now + 1000;
            status = "Warte auf Fensterinhalt.";
            return;
        }
        if (now < nextClick) return;
        int filled = Occupied(out int total);
        occupiedSlots = filled;
        var check = At(menu, Confirm);
        var held = At(GetPlayerInventory(), -1);

        // MCC verschiebt beim Linksklick den Haken lokal auf den Cursor. Manche
        // Versionen lesen SetCursorItem, ohne das lokale Abbild zu aktualisieren.
        // Nur die eigene Klickvorhersage nach bestaetigter Neubelegung korrigieren.
        if (predictedButton != null && ReferenceEquals(held, predictedButton) &&
            filled < Confirm && check != null && !ReferenceEquals(check, predictedButton) &&
            check.Type == predictedButton.Type &&
            GetVerbatim(check.DisplayName) == GetVerbatim(predictedButton.DisplayName))
        {
            Handler.OnSetSlot(255, -1, null, 0); // Lokaler Cursor, kein Paket an den Server.
            held = At(GetPlayerInventory(), -1);
        }
        if (held == null) predictedButton = null;
        // Erst nach einer sichtbaren Aenderung wieder verschieben oder verkaufen.
        if (awaitingSale)
        {
            if (filled == Confirm || check == null || held != null)
            {
                if (now - saleSent >= 15000)
                    LogToConsole(Stop("Keine eindeutige Verkaufsbestaetigung. Bitte Menue pruefen."));
                return;
            }
            if (mode == Mode.Once && receiptPending) return;
            awaitingSale = false;
            if (mode == Mode.Once) { LogToConsole(Stop("Ein Durchlauf beendet.", false)); return; }
            nextClick = now + 300;
            return;
        }
        if (check == null || held != null)
        {
            status = check == null ? "Warte auf Haken in Slot 35." : "Pausiert. Inventar-Cursor belegt.";
            if (now - waitingSince > 15000) LogToConsole(Stop(status));
            return;
        }
        waitingSince = now;
        string marker = (check.Type.ToString() + " " + GetVerbatim(check.DisplayName)).Trim();
        for (int i = 0; i < Confirm; i++)
        {
            var existing = At(menu, i);
            if (existing != null && !IsAllowed(existing))
            {
                button = "";
                LogToConsole(Stop("Nicht ausgewaehltes Item im Verkaufsmenue. Bitte Menue pruefen."));
                return;
            }
        }
        if (mode == Mode.Preview)
        {
            button = marker;
            mode = Mode.Off;
            idleState = "Ready";
            status = "Vorschau: " + filled + "/35 | Slot 35: " + marker +
                " | /autosell start verkauft auch vorhandene Items aus Hauptinventar und Hotbar.";
            LogToConsole(status);
            return;
        }
        if (marker != button)
        {
            button = "";
            LogToConsole(Stop("Haken geaendert. Bitte /autosell test ausfuehren."));
            return;
        }

        // Bei zurueckgesetzten Shift-Klicks nicht endlos denselben Stapel anklicken.
        if (lastSource >= 0)
        {
            var current = At(menu, lastSource);
            bool unchanged = current != null && current.Type == lastType &&
                             current.Count >= lastCount && total <= lastTotal;
            rejected = unchanged ? rejected + 1 : 0;
            lastSource = -1;
            if (rejected >= 5)
            {
                LogToConsole(Stop("Server hat fuenf Verschiebungen abgelehnt. Shift-Klick pruefen."));
                return;
            }
        }
        if (filled == Confirm)
        {
            for (int i = 0; i < Confirm; i++)
            {
                var existing = At(menu, i);
                if (existing != null && !IsAllowed(existing))
                {
                    LogToConsole(Stop("Nicht ausgewaehltes Item im Verkaufsmenue. Bitte Menue pruefen."));
                    return;
                }
            }
            if (receiptPending) return;
            awaitingSale = true;
            receiptPending = true;
            predictedButton = check;
            saleSent = now;
            nextClick = now + 450;
            status = "35/35. Warte auf Verkauf.";
            if (!WindowAction(window, Confirm, WindowActionType.LeftClick))
                LogToConsole(Stop("Linksklick fehlgeschlagen."));
            else LogToConsole("35/35. Haken einmal angeklickt.");
            return;
        }

        status = "Aktiv. " + filled + "/35 belegt. Warte auf Items.";
        for (int n = 0; n < 36; n++)
        {
            int source = nextSlot;
            nextSlot = source == LastPlayer ? FirstPlayer : source + 1;
            var item = At(menu, source);
            if (item == null || !IsAllowed(item)) continue;
            lastSource = source;
            lastType = item.Type;
            lastCount = item.Count;
            lastTotal = total;
            nextClick = now + 350;
            status = "Aktiv. " + filled + "/35 belegt. Verschiebe " + item.Type + ".";
            if (!WindowAction(window, source, WindowActionType.ShiftClick))
                LogToConsole(Stop("Shift-Klick fehlgeschlagen."));
            return;
        }
    }

    public override bool OnDisconnect(DisconnectReason reason, string message)
    {
        Stop("Verbindung getrennt.");
        balance = null;
        balanceRequestId = "";
        balanceRequestStatus = "";
        balanceUncertain = false;
        requestBalance = true;
        predictedButton = null;
        button = "";
        idleState = "NotLoaded";
        revenue = 0;
        sales = 0;
        Report(true);
        return false;
    }
}
