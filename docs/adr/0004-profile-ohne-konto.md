# 4. Profile ohne Konto

## Ausgangslage

Die App ist für einen kleinen Kreis gedacht: Freunde und Familie. Niemand soll eine
E-Mail-Adresse angeben oder sich ein Passwort merken müssen. Trotzdem muss ein Profil auf ein
neues Handy umziehen können.

## Entscheidung

- Ein Profil besteht aus einem Namen und, wenn man mag, einem Bild.
- Ein Gerät bleibt über ein langes Zufallsgeheimnis in einem HttpOnly-Cookie angemeldet. Der
  Server speichert davon nur den SHA-256-Hash.
- Jedes Profil hat einen Wiederherstellungscode aus 12 Zeichen (ohne die leicht verwechselbaren
  0, 1, I, L und O). Wer ihn auf einem anderen Gerät eingibt oder als QR-Code scannt, hat dort
  dasselbe Profil.
- „Neuer Code“ macht den alten ungültig und meldet alle anderen Geräte sofort ab.
- Codes lassen sich nicht durchprobieren: 20 Versuche je Minute und Adresse.

Der Wiederherstellungscode liegt lesbar in der Datenbank, damit das Profil ihn jederzeit
anzeigen kann.

## Alternativen

- **Konten mit Passwort.** Sicherer gegen einen gestohlenen Datenordner, aber mit Registrierung,
  Passwort-Regeln und einem Weg zum Zurücksetzen, der wieder eine E-Mail-Adresse braucht.
- **Code nur einmal anzeigen und gehasht speichern.** Schützt den Code im Datenordner. Wer ihn
  nicht notiert hat, verliert dann aber mit dem Handy auch das Profil.

## Folgen

- Wer den Datenordner lesen kann, kann jedes Profil übernehmen. Der Ordner gehört deshalb nur
  dem Benutzer, unter dem der Server läuft.
- Ist der Server aus dem Internet erreichbar, sollte ein Zugangscode für neue Profile gesetzt
  sein (`Boratio:AccessCode`).
