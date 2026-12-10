# Boratio

Privates, gemeinsames Live-Whiteboard für Freunde und Familie – als Web-App für Android und iOS.

**Stand: Meilenstein 7** – Profile (Name, Profilbild, Wiederherstellungscode mit QR-Code),
beliebig viele Boards im Hoch- oder Querformat, Einladen per Code, Mitglieder und Rechte,
Anzeige, wer gerade im Board ist, Live-Malen mit Stift (zehn Farben, vier Stärken), Schwamm
(vier Größen), Bilder aus der Galerie, Rückgängig/Wiederholen für die eigenen Aktionen, Board
leeren und Zoom mit zwei Fingern – in der gestalteten Oberfläche, hell und dunkel. Über HTTPS
lässt sich die App auf dem Handy installieren und auch ohne Verbindung öffnen und benutzen. Für
den Linux-Homeserver liegt ein Docker-Aufbau bei, der sich das HTTPS-Zertifikat selbst holt
(siehe „Umzug auf den Homeserver“).

## Voraussetzungen

- Windows-PC mit .NET SDK 10 (`dotnet --list-sdks` zeigt eine Version 10.x)

## Starten

```
start.cmd
```

Der Server läuft dann auf Port 5080. Am PC: <http://localhost:5080>

## Auf dem Handy testen (WLAN)

1. PC und Handy müssen im selben WLAN sein.
2. IP-Adresse des PCs ermitteln: `ipconfig` → „IPv4-Adresse“ des WLAN-Adapters, z. B. `192.168.0.197`.
3. Einmalig den Port in der Windows-Firewall freigeben (PowerShell **als Administrator**):

   ```powershell
   Set-NetConnectionProfile -InterfaceAlias "WLAN" -NetworkCategory Private
   New-NetFirewallRule -DisplayName "Boratio" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
   ```

   Die erste Zeile stellt das Heim-WLAN auf „Privates Netzwerk“ (Windows legt neue WLANs oft
   als „Öffentlich“ an, dann greift die Freigabe nicht). Die zweite gibt den Port nur in
   privaten Netzwerken frei.
4. Auf dem Handy im Browser öffnen: `http://192.168.0.197:5080` (eigene IP einsetzen).
5. Namen eingeben, ein Board erstellen und im Board über die drei Punkte → „Einladen“ den Code
   anzeigen.
6. Dieselbe Adresse auf einem zweiten Gerät öffnen, Namen eingeben und den Code unter „Code
   eingeben“ eintippen – Striche erscheinen live.

Bedienung: ein Finger malt, zwei Finger zoomen und verschieben. Am PC: linke Maustaste malt,
Mausrad zoomt, rechte Maustaste verschiebt. Ein Tipp auf Stift oder Schwamm blendet Farben und
Größen ein und wieder aus; die drei Punkte oben rechts zeigen Boardname und Mitglieder.

## Bilder

Der Bild-Knopf in der Werkzeugleiste öffnet die Galerie. Das gewählte Bild liegt zuerst lose in
der Mitte des sichtbaren Ausschnitts:

- **Verschieben:** mit einem Finger ziehen.
- **Drehen und Größe ändern:** mit zwei Fingern, oder mit einem Finger am runden Griff an der
  Bildecke. Beim Drehen rastet das Bild bei gerade und bei Vierteldrehungen ein. Am PC: Mausrad
  ändert die Größe, Umschalt + Mausrad dreht.
- **Platzieren** legt das Bild fest, **Abbrechen** nimmt es wieder weg. Solange es lose liegt,
  sehen es die anderen nicht.

Ein platziertes Bild lässt sich nicht mehr verschieben, drehen oder in der Größe ändern. Weg
bekommt man es nur mit dem Schwamm – er wischt wie bei Strichen genau das weg, worüber er fährt,
auch bei Bildern der anderen. Wer das Bild eingefügt hat, kann das Einfügen mit „Rückgängig“
zurücknehmen, wie jede eigene Aktion.

Bilder werden vor dem Hochladen auf höchstens 2000 Pixel Kantenlänge verkleinert und als JPEG
gespeichert (durchsichtige Stellen werden weiß).

## HTTPS mit eigener Domain

Installieren („Zum Home-Bildschirm“) und Offline brauchen HTTPS – Browser erlauben den dafür
nötigen Service Worker sonst nur auf `localhost`. Über `http://192.168…` läuft die App weiter wie
bisher, nur eben ohne Installation und ohne Offline.

Mit einer eigenen Domain gibt es ein echtes Zertifikat, und auf den Handys muss nichts
eingerichtet werden. Solange der Server nur im WLAN erreichbar ist, geht das so:

