using System.Text.Json;

namespace MccDesktop.Core.AutoSell;

public static class AutoSellEventParser
{
    public static bool TryParse(string line, string sessionId, out AutoSellSnapshot? snapshot)
    {
        snapshot = null;
        var prefix = $"[MCCGUI:{sessionId}]";
        if (string.IsNullOrEmpty(sessionId) || !line.StartsWith(prefix, StringComparison.Ordinal)
            || line.Length > 8192) return false;

        try
        {
            using var document = JsonDocument.Parse(line.AsMemory(prefix.Length));
            var data = document.RootElement;
            if (data.GetProperty("version").GetInt32() != 1 ||
                data.GetProperty("capacity").GetInt32() != AutoSellSnapshot.Capacity) return false;

            var name = data.GetProperty("state").GetString();
            if (!Enum.TryParse<AutoSellState>(name, out var state) || !Enum.IsDefined(state) ||
                name != state.ToString() || state is AutoSellState.Loading or AutoSellState.Stopping
                or AutoSellState.Unknown) return false;

            var filled = data.GetProperty("filled").Deserialize<int?>();
            var balance = data.GetProperty("balance").Deserialize<decimal?>();
            var revenue = data.GetProperty("sessionRevenue").GetDecimal();
            var sales = data.GetProperty("sales").GetInt32();
            var valid = data.GetProperty("previewValid").GetBoolean();
            var status = data.GetProperty("status").GetString();
            var filterMode = data.GetProperty("filterMode").GetString();
            var filterItems = data.GetProperty("filterItems").Deserialize<string[]>();
            var balanceRequestId = data.GetProperty("balanceRequestId").GetString();
            var balanceRequestStatus = data.GetProperty("balanceRequestStatus").GetString();
            if (filled is < 0 or > AutoSellSnapshot.Capacity || balance < 0 || revenue < 0 ||
                sales < 0 || string.IsNullOrWhiteSpace(status) || filterMode is not ("all" or "selected") ||
                filterItems is null || filterItems.Length > 256 || filterItems.Any(item => string.IsNullOrEmpty(item) ||
                    item.Length > 128 || item.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) ||
                (filterMode == "all" && filterItems.Length != 0) ||
                balanceRequestId is null || balanceRequestId.Length > 64 ||
                balanceRequestId.Any(c => !char.IsAsciiLetterOrDigit(c)) ||
                balanceRequestStatus is not ("" or "pending" or "success" or "timeout" or "denied" or "invalidated") ||
                (balanceRequestStatus != "" && balanceRequestId.Length == 0) ||
                (balanceRequestStatus == "success" && balance is null)) return false;

            snapshot = new(state, filled, balance, revenue, sales, valid, status, filterMode, filterItems,
                balanceRequestId, balanceRequestStatus);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException
                                   or KeyNotFoundException or FormatException)
        {
            return false;
        }
    }
}
