<p align="center"><img src="branding/png/thixshred-256.png" alt="ThixShred" width="128"></p>

# ThixShred

Festplatten und SSDs sicher löschen, viele gleichzeitig, für Windows, macOS und Linux (C#, Avalonia mit MatDesktop). Platten auswählen, Verfahren wählen, bestätigen: ThixShred überschreibt sie, prüft das Ergebnis und
stellt für jede ein Löschzertifikat als PDF aus.

- **Viele auf einmal:** 40 Platten und mehr laufen gleichzeitig, jede für sich. Eine langsame oder defekte hält die anderen nicht auf.
- **Warteschlange:** Lege fest, wie viele Platten zugleich laufen; die anderen rücken nach. Einzelne anhalten, fortsetzen, vorziehen oder abbrechen.
- **Tempo:** für jede Platte und für alle zusammen, dazu der Verlauf, die Restzeit und die Temperatur. Wird eine Festplatte zu heiß, pausiert sie von selbst.
- **Verfahren:** Nullen (NIST SP 800-88 Clear), Zufallsdaten, HMG IS5 Enhanced, DoD 5220.22-M und ECE, BSI VSITR, Schneier, Gutmann
- **NVMe-SSDs löschen sich selbst** (Sanitize, NIST Purge), auch die Reservebereiche, die Überschreiben nie erreicht; ab Windows 11
- **Prüfung:** als Stichprobe über 10 % der Platte, wie NIST sie beschreibt, oder Sektor für Sektor
- **Löschzertifikat:** Sobald eine Platte fertig ist, liegt ihr PDF im Ordner `Dokumente\ThixShred`, mit Nummer, Barcode, Verfahren und Prüfung, auf Wunsch mit Firma, Kunde, Unterschriftenfeld und deinem Logo. Dahinter stehen
  das technische Protokoll, Tempo und Temperatur als Kurven, alle SMART-Werte vorher und nachher und der Computer. Ist die Warteschlange fertig, kommt eine Übersicht dazu.
- **Versteckte Bereiche** (HPA, DCO) von SATA-Platten werden vor dem Löschen gesucht (Windows). Findet sich etwas, sagt das Zertifikat auf der ersten Seite, dass dieser Teil nicht gelöscht ist.
- **Steckplatz:** Jede Platte steht mit ihrer Nummer (wie in der Datenträgerverwaltung) und ihrem Steckplatz, so wie der Controller zählt. Die Liste sieht aus wie die von ThixRescue.
- **SMART-Werte** aller angeschlossenen Platten, auch ohne sie zu löschen: Zustand, Laufzeit, Temperatur, ersetzte und unlesbare Sektoren, Abnutzung und die ganze Tabelle der Platte (SATA, SAS, NVMe)
- **MatCloud**, wenn du magst: Jedes Zertifikat liegt dann auch in deiner Ablage im Browser
- **Fortsetzen** nach Neustart, Stromausfall oder gezogenem Kabel, dort wo es stehen blieb
- **Ehrlich bei Defekten:** Was sich nicht überschreiben oder nicht bestätigen ließ, steht im Protokoll, mit dem Grund und dem, was du tun kannst. Eine solche Platte gilt nie als gelöscht.

![Die Warteschlange mit vierzig Platten](docs/images/main-queue-light.png)

## Screenshots

| Platten | Verfahren wählen und bestätigen |
|---|---|
| ![Alle Platten mit Auswahl und Schutz](docs/images/main-disks-dark.png) | ![Verfahren, Prüfung, Hinweise und Bestätigung](docs/images/main-plan-light.png) |

| SMART-Werte einer Platte | Ein Löschzertifikat |
|---|---|
| ![Zustand, Laufzeit, Temperatur und jeder einzelne Wert](docs/images/main-disk-light.png) | ![Das Zertifikat, Seite 2 ist das technische Protokoll](docs/images/certificate-light.png) |

| Warteschlange als Liste | Zertifikate |
|---|---|
| ![Durchgang, Tempo, Verlauf, Restzeit und Temperatur](docs/images/main-queue-list-dark.png) | ![Nachweis für jede Platte](docs/images/main-log-light.png) |

| SSDs | Das technische Protokoll |
|---|---|
| ![NVMe-SSDs löschen sich selbst](docs/images/main-plan-ssd-dark.png) | ![Datenträger, Löschung, Durchgänge, Bearbeitung](docs/images/certificate-record-light.png) |

| Tempo und Temperatur | Übersicht eines Auftrags |
|---|---|
| ![Zwei Kurven über den Fortschritt](docs/images/certificate-curves-light.png) | ![Alle Platten mit Ergebnis und Unterschrift](docs/images/certificate-list-light.png) |

## Damit nicht die falsche Platte verschwindet

- **Das laufende System** löscht ThixShred nie: die Platte mit Windows oder macOS, die Startpartition, Auslagerungsdateien, deinen Benutzerordner und ThixShred selbst. Der Hilfsprozess, der schreibt, prüft das
  unmittelbar vor dem Schreiben noch einmal selbst.
- **Schützen:** Platten, die nie gelöscht werden dürfen, lassen sich sperren.
- **Schreibschutz von Windows:** Platten, die mit „Sicher anschließen“ von ThixRescue kamen (oder bei Windows Server an einem SAS-Controller hängen), hält Windows offline und schreibgeschützt.
  Sie stehen als „Offline“ in der Liste; **„Schreibschutz aufheben …“** gibt sie nach einer Rückfrage frei, mit derselben einen Frage nach Administratorrechten wie das Löschen. Ein Schalter am Dock
  oder an der Karte lässt sich so nicht aufheben.
- **Bestätigen:** Vor dem Start stehen alle Platten mit Seriennummer und den Laufwerken darauf da. Erst wenn du „LÖSCHEN“ eintippst, geht es los.
- **Ein gezogenes Kabel** stoppt den Auftrag. Er läuft nur weiter, wenn du es sagst, und nur, wenn auf der Platte steht, was ThixShred dort geschrieben hat. Manche Docks melden für jede Platte dieselbe
  Seriennummer.

Zum Ausprobieren ohne Risiko: `ThixShred.exe --demo` zeigt 40 simulierte Platten, echte werden dabei nicht einmal gelesen.

## Zertifikate

- **Wohin:** nach `Dokumente\ThixShred`, oder in den Ordner, den du unter „Einstellungen › Zertifikate“ wählst. Aus `Dokumente\Löschzertifikate` früherer Versionen ziehen sie von selbst um. Dort stehen auch Logo, Organisation mit Adresse und Telefon,
  wer löscht, und ob der Computer genannt wird. Den Kunden wählst du beim Löschen.
- **Was darauf steht:** alles, was auch das Zertifikat von [ShredOS](https://github.com/PartialVolume/shredos.x86_64) (nwipe) enthält: beide Seiten mit Adresse und Kontakt, Barcode aus Modell und Seriennummer,
  sichtbare und tatsächliche Größe, versteckte Bereiche, Beginn, Ende, Dauer, Verfahren, Zufallsgenerator, letzter Durchgang, Prüfung, gelöschte Bytes, Durchgänge, Fehler, Tempo, Kurven, SMART-Werte und Computer.
- **Firma und Kunde sind freiwillig:** Ohne beide beschränkt sich das Zertifikat auf die Löschung selbst, ohne Adressen und Unterschriftenfeld; dafür zeigt die erste Seite den Verlauf. Ist nur eine Seite angegeben,
  steht nur sie da.
- **Nur was stimmt:** Der Titel „Löschzertifikat“ steht nur auf dem PDF einer Platte, die wirklich gelöscht und deren Prüfung bestanden ist. Sonst heißt es „Löschprotokoll“ und sagt, was fehlt. Wurde nur eine
  Stichprobe geprüft, steht das da.
- **MatCloud:** Unter „Einstellungen › Verbindungen“ verbindest du ThixShred im Browser. Neue und ältere Zertifikate landen dann in deiner Ablage unter `Löschzertifikate/<Jahr>`. Ohne Netz warten sie und kommen
  später nach. Das geht mit [matcloud.info](https://matcloud.info) und mit jedem eigenen Server ab Vertrag 1.40.0.
- **Demo:** Zertifikate aus `--demo` tragen quer über jeder Seite „DEMO“ und gehen nie in die MatCloud.

## Welches Verfahren?

Für Festplatten genügt nach NIST SP 800-88 ein Durchgang mit Nullen; mehr Durchgänge verlangen nur ältere Vorgaben. Bei SSDs und USB-Sticks erreicht Überschreiben die Reservebereiche nicht. NVMe-SSDs löschst du
deshalb besser über die Selbstlöschung, andere SSDs mit sehr vertraulichen Daten zerstörst du nach dem Überschreiben.

| Verfahren | Durchgänge |
|---|---|
| Nullen (NIST 800-88 Clear) | `00` |
| Zufallsdaten | Zufall |
| HMG IS5 Enhanced, DoD 5220.22-M | `00`, `FF`, Zufall |
| DoD 5220.22-M ECE | `00`, `FF`, Zufall, `96`, `00`, `FF`, Zufall |
| BSI VSITR | `00`, `FF`, `00`, `FF`, `00`, `FF`, `AA` |
| Schneier | `FF`, `00`, fünfmal Zufall |
| Gutmann | 35 nach der Arbeit von 1996, die 27 Muster in zufälliger Reihenfolge |

## Grenzen

- **SATA-SSDs und SAS-Platten** können sich auch selbst löschen. Windows lässt die Befehle dafür nur in seiner Installationsumgebung (WinPE) zu, deshalb überschreibt ThixShred sie.
- **Selbstlöschung unter macOS** geht nicht.
- **Versteckte Bereiche** (HPA, DCO) findet ThixShred, löscht sie aber nicht. Antwortet die Platte nicht auf die Frage danach, oder läuft ThixShred unter macOS, steht „ließ sich nicht prüfen“ im Zertifikat.
- **Ersetzte Sektoren** erreicht kein Programm mehr. Wie viele eine Platte ersetzt hat, steht im Zertifikat.
- **Hinter einem RAID-Controller** sieht ThixShred nur den Verbund, nicht die einzelnen Platten.
- **SMART hinter USB-Docks:** Viele Docks antworten erst mit Administratorrechten, manche gar nicht. ThixShred fragt sie damit von selbst, sobald das Fenster offen ist
  (Windows fragt dafür einmal nach den Rechten). macOS verrät nur, ob eine Platte gesund ist, keine einzelnen Werte und keine
  Temperatur.
- **Ein Löschzertifikat von ThixShred** belegt, was ThixShred getan hat. Es ersetzt keine Zulassung durch eine Prüfstelle. Verlangt dein Auftraggeber ein zugelassenes Produkt, kläre das vorher.

## Installation

Die Pakete liegen unter [Releases](https://github.com/Real-TTX/ThixShred/releases):

- **Windows:** `ThixShredSetup.exe` installiert ThixShred ohne Administratorrechte für dein Benutzerkonto nach `%LocalAppData%\Programs\ThixShred`. Die Exe ist zugleich ihr eigenes Setup. Erst beim Löschen fragt
  Windows einmal nach Administratorrechten.
- **macOS:** `ThixShred-macOS-arm64.dmg` (Apple Silicon) oder `ThixShred-macOS-x64.dmg` (Intel) öffnen und ThixShred in „Programme“ ziehen.
- **Linux** (x64): `ThixShred-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

Ohne Fenster: `ThixShredSetup.exe --quiet [--autostart=yes] [--minimize-to-tray=yes]`, `--update`, `ThixShred.exe --uninstall [--quiet]`.

Administratoren können per Richtlinie eingreifen, unter Windows in `HKLM\SOFTWARE\Policies\ThixShred` (DWORD 1), unter macOS im Konfigurationsprofil `info.schmoldt.thixshred`:

- `LockConfiguration` sperrt die Einstellungen, den Schutz von Platten und das Löschen von Einträgen der Zertifikate.
- `DisableCloud` verbietet die Verbindung mit MatCloud.
- `DisableUpdates` schaltet die Updates ab.
- `DisableWiping` verbietet das Löschen von Platten.

## Bauen

```bash
dotnet build ThixShred.slnx
dotnet test tests/ThixShred.Tests
dotnet run --project src/ThixShred -- --demo
```

- Eine eigene Instanz mit eigenen Daten: `THIXSHRED_DATA_DIR=<ordner>`.
- Das veröffentlichte Programm prüft sich selbst: `ThixShred.exe --self-test bericht.txt`.
- Löschen auf echten (virtuellen) Platten prüft der Workflow `wipe-check.yml` auf Wegwerf-Computern von GitHub.
- Bilder für README und Doku: `dotnet run --project src/ThixShred -- --snapshot docs/images [--language en]`.

| Kanal | Branch | Version |
|---|---|---|
| Release | `main` | `0.1.<build>-<datum>` |
| Nightly | `dev` | `nightly-<build>-<datum>` |
| Local | alles andere | `local-<datum>` |

## Hinweise

- Windows: Setup und Exe sind nicht signiert, SmartScreen kann beim ersten Start nachfragen.
- macOS: Das DMG ist nur ad-hoc signiert. Beim ersten Start mit Rechtsklick auf die App „Öffnen“ wählen.
