# 7. Demo-Modus als Einstellung

## Ausgangslage

Die App ist für Leute gebaut, die sich kennen. Als öffentliche Demo kann sie jeder öffnen.
Ohne Vorkehrung könnte jeder Bilder hochladen und beliebig viele Profile und Boards anlegen.

## Entscheidung

Eine einzige Einstellung, `Boratio:Demo`, ändert die Regeln des Servers:

- Ein Tipp auf „Demo ausprobieren“ legt ein Gastprofil und ein eigenes Board an.
- Bilder auf Boards und Profilbilder lehnt der Server ab.
- Höchstens 200 Profile, höchstens 3 Boards je Profil.

Die Demo bewahrt nichts auf. Sie läuft bei Render ohne dauerhafte Festplatte, jeder Neustart
beginnt mit einem leeren Datenordner. Ohne die Einstellung verhält sich der Server wie vorher.

## Alternativen

- **Ein eigener Zweig für die Demo.** Läuft mit der Zeit auseinander, und die Demo zeigt dann
  nicht mehr den Code im Hauptzweig.
- **Ein gemeinsames Board für alle Besucher.** Zeigt das gemeinsame Malen sofort, aber auch,
  was Fremde dort hinterlassen.
- **Zugangscode nur für Eingeladene.** Kein Umbau nötig, aber eine Hürde vor dem Ausprobieren.

## Folgen

- Im Server gibt es wenige Stellen mit `if (demo.Enabled)`, alle in `Api.cs`. Tests prüfen
  jede Regel mit und ohne die Einstellung.
- Die Demo zeigt keine Bilder. Wer gemeinsames Malen sehen will, öffnet das Board mit dem
  Einladungscode auf einem zweiten Gerät.
