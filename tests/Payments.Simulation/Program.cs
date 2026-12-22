using System.Globalization;
using MccDesktop.Core.Payments;

static void Check(bool value) { if (!value) throw new Exception("Payment plan test failed."); }
static void Reject(Action action)
{
    try { action(); }
    catch (ArgumentException) { return; }
    catch (InvalidOperationException) { return; }
    throw new Exception("Invalid payment was accepted.");
}

CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
var plan = PaymentPlan.Create("papkarton_", 1234.99m);
Check(plan.Amount == 1234 && plan.Remainder == .99m);
Check(plan.RequestCommand == "/pay papkarton_ 1234");
Check(plan.ConfirmCommand == "/pay papkarton_ 1234 confirm");
Check(PaymentPlan.Create("abc", 1m).Remainder == 0);
Reject(() => PaymentPlan.Create("abc", .99m));
Reject(() => PaymentPlan.Create("abc", -1m));
Reject(() => PaymentPlan.Create("abc\n/pay bad 1", 100));
Reject(() => PaymentPlan.Create("a b", 100));
var controller = new PaymentController();
var sent = new List<string>();
var statuses = new List<string>();
int balanceCalls = 0, invalidations = 0;
await controller.ExecuteAsync("papkarton_", () => Task.FromResult(++balanceCalls == 1 ? 1000000.32m : .32m),
    p => p.Amount == 1000000m && p.Remainder == .32m, () => true,
    command =>
    {
        sent.Add(command);
        if (sent.Count == 1)
        {
            controller.ObserveLine("[HugoSMP] Zahlung von $1m (= $1.000.000) an anderer bestätigen mit: /pay anderer 1m confirm");
            Check(sent.Count == 1);
            controller.ObserveLine("[HugoSMP] Zahlung von $1m (= $1.000.000) an papkarton_ bestätigen mit: /pay papkarton_ 1m confirm");
        }
        else controller.ObserveLine("[HugoSMP] Du hast $1.000.000 an papkarton_ gezahlt.");
        return Task.CompletedTask;
    },
    () => { invalidations++; return Task.CompletedTask; }, statuses.Add);
Check(sent.SequenceEqual(new[] { "/pay papkarton_ 1000000", "/pay papkarton_ 1000000 confirm" }));
Check(balanceCalls == 2 && invalidations == 1 && !controller.RequiresReconnect && !controller.IsBusy);
Check(statuses.Last().Contains("aktualisiert"));
var uncertain = new PaymentController();
int commands = 0;
try
{
    await uncertain.ExecuteAsync("papkarton_", () => Task.FromResult(100m), _ => true, () => true,
        _ =>
        {
            commands++;
            uncertain.ObserveLine("[HugoSMP] Du hast $100 an papkarton_ gezahlt.");
            uncertain.ObserveLine("[HugoSMP] Zahlung von $100 an papkarton_ bestätigen mit: /pay papkarton_ 100 confirm");
            return Task.CompletedTask;
        }, () => Task.CompletedTask, _ => { });
    throw new Exception("Premature receipt was accepted.");
}
catch (InvalidOperationException) { }
Check(commands == 1 && uncertain.RequiresReconnect);
var mismatch = new PaymentController();
int mismatchBalances = 0;
await mismatch.ExecuteAsync("papkarton_", () => Task.FromResult(++mismatchBalances == 1 ? 100.25m : 100.25m),
    _ => true, () => true,
    command =>
    {
        mismatch.ObserveLine(command.EndsWith("confirm", StringComparison.Ordinal)
            ? "[HugoSMP] Du hast $100 an papkarton_ gezahlt."
            : "[HugoSMP] Zahlung von $100 an papkarton_ bestätigen mit: /pay papkarton_ 100 confirm");
        return Task.CompletedTask;
    }, () => Task.CompletedTask, _ => { });
Check(mismatch.RequiresReconnect && mismatchBalances == 2);
Console.WriteLine("Payment amount and command tests passed.");
