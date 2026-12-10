# Betrieb

Wie Boratio im WLAN, mit HTTPS, auf einem eigenen Server und als öffentliche Demo läuft.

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

## Als App installieren

- **Android (Chrome):** Menü (drei Punkte) → „App installieren“ bzw. „Zum Startbildschirm
  hinzufügen“.
- **iPhone/iPad (Safari):** Teilen-Knopf → „Zum Home-Bildschirm“. Die installierte App hat auf
  iOS einen eigenen Speicher: Sie fragt beim ersten Start nach dem Profil – dort den
  Wiederherstellungscode eingeben.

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

Das Bauen des Containers läuft bei jedem Push in GitHub Actions, und die Fassung des Programms,
die im Container läuft, besteht den Browser-Test. Die Einstellung für den Betrieb hinter einem
Proxy (`Boratio:BehindProxy`) ist mit Tests abgedeckt. **Nicht geprüft** ist das Zusammenspiel
mit Caddy auf einem eigenen Server. Schlägt `docker compose up` fehl, steht die Ursache in der
Ausgabe bzw. in `docker compose logs`.

Boratio ist im Container nur über Caddy erreichbar (kein eigener Port nach außen). Das muss so
bleiben: Mit `Boratio:BehindProxy` glaubt der Server den Angaben des Proxys zur Adresse des
Besuchers; direkt erreichbar, ließe sich damit die Begrenzung der Code-Versuche umgehen.

## Öffentliche Demo

Mit `Boratio:Demo=true` lässt sich die App gefahrlos öffentlich zeigen:

- Die Willkommensseite bekommt den Knopf „Demo ausprobieren“. Er legt ein Gastprofil und ein
  eigenes Board mit einer kleinen Zeichnung an und öffnet es.
- Bilder auf Boards und Profilbilder sind abgeschaltet. Der Server lehnt sie ab, die Oberfläche
  zeigt die Knöpfe nicht.
- Es gibt höchstens 200 Profile, und jedes Profil kann höchstens 3 Boards erstellen.
- Jeder Besucher sieht nur seine eigenen Boards. Ein gemeinsames öffentliches Board gibt es nicht.

Die Demo soll ihre Daten regelmäßig verlieren. Am einfachsten geht das mit einem Datenordner,
der einen Neustart nicht überlebt.

### Auf Render

`render.yaml` beschreibt die Demo als kostenlosen Dienst bei [Render](https://render.com): Render
baut den `Dockerfile` bei jedem Push auf `main` und startet die App im Demo-Modus. Ohne Besucher
legt Render den Dienst nach 15 Minuten schlafen; beim Aufwachen ist der Datenordner leer. Das
Aufwachen dauert etwa eine Minute.

Damit Besucher nicht warten müssen, kann eine andere Website den Dienst vorab wecken: Sie ruft
im Hintergrund `https://<Adresse der Demo>/api/health` auf. Welche Website die Antwort lesen
darf, steht in `Boratio:HealthOrigin`.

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
| `Boratio:Demo` | Öffentliche Demo: Einstieg mit einem Tipp, keine Uploads, höchstens 200 Profile und 3 Boards je Profil (siehe „Öffentliche Demo“) | `false` |
| `Boratio:HealthOrigin` | Adresse einer anderen Website, die `/api/health` aus dem Browser abfragen darf, z. B. `https://meine-seite.de`; leer = keine | leer |

Alles lässt sich ohne Dateiänderung überschreiben: als Startargument
(`start.cmd --urls http://0.0.0.0:8080 --Boratio:DataDir D:\boratio-daten`) oder als
Umgebungsvariable (`Urls`, `Boratio__DataDir`, `Boratio__AccessCode`).

Alle Daten liegen im Datenordner (Standard: `src/Boratio.Server/data`). Wer ihn bei gestopptem
Server kopiert, hat alles gesichert.