1. **Feste Adresse für den PC:** im Router einstellen, dass der PC immer dieselbe IP-Adresse
   bekommt (z. B. `192.168.0.197`).
2. **Name auf diese Adresse zeigen lassen:** beim Anbieter der Domain einen A-Eintrag anlegen,
   z. B. `boratio.meine-domain.de` → `192.168.0.197`. Der Name ist dann nur im eigenen WLAN
   erreichbar. Manche Router verwerfen solche Antworten als Schutz („DNS-Rebind-Schutz“, z. B.
   FRITZ!Box: Heimnetz → Netzwerk → Netzwerkeinstellungen); dort den Namen als Ausnahme eintragen.
3. **Zertifikat holen:** Let’s Encrypt stellt es kostenlos aus. Weil der Server aus dem Internet
   nicht erreichbar ist, muss der Nachweis über einen DNS-Eintrag laufen („DNS-01“), z. B. mit
   `win-acme` oder dem PowerShell-Modul `Posh-ACME`. Gebraucht werden am Ende zwei PEM-Dateien:
   die Zertifikatskette und der private Schlüssel. Das Zertifikat gilt 90 Tage; nach dem
   Erneuern den Server neu starten.
4. **Server einstellen** – in `src/Boratio.Server/appsettings.json` den Eintrag `"Urls"` ersetzen
   durch:

   ```json
   "Kestrel": {
     "Endpoints": {
       "Http": { "Url": "http://0.0.0.0:5080" },
       "Https": {
         "Url": "https://0.0.0.0:5443",
         "Certificate": { "Path": "C:\\zertifikate\\boratio-chain.pem", "KeyPath": "C:\\zertifikate\\boratio-key.pem" }
       }
     }
   },
   ```

   und unter `"Boratio"` zusätzlich `"RedirectToHttps": true` setzen, damit auch die alte
   HTTP-Adresse zur sicheren führt.
5. **Port freigeben** (PowerShell als Administrator):

   ```powershell
   New-NetFirewallRule -DisplayName "Boratio HTTPS" -Direction Inbound -Protocol TCP -LocalPort 5443 -Action Allow -Profile Private
   ```

6. Auf dem Handy `https://boratio.meine-domain.de:5443` öffnen.

Die Server-Einstellungen aus Schritt 4 sind mit einem Testzertifikat geprüft. Das Ausstellen
eines echten Zertifikats (Schritte 2 und 3) hängt vom Anbieter der Domain ab und ist hier nicht
getestet. Ein Wechsel der Adresse (von `http://192.168…` auf die Domain) ist für den Browser
eine neue Seite: Jedes Gerät meldet sich dort einmal mit dem Wiederherstellungscode an.

## Umzug auf den Homeserver (Linux, Docker)

