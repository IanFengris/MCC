# MCC Desktop

Eine Windows-Oberfläche für den vorhandenen Minecraft Console Client. Das Fenster startet zunächst ohne Verbindung. Mit **Verbinden** startet MCC im Hintergrund. Nach dem Beitritt kann das AutoSell-Skript manuell geladen werden. Die Vorschau öffnet das Verkaufsmenü. Start und einmaliger Verkauf verlangen eine Bestätigung.

## Start und Entwicklung

Die Dateien `MinecraftClient.ini`, `AutoSell.cs` und die MCC-EXE gehören in dasselbe Verzeichnis wie die veröffentlichte Anwendung. Die Anwendung verwendet dieses Verzeichnis als Arbeitsverzeichnis. Während der Entwicklung kann das MCC-Verzeichnis angegeben werden:

```powershell
dotnet run --project src/MccDesktop -- --mcc-directory .
```

Mit `dotnet build MccDesktop.sln` wird die Lösung gebaut. Der MCC-Prozess und das AutoSell-Protokoll befinden sich im Core-Projekt, die Windows-Oberfläche im WPF-Projekt. Die bestehende MCC-Konfiguration und Anmeldung werden von MCC verwaltet.

Die Anzeige des Kontostands beruht auf den vom Skript bestätigten Meldungen. Andere Transaktionen auf dem Server können den tatsächlichen Kontostand verändern. Das Skript kann Gegenstände aus dem Hauptinventar und der Hotbar verkaufen.

## Mehrere Konten

Jedes Konto braucht einen eigenen MCC-Arbeitsordner mit einer eigenen MCC-EXE, `MinecraftClient.ini` und der aktuellen `AutoSell.cs`. Richte Anmeldung, Server und Inventarverarbeitung für jedes Konto separat ein. Kopiere keine Zugangsdaten oder Token-Caches zwischen Konten. Über **Konto hinzufügen** wählst du den jeweiligen Ordner aus. Danach kann jedes Konto einzeln verbunden und über die Kontenauswahl gesteuert werden. Ein Wechsel der Auswahl trennt andere Konten nicht; ihre gestarteten Makros laufen weiter.

Die zusätzlichen Ordnerpfade werden lokal in `MccDesktop.accounts.json` neben der Anwendung gespeichert. Diese Datei kann persönliche Ordnernamen enthalten und gehört nicht in Weitergabe-Archive. Beim Beenden versucht die Oberfläche alle laufenden MCC-Prozesse gleichzeitig zu stoppen. Konten und Verkäufe wurden noch nicht mit echten Anmeldungen oder einem Server getestet.

Der Button zum Aktualisieren des Guthabens funktioniert nur bei geladenem und gestopptem AutoSell. Die Anzeige kann durch andere Transaktionen veralten. Da die Serverantwort keine Anfragekennung enthält, kann eine verzögerte Antwort nicht in jedem Fall sicher zugeordnet werden. Nach einem unklaren Abruf ist gegebenenfalls eine neue Verbindung nötig.

## Guthaben auszahlen

Die Auszahlung ist auf das angegebene HugoSMP-Nachrichtenformat ausgelegt. Bei geladenem und gestopptem AutoSell einen Minecraft-Empfänger eintragen und **Alles auszahlen** wählen. Die Oberfläche fragt den Kontostand ab und zeigt Konto, Empfänger, ganzzahligen Betrag und verbleibende Cent zur Bestätigung. Sie wartet nach `/pay` auf die passende Serveraufforderung, sendet dann den Bestätigungsbefehl und fragt nach passender Quittung den Kontostand erneut ab. Bei unklarer Antwort wird nicht automatisch wiederholt; vor einem erneuten Versuch bitte Kontostand und Transaktionen prüfen und neu verbinden. Manuelle Zahlungs- und Guthabenbefehle sperren die automatische Auszahlung bis zur nächsten Verbindung.

Diese Funktion wurde mit simulierten Nachrichten, jedoch noch nicht auf dem echten Server getestet. Servernachrichten besitzen keine eindeutige Transaktionskennung; die Oberfläche kann deshalb nicht jede verspätete oder doppelte Nachricht zweifelsfrei zuordnen. Die lokal gespeicherte `MccDesktop.recipients.json` enthält Empfänger und Ordnerpfade und gehört ebenfalls nicht in Weitergabe-Archive.

## AutoSell-Itemfilter

1. Verbinde dich und lade das AutoSell-Skript manuell. Nach jedem Laden muss der Filter erneut ?bernommen werden; er wird nicht dauerhaft gespeichert.
2. W?hle **Alle Items verkaufen** oder **Nur ausgew?hlte Items**. Bei der Auswahl gib die exakten MCC-`ItemType`-Namen ein, zum Beispiel `Diamond Emerald`, getrennt durch Leerzeichen oder Kommas. Das Wort `all` ist in der Einzelauswahl nicht erlaubt. Die Filterauswahl mit **Filter ?bernehmen** an das Skript senden.
3. Warte die Best?tigung ab und f?hre danach die **Vorschau** erneut aus. ?nderungen an der Eingabe erfordern ein erneutes ?bernehmen und eine neue Vorschau. Erst danach sind Start und einmaliger Verkauf freigegeben.

Die Auswahl betrifft Gegenst?nde im Hauptinventar und in der Hotbar. Das Verkaufsmen? besitzt 35 Pl?tze; der tats?chliche Verkauf h?ngt vom Servermen? und den dort angebotenen Gegenst?nden ab. Auch bei einer Auswahl kann ein Verkauf wertvoll sein: Pr?fe vor der Best?tigung, welche Gegenst?nde du freigibst.

Die GUI-Integration und das Skript wurden nicht mit einer echten Anmeldung und einem Live-Verkauf auf dem Server getestet. Die Funktion h?ngt von der verwendeten MCC-Version, den `ItemType`-Namen und dem Aufbau des Servermen?s ab.
