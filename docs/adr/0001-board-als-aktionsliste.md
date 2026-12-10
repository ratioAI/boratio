# 1. Ein Board ist eine Liste von Aktionen

## Ausgangslage

Mehrere Leute malen gleichzeitig auf demselben Board. Der Schwamm soll wie ein echter Schwamm
genau das wegwischen, worüber er fährt, auch fremde Striche und Bilder. Rückgängig soll nur die
eigenen Aktionen betreffen. Striche müssen auch bei zehnfachem Zoom scharf bleiben.

## Entscheidung

Ein Board ist eine geordnete Liste von Aktionen: Strich, Wischspur, Bild, Leeren. Der Server
vergibt jeder Aktion eine fortlaufende Nummer, und jedes Gerät zeichnet die Liste in dieser
Reihenfolge nach. Eine Wischspur löscht beim Nachzeichnen alles, was vor ihr in der Liste steht.

Änderungen an einem Board laufen auf dem Server streng nacheinander (eine Sperre je Board in
`BoardLocks`). Die Regeln für Rückgängig, Wiederholen und Einfrieren stehen ohne Abhängigkeiten
in `Boratio.Core/ActionListRules.cs`.

## Alternativen

- **Ein Pixelbild auf dem Server.** Der Schwamm wäre trivial. Dafür gäbe es keinen scharfen Zoom,
  viel mehr Daten und kein Rückgängig je Person.
- **Objekte, die der Schwamm zerschneidet.** Jede Wischspur müsste fremde Striche geometrisch
  teilen. Das ist aufwendig und fehleranfällig, und Rückgängig müsste die Teile wieder verbinden.
- **CRDT.** Lohnt sich, wenn Geräte ohne Server zusammenführen. Hier ordnet der Server ohnehin
  alles, also reicht seine Reihenfolge als einzige Regel.

## Folgen

- Die Reihenfolge auf dem Server entscheidet jeden Konflikt. Zwei gleichzeitige Striche liegen
  übereinander, der spätere oben.
- Rückgängig nimmt eine Aktion aus der Liste. Nimmt jemand eine Wischspur zurück, ist das
  Weggewischte wieder da.
- Die Liste wächst mit jeder Aktion. Wie sie klein bleibt, steht in Notiz 2.
