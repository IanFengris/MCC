using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MccDesktop.Core;
using MccDesktop.Core.AutoSell;
using MccDesktop.Core.Payments;
using Microsoft.Win32;

namespace MccDesktop;

public partial class MainWindow : Window
{
    private sealed class AccountSession(string directory)
    {
        public string Directory { get; } = directory;
        public string Name => Path.GetFileName(Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + " — " + Directory;
        public MccProcessClient Client { get; } = new();
        public AutoSellController AutoSell { get; } = new();
        public PaymentController Payment { get; } = new();
        public ObservableCollection<string> Messages { get; } = new();
        public CommandHistory History { get; } = new();
        public bool Connected, AwaitingPrompt, SecretPrompt, Busy, PaymentActive, ManualPaymentUsed, ManualBalanceUsed;
        public int ConnectionGeneration;
        public string ConnectionText = "● Getrennt";
        public string Recipient = "";
        public string PaymentStatus = "Auszahlung noch nicht verfügbar";
        public string FilterText = "";
        public bool FilterAll = true;
    }

    private readonly ObservableCollection<AccountSession> accounts = new();
    private Dictionary<string, string> storedRecipients = new(StringComparer.OrdinalIgnoreCase);
    private AccountSession? selected;
    private bool closing, restoring;
    private static string RecipientsFile => Path.Combine(AppContext.BaseDirectory, "MccDesktop.recipients.json");
    private static string AccountsFile => Path.Combine(AppContext.BaseDirectory, "MccDesktop.accounts.json");

    public MainWindow()
    {
        InitializeComponent();
        ItemFilterInput.TextChanged += (_, _) => FilterChanged();
        PayoutRecipientInput.TextChanged += (_, _) => { if (!restoring && selected is { } session) { session.Recipient = PayoutRecipientInput.Text; RefreshControls(); } };
        PayoutRecipientInput.LostFocus += (_, _) => SaveRecipients();
        SellAllItems.Checked += (_, _) => FilterChanged();
        SellSelectedItems.Checked += (_, _) => FilterChanged();
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--mcc-directory");
        string directory = Path.GetFullPath(index >= 0 && index + 1 < args.Length ? args[index + 1] : AppContext.BaseDirectory);
        AccountSelector.ItemsSource = accounts;
        AddAccount(directory);
        RestoreAccounts();
        RestoreRecipients();
        AccountSelector.SelectedIndex = 0;
        Closing += OnClosing;
        RefreshControls();
    }

    private void AddAccount(string directory)
    {
        var session = new AccountSession(directory);
        if (storedRecipients.TryGetValue(directory, out var recipient)) session.Recipient = recipient;
        session.Client.Output += line => { var id = session.Client.SessionId; Dispatcher.BeginInvoke(() => { if (id == session.Client.SessionId) Receive(session, line); }); };
        session.Client.Error += line => { var id = session.Client.SessionId; Dispatcher.BeginInvoke(() => { if (id == session.Client.SessionId) AddMessage(session, line); }); };
        session.Client.Exited += code => { var id = session.Client.SessionId; Dispatcher.BeginInvoke(() => {
            if (id != session.Client.SessionId) return;
            session.ConnectionGeneration++; session.Payment.MarkUncertain();
            session.Connected = session.AwaitingPrompt = session.SecretPrompt = false;
            session.AutoSell.Reset(); session.ConnectionText = $"● Getrennt (MCC beendet, Code {code})";
            if (selected == session) { SecretInput.Clear(); RefreshControls(); }
        }); };
        session.AutoSell.Changed += () => { if (selected == session) RefreshControls(); };
        accounts.Add(session);
    }