Auf dem Homeserver laufen zwei Container: Boratio selbst und davor
[Caddy](https://caddyserver.com), der HTTPS übernimmt und sich das Zertifikat von Let’s Encrypt
selbst holt und erneuert. Gebraucht werden Docker mit dem Compose-Plugin, eine Domain und ein
Router, der Ports weiterleiten kann.

### 1. Programm auf den Server bringen

Den Projektordner auf den Server kopieren oder das Repository dort klonen, z. B. nach
`~/boratio`. Gebaut wird im Container; .NET muss auf dem Server nicht installiert sein.

### 2. Daten mitnehmen

1. Am Windows-PC: Offline-Änderungen auf den Handys vorher absenden (Board öffnen, solange der
   alte Server noch läuft) – was nur auf einem Gerät liegt, zieht nicht mit um.
2. Den Server am PC beenden.
3. Den ganzen Ordner `src\Boratio.Server\data` vom PC nach `~/boratio/data` auf dem Server
   kopieren, mit allem, was darin liegt (auch `boratio.db-wal` und `boratio.db-shm`, falls
   vorhanden).

Ohne alte Daten genügt `mkdir ~/boratio/data`. Der Ordner muss dem Benutzer gehören, unter dem
Boratio läuft (siehe `BORATIO_UID` unten); wer ihn selbst anlegt oder hineinkopiert, hat das
schon.

### 3. Einstellen

```
cd ~/boratio
cp .env.example .env
```

In `.env` eintragen:

| Eintrag               | Bedeutung                                                              |
|-----------------------|------------------------------------------------------------------------|
| `BORATIO_DOMAIN`      | Name, unter dem Boratio erreichbar ist, z. B. `boratio.meine-domain.de` |
| `BORATIO_ACCESS_CODE` | Zugangscode für neue Profile. Im Internet dringend empfohlen – sonst kann jeder, der die Adresse findet, ein Profil anlegen und Bilder hochladen. |
| `BORATIO_UID`, `BORATIO_GID` | Besitzer des Datenordners; `id -u` und `id -g` zeigen die Nummern (meist `1000`) |

### 4. Aus dem Internet erreichbar machen

1. **Name auf den Anschluss zeigen lassen:** beim Anbieter der Domain einen A-Eintrag auf die
   öffentliche IP-Adresse des Internetanschlusses anlegen. Wechselt die Adresse (bei den
   meisten Anschlüssen), einen DynDNS-Dienst einrichten – viele Router und Domain-Anbieter
   bringen einen mit. Ein A-Eintrag auf `192.168…` aus dem Abschnitt oben muss weg.
2. **Ports weiterleiten:** im Router die Ports 80 und 443 (TCP) auf den Homeserver leiten. Port
   80 braucht Let’s Encrypt für den Nachweis, außerdem führt er Besucher auf HTTPS.
3. Läuft auf dem Server eine Firewall, dort 80 und 443 freigeben (z. B. `sudo ufw allow 80,443/tcp`).

Hat der Anschluss keine eigene öffentliche IPv4-Adresse (DS-Lite, oft bei Kabel und Glasfaser),
funktioniert die Portweiterleitung nicht. Dann braucht es einen Tunnel oder ein VPN; das ist
hier nicht beschrieben.

### 5. Starten

```
docker compose up -d --build
```

Der erste Start dauert ein paar Minuten (das Programm wird gebaut). Danach ist Boratio unter
`https://boratio.meine-domain.de` erreichbar; das Zertifikat ist nach wenigen Sekunden da.
Nach einem Neustart des Servers starten beide Container von selbst.

- **Nachsehen, ob alles läuft:** `docker compose ps` und `docker compose logs -f`
- **Neue Version einspielen:** Projektordner aktualisieren, dann wieder
  `docker compose up -d --build`. Der Datenordner bleibt, wie er ist.
- **Sichern:** `docker compose stop boratio`, den Ordner `data` kopieren,
  `docker compose start boratio`.

### 6. Handys umstellen

Die neue Adresse ist für den Browser eine neue Seite: Auf jedem Gerät die neue Adresse öffnen,
den Wiederherstellungscode eingeben und die App neu „Zum Home-Bildschirm“ legen. Die alte
Verknüpfung kann weg.

Im eigenen WLAN zeigt der Name auf die öffentliche Adresse des eigenen Anschlusses. Die meisten
Router leiten das richtig nach innen. Klappt es nur von außen (Mobilfunk), im Router einen
lokalen DNS-Eintrag für den Namen auf die Adresse des Homeservers setzen.

### Was geprüft ist und was nicht

Geprüft ist die Fassung des Programms, die im Container läuft (der Browser-Test läuft gegen sie
durch), und die Einstellung für den Betrieb hinter Caddy (`Boratio:BehindProxy`). **Nicht
geprüft** sind das Bauen des Containers und das Zusammenspiel mit Caddy: Auf dem Windows-PC, auf
dem Boratio entwickelt wurde, ist kein Docker installiert. Schlägt `docker compose up` fehl,
steht die Ursache in der Ausgabe bzw. in `docker compose logs`.

Boratio ist im Container nur über Caddy erreichbar (kein eigener Port nach außen). Das muss so
bleiben: Mit `Boratio:BehindProxy` glaubt der Server den Angaben des Proxys zur Adresse des
Besuchers; direkt erreichbar, ließe sich damit die Begrenzung der Code-Versuche umgehen.

## Als App installieren

- **Android (Chrome):** Menü (drei Punkte) → „App installieren“ bzw. „Zum Startbildschirm
  hinzufügen“.
- **iPhone/iPad (Safari):** Teilen-Knopf → „Zum Home-Bildschirm“. Die installierte App hat auf
  iOS einen eigenen Speicher: Sie fragt beim ersten Start nach dem Profil – dort den
  Wiederherstellungscode eingeben.

## Ohne Verbindung

Die App merkt sich auf dem Gerät, was sie zuletzt vom Server geladen hat: sich selbst, das
Profil, die Board-Liste und von jedem geöffneten Board den letzten Stand samt den Bildern, die
dabei zu sehen waren. Damit lässt sie sich ohne Verbindung öffnen. Boards, die auf diesem Gerät
noch nie geöffnet waren, bleiben offline leer; Erstellen, Beitreten und Verwalten brauchen eine
Verbindung.

Offline kann man weiter malen, wischen, Bilder einfügen und das Board leeren. Diese Änderungen
bleiben auf dem Gerät („Offline · Änderungen warten“), auch wenn die App geschlossen wird.
„Rückgängig“ und „Wiederholen“ wirken offline auf das, was offline entstanden ist.

Sobald die Verbindung wieder da ist und das Board geöffnet wird:

- **Hat sich das Board inzwischen nicht verändert,** werden die Änderungen ohne Nachfrage
  gesendet (typisch: ein kurzes Funkloch).
- **Hat inzwischen jemand etwas geändert,** wird nichts gesendet. Die eigenen Änderungen liegen
  als Vorschau mit gestricheltem Rahmen über dem aktuellen Board. Mit einem Finger lassen sie
  sich als Ganzes an eine andere Stelle ziehen (zwei Finger zoomen und verschieben weiter das
  Board); Wischspuren wandern mit, und die Vorschau zeigt, was sie am neuen Ort wegwischen.
  **Absenden** schickt alles so ab, wie es liegt, **Verwerfen** wirft es weg. Bis dahin sehen
  die anderen nichts davon.

In der Board-Liste steht bei Boards mit wartenden Änderungen „Änderungen noch nicht gesendet“.
Wer sich auf einem Gerät abmeldet, löscht damit auch alles, was dort für offline gespeichert ist
– auch noch nicht gesendete Änderungen.

## Profile, Boards und Rechte

- **Kein Konto, kein Passwort.** Beim ersten Öffnen gibt man einen Namen ein und wählt, wenn
  man mag, ein Profilbild aus der Galerie. Das Gerät bleibt über ein Cookie angemeldet.
- **Wiederherstellungscode:** steht im Profil, auch als QR-Code. Auf einem weiteren Gerät gibt
  man ihn auf der Willkommensseite ein oder scannt den QR-Code mit der Kamera-App; dann hat das
  Gerät dasselbe Profil mit allen Boards. Mehrere Geräte gleichzeitig sind möglich. „Neuer Code“
  macht den alten ungültig und meldet alle anderen Geräte ab – auch ein Board, das dort gerade
  offen ist, schließt sich sofort.
- **Boards:** Wer ein Board erstellt, verwaltet es: umbenennen, Einladungscode erneuern,
  Mitglieder entfernen, die Rolle an ein anderes Mitglied übergeben, Board löschen. Mitglieder
  können malen, wischen, leeren, den Einladungscode sehen und das Board verlassen. Wer das Board
  erstellt hat, kann es nicht verlassen, sondern nur übergeben oder löschen.
- **Einladungscode:** Wer ihn eingibt, wird Mitglied. Wird jemand entfernt, erneuert sich der
  Code von selbst.
- **Zugangscode des Servers** (optional): Ist `Boratio:AccessCode` gesetzt, braucht man diesen
  Code, um ein neues Profil anzulegen. Für das Wiederherstellen eines Profils braucht man ihn
  nicht.

Der Wiederherstellungscode liegt lesbar in der Datenbank, damit das Profil ihn jederzeit anzeigen
kann. Wer den Datenordner lesen kann, kann also jedes Profil übernehmen.

## Konfiguration

Datei `src/Boratio.Server/appsettings.json`:

| Einstellung       | Bedeutung                                              | Standard              |
|-------------------|--------------------------------------------------------|-----------------------|
| `Urls`            | Adresse und Port, auf denen der Server lauscht         | `http://0.0.0.0:5080` |
| `Boratio:DataDir` | Datenordner (Datenbank, Profilbilder, Vorschaubilder, Bilder auf den Boards) | `data` |
| `Boratio:AccessCode` | Zugangscode für neue Profile; leer = jeder, der die Adresse kennt, darf ein Profil anlegen | leer |
| `Boratio:AttemptsPerMinute` | Wie oft pro Minute und Adresse ein Code (Zugang, Wiederherstellung, Einladung) probiert werden darf | `20` |
| `Boratio:RedirectToHttps` | Leitet Aufrufe über HTTP auf HTTPS um (nur sinnvoll, wenn HTTPS eingerichtet ist, siehe oben) | `false` |
| `Boratio:BehindProxy` | Der Server läuft hinter einem Proxy, der HTTPS übernimmt, und glaubt dessen Angaben zum Besucher (`X-Forwarded-For`, `X-Forwarded-Proto`). Im Docker-Aufbau eingeschaltet; sonst aus lassen. | `false` |

Alles lässt sich ohne Dateiänderung überschreiben: als Startargument
(`start.cmd --urls http://0.0.0.0:8080 --Boratio:DataDir D:\boratio-daten`) oder als
Umgebungsvariable (`Urls`, `Boratio__DataDir`, `Boratio__AccessCode`).

Alle Daten liegen im Datenordner (Standard: `src/Boratio.Server/data`). Wer ihn bei gestopptem
Server kopiert, hat alles gesichert.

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