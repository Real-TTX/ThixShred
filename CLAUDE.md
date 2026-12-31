# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixShred is

**Erases hard disks and SSDs so that nobody gets at the data any more**, many at once (the case it was made for: forty disks at one computer), with a queue, the speed of every disk, verification, the SMART values and a
certificate (PDF) for each. Windows, macOS and Linux.

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (toolkit of MatDesign, a copy), SQLite. The app follows MatDesign's rules DESK, TRAY and SETUP. The scaffolding (setup, updates, autostart, tray, self
test, snapshots, CI) comes from ThixRescue. UI in **German and English**, code and comments English. Connected to MatCloud (app id `shred`, contract 1.40.0): certificates go into the person's Drive.

## Safety – never break these

- **Only `WiperHost` writes to a disk.** It is a process of its own ("--disk-wiper <pipe>") with administrator rights, started once (one UAC question) and gone with the app: when the pipe closes, it stops writing.
- **It believes nothing.** Right before opening a disk it lists the disks itself and refuses one that the system needs or that is not the one that was meant (model, serial number, size). `OpenForWiping` then asks the
  identity once more **through the very handle that writes** (Windows), because numbers like PhysicalDrive7 wander.
- **The disk of the running system is never erased** (`DiskDevice.IsSystem`): Windows/macOS, the partition the computer starts from (it may be on another disk than Windows), page files, the person's folder, the program,
  its data. When nobody can tell which disk that is, every built-in disk counts as it. Never loosen this.
- **`DiskService.WhyNot` is the one place with the rules** (system, protected, write-protected, in the queue already, policy). The pages ask it, `WipeService` asks it again before and after the UAC question.
- **A job belongs to the disk that was confirmed.** Unplugged, even for a moment, it becomes `Interrupted` and goes on only when the person says so – and only when the bytes it wrote are on the disk (`WipeEngine.GoOn`),
  because docks exist that report one serial number for every disk. It never begins anew by itself.
- **Nothing that went wrong is ever called erased.** What could not be written is `Unwritten`, what could not be read back or held something else is `Unverified`; with either the state is `Incomplete`.
  `Unreadable` is the part of `Unverified` that could not be read (null: erased before 21.12.2026, nobody wrote it down). The certificate claims
  Clear or Purge only for `Erased`, calls a sample a sample (`CertificateSheet.Proof`) and tells what overwriting cannot reach (`AddLimits`). Papers of the demo carry "DEMO" across every page and never go to MatCloud.
- **Reading SMART never writes.** `SmartReader` may send only INQUIRY, SMART READ DATA / READ THRESHOLDS, LOG SENSE and READ DEFECT DATA (`SmartTests.Only_reading_commands_are_ever_sent`).
  `HiddenAreaReader` may send only IDENTIFY DEVICE, READ NATIVE MAX ADDRESS (EXT), GET NATIVE MAX ADDRESS EXT (78h/0000h) and DEVICE CONFIGURATION IDENTIFY (B1h/C2h): their neighbours change the disk for good
  (`SmartTests.Looking_for_hidden_areas_only_asks`). Nobody removes an HPA or DCO here.
- **INQUIRY comes before every other SCSI command** (`SmartReader.IsDisk`), and only a disk (type 0 or 14h) is asked any further: A1h, the short form of SAT, means "erase" to a drive for discs.
- **A question without an answer in all its time is the last one** (`ISmartPort.IsStuck`, `HealthReport.IsStuck`): Windows resets a dock that hangs, with every disk in it that is being erased. New commands go through
  `SmartReader.AskScsi` or check `IsStuck` themselves.
- **The write protection of Windows is taken away only by the helper, only when the person confirms it** (`WipeService.ReleaseAsync` → `WiperCommand.Release` → `WindowsDisks.Release`): the same checks as before
  erasing (the disk that was meant, never the system), then "offline" and "read-only" (`WindowsGuard`, IOCTL_DISK_SET_DISK_ATTRIBUTES) go. Nothing is written to the disk by that. `IsHeldBack` disks are refused
  like write-protected ones until then; `IsReadOnly` without it is the disk itself (a switch), which no program changes.
- **One writer per disk over all processes** (`DiskClaim`): a helper that is still finishing its last block and a new one must not meet on one disk.
- **Tests and agents never erase a real disk and never run diskpart on a computer of ours.** `DiskService.ListForTests` and `ElevatedHelper.ServeForTests` give every test disks in memory; between tests no disk is there and
  no helper starts (`TestSandbox`). The one exception, `VirtualDiskTests`, needs `THIXSHRED_VIRTUAL_DISK`, refuses everything that is not virtual or larger than 2 GB, and runs in `wipe-check.yml` (or with
  `scripts/wipe-check-macos.sh` and its own disk image on the Mac mini).
- nwipe, DBAN, hdparm and nvme-cli are GPL: take knowledge, never code.

## Build / run / test

- `dotnet build ThixShred.slnx` – expected: 0 warnings, 0 errors.
- `dotnet test tests/ThixShred.Tests` (about a minute; groups may run side by side with `--no-build --filter`): `EngineTests` (every method byte by byte, the sample, defects, disks that lie, hang or leave, going on, the disk
  that erases itself), `QueueTests` (the real helper behind the real pipe: forty at once, the limit, refusals, unplugging, restarts), `SystemDiskTests` (which disk the system needs), `SmartTests` (SATA, docks, SAS, NVMe, nonsense; limits, docks that
  hang; asking with rights by itself once the window is there, and not again after a no), `CertificateTests` (PDFs that make themselves, the logo, MatCloud in memory, the copy of the contract), `UiTests` (with the demo: forty
  simulated disks at real speeds), `LanguageTests` (English without a German word), `PlatformTests`, `UpdateChannelTests`. `THIXSHRED_SCREENSHOTS=<folder>` keeps the screenshots.
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of `UiLoop`
  (`using static ThixShred.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job it ran: in a window
  at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is gone, and closes the windows a
  test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and `--blame-hang-timeout` (`WorkflowTests`): a test
  that hangs is named and ends the job.
- **After a change in `Wiping/` or `Infrastructure/Disks`: run `.github/workflows/wipe-check.yml`** (by hand, or push to the branch `wipe-check`): virtual disks with mounted volumes and an open file; afterwards the raw file
  is searched without ThixShred.
- `ThixShred.exe --demo`: forty simulated disks, a queue and log of its own (temp folder). Real disks are not even listed.
- Snapshots: `dotnet run --project src/ThixShred -- --snapshot docs/images [--language en]` (SampleData, pinned clock). A new page: add it to `Snapshot.cs` and look at it.
- `ThixShred.exe --self-test <report>` checks the published, trimmed program; CI runs it.
- **Linux** (x86-64): `scripts/package-linux.sh` builds `ThixShred-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/ThixShred`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on
  an empty desktop in the CI job `linux`. `LinuxWiping` erases with the rights of `pkexec`; SMART values come from `smartctl` when
  it is installed. The three scripts and `LinuxApp.cs`, `LinuxDisks.cs`, `LinuxFiles.cs` (temporary files belong to one user; files and mails handed to other programs: one from the Snap Store sees neither /tmp nor a hidden folder) are COPIES from MatLauncher (`tools/linux`; package,
  places and limits: its docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs ../ThixShred`.
- `THIXSHRED_DATA_DIR=<folder>` runs an instance of its own. Icons: `node tools/render-icon.mjs` (needs ../Matthix.Apps).
- MatDesktop (`src/ThixShred/MatDesktop`) is a COPY from MatDesign: never edit it here (`UiTests.The_copy_of_MatDesktop_is_unchanged`).

## Map

```
src/ThixShred.Core      (no UI)
  Models/               Disks (DiskDevice, HealthReport), WipeMethods (WipeMethodId + the passes of every method), WipeJob (a disk to erase = an entry of the log; WipeState, WipeProblem, PassRecord, WipeLive), AppSettings, Smart (SmartId = stored numbers, SmartValue)
  Wiping/               WipeEngine (one disk: passes, verification, defects, pausing, going on), PassPattern + RandomStream (AES-CTR with the instructions of the processor), SampleMap (the places NIST wants read),
                        RangeList, DiskZones (a hard disk gets slower), WiperHost (the helper: one thread per disk), WiperClient, WiperProtocol (length + JSON), ElevatedHelper (UAC / osascript), WipeOrder (messages),
                        MemoryDisk (tests, self test), SimulatedDisk (demo)
  Infrastructure/Disks/ WindowsDisks, MacDisks (list and OpenForWiping), WindowsGuard (offline, read-only and the address of a disk), DeviceWipeDisk, SmartReader (what the answers mean) + WindowsHealth (how to ask), SystemDisks
  Infrastructure/       ShredStore (SQLite shred.db: WipeJob), TokenStore + MacKeychain (device token of MatCloud), …
  MatCloud/             the contract, a COPY (`node tools/contract-copy.js <ThixShred>/src/ThixShred.Core` in MatCloud): never edit it here
  Business/             static classes: DiskService (watcher, protection, WhyNot), SmartService (health of every connected disk), WipeService (the queue, the log, estimates), CloudService (MatCloud), SettingsService, AccessPolicy, SampleData (pictures and demo), setup/update/autostart
src/ThixShred           pages DisksPage (boxes to tick, the health of every disk), DiskPage (SMART of one disk), WipePage (method + confirmation), QueuePage (tiles or list), LogPage ("Zertifikate"), SettingsPage, AboutPage; Controls/QueueRow (the live cells and tiles), SpeedCurve;
                        Reports/CertificateSheet + PaperPages (PDF with Skia), CertificateKeeper (saves them by itself); Texts, SmartTexts = the words of every model value
```

## How it works

- **Writing:** blocks of 4 MiB without the cache of Windows but **with the cache of the disk** (write-through would cost a turn of the platter per block); the cache is emptied after every pass. Random data for the next block
  is made while the current one is written.
- **Random data** is AES-128 in counter mode keyed by seed and pass, so the verification can make it again at any place. The .NET class manages 1 GB/s per core, the intrinsics 14: forty disks need 10.
  `FillPortable` is the reference; the tests compare both on x64 and ARM.
- **A defect** is narrowed down 4 MiB → 64 KiB → 4 KiB. A failure is only a defect while the disk is listed and answers somewhere; else what looked like defects since the last success is taken back and the job is
  `Interrupted`. Too many defects (1000 places, 64 MiB, an hour) end it.
- **An incomplete disk says why and what helps:** `Texts.Outcome` is the cause and what it means (short: it stands in a notification of Windows, 255 characters), `Texts.WayOut` what the person can do. Bad sectors
  (`WipeJob.HasBadSectors`): destroy it, or erase it once more and read everything back, because a disk often replaces bad sectors when it is written to. Other contents at the edge of the disk: a new partition table.
  What cannot be written: destroy it. Both stand on the certificate and below the lists (`InfoBar.Explain`; below, so that no row moves away under a double click).
- **Windows:** volumes are locked and dismounted (the handles stay open), then the partitions are deleted: without them Windows mounts nothing again. **macOS:** `diskutil unmountDisk force`, then `/dev/rdiskN`.
- **NVMe Sanitize:** `IOCTL_STORAGE_REINITIALIZE_MEDIA` (0x002D9640, builds from 20348): crypto erase, else block erase. It returns no proof, so 2000 blocks are read before and after; one that is still the same means
  `NotErased`. ATA Secure Erase and Sanitize are only let through in WinPE, so SATA SSDs are overwritten.
- **The queue** lives in the app, the helper only does what it is told. Positions are saved every 20 s; going on begins 256 MiB earlier (the cache of the disk).
- **Live numbers** come every 400 ms for all disks in one message. `QueueRow` objects stay the same and only change the words of their cells; never rebuild the list for progress.
- **SMART** is read when a disk is connected and every 5 minutes: NVMe health log, else the failure prediction of Windows with its table (without the limits of the maker). Docks and SAS disks often answer only
  with rights, through the helper (ATA pass-through, then INQUIRY, SAT 16/12, the log pages of SAS). There is no button for it: **once the window is on the screen** (`SmartService.AskWithRights`, never from a
  start into the tray) a disk that keeps something back starts the helper by itself, one UAC question, and from then on every disk is asked through it. Said no: nothing asks by itself again, "Neu lesen" does.
  A disk that is being erased is left to its job. The snapshots and the self test refuse the helper (`ElevatedHelper.DeclineForTests`): they never start the real one. macOS only tells healthy or not. A table
  counts only when its checksum is right.
- **The list of disks looks like the one of ThixRescue** (the person asked for it): the number of the system and the slot as the controller counts it (`DiskDevice.Port`, IOCTL_SCSI_GET_ADDRESS, `Slot`:
  the port at a SATA controller, the target at a SAS or RAID one; none for USB and NVMe), size and kind in one cell, the same verdicts, words and SMART page. A change of one of them: change the other, too.
- **The list of disks** shows the verdict and under it what matters most (`SmartTexts.Brief`: defects, the wear of an SSD, the running time); the tooltip has all of it. Disks are ticked
  (`DataTable.HasCheckBoxes`: the box of a row is the selection of its row; Ctrl and Shift go on working).
- **At its limit only a value with the pre-failure flag makes a disk "Schlecht"** (`SmartValue.HasFailed`, bit 0 of the flags); the others are old or warm (190 of a Seagate at 55 °C): "Auffällig" in their own line, here and on
  the certificate, and the verdict of the disk stays. The marks 0, 254 and 255 are none (`IsRated`). Values stored before 20.12.2026 have no flag: the verdict of their disk stays as it was stored, the line says "Auffällig".
- **A disk that hung** is not asked by itself again: not every 5 minutes (`SmartService.ReadAll`), not for its temperature while it is erased (`WiperHost.LookAtHealth`; if it was resting, it goes on), not for hidden areas. "Neu
  lesen" asks again, and the end of a job asks once more when the disk had told something before. What it told earlier stays on the page.
- **Certificates:** `CertificateKeeper` listens to `WipeService` and writes one PDF per disk and a list per queue (".part", then moved; an existing name gets " (2)")
  into `Documents/ThixShred`, the same name in every language. Until 0.1.15 the folder was called "Löschzertifikate" or "Certificates of erasure": `MoveFrom` takes the files that carry a name of ours
  along at the start, and nothing else. Whatever goes wrong is shown, never swallowed. The number `TS-yyyyMMdd-XXXXXXXX` comes from the job and never changes.
- **What the certificate holds** follows the one of ShredOS (nwipe 0.43), the person asked for all of it (`CertificateTests.The_certificate_holds_everything_the_one_of_ShredOS_holds`): page one with the statement and
  its seal, the numbers, the disk, the erasure, both parties (`Party`), signature and barcode (`Code128`: model:serial); the record; speed and temperature (`WipeJob.Curve`, `Heat`, 120 points, two charts, never two axes); all SMART values; the computer
  (`HostReader`: SMBIOS or system_profiler, the person can leave it out). Everything is copied into the job when it is made: a customer renamed later changes no certificate.
- **Without an organization and a customer the certificate keeps to the erasure** (asked for on 20.12.2026): no addresses, no line to sign, page one shows the course instead; the same for the list. Only one of
  them given: only that one stands there. A change of the papers: look at `certificate-*.png` (`THIXSHRED_SCREENSHOTS=<folder>` with `CertificateTests` draws every variant).
- **Hidden areas** are looked for once, by the helper, before it writes. "None" is only said when the disk said it; found ones stay, and the certificate says on its first page that they were not erased
  (`WipeJob.HiddenBytes`, `Texts.Result`).
- **MatCloud:** `CloudService` uploads every certificate without `CloudFileId` into "Löschzertifikate/<year>" of the Drive (guest app). The folder is known by its number, so it may be renamed; a trashed one is made anew.
  507 = no room, 401 = signed out; both keep the certificates waiting. A public page to check a certificate (QR code) would be a service of MatCloud for all apps, not code here.
- **No waiting on the thread of the window:** everything in `Business/` that the window may wait for uses `ConfigureAwait(false)`.
- **The rest of the time** counts with `DiskZones`: at its end a hard disk manages half the speed of its beginning.

## Conventions

- Microsoft C# conventions, file-scoped namespaces, `_camelCase` fields, readable names, early returns.
- **Business layer = static classes**; the UI never touches the store, a disk or a file. Errors are `BusinessException(message, field)`.
- **Texts:** every text a person reads is a pair, German first: `T("Speichern", "Save")`, `F("{0} Platten", "{0} disks", n)`, `{mat:T …}` in AXAML. `Wiping/` has no texts of its own (its messages are for the log).
- **UI rules:** toolbar above lists, actions below left-aligned from positive to negative, delete with a gap; colours only from MatDesktop (`Mat.*`) and the accent `#B0401A`. A state is never shown by its colour alone.
- The numbers of `WipeMethodId`, `WipeState`, `WipeProblem` and `SmartId` are stored: never change or reuse one.
- Relational rules (SQLite): PascalCase, key `Id`, CreateDate/CreateUserId/UpdateDate/UpdateUserId/UpdateState.

## Versioning, branches, CI

- `main` = release, `dev` = nightly; `Directory.Build.props` holds major/minor. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish, self test), macOS on the Mac mini (pull requests on GitHub's), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (update manifest, rolling releases). The update check of an installed app reads the
  releases anonymously: it only works while the repository is public.

## Verified, and not

Verified on 19.12.2026: the whole way on macOS with an attached disk image on the Mac mini (a FAT32 volume with 60,000 markers; afterwards every byte of the raw file is zero), and the
SMART values of one NVMe SSD on Windows without administrator rights. The Windows way on a virtual disk of 96 MB with two mounted volumes and an open file (`wipe-check.yml`: 160,000 markers
before, none after, every byte zero). Verified on 21.12.2026 by Matthias: 23 real SATA hard disks of 4 TB (Seagate, WD) at once behind the
SAS controller of a server (Windows Server 2022, version 0.1.17), random data and a sample, about 7 to 11 hours, with SMART tables and temperatures. 18 erased; five old WD Red (90,000 hours and more) incomplete, with 4 to 20 KB
that could not be read back and new pending sectors in their SMART values. HPA/DCO could not be asked behind that controller. Not verified yet: SSDs, docks, the UAC start of the helper, the password dialog of macOS, NVMe Sanitize on a real SSD, the resting of hot disks with
real temperatures, SMART of real SAS disks and through docks, the search for hidden areas on real hardware, the upload with a real account (matcloud.info knows the app id since 19.12.2026, contract 1.40.0 and MatDrive.Module 1.10.0; its tests put a file there as `shred`).
