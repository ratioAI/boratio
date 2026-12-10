# Boratio

[![CI](https://github.com/ratioAI/boratio/actions/workflows/ci.yml/badge.svg)](https://github.com/ratioAI/boratio/actions/workflows/ci.yml)

Gemeinsames Live-Whiteboard für Freunde und Familie, als installierbare Web-App für Android und
iOS. Was einer malt, sehen alle anderen im Board sofort, schon während der Strich entsteht.

**Demo:** <https://boratio.fink-alexander.de>. Sie schläft ohne Besucher ein und braucht dann
etwa eine Minute zum Aufwachen. Ihre Daten werden regelmäßig gelöscht.

## Was die App kann

- Profile ohne Konto und Passwort: Name eingeben, fertig. Auf ein weiteres Gerät kommt das
  Profil mit einem Wiederherstellungscode oder dessen QR-Code.
- Beliebig viele Boards im Hoch- oder Querformat, Einladen per Code, Mitglieder und Rechte.
- Stift in zehn Farben und vier Stärken, ein Schwamm, der genau das wegwischt, worüber er fährt,
  und Bilder aus der Galerie.
- Rückgängig und Wiederholen nur für die eigenen Aktionen, auch nach dem Schließen der App.
- Zoom bis zum Zehnfachen mit zwei Fingern, Striche bleiben scharf.
- Ohne Verbindung öffnen und weitermalen. Zurück im Netz wird nichts still überschrieben:
  Hat sich das Board inzwischen geändert, zeigt die App die eigenen Änderungen als Vorschau.
- Helle und dunkle Oberfläche nach Systemeinstellung.

Mehr dazu in [docs/funktionen.md](docs/funktionen.md).

## Technik

| Teil | Technik |
|---|---|
| Server | ASP.NET Core 10: Web-API, SignalR-Hub für die Live-Verbindung |
| Daten | SQLite über EF Core, alles in einem Datenordner |
| App | Blazor WebAssembly für die Seiten, JavaScript-Canvas für die Zeichenfläche |
| Offline | Service Worker und IndexedDB |
| Tests | xUnit gegen den echten Server im Speicher, dazu ein Browser-Test mit zwei simulierten Handys |
| Auslieferung | Docker, GitHub Actions, Demo bei Render |

## Aufbau

| Ordner               | Inhalt                                                                  |
|----------------------|-------------------------------------------------------------------------|
| `src/Boratio.Core`   | Regeln ohne Abhängigkeiten: Aktionsliste, Rückgängig, Einfrieren, Codes, Rechte |
| `src/Boratio.Server` | ASP.NET Core: Web-API, SignalR-Hub, SQLite, liefert die App aus         |
| `src/Boratio.Client` | Blazor WebAssembly; Zeichenfläche in `wwwroot/js/board.js`              |
| `tests`              | Automatische Tests                                                      |

### Wie ein Board gespeichert wird

Ein Board ist eine geordnete Liste von Aktionen: Strich, Wischspur (Schwamm), Bild, Leeren. Der
Server nummeriert jede Aktion; gezeichnet wird in dieser Reihenfolge. Eine Wischspur wischt alles
weg, was vor ihr in der Liste steht – so trifft der Schwamm eigene wie fremde Striche und Bilder,
und zwar genau dort, wo er entlangfährt.

- **Bilder:** Die Aktion enthält nur Lage, Größe, Drehung und die Nummer der Bilddatei; die Datei
  selbst liegt im Datenordner unter `images/<Board>/`. Eine einmal gespeicherte Lage wird nie
  geändert. Die Datei wird gelöscht, sobald ihre Aktion endgültig weg ist (zurückgenommen und
  danach weitergemalt, von einem alten „Leeren“ erfasst, Board gelöscht). Ein Bild, das nur
  weggewischt wurde, bleibt gespeichert – wer gewischt hat, kann das ja noch zurücknehmen.
- **Rückgängig** nimmt die eigene letzte Aktion aus der Liste (auch eine Wischspur oder ein
  Leeren – dann ist das Weggewischte wieder da). **Wiederholen** stellt sie an ihrem alten Platz
  wieder her. Eine neue Aktion beendet die Möglichkeit zum Wiederholen.
- Rückgängig reicht 50 eigene Aktionen zurück und bleibt auch nach dem Schließen der App erhalten.
- **Einfrieren:** Ältere Aktionen, die niemand mehr zurücknehmen kann, wandern in Blöcken von
  mindestens 250 in unveränderliche, komprimierte Pakete. Die App lädt diese Pakete einmal (der
  Browser darf sie dauerhaft behalten) und danach nur noch die wenigen neueren Aktionen. Mehr als
  etwa 1500 Aktionen bleiben nie „lebendig“ – dann friert auch ein, was jemand noch hätte
  zurücknehmen können.
- Striche in Arbeit werden nur weitergereicht; gespeichert wird erst der fertige Strich.

## Entscheidungen

Warum die App so gebaut ist, steht in kurzen Notizen unter [docs/adr](docs/adr):

1. [Ein Board ist eine Liste von Aktionen](docs/adr/0001-board-als-aktionsliste.md)
2. [Alte Aktionen frieren ein](docs/adr/0002-einfrieren.md)
3. [Offline-Änderungen kommen als Vorschau zurück](docs/adr/0003-offline-vorschau.md)
4. [Profile ohne Konto](docs/adr/0004-profile-ohne-konto.md)
5. [Blazor für die Seiten, JavaScript für die Zeichenfläche](docs/adr/0005-blazor-und-canvas.md)
6. [SQLite und ein Datenordner](docs/adr/0006-sqlite-datenordner.md)
7. [Demo-Modus als Einstellung](docs/adr/0007-demo-modus.md)

## Lokal starten

Gebraucht wird ein Windows-PC mit .NET SDK 10 (`dotnet --list-sdks` zeigt eine Version 10.x).

```
start.cmd
```

Der Server läuft dann auf <http://localhost:5080>. Wie man die App im WLAN auf dem Handy testet,
mit HTTPS betreibt oder auf einen eigenen Server umzieht, steht in [docs/betrieb.md](docs/betrieb.md).

## Tests

```
dotnet test
```

Zusätzlich gibt es einen Browser-Test, der zwei Handys simuliert (Profil anlegen, Board
erstellen, per Code beitreten, Malen, Schwamm, Rückgängig, Leeren, Bild einfügen, Zoom, Neuladen,
Verbindung weg und wieder da samt Vorschau, Verschieben, Absenden und Verwerfen, ein großes
Board mit 3000 Aktionen, Profil auf einem dritten Gerät wiederherstellen, Mitglied entfernen). Er braucht Node.js und Edge oder
Chrome und startet sich selbst einen Wegwerf-Server mit leerem Datenordner:

```
powershell -ExecutionPolicy Bypass -File tests\e2e\run.ps1
```

Findet er den Browser nicht, den Pfad in der Umgebungsvariable `BROWSER_EXE` angeben.

## Lizenz

[MIT](LICENSE)
