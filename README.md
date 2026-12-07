# Lock Monitor

Kleines Windows-Tray-Tool: Ausgewählte Monitore werden für den Mauszeiger gesperrt. Der Zeiger
stoppt an der Kante, als wäre dort der Bildschirm zu Ende. Nur solange du **Strg gedrückt hältst**,
kommt die Maus auf den gesperrten Monitor.

## Bedienung

1. `LockMonitor.exe` starten. Rechts unten im Infobereich erscheint ein Monitor-Symbol.
2. Rechtsklick auf das Symbol und unter **Gesperrte Monitore** den gewünschten Monitor anhaken.
   **Monitore identifizieren** blendet auf jedem Bildschirm seine Nummer ein.
3. Wechseln: **Strg gedrückt halten** und die Maus auf den gesperrten Monitor bewegen.

Regeln:

- **Betreten** eines gesperrten Monitors geht nur mit gedrückter Taste.
- Bist du drauf, kannst du die Taste loslassen. Die Maus bewegt sich dort frei und kann den Monitor
  jederzeit verlassen. Zurück geht es danach nur wieder mit gedrückter Taste.
- Die Taste wird nur abgefragt, nicht abgefangen. Strg funktioniert in allen Programmen ganz normal weiter.

| Symbol | Bedeutung |
|---|---|
| rot, Schloss zu | Sperre aktiv |
| grün, Schloss offen | Sperre ausgeschaltet (Menü „Sperre aktiv“ oder Doppelklick auf das Symbol) |
| grau | kein Monitor gewählt bzw. inaktiv |

Weitere Menüpunkte:

- **Zum Wechseln gedrückt halten:** Strg, Strg rechts, Umschalt oder Strg + Umschalt.
  *Strg rechts* ist praktisch, wenn du die linke Strg-Taste oft beim Arbeiten mit der Maus hältst.
- **Mit Windows starten**

## Verhalten im Detail

- Mehrere Monitore können gleichzeitig gesperrt werden, mindestens einer bleibt immer frei.
- Die Monitore werden über ihren Geräte-Pfad gespeichert (Modell plus Anschluss). Die Sperre
  übersteht also Neustarts und Umsortieren. Ist der Monitor nicht angeschlossen (z.B. Laptop
  abgedockt), ist keine Sperre aktiv. Beim Wiederanstecken greift sie automatisch.
- Änderungen an Auflösung, Skalierung oder Anordnung werden sofort übernommen.
- Wird ein Monitor gesperrt, während die Maus darauf steht, darf sie bleiben (wie nach einem Wechsel mit Strg).

## Technik

- Low-Level-Maus-Hook (`WH_MOUSE_LL`) auf eigenem Thread: Bewegungen in einen gesperrten Monitor
  werden verworfen, solange die Freigabe-Taste nicht gedrückt ist (`GetAsyncKeyState`). Der Zeiger
  gleitet dann an der Kante entlang.
- **„Einfache Cursorbewegung zwischen Anzeigen“** (Windows 11) wird berücksichtigt. Windows lässt den
  Zeiger dabei über Lücken neben versetzten Monitoren springen. Lock Monitor erkennt, auf welchem
  Monitor der Sprung landen würde, und blockiert ihn, wenn das der gesperrte ist. Sprünge zu freien
  Monitoren funktionieren weiter.
- Der Zeiger gilt nur dann als „schon auf dem gesperrten Monitor“, wenn er auch erlaubt dorthin kam.
  Landet er auf anderem Weg dort (Sprung, andere Programme), wird er sofort zurückgesetzt.
- Polling-Absicherung (~alle 15 ms): fängt ab, was am Hook vorbeigeht, z.B. `SetCursorPos` anderer
  Programme, Eingaben in Admin-Fenstern oder einen Hook, den Windows entfernt hat (er wird dann neu installiert).
- Per-Monitor-DPI-aware (V2): alle Koordinaten sind echte Pixel, auch bei 150 % Skalierung.
- .NET Framework 4.8. Ist in Windows 10/11 enthalten, keine Installation nötig.

## Grenzen

- **Monitor in der Mitte:** Sperrst du einen Monitor, der zwischen zwei anderen liegt, kommst du
  ohne Taste auch nicht auf den Monitor dahinter, weil der einzige Weg dorthin über den gesperrten führt.
- Fenster lassen sich weiterhin per Tastatur (Win+Umschalt+Pfeil) auf den gesperrten Monitor schieben.
  Gesperrt wird nur der Mauszeiger.
- Über Fenstern, die als Administrator laufen, sieht ein normaler Hook ggf. keine Eingaben. Dann greift
  die Polling-Absicherung, und der Zeiger kann für einen Moment über die Kante rutschen, bevor er zurückspringt.
- Ist in Windows „Zeigerposition beim Drücken von Strg anzeigen“ (oder PowerToys „Find My Mouse“)
  aktiv, erscheinen beim Wechseln die Kreise. Dann besser *Strg rechts* oder *Umschalt* wählen.

## Dateien

- Einstellungen: `%APPDATA%\LockMonitor\settings.ini`
- Fehlerprotokoll (nur bei Problemen): `%APPDATA%\LockMonitor\lockmonitor.log`
- `LockMonitor.exe --list` zeigt die erkannten Monitore mit Koordinaten in der Konsole.

## Bauen

```powershell
dotnet build -c Release
# Ergebnis: bin\Release\net48\LockMonitor.exe (+ LockMonitor.exe.config)
```

Für den Autostart die EXE besser an einen festen lokalen Ort kopieren
(z.B. `%LOCALAPPDATA%\Programs\LockMonitor`) und nicht aus dem OneDrive-Ordner starten.
