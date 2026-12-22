# AutoSell simulation

Run from the repository root with the .NET 10 SDK.

```powershell
dotnet run --project tests/AutoSell.Simulation
```

This console test compiles the original AutoSell.cs directly with simulated MCC APIs and passes its output to the production controller. It uses no account, client process, network connection or real items. A failed check exits with a nonzero code. Actual MCC script compiler compatibility and live connection behavior require a separate integration test.
