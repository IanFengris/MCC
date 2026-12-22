using MccDesktop.Core.AutoSell;
public static class MCC
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    public static void SetSession() => Environment.SetEnvironmentVariable("MCC_GUI_SESSION", Guid.NewGuid().ToString("N"));

    public static void LoadBot(AutoSellBot bot) => Run(bot).GetAwaiter().GetResult();

    private static async Task Run(AutoSellBot bot)
    {
        var session = Environment.GetEnvironmentVariable("MCC_GUI_SESSION") ?? throw new Exception("Test session missing");

        var controller = new AutoSellController();
        controller.Connected(true);
        var stream = new StringWriter();
        var console = Console.Out;
        Console.SetOut(stream);
        void Check(bool ok) { if (!ok) throw new Exception(stream.ToString() + controller.Snapshot); }
        void Apply()
        {
            foreach (var line in stream.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            {
                Check(AutoSellEventParser.TryParse(line, session, out _));
                Check(controller.Consume(line, session));
            }
            stream.GetStringBuilder().Clear();
        }
        bot.Initialize();
        Apply();
        Check(controller.Snapshot.State == AutoSellState.Previewing && !controller.CanExecute(AutoSellAction.Start));
        bot.Update();
        bot.GetText("[HugoSMP] Dein Kontostand: $1.234.567,89");
        bot.Update();
        Thread.Sleep(550);
        bot.Update();
        Apply();
        Check(controller.Snapshot.State == AutoSellState.Ready && controller.Snapshot.Filled == 35 && controller.Snapshot.Balance == 1234567.89m && bot.clicks == 0);
        Check(bot.control("", new[] { "balance", "abc123" }).Contains("Warte"));
        Check(bot.control("", new[] { "start" }).Contains("Kontostand"));
        bot.GetText("+ $88,99 (Basis: test)");
        bot.GetText("Dein Kontostand: $1.234,56");
        Check(stream.ToString().Contains("\"balanceRequestId\":\"abc123\",\"balanceRequestStatus\":\"success\""));
        var balanceLine = stream.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Last(line => line.Contains("\"balanceRequestStatus\":\"success\""));
        Apply();
        Check(controller.Snapshot.Balance == 1234.56m && controller.Snapshot.Status.Contains("aktualisiert"));
        var second = new AutoSellController();
        second.Connected(true);
        second.Consume(balanceLine, session);
        await controller.RequestBalanceAsync("first", _ => Task.CompletedTask);
        await second.RequestBalanceAsync("second", _ => Task.CompletedTask);
        string Reply(string id, string result) => balanceLine.Replace("\"abc123\"", "\"" + id + "\"")
            .Replace("\"balanceRequestStatus\":\"success\"", "\"balanceRequestStatus\":\"" + result + "\"");
        controller.Consume(Reply("second", "success"), session);
        Check(!controller.CanRequestBalance && !second.CanRequestBalance);
        controller.Consume(Reply("first", "denied"), session);
        Check(controller.CanRequestBalance && controller.Snapshot.BalanceRequestStatus == "denied" && !second.CanRequestBalance);
        second.Consume(Reply("second", "timeout"), session);
        Check(second.CanRequestBalance && second.Snapshot.BalanceRequestStatus == "timeout");
        Check(!controller.CanExecute(AutoSellAction.Start) && !controller.CanExecute(AutoSellAction.Once));
        await controller.ApplyItemFilterAsync("all", line =>
        {
            Check(line == "/autosell items all");
            bot.control("", new[] { "items", "all" });
            return Task.CompletedTask;
        });
        Check(!controller.CanExecute(AutoSellAction.Start));
        Apply();
        Check(controller.CanExecute(AutoSellAction.Start) && controller.CanExecute(AutoSellAction.Once));
        await controller.ExecuteAsync(AutoSellAction.Once, _ => throw new Exception(), _ => false);
        await controller.ExecuteAsync(AutoSellAction.Once, line => { Check(line == "/autosell einmal"); bot.control("", new[] { "einmal" }); return Task.CompletedTask; }, _ => true);
        bot.Update();
        bot.Update();
        Apply();
        Check(bot.clicks == 1 && controller.Snapshot.Sales == 0);
        bot.GetText("+ $88,99 (Basis: test)");
        bot.GetText("+ $88,99 (Basis: test)");
        bot.shop.Items.Remove(0);
        Thread.Sleep(480);
        bot.Update();
        Apply();
        Check(controller.Snapshot.Sales == 1 && controller.Snapshot.SessionRevenue == 88.99m && controller.Snapshot.State == AutoSellState.Stopped);
        bot.shop.Items[0] = new Item();
        Check(bot.control("", new[] { "items", "0" }).Contains("Ungueltiger"));
        Check(bot.control("", new[] { "items", "missing" }).Contains("Ungueltiger"));
        Check(bot.control("", new[] { "start" }).Contains("leer"));
        Check(bot.control("", new[] { "items", "blue" }).Contains("Blue"));
        Check(stream.ToString().Contains("\"filterMode\":\"selected\",\"filterItems\":[\"Blue\"]"));
        Check(bot.control("", new[] { "start" }).Contains("test"));
        bot.control("", new[] { "test" });
        bot.Update();
        Thread.Sleep(550);
        bot.Update();
        Apply();
        Check(bot.clicks == 1 && controller.Snapshot.State == AutoSellState.Error);
        Check(bot.control("", new[] { "balanceinvalidate", "pay1" }).Contains("verworfen"));
        Check(stream.ToString().Contains("\"balance\":null"));
        Check(stream.ToString().Contains("\"balanceRequestId\":\"pay1\",\"balanceRequestStatus\":\"invalidated\""));
        Check(bot.control("", new[] { "balance", "pay2" }).Contains("Warte"));
        bot.GetText("Dein Kontostand: $42,00");
        Check(stream.ToString().Contains("\"balanceRequestId\":\"pay2\",\"balanceRequestStatus\":\"success\""));
        bot.OnDisconnect(0, "");
        Apply();
        Check(controller.Snapshot.SessionRevenue == 0 && !controller.CanExecute(AutoSellAction.Start));
        Console.SetOut(console);
        Console.WriteLine("Passed preview, escaped marker, cancel, one simulated sale, duplicate receipt, item filter and disconnect");
    }
}
public class ChatBot
{
    public enum DisconnectReason { Disconnect }
    public Container shop = new Container();
    public int clicks;
    public HandlerStub Handler = new();
    public Func<string, string[], string> control;
    public virtual void Update() { }
    public virtual void Initialize() { }
    public virtual bool OnDisconnect(DisconnectReason r, string s) => false;
    public virtual void GetText(string s) { }
    public virtual void OnInventoryClose(int i) { }
    public static string GetVerbatim(string s) => s;
    public void SendText(string s) { }
    public void LogToConsole(string s) { }
    public ChatBot[] GetLoadedChatBots() => Array.Empty<ChatBot>();
    public void UnloadBot() { }
    public bool GetInventoryEnabled() => true;
    public void RegisterChatBotCommand(string s, string t, string h, Func<string, string[], string> f) => control = f;
    public Dictionary<int, Container> GetInventories() => new() { { 1, shop } };
    public Container GetPlayerInventory() => shop;
    public bool CloseInventory(int i) => true;
    public bool WindowAction(int a, int b, WindowActionType t) { clicks++; return true; }
}
public class HandlerStub { public void OnSetSlot(int a, int b, Item c, int d) { } }
public enum ItemType { Green, Blue }
public enum WindowActionType { LeftClick, ShiftClick }
public enum ContainerType { Generic_9x4 }
public class Item { public ItemType Type; public string DisplayName = "A\"B\\C\nD"; public bool IsEmpty; public int Count = 1; }
public class Container { public Dictionary<int, Item> Items = Enumerable.Range(0, 36).ToDictionary(x => x, x => new Item()); public string Title = "Items verkaufen"; public ContainerType Type; }



