namespace MccDesktop.Core.AutoSell;

public enum AutoSellState
{
    Unavailable, NotLoaded, Loading, Previewing, Ready, Running, SellingOnce,
    Stopping, Stopped, Error, Unknown
}

public enum AutoSellAction { Load, Preview, Start, Once, Stop, Status, ItemFilter, Balance, BalanceInvalidate }

public sealed record AutoSellSnapshot(
    AutoSellState State,
    int? Filled,
    decimal? Balance,
    decimal SessionRevenue,
    int Sales,
    bool PreviewValid,
    string Status,
    string? FilterMode = null,
    IReadOnlyList<string>? FilterItems = null,
    string BalanceRequestId = "",
    string BalanceRequestStatus = "")
{
    public const int Capacity = 35;
}
