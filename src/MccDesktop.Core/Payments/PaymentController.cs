using System.Globalization;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MccDesktop.Core.Payments;

/// <summary>One instance belongs to one MCC connection. No operation is retried automatically.</summary>
public sealed class PaymentController
{
    private TaskCompletionSource<bool>? expected;
    private PaymentPlan? plan;
    private bool waitingForReceipt;
    private bool prematureReceipt;
    public bool IsBusy { get; private set; }
    public bool RequiresReconnect { get; private set; }

    public void MarkUncertain()
    {
        RequiresReconnect = true;
        expected?.TrySetException(new InvalidOperationException("Verbindung oder Zahlungsstatus unklar."));
    }

    public void Reset()
    {
        RequiresReconnect = false;
        expected?.TrySetException(new InvalidOperationException("Verbindung beendet."));
    }

    public void ObserveLine(string line)
    {
        if (expected is null || plan is null) return;
        var text = MccOutputParser.Clean(line).Trim();
        if (!waitingForReceipt && IsReceipt(text, plan))
        {
            prematureReceipt = true;
            expected.TrySetException(new InvalidOperationException("Zahlungsquittung vor Bestätigung empfangen."));
        }
        else if (waitingForReceipt ? IsReceipt(text, plan) : IsPrompt(text, plan)) expected.TrySetResult(true);
    }

    public async Task ExecuteAsync(string recipient, Func<Task<decimal>> getBalance,
        Func<PaymentPlan, bool> confirm, Func<bool> isSessionValid, Func<string, Task> send,
        Func<Task> invalidateBalance, Action<string> status)
    {
        if (IsBusy || RequiresReconnect) throw new InvalidOperationException("Zahlung nicht möglich. Bitte Verbindung prüfen oder neu verbinden.");
        IsBusy = true;
        bool sent = false, succeeded = false;
        try
        {
            CheckSession(isSessionValid);
            status("Kontostand wird abgefragt …");
            decimal balance = await getBalance();
            var balanceAge = Stopwatch.StartNew();
            CheckSession(isSessionValid);
            plan = PaymentPlan.Create(recipient, balance);
            if (!confirm(plan)) { status("Zahlung abgebrochen."); return; }
            CheckSession(isSessionValid);
            if (balanceAge.Elapsed > TimeSpan.FromSeconds(30))
                throw new InvalidOperationException("Kontostand ist veraltet. Bitte erneut abfragen und bestätigen.");
            await invalidateBalance();
            CheckSession(isSessionValid);
            if (balanceAge.Elapsed > TimeSpan.FromSeconds(30))
                throw new InvalidOperationException("Kontostand ist veraltet. Bitte erneut abfragen und bestätigen.");

            status("Warte auf Zahlungsaufforderung …");
            waitingForReceipt = false;
            prematureReceipt = false;
            expected = NewExpectation();
            sent = true; // An interrupted write may still have reached the server.
            await send(plan.RequestCommand);
            await expected.Task.WaitAsync(TimeSpan.FromSeconds(15));
            CheckSession(isSessionValid);
            if (prematureReceipt) throw new InvalidOperationException("Unerwartete Quittung; Zahlung nicht erneut bestätigen.");

            status("Warte auf Zahlungsbestätigung …");
            waitingForReceipt = true;
            expected = NewExpectation();
            CheckSession(isSessionValid);
            if (balanceAge.Elapsed > TimeSpan.FromSeconds(30))
                throw new InvalidOperationException("Kontostand ist veraltet. Zahlung nicht bestätigt.");
            await send(plan.ConfirmCommand);
            await expected.Task.WaitAsync(TimeSpan.FromSeconds(15));
            CheckSession(isSessionValid);
            succeeded = true;
            expected = null;
            status("Zahlung bestätigt. Kontostand wird aktualisiert …");
            try
            {
                decimal updatedBalance = await getBalance();
                CheckSession(isSessionValid);
                if (updatedBalance != plan.Remainder)
                {
                    RequiresReconnect = true;
                    status("Zahlung bestätigt; der Kontostand weicht vom erwarteten Rest ab. Bitte prüfen und neu verbinden.");
                }
                else status("Zahlung bestätigt. Kontostand aktualisiert.");
            }
            catch
            {
                RequiresReconnect = true;
                status("Zahlung bestätigt; Kontostand unbekannt. Bitte neu verbinden und prüfen.");
            }
        }
        catch
        {
            if (sent && !succeeded)
            {
                RequiresReconnect = true;
                status("Zahlungsstatus unklar. Nicht erneut senden; neu verbinden und Kontostand prüfen.");
            }
            throw;
        }
        finally { expected = null; plan = null; IsBusy = false; }
    }

    private static TaskCompletionSource<bool> NewExpectation() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void CheckSession(Func<bool> valid)
    {
        if (!valid()) throw new InvalidOperationException("Die ursprüngliche Verbindung ist nicht mehr aktiv.");
    }

    private static bool IsPrompt(string text, PaymentPlan plan)
    {
        var match = Regex.Match(text,
            @"^\[HugoSMP\]\s+Zahlung von \$(?<display>[^\s]+)(?:\s+\(=\s*\$(?<expanded>[^\s)]+)\))?\s+an\s+(?<recipient>[A-Za-z0-9_]{3,16})\s+bestätigen mit:\s*/pay\s+(?<commandRecipient>[A-Za-z0-9_]{3,16})\s+(?<commandAmount>[^\s]+)\s+confirm\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && SameRecipient(match.Groups["recipient"].Value, plan) &&
            SameRecipient(match.Groups["commandRecipient"].Value, plan) &&
            SameAmount(match.Groups["display"].Value, plan.Amount) &&
            (!match.Groups["expanded"].Success || SameAmount(match.Groups["expanded"].Value, plan.Amount)) &&
            SameCommandAmount(match.Groups["commandAmount"].Value, plan.Amount);
    }

    private static bool IsReceipt(string text, PaymentPlan plan)
    {
        var match = Regex.Match(text, @"^\[HugoSMP\]\s+Du hast \$(?<amount>[^\s]+)\s+an\s+(?<recipient>[A-Za-z0-9_]{3,16})\s+gezahlt\.\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && SameRecipient(match.Groups["recipient"].Value, plan) && SameAmount(match.Groups["amount"].Value, plan.Amount);
    }

    private static bool SameRecipient(string value, PaymentPlan plan) => value.Equals(plan.Recipient, StringComparison.OrdinalIgnoreCase);
    private static bool SameCommandAmount(string text, decimal amount)
    {
        // Never guess whether a period in a command is decimal or a thousands separator.
        if (!Regex.IsMatch(text, @"^[0-9]+[kKmM]?$") ) return false;
        return SameAmount(text, amount);
    }
    private static bool SameAmount(string text, decimal expectedAmount)
    {
        var match = Regex.Match(text, @"^(?<number>(?:[0-9]{1,3}(?:\.[0-9]{3})+|[0-9]+)(?:,[0-9]{1,2})?)(?<suffix>[kKmM]?)$");
        if (!match.Success || !decimal.TryParse(match.Groups["number"].Value.Replace(".", "").Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return false;
        var multiplier = match.Groups["suffix"].Value.ToLowerInvariant() switch { "k" => 1000m, "m" => 1000000m, _ => 1m };
        try { return value * multiplier == expectedAmount; } catch (OverflowException) { return false; }
    }
}
