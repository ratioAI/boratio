# 2. Alte Aktionen frieren ein

## Ausgangslage

Die Aktionsliste aus Notiz 1 wächst unbegrenzt. Jedes Öffnen eines Boards müsste alle Aktionen
laden und nachzeichnen. Gleichzeitig müssen die neuesten Aktionen veränderlich bleiben, weil
ihre Urheber sie noch zurücknehmen können.

## Entscheidung

Aktionen, die niemand mehr zurücknehmen kann, wandern in Blöcken von mindestens 250 in
unveränderliche, komprimierte Pakete. Rückgängig reicht 50 eigene Aktionen zurück. Mehr als
1500 Aktionen bleiben nie veränderlich, dann friert auch ein, was jemand noch hätte zurücknehmen
können.

Die Nummer eines Pakets wird nie wiederverwendet. Der Server liefert Pakete deshalb mit
`Cache-Control: immutable` aus, und der Browser lädt jedes nur einmal.

## Alternativen

- **Immer alles laden.** Einfach, aber ein viel benutztes Board öffnet immer langsamer.
- **Ein Standbild als Zwischenstand.** Schnell zu laden, aber beim Zoomen unscharf.

## Folgen

- Ein Board mit 3000 Aktionen kommt als wenige Pakete plus die neuesten Aktionen. Der
  Browser-Test prüft, dass es auf einem Arbeits-PC in unter vier Sekunden scharf dasteht.
- Was eingefroren ist, lässt sich nicht mehr zurücknehmen.
- Ein „Leeren“ erlaubt es, alles davor beim nächsten Einfrieren endgültig wegzuwerfen.
