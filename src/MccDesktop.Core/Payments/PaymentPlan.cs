using System.Globalization;

namespace MccDesktop.Core.Payments;

/// <summary>Immutable command data for a transfer. Sending and server confirmation are handled separately.</summary>
public sealed record PaymentPlan
{
    public string Recipient { get; }
    public decimal Amount { get; }
    public decimal Remainder { get; }
    public string RequestCommand { get; }
    public string ConfirmCommand => RequestCommand + " confirm";

    private PaymentPlan(string recipient, decimal amount, decimal remainder)
    {
        Recipient = recipient;
        Amount = amount;
        Remainder = remainder;
        RequestCommand = $"/pay {recipient} {amount.ToString("0", CultureInfo.InvariantCulture)}";
    }

    public static PaymentPlan Create(string recipient, decimal balance)
    {
        if (recipient is null || recipient.Length is < 3 or > 16 ||
            recipient.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Bitte einen gültigen Minecraft-Nutzernamen eingeben.", nameof(recipient));
        if (balance < 0) throw new ArgumentOutOfRangeException(nameof(balance));
        decimal amount = decimal.Floor(balance);
        if (amount < 1) throw new InvalidOperationException("Der Kontostand enthält keinen auszahlbaren ganzen Betrag.");
        return new PaymentPlan(recipient, amount, balance - amount);
    }
}
