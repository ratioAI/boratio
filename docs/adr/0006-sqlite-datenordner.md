# 6. SQLite und ein Datenordner

## Ausgangslage

Der Server läuft zuerst auf einem Windows-PC im WLAN und zieht später auf einen eigenen
Linux-Server um. Es gibt eine Handvoll Nutzer. Umziehen und Sichern sollen ohne
Datenbank-Werkzeuge gehen.

## Entscheidung

Alles, was der Server behält, liegt in einem Ordner (`Boratio:DataDir`): die SQLite-Datenbank,
Profilbilder, Vorschaubilder und die Bilder auf den Boards. Das Schema verwaltet EF Core mit
Migrationen, die beim Start laufen. Die Datenbank arbeitet im WAL-Modus.

## Alternativen

- **PostgreSQL.** Ein zweiter Dienst mit eigener Sicherung und eigenem Umzug, für wenige
  Nutzer ohne Gegenwert.
- **Bilder in der Datenbank.** Ein Ort weniger, aber eine schnell wachsende Datei.

## Folgen

- Sichern heißt: Server stoppen, Ordner kopieren. Umziehen genauso.
- Es kann nur eine Instanz des Servers geben. Die Sperren je Board und die Liste, wer gerade
  im Board ist, leben im Speicher dieses einen Prozesses.
