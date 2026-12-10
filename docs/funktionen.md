# Funktionen im Einzelnen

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
