# 5. Blazor für die Seiten, JavaScript für die Zeichenfläche

## Ausgangslage

Server und App sollen in C# entstehen und Regeln und Datenformate teilen. Malen mit dem Finger
muss sich aber sofort anfühlen: Der Browser liefert dabei viele Zeigerereignisse pro Sekunde.

## Entscheidung

- Seiten, Formulare und Navigation sind Blazor WebAssembly. `Boratio.Core` mit den Regeln und
  den Datenformaten der Web-API wird von Server und App benutzt.
- Die Zeichenfläche ist ein eigenes JavaScript-Modul (`wwwroot/js/board.js`). Es zeichnet auf
  ein Canvas, hält die SignalR-Verbindung zum Board und kümmert sich um den Offline-Speicher.
- Blazor und das Modul reden nur über wenige Aufrufe miteinander: Werkzeug setzen, Rückgängig,
  Status melden.

## Alternativen

- **Alles in Blazor.** Jedes Zeigerereignis müsste die Grenze zwischen JavaScript und .NET
  überqueren. Das kostet beim Malen spürbar Zeit.
- **Alles in einem JavaScript-Framework.** Kein geteilter C#-Code mehr, und eine zweite
  Werkzeugkette.
- **Blazor Server.** Braucht eine dauerhafte Verbindung und schließt Offline aus.

## Folgen

- Zwei Sprachen in der App. `board.js` ist mit rund 1800 Zeilen die größte Datei, ohne
  Build-Schritt, mit Typprüfung über `// @ts-check` und JSDoc.
- Der erste Aufruf lädt die .NET-Laufzeit, einige Megabyte. Danach hält der Service Worker
  die App auf dem Gerät.
