# 3. Offline-Änderungen kommen als Vorschau zurück

## Ausgangslage

Die App soll ohne Verbindung benutzbar sein: öffnen, den letzten Stand sehen, weitermalen. Kommt
die Verbindung zurück, kann sich das Board inzwischen geändert haben. An der Stelle, an der
jemand offline seine Einkaufsliste geschrieben hat, steht dann vielleicht schon etwas anderes.

## Entscheidung

Offline-Änderungen bleiben auf dem Gerät (IndexedDB), auch wenn die App geschlossen wird. Sobald
das Board wieder mit Verbindung geöffnet wird, gibt es zwei Fälle:

- **Das Board ist unverändert.** Die Änderungen gehen ohne Nachfrage an den Server. Das ist der
  häufige Fall, ein kurzes Funkloch.
- **Jemand anderes hat etwas geändert.** Nichts wird gesendet. Die eigenen Änderungen liegen als
  Vorschau über dem aktuellen Board. Man kann sie als Ganzes verschieben, absenden oder verwerfen.

Ob sich das Board geändert hat, erkennt das Gerät an den Nummern der Aktionen und Pakete, die
der Server beim Öffnen meldet. Eigene Aktionen, die den Server kurz vor dem Abriss noch
erreicht haben, zählen nicht als fremde Änderung.

## Alternativen

- **Automatisch anhängen.** Mit der Aktionsliste technisch am einfachsten: Die Offline-Aktionen
  kommen ans Ende. Dann übermalt aber jemand unbemerkt, was andere inzwischen gezeichnet haben.
- **Der letzte Stand gewinnt.** Verwirft Arbeit, ohne dass es jemand merkt.

## Folgen

- Mehr Oberfläche: Vorschau, Verschieben, zwei Knöpfe. Der Browser-Test spielt alle Fälle durch.
- Bilder, die offline eingefügt wurden, liegen bis zum Absenden ebenfalls auf dem Gerät.
- Wer sich auf einem Gerät abmeldet, löscht dort auch die nicht gesendeten Änderungen.