    private void ValidateAccountDirectories(AccountSession starting)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in accounts)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.Directory));
            if (!paths.Add(path)) throw new InvalidOperationException("Jedes Konto braucht einen eigenen MCC-Ordner.");
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (dir.LinkTarget != null) throw new InvalidOperationException("Verknüpfte MCC-Ordner sind für mehrere Konten nicht zulässig.");
            var ini = new FileInfo(Path.Combine(path, MccFileLocator.Configuration));
            if (ini.LinkTarget != null) throw new InvalidOperationException("Eine verknüpfte MinecraftClient.ini ist nicht zulässig.");
            if (session == starting) MccFileLocator.FindExecutable(path);
        }
    }

    private void AddAccountClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Eigenen MCC-Ordner für dieses Konto auswählen" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dialog.FolderName));
            if (accounts.Any(a => string.Equals(Path.TrimEndingDirectorySeparator(a.Directory), directory, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Dieser MCC-Ordner ist bereits hinzugefügt. Jedes Konto benötigt einen eigenen Ordner.");
            // Links in either path can alias another session's files.
            foreach (var existing in accounts)
                for (var dir = new DirectoryInfo(existing.Directory); dir != null; dir = dir.Parent)
                    if (dir.LinkTarget != null)
                        throw new InvalidOperationException("Ein bereits hinzugefügter MCC-Ordner liegt hinter einer Verknüpfung.");
            for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                if (dir.LinkTarget != null)
                    throw new InvalidOperationException("MCC-Ordner über Verknüpfungen werden für mehrere Konten nicht unterstützt.");
            MccFileLocator.FindExecutable(directory);
            AddAccount(directory);
            SaveAccounts();
            AccountSelector.SelectedIndex = accounts.Count - 1;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Konto hinzufügen", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void RestoreAccounts()
    {
        try
        {
            if (!File.Exists(AccountsFile)) return;
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllText(AccountsFile)) ?? [];
            foreach (string path in paths)
            {
                try
                {
                    string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                    if (accounts.Any(a => string.Equals(Path.TrimEndingDirectorySeparator(a.Directory), directory, StringComparison.OrdinalIgnoreCase))) continue;
                    foreach (var existing in accounts)
                        for (var dir = new DirectoryInfo(existing.Directory); dir != null; dir = dir.Parent)
                            if (dir.LinkTarget != null) throw new InvalidOperationException("Ein vorhandener Ordner liegt hinter einer Verknüpfung.");
                    for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                        if (dir.LinkTarget != null) throw new InvalidOperationException("Verknüpfter Ordner.");
                    MccFileLocator.FindExecutable(directory);
                    AddAccount(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    if (accounts.Count > 0) AddMessage(accounts[0], "Konto konnte nicht geladen werden: " + ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (accounts.Count > 0) AddMessage(accounts[0], "Kontenliste konnte nicht geladen werden: " + ex.Message);
        }
    }

    private void SaveAccounts()
    {
        try { File.WriteAllText(AccountsFile, JsonSerializer.Serialize(accounts.Skip(1).Select(a => a.Directory).ToArray())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Die Kontenliste konnte nicht gespeichert werden: " + ex.Message, "Konto hinzufügen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RestoreRecipients()
    {
        try
        {
            if (!File.Exists(RecipientsFile)) return;
            storedRecipients = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RecipientsFile)) ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var session in accounts)
                if (storedRecipients.TryGetValue(session.Directory, out var value)) session.Recipient = value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (accounts.Count > 0) AddMessage(accounts[0], "Empfänger konnten nicht geladen werden: " + ex.Message);
        }
    }

    private void SaveRecipients()
    {
        if (restoring) return;
        try
        {
            foreach (var session in accounts)
                if (string.IsNullOrWhiteSpace(session.Recipient)) storedRecipients.Remove(session.Directory);
                else storedRecipients[session.Directory] = session.Recipient;
            File.WriteAllText(RecipientsFile, JsonSerializer.Serialize(storedRecipients));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (selected is { } session) AddMessage(session, "Empfänger konnte nicht gespeichert werden: " + ex.Message);
        }
    }

    private void AccountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AccountSelector.SelectedItem is not AccountSession next) return;
        selected = next;
        restoring = true;
        try
        {
            SecretInput.Clear(); Input.Clear();
            Messages.ItemsSource = next.Messages;
            ItemFilterInput.Text = next.FilterText;
            PayoutRecipientInput.Text = next.Recipient;
            SellAllItems.IsChecked = next.FilterAll;
            SellSelectedItems.IsChecked = !next.FilterAll;
        }
        finally { restoring = false; }
        RefreshControls();
        if (next.Messages.Count > 0) Messages.ScrollIntoView(next.Messages[^1]);
    }

    private void FilterChanged()
    {
        if (restoring || selected is not { } session) return;
        session.FilterText = ItemFilterInput.Text;
        session.FilterAll = SellAllItems.IsChecked == true;
        session.AutoSell.InvalidateItemFilter();
        RefreshControls();
    }

    private void AddMessage(AccountSession session, string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        session.Messages.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        if (session.Messages.Count > 5000) session.Messages.RemoveAt(0);
        if (selected == session) Messages.ScrollIntoView(session.Messages[^1]);
    }

    private void Receive(AccountSession session, string line)
    {
        session.Payment.ObserveLine(line);
        if (session.AutoSell.Consume(line, session.Client.SessionId)) return;
        var signal = MccOutputParser.Parse(line);
        if (signal == MccSignal.Joined && !session.Connected) { session.ConnectionGeneration++; session.Connected = true; session.AwaitingPrompt = session.SecretPrompt = false; session.ConnectionText = "● Verbunden"; session.AutoSell.Connected(File.Exists(Path.Combine(session.Directory, "AutoSell.cs"))); }
        else if (signal == MccSignal.Disconnected) { session.ConnectionGeneration++; session.Payment.MarkUncertain(); session.Connected = session.AwaitingPrompt = session.SecretPrompt = false; session.AutoSell.Reset(); session.ConnectionText = "● Getrennt"; if (selected == session) SecretInput.Clear(); }
        else if (signal == MccSignal.Authenticating && !session.Connected) { session.ConnectionText = line; if (selected == session) RefreshControls(); return; }
        else if (!session.Connected && (signal == MccSignal.Password || signal == MccSignal.Prompt)) { session.AwaitingPrompt = true; session.SecretPrompt = signal == MccSignal.Password; }
        AddMessage(session, line);
        if (selected == session) RefreshControls();
    }

    private async void ConnectClicked(object sender, RoutedEventArgs e)
    {
        if (selected is not { } s || s.Busy || closing) return;
        s.Busy = true; RefreshControls();
        try
        {
            if (s.Client.IsRunning) { try { if (s.Connected && s.AutoSell.CanExecute(AutoSellAction.Stop)) await s.AutoSell.ExecuteAsync(AutoSellAction.Stop, s.Client.SendAsync, action => Confirm(s, action)); } finally { await s.Client.StopAsync(); } s.Connected = false; s.AutoSell.Reset(); s.ConnectionText = "● Getrennt"; }
            else
            {
                ValidateAccountDirectories(s);
                s.ConnectionGeneration++;
                s.Connected = s.AwaitingPrompt = s.SecretPrompt = false;
                s.AutoSell.Reset(); s.Payment.Reset();
                s.ManualPaymentUsed = s.ManualBalanceUsed = false;
                s.PaymentStatus = "Bereit";
                if (selected == s) SecretInput.Clear();
                s.ConnectionText = "Verbindung wird hergestellt";
                await s.Client.StartAsync(s.Directory);
            }
        }
        catch (Exception ex) { s.ConnectionText = "● Verbindungsfehler"; AddMessage(s, ex.Message); }
        finally { s.Busy = false; if (selected == s) RefreshControls(); }
    }

    private async Task SendInputAsync()
    {
        if (selected is not { } s || s.Busy || closing || (!s.Connected && !s.AwaitingPrompt)) return;
        bool sensitive = !s.Connected && s.AwaitingPrompt && s.SecretPrompt;
        string value = sensitive ? SecretInput.Password : Input.Text.Trim();
        if (value.Length == 0 || value.IndexOfAny(['\r', '\n', '\0']) >= 0) return;
        Input.Clear(); SecretInput.Clear(); s.AwaitingPrompt = s.SecretPrompt = false; RefreshControls();
        try
        {
            string command = (value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "").TrimStart('/');
            bool isPay = value.StartsWith('/') && command.Equals("pay", StringComparison.OrdinalIgnoreCase);
            bool isBalance = value.StartsWith('/') && (command.Equals("balance", StringComparison.OrdinalIgnoreCase) || command.Equals("bal", StringComparison.OrdinalIgnoreCase));
            if (s.Connected && s.AutoSell.BalanceRequestPending && (isPay || isBalance))
                AddMessage(s, "Während der laufenden Guthabenabfrage ist dieser Befehl gesperrt.");
            else if (s.Connected && AutoSellController.TryParseCommand(value, out var action)) await s.AutoSell.ExecuteAsync(action, s.Client.SendAsync, action => Confirm(s, action));
            else if (s.Connected && value.StartsWith("/autosell", StringComparison.OrdinalIgnoreCase)) AddMessage(s, "Unbekannter AutoSell-Befehl.");
            else
            {
                if (s.Connected)
                {
                    if (isPay || isBalance)
                    {
                        s.ManualPaymentUsed |= isPay; s.ManualBalanceUsed |= isBalance;
                        s.Payment.MarkUncertain();
                        s.PaymentStatus = "Manueller Zahlungs- oder Guthabenbefehl: Vor automatischer Auszahlung erneut verbinden.";
                        RefreshControls();
                    }
                    s.History.Add(value); AddMessage(s, "Eingabe: " + value);
                }
                await s.Client.SendAsync(value);
            }
        }
        catch (Exception ex) { AddMessage(s, "Fehler: " + ex.Message); }
    }
    private async void SendClicked(object sender, RoutedEventArgs e) => await SendInputAsync();
    private async void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (selected is not { } s) return;
        if (e.Key == Key.Enter) { e.Handled = true; await SendInputAsync(); }
        else if (s.Connected && e.Key == Key.Up) { Input.Text = s.History.Previous(Input.Text); Input.CaretIndex = Input.Text.Length; e.Handled = true; }
        else if (s.Connected && e.Key == Key.Down) { Input.Text = s.History.Next(); Input.CaretIndex = Input.Text.Length; e.Handled = true; }
        else if (e.Key == Key.Escape) { Input.Clear(); SecretInput.Clear(); e.Handled = true; }
    }
    private async void AutoClicked(object sender, RoutedEventArgs e)
    {
        if (selected is not { } s || s.Busy || closing) return;
        if (sender is not Button button || !Enum.TryParse<AutoSellAction>((string)button.Tag, out var action)) return;
        try { await s.AutoSell.ExecuteAsync(action, s.Client.SendAsync, action => Confirm(s, action)); } catch (Exception ex) { AddMessage(s, "AutoSell: " + ex.Message); }
    }
    // Falls der Server nicht antwortet, kann MCC eine weitere Abfrage erst nach erneutem Verbinden zulassen.
    private async Task<AutoSellSnapshot> WaitForBalanceOperation(AccountSession session, bool invalidate)
    {
        string id = Guid.NewGuid().ToString("N");
        string generation = session.Client.SessionId;
        int connectionGeneration = session.ConnectionGeneration;
        var response = new TaskCompletionSource<AutoSellSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed()
        {
            var snapshot = session.AutoSell.Snapshot;
            if (!session.Connected || session.Client.SessionId != generation || session.ConnectionGeneration != connectionGeneration || closing)
                response.TrySetException(new InvalidOperationException("Sitzung wurde beendet."));
            else if (snapshot.BalanceRequestId == id && snapshot.BalanceRequestStatus is "success" or "timeout" or "denied" or "invalidated")
                response.TrySetResult(snapshot);
        }
        session.AutoSell.Changed += Changed;
        try
        {
            if (invalidate) await session.AutoSell.InvalidateBalanceAsync(id, session.Client.SendAsync);
            else await session.AutoSell.RequestBalanceAsync(id, session.Client.SendAsync);
            var result = await response.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (invalidate && result.BalanceRequestStatus != "invalidated") throw new InvalidOperationException("Kontostand konnte nicht zurückgesetzt werden.");
            if (!invalidate && (result.BalanceRequestStatus != "success" || result.Balance is null)) throw new InvalidOperationException("Kontostand konnte nicht bestätigt werden. Bitte erneut verbinden.");
            return result;
        }
        finally { session.AutoSell.Changed -= Changed; }
    }

    private async void PayoutClicked(object sender, RoutedEventArgs e)
    {
        if (selected is not { } s || s.Busy || closing || !s.Connected || !s.AutoSell.CanRequestBalance || s.Payment.RequiresReconnect || s.ManualPaymentUsed || s.ManualBalanceUsed) return;
        string recipient = s.Recipient.Trim();
        string generation = s.Client.SessionId;
        int connectionGeneration = s.ConnectionGeneration;
        s.PaymentActive = s.Busy = true;
        RefreshControls();
        try
        {
            await s.Payment.ExecuteAsync(recipient,
                async () => (await WaitForBalanceOperation(s, false)).Balance!.Value,
                plan => selected == s && MessageBox.Show($"Konto: {s.Name}\nEmpfänger: {plan.Recipient}\nAuszahlung: ${plan.Amount:N0}\nRestbetrag: ${plan.Remainder:N2}\n\nZahlung wirklich ausführen?", "Auszahlung bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes,
                () => s.Connected && s.Client.IsRunning && s.Client.SessionId == generation && s.ConnectionGeneration == connectionGeneration && !closing,
                s.Client.SendAsync,
                async () => { await WaitForBalanceOperation(s, true); },
                status => { s.PaymentStatus = status; if (selected == s) RefreshControls(); });
        }
        catch (Exception ex)
        {
            AddMessage(s, "Auszahlung: " + ex.Message);
            if (!s.Payment.RequiresReconnect) s.PaymentStatus = "Auszahlung fehlgeschlagen: " + ex.Message;
        }
        finally { s.PaymentActive = s.Busy = false; if (selected == s) RefreshControls(); }
    }
    private async void BalanceClicked(object sender, RoutedEventArgs e)
    {
        if (selected is not { } s || s.Busy || closing || !s.AutoSell.CanRequestBalance || s.ManualBalanceUsed) return;
        try { await s.AutoSell.RequestBalanceAsync(Guid.NewGuid().ToString("N"), s.Client.SendAsync); }
        catch (Exception ex) { AddMessage(s, "Guthaben: " + ex.Message); }
    }
    private async void ApplyItemsClicked(object sender, RoutedEventArgs e)
    {
        if (selected is not { } s || s.Busy || closing || !s.AutoSell.CanApplyItemFilter) return;
        string argument;
        if (SellAllItems.IsChecked == true) argument = "all";
        else
        {
            var items = ItemFilterInput.Text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (items.Length == 0 || items.Any(item => item.Equals("all", StringComparison.OrdinalIgnoreCase) || item.Length > 80 || !item.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
            {
                MessageBox.Show("Bitte gültige ItemType-Namen eingeben, z. B. Diamond Emerald. „all“ ist hier nicht erlaubt.", "Itemauswahl", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            argument = string.Join(' ', items.Distinct(StringComparer.OrdinalIgnoreCase));
        }
        try { await s.AutoSell.ApplyItemFilterAsync(argument, s.Client.SendAsync); }
        catch (Exception ex) { AddMessage(s, "Itemfilter: " + ex.Message); }
    }
    private bool Confirm(AccountSession session, AutoSellAction action)
    {
        var snapshot = session.AutoSell.Snapshot;
        string filter = snapshot.FilterMode == "all" ? "Alle Items" : "Nur: " + string.Join(", ", snapshot.FilterItems ?? []);
        return MessageBox.Show($"Konto: {session.Name}\nAktiver Filter: {filter}\n\nAutoSell kann Gegenstände aus Hauptinventar und Hotbar verkaufen. Fortfahren?", "Verkauf bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
    private void ClearClicked(object sender, RoutedEventArgs e) => selected?.Messages.Clear();
    private void RefreshControls()
    {
        if (selected is not { } s) return;
        var client = s.Client; var autoSell = s.AutoSell;
        bool busy = s.Busy;
        AccountSelector.IsEnabled = !closing; AddAccountButton.IsEnabled = !closing;
        ConnectionText.Text = s.ConnectionText;
        ConnectButton.IsEnabled = !busy && !closing; ConnectButton.Content = client.IsRunning ? "Trennen" : "Verbinden";
        Input.IsEnabled = !busy && !closing && (s.Connected || s.AwaitingPrompt); SecretInput.IsEnabled = !busy && !closing && s.AwaitingPrompt; Input.Visibility = s.SecretPrompt ? Visibility.Collapsed : Visibility.Visible; SecretInput.Visibility = s.SecretPrompt ? Visibility.Visible : Visibility.Collapsed; SendButton.IsEnabled = !busy && !closing && (s.Connected || s.AwaitingPrompt);
        LoadButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Load); PreviewButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Preview); StartButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Start); OnceButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Once); StopButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Stop); StatusButton.IsEnabled = !busy && !closing && autoSell.CanExecute(AutoSellAction.Status);
        BalanceButton.IsEnabled = !busy && !closing && autoSell.CanRequestBalance && !s.ManualBalanceUsed;
        PayoutRecipientInput.IsEnabled = !busy && !closing;
        PayoutButton.IsEnabled = !busy && !closing && s.Connected && autoSell.CanRequestBalance && !s.Payment.RequiresReconnect && !s.ManualPaymentUsed && !s.ManualBalanceUsed && !string.IsNullOrWhiteSpace(s.Recipient);
        PayoutStatus.Text = s.PaymentStatus;
        bool canEditFilter = !busy && !closing && autoSell.CanApplyItemFilter;
        ApplyItemsButton.IsEnabled = canEditFilter; SellAllItems.IsEnabled = canEditFilter; SellSelectedItems.IsEnabled = canEditFilter; ItemFilterInput.IsEnabled = canEditFilter && SellSelectedItems.IsChecked == true;
        var snapshot = autoSell.Snapshot; AutoStatus.Text = snapshot.Status; var de = CultureInfo.GetCultureInfo("de-DE"); BalanceText.Text = !s.ManualPaymentUsed && !s.ManualBalanceUsed && snapshot.Balance.HasValue ? "$" + snapshot.Balance.Value.ToString("N2", de) : "Unbekannt"; RevenueText.Text = "+$" + snapshot.SessionRevenue.ToString("N2", de); SalesText.Text = $"Verkäufe  {snapshot.Sales}"; SlotsText.Text = $"Verkaufsmenü  {(snapshot.Filled?.ToString() ?? "—")} / 35"; SlotsProgress.Value = snapshot.Filled ?? 0;
    }
    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (closing) { e.Cancel = true; return; }
        if (accounts.Any(s => s.PaymentActive))
        {
            e.Cancel = true;
            MessageBox.Show("Eine Auszahlung ist noch in Bearbeitung. Bitte warte auf das Ergebnis.", "Auszahlung", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!accounts.Any(s => s.Client.IsRunning)) return;
        e.Cancel = true; closing = true; RefreshControls();
        async Task<string?> StopAccount(AccountSession s)
        {
            var errors = new List<string>();
            try { if (s.AutoSell.CanExecute(AutoSellAction.Stop)) await s.AutoSell.ExecuteAsync(AutoSellAction.Stop, s.Client.SendAsync, action => Confirm(s, action)); } catch (Exception ex) { errors.Add(ex.Message); }
            try { await s.Client.StopAsync(); } catch (Exception ex) { errors.Add(ex.Message); }
            return errors.Count == 0 ? null : s.Name + ": " + string.Join("; ", errors);
        }
        var errors = (await Task.WhenAll(accounts.Select(StopAccount))).Where(error => error != null).ToArray();
        if (errors.Length != 0)
        {
            MessageBox.Show(string.Join("\n", errors), "Fehler beim Schließen", MessageBoxButton.OK, MessageBoxImage.Warning);
            closing = false; RefreshControls(); return;
        }
        _ = Dispatcher.BeginInvoke(() => { closing = false; Close(); });
    }
}
