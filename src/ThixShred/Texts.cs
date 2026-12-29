using ThixShred.Core.Business;
using ThixShred.Core.Models;

namespace ThixShred;

/// <summary>The words of the model values, German and English (one place, so every page and the certificate say the same).</summary>
internal static class Texts
{
    public static string Count(long count, string one, string many) => $"{Ui.FormatCount(count)} {(count == 1 ? one : many)}";

    public static string Disks(int count) => Count(count, T("Platte", "disk"), T("Platten", "disks"));

    /// <summary>The size as it is printed on the disk: decimal units, without a useless ",0" ("4 TB", "1,5 TB", "500 GB").</summary>
    public static string DiskSize(long bytes)
    {
        (double Factor, string Unit)[] units = [(1e15, "PB"), (1e12, "TB"), (1e9, "GB"), (1e6, "MB"), (1e3, "KB")];
        foreach (var (factor, unit) in units)
        {
            if (bytes >= factor * 0.95)
            {
                var value = bytes / factor;
                return $"{value.ToString(value >= 100 ? "0" : "0.#", Culture)} {unit}";
            }
        }

        return $"{bytes} B";
    }

    /// <summary>"182 MB/s", "5,32 GB/s" – decimal, as disks are sold.</summary>
    public static string Speed(double bytesPerSecond) => bytesPerSecond switch
    {
        <= 0 => "–",
        >= 1e9 => $"{(bytesPerSecond / 1e9).ToString("0.00", Culture)} GB/s",
        >= 1e7 => $"{(bytesPerSecond / 1e6).ToString("0", Culture)} MB/s",
        _ => $"{(bytesPerSecond / 1e6).ToString("0.0", Culture)} MB/s",
    };

    /// <summary>"2 Tage 4 Std.", "6 Std. 20 Min.", "12 Min.", "unter 1 Min.".</summary>
    public static string Duration(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalDays >= 2 ? F("{0} Tage {1} Std.", "{0} days {1} h", (int)time.TotalDays, time.Hours)
            : time.TotalHours >= 1 ? F("{0} Std. {1} Min.", "{0} h {1} min", (int)time.TotalHours, time.Minutes)
            : time.TotalMinutes >= 1 ? F("{0} Min.", "{0} min", (int)time.TotalMinutes) : T("unter 1 Min.", "under 1 min");
    }

    public static string Percent(double fraction) => Math.Min(fraction, 0.999).ToString(fraction < 0.1 ? "P1" : "P0", Culture);

    public static string Bus(DiskBus bus) => bus switch
    {
        DiskBus.Usb => "USB",
        DiskBus.SdCard => T("SD-Karte", "SD card"),
        DiskBus.Sata => "SATA",
        DiskBus.Nvme => "NVMe",
        DiskBus.Thunderbolt => "Thunderbolt",
        DiskBus.FireWire => "FireWire",
        DiskBus.Virtual => T("Virtuell", "Virtual"),
        DiskBus.Sas => "SAS",
        DiskBus.Raid => T("RAID-Controller", "RAID controller"),
        _ => T("Intern", "Internal"),
    };

    /// <summary>"HDD, SATA", "SSD, NVMe", "USB".</summary>
    /// <summary>"Platte 3": the number the system gives the disk today (Disk Management shows the same).</summary>
    public static string Number(DiskDevice device) => OperatingSystem.IsLinux() && device.Id.StartsWith("/dev/", StringComparison.Ordinal) ? device.Id[5..] : F("Platte {0}", "Disk {0}", device.Number);

    /// <summary>"Steckplatz 5", with the controller before it when there are several ("Steckplatz 1:5"); empty where no controller counts.</summary>
    public static string Slot(DiskDevice device) => device.Slot is not { } slot ? ""
        : F("Steckplatz {0}", "Slot {0}", DiskService.Connected.Where(other => other.Slot is not null).Select(other => other.Port!.Controller).Distinct().Count() > 1 ? $"{device.Port!.Controller}:{slot}" : slot);

    /// <summary>What the two numbers mean.</summary>
    public static string NumberHint(DiskDevice device) => (OperatingSystem.IsLinux() ? F("Im Terminal heißt sie {0}. Der Name kann sich beim nächsten Anstecken ändern.", "In the terminal it is {0}. The name may change the next time it is plugged in.", device.Id) : OperatingSystem.IsMacOS() ? F("Im Terminal heißt sie /dev/disk{0}. Die Nummer kann sich beim nächsten Anstecken ändern.", "In the Terminal it is /dev/disk{0}. The number may change the next time it is plugged in.", device.Number)
            : F("Platte {0} heißt sie auch in der Datenträgerverwaltung. Die Nummer kann sich beim nächsten Anstecken ändern.", "It is called disk {0} in Disk Management, too. The number may change the next time it is plugged in.", device.Number))
        + (device is { Slot: { } slot, Port: { } port } ? "\n" + F("Steckplatz {0} am Controller {1}, so wie der Controller zählt. Am Gehäuse kann eine andere Nummer stehen.", "Slot {0} at controller {1}, as the controller counts. The case may show another number.", slot, port.Controller) : "");

    public static string Kind(DiskBus bus, bool? isSolidState) => isSolidState switch { true => "SSD, ", false => "HDD, ", _ => "" } + Bus(bus);

    public static string Health(DiskHealth health) => health switch
    {
        DiskHealth.Good => T("Gut", "Good"),
        DiskHealth.Watch => T("Auffällig", "Watch"),
        DiskHealth.Bad => T("Schlecht", "Bad"),
        _ => T("Unbekannt", "Unknown"),
    };

    /// <summary>The icon and the colour of a verdict (never the colour alone).</summary>
    public static (string Icon, string Colour) HealthLook(DiskHealth health) => health switch
    {
        DiskHealth.Good => ("check-circle", "Mat.SuccessText"),
        DiskHealth.Watch => ("alert", "Mat.WarningText"),
        DiskHealth.Bad => ("x-circle", "Mat.DangerText"),
        _ => ("help-circle", "Mat.TextMuted"),
    };

    /// <summary>"E: Fotos, F:"; a dash when no volume is mounted.</summary>
    public static string OnDisk(DiskDevice device)
    {
        var volumes = device.Volumes.Where(volume => volume.MountPoint.Length > 0 || volume.Label.Length > 0).Select(volume => $"{volume.MountPoint} {volume.Label}".Trim()).ToList();
        return volumes.Count > 0 ? string.Join(", ", volumes) : device.Volumes.Count > 0 ? T("Partitionen", "Partitions") : "–";
    }

    /// <summary>Which disks lose the protection of Windows, where it came from, and what that means.</summary>
    public static string ReleaseQuestion(IReadOnlyList<DiskDevice> held) =>
        string.Join("\n", held.Take(8).Select(device => string.Join(" · ", new[] { Number(device), Slot(device), Name(device.Model), device.Serial, DiskSize(device.Size) }.Where(part => part.Length > 0))))
        + (held.Count > 8 ? "\n" + F("und {0} weitere", "and {0} more", held.Count - 8) : "") + "\n\n"
        + T("Windows hält diese Platten zurück, damit nichts auf sie geschrieben wird. Das stellt „Sicher anschließen“ in ThixRescue ein, und Windows Server macht es bei SAS-Platten von sich aus. Danach kann Windows wieder auf sie schreiben: Lass den Schutz an, wenn du von einer der Platten noch Daten retten willst.",
            "Windows holds these disks back so that nothing is written to them. “Connect safely” in ThixRescue sets that, and Windows Server does it by itself with SAS disks. Afterwards Windows can write to them again: keep the protection if you still want to rescue data from one of the disks.");

    public static string Name(string model) => model.Length > 0 ? model : T("Platte ohne Namen", "Disk without a name");

    // ---- Methods ------------------------------------------------------------------------------------------------------------------------

    public static string Method(WipeMethodId method) => method switch
    {
        WipeMethodId.Zeros => T("Nullen (NIST 800-88 Clear)", "Zeros (NIST 800-88 Clear)"),
        WipeMethodId.Random => T("Zufallsdaten", "Random data"),
        WipeMethodId.Is5Enhanced => "HMG IS5 Enhanced",
        WipeMethodId.Dod => "DoD 5220.22-M",
        WipeMethodId.DodEce => "DoD 5220.22-M ECE",
        WipeMethodId.Vsitr => "BSI VSITR",
        WipeMethodId.Schneier => "Schneier",
        WipeMethodId.Gutmann => "Gutmann",
        WipeMethodId.Firmware => T("Selbstlöschung (NVMe Sanitize)", "Self-erase (NVMe Sanitize)"),
        _ => "",
    };

    /// <summary>What is written, and when it makes sense.</summary>
    public static string MethodHint(WipeMethodId method) => method switch
    {
        WipeMethodId.Zeros => T("Überschreibt alles einmal mit Nullen. Für Festplatten genügt das nach heutigem Stand, sagt NIST SP 800-88.", "Overwrites everything once with zeros. For hard disks this is enough today, says NIST SP 800-88."),
        WipeMethodId.Random => T("Überschreibt alles einmal mit Zufallsdaten. Gut für Platten, die danach verschlüsselt werden.", "Overwrites everything once with random data. Good for disks that will be encrypted afterwards."),
        WipeMethodId.Is5Enhanced => T("Nullen, Einsen, Zufall. Britischer Regierungsstandard.", "Zeros, ones, random. British government standard."),
        WipeMethodId.Dod => T("Nullen, Einsen, Zufall. Wird oft verlangt; das US-Verteidigungsministerium schreibt es seit 2006 nicht mehr vor.", "Zeros, ones, random. Often asked for; the US Department of Defense has not required it since 2006."),
        WipeMethodId.DodEce => T("Nullen, Einsen, Zufall, ein festes Zeichen, dann noch einmal Nullen, Einsen, Zufall.", "Zeros, ones, random, one fixed character, then zeros, ones, random once more."),
        WipeMethodId.Vsitr => T("Dreimal Nullen und Einsen im Wechsel, zum Schluss 0xAA. Alte Richtlinie des BSI von 1999.", "Zeros and ones in turn three times, 0xAA at the end. Old directive of the German BSI from 1999."),
        WipeMethodId.Schneier => T("Einsen, Nullen, fünfmal Zufall.", "Ones, zeros, five times random."),
        WipeMethodId.Gutmann => T("35 Muster für Festplatten der 1990er. Bei heutigen Platten bringt das nichts mehr und dauert Tage bis Wochen.", "35 patterns for the hard disks of the 1990s. On today's disks it gains nothing and takes days to weeks."),
        WipeMethodId.Firmware => T("Die SSD löscht sich selbst, auch die Reservebereiche, die Überschreiben nie erreicht (NIST 800-88 Purge). Dauert meist unter einer Minute.",
            "The SSD erases itself, including the spare areas that overwriting never reaches (NIST 800-88 Purge). Usually takes less than a minute."),
        _ => "",
    };

    public static string Passes(WipeMethodId method) => method == WipeMethodId.Firmware ? T("Ein Befehl", "One command") : Count(WipeMethods.PassCount(method), T("Durchgang", "pass"), T("Durchgänge", "passes"));

    public static string Verify(Verification verification) => verification switch
    {
        Verification.Sample => T("Stichprobe (10 %)", "Sample (10%)"),
        Verification.Full => T("Alles zurücklesen", "Read everything back"),
        _ => T("Nicht prüfen", "Do not verify"),
    };

    public static string VerifyHint(Verification verification) => verification switch
    {
        Verification.Sample => T("Liest 2000 zufällige Stellen über die ganze Platte, dazu Anfang und Ende. So beschreibt es NIST 800-88.", "Reads 2000 random places all over the disk, plus its beginning and end. This is how NIST 800-88 describes it."),
        Verification.Full => T("Liest jeden Sektor und vergleicht ihn. Dauert so lange wie ein weiterer Durchgang.", "Reads every sector and compares it. Takes as long as one more pass."),
        _ => T("Ohne Prüfung gibt es keinen Beleg, dass die Platte alles angenommen hat.", "Without verification nothing proves that the disk took everything."),
    };

    // ---- Jobs ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>What the disk is doing: "Durchgang 2 von 3: Einsen", "Prüfen".</summary>
    public static string Step(WipeJob job) => job.Phase switch
    {
        WipePhase.Firmware => T("Löscht sich selbst", "Erasing itself"),
        WipePhase.Verify => T("Wird geprüft", "Verifying"),
        _ => job.PassCount == 1 ? T("Wird überschrieben", "Overwriting") : F("Durchgang {0} von {1}", "Pass {0} of {1}", Math.Min(job.Pass + 1, job.PassCount), job.PassCount),
    };

    public static string State(WipeState state) => state switch
    {
        WipeState.Waiting => T("Wartet", "Waiting"),
        WipeState.Running => T("Läuft", "Running"),
        WipeState.Paused => T("Angehalten", "Paused"),
        WipeState.Interrupted => T("Unterbrochen", "Interrupted"),
        WipeState.Erased => T("Gelöscht", "Erased"),
        WipeState.Incomplete => T("Unvollständig", "Incomplete"),
        WipeState.Failed => T("Fehlgeschlagen", "Failed"),
        _ => T("Abgebrochen", "Canceled"),
    };

    /// <summary>The icon and the colour that go with a state (never the colour alone).</summary>
    public static (string Icon, string Colour) StateLook(WipeState state) => state switch
    {
        WipeState.Erased => ("check-circle", "Mat.SuccessText"),
        WipeState.Incomplete or WipeState.Failed => ("x-circle", "Mat.DangerText"),
        WipeState.Interrupted => ("alert", "Mat.WarningText"),
        WipeState.Paused => ("pause", "Mat.WarningText"),
        WipeState.Running => ("activity", "Mat.AccentText"),
        WipeState.Waiting => ("clock", "Mat.TextMuted"),
        _ => ("x", "Mat.TextMuted"),
    };

    public static string Problem(WipeJob job) => job.Problem switch
    {
        WipeProblem.DiskGone => T("Die Platte wurde getrennt. Stecke sie wieder an und setze fort.", "The disk was disconnected. Connect it again and continue."),
        WipeProblem.OtherDisk => T("Das ist eine andere Platte als die, die du ausgewählt hast. Auf ihr wurde nichts verändert.", "This is another disk than the one you chose. Nothing was changed on it."),
        WipeProblem.WriteProtected => T("Die Platte lässt sich nicht beschreiben. Sie ist schreibgeschützt, oder ein Programm hält sie fest.", "The disk cannot be written. It is write-protected, or a program holds on to it."),
        WipeProblem.TooManyDefects => T("Zu viele Stellen lassen sich nicht beschreiben. Zerstöre die Platte mechanisch.", "Too many places cannot be written. Destroy the disk physically."),
        WipeProblem.NotSupported => T("Die Platte kann sich nicht selbst löschen. Wähle ein Verfahren, das überschreibt.", "The disk cannot erase itself. Choose a method that overwrites."),
        WipeProblem.NotErased => T("Die Platte meldet Erfolg, aber alte Daten sind noch da. Überschreibe sie oder zerstöre sie.", "The disk reports success, but old data is still there. Overwrite it or destroy it."),
        WipeProblem.Ended => T("ThixShred wurde beendet, bevor die Platte fertig war.", "ThixShred ended before the disk was finished."),
        WipeProblem.Refused => T("Das laufende System braucht diese Platte, oder sie wird schon gelöscht.", "The running system needs this disk, or it is being erased already."),
        WipeProblem.Other => F("Die Platte meldet einen Fehler: {0}", "The disk reports an error: {0}", job.Detail),
        _ => "",
    };

    /// <summary>The line under the state of a job that ended or stopped; what it means for the data.</summary>
    public static string Outcome(WipeJob job) => job.State switch
    {
        WipeState.Erased when job.Method == WipeMethodId.Firmware => job.Compared > 0
            ? T("Die Platte hat sich selbst gelöscht. An allen geprüften Stellen sind die alten Daten weg.", "The disk erased itself. The old data is gone at every place that was checked.")
            : T("Die Platte meldet, dass sie sich gelöscht hat. Vorher war nichts darauf, womit es sich prüfen ließe.", "The disk reports that it erased itself. There was nothing on it before to check it with."),
        WipeState.Erased => (job.Compared > 0 ? F("Überschrieben und geprüft ({0}).", "Overwritten and verified ({0}).", DiskSize(job.Compared)) : T("Überschrieben, nicht geprüft.", "Overwritten, not verified."))
                            + (job.HiddenBytes > 0 ? " " + F("{0} verbirgt die Platte (HPA/DCO), sie sind NICHT gelöscht.", "The disk hides {0} (HPA/DCO), they are NOT erased.", DiskSize(job.HiddenBytes)) : ""),
        WipeState.Incomplete => Defects(job),
        WipeState.Cancelled when job.Started is not null => T("Die Platte ist nur teilweise überschrieben. Sie gilt nicht als gelöscht.", "The disk is only partly overwritten. It does not count as erased."),
        WipeState.Cancelled => T("Auf der Platte wurde nichts verändert.", "Nothing was changed on the disk."),
        _ => Problem(job),
    };

    /// <summary>The state as a paper says it: erased, but not what the disk hides, is not simply erased.</summary>
    public static string Result(WipeJob job) => job is { State: WipeState.Erased, HiddenBytes: > 0 } ? T("Gelöscht, außer versteckten Bereichen", "Erased, except hidden areas") : State(job.State);

    public static string Hidden(HiddenArea? hidden) => hidden?.State switch
    {
        HiddenState.None => T("keine", "none"),
        HiddenState.Found => F("{0} verborgen, NICHT gelöscht", "{0} hidden, NOT erased", DiskSize(hidden.Bytes)),
        HiddenState.NotApplicable => T("gibt es bei dieser Platte nicht", "this disk has no such areas"),
        _ => T("ließ sich nicht prüfen", "could not be checked"),
    };

    public static string Host(HostPart part) => part switch
    {
        HostPart.OperatingSystem => T("Betriebssystem", "Operating system"),
        HostPart.SystemManufacturer or HostPart.BiosVendor or HostPart.BoardManufacturer or HostPart.ChassisManufacturer or HostPart.ProcessorManufacturer => T("Hersteller", "Manufacturer"),
        HostPart.SystemProduct or HostPart.BoardProduct or HostPart.ProcessorName => T("Modell", "Model"),
        HostPart.SystemVersion or HostPart.BiosVersion or HostPart.BoardVersion or HostPart.ChassisVersion => T("Version", "Version"),
        HostPart.SystemSerial or HostPart.BoardSerial or HostPart.ChassisSerial => T("Seriennummer", "Serial number"),
        HostPart.SystemUuid => "UUID",
        HostPart.BiosDate => T("Datum", "Date"),
        HostPart.BoardAssetTag or HostPart.ChassisAssetTag => T("Inventarnummer", "Asset tag"),
        HostPart.ChassisType => T("Bauform", "Type"),
        HostPart.ProcessorFamily => T("Familie", "Family"),
        _ => T("Takt", "Speed"),
    };

    public static string HostValue(HostFact fact) => fact.Part switch
    {
        HostPart.ProcessorSpeed => $"{fact.Value} MHz",
        HostPart.ChassisType => fact.Value switch
        {
            "3" or "4" or "5" or "15" or "16" or "24" => T("Desktop", "Desktop"),
            "6" or "7" => T("Tower", "Tower"),
            "8" or "9" or "10" or "14" => T("Notebook", "Notebook"),
            "11" or "30" => T("Tablet", "Tablet"),
            "13" => T("All-in-One", "All in one"),
            "17" => T("Server", "Server"),
            "23" => T("Rack-Gehäuse", "Rack mount"),
            "28" or "29" => T("Blade", "Blade"),
            "31" or "32" => T("2-in-1", "2 in 1"),
            "35" or "36" => T("Mini-PC", "Mini PC"),
            _ => F("Nummer {0} nach SMBIOS", "number {0} as of SMBIOS", fact.Value),
        },
        _ => fact.Value,
    };

    /// <summary>What went wrong, why, and what it means. It stands in a notification of Windows, too, which ends after 255 characters.</summary>
    private static string Defects(WipeJob job)
    {
        // what could not even be written is told once, not again as something that is not confirmed
        long Beyond(IReadOnlyList<ByteRange> ranges) => ranges.Sum(range => range.Length - range.SharedWith(job.Unwritten));
        var unverified = Beyond(job.Unverified);
        var parts = new List<string>();
        if (job.Unwritten.Count > 0)
        {
            parts.Add(F("{0} ließen sich nicht überschreiben.", "{0} could not be overwritten.", Ui.FormatSize(job.UnwrittenBytes)));
        }

        if (job.Unreadable is null)
        {
            if (unverified > 0)
            {
                parts.Add(F("{0} ließen sich nicht bestätigen.", "{0} could not be confirmed.", Ui.FormatSize(unverified)));
            }
        }
        else
        {
            var unreadable = Beyond(job.Unreadable);
            if (unreadable > 0)
            {
                parts.Add(F("{0} ließen sich nicht zurücklesen.", "{0} could not be read back.", Ui.FormatSize(unreadable)));
            }

            if (unverified > unreadable)
            {
                parts.Add(F("{0} enthalten etwas anderes, als geschrieben wurde.", "{0} hold something else than what was written.", Ui.FormatSize(unverified - unreadable)));
            }
        }

        if (job.HasBadSectors)
        {
            parts.Add(job.PendingSectors switch
            {
                0 => T("Vermutlich sind dort Sektoren defekt.", "Sectors are probably bad there."),
                1 => T("Die Platte meldet selbst einen defekten Sektor.", "The disk itself reports a bad sector."),
                var count => F("Die Platte meldet selbst {0} defekte Sektoren.", "The disk itself reports {0} bad sectors.", Ui.FormatCount(count)),
            });
        }

        parts.Add(T("Dort können alte Daten stehen.", "Old data may be there."));
        return string.Join(" ", parts);
    }

    /// <summary>What the person can do about a disk that is not erased completely; empty for every other one.</summary>
    public static string WayOut(WipeJob job)
    {
        if (job.State != WipeState.Incomplete)
        {
            return "";
        }

        var destroy = T("Zerstöre die Platte mechanisch.", "Destroy the disk physically.");
        if (job.Unwritten.Count > 0 || job.Method == WipeMethodId.Firmware || (!job.HasBadSectors && job.Unreadable is null))
        {
            return destroy;
        }

        // "Alles zurücklesen" is the name of the choice: a sample reads a tenth, so there may be more of them
        if (job.HasBadSectors)
        {
            return destroy + " " + F("Oder lösche sie noch einmal mit der Prüfung „{0}“: Beim Schreiben ersetzt sie defekte Sektoren oft durch Reserve.",
                "Or erase it once more with the verification “{0}”: when it is written to, it often replaces bad sectors by spare ones.", Verify(Verification.Full));
        }

        return IsAtTheEdge(job)
            ? T("Betroffen ist nur der Anfang oder das Ende der Platte: Vielleicht hat ein anderes Programm eine neue Partitionstabelle geschrieben, zum Beispiel die Datenträgerverwaltung. Schließe es und lösche die Platte noch einmal.",
                "Only the beginning or the end of the disk is affected: another program may have written a new partition table, Disk Management for example. Close it and erase the disk once more.")
            : F("Lösche die Platte noch einmal mit der Prüfung „{0}“. Bleibt es dabei, zerstöre sie mechanisch.", "Erase the disk once more with the verification “{0}”. If it stays like this, destroy it physically.", Verify(Verification.Full));
    }

    /// <summary>All of it lies where partition tables are: in the first or the last MiB.</summary>
    private static bool IsAtTheEdge(WipeJob job) => job.Unverified.All(range => range.End <= 1 << 20 || range.Start >= job.Size - (1 << 20));

    /// <summary><see cref="Outcome"/> with the <see cref="WayOut"/>, where there is room for both.</summary>
    public static string OutcomeAndWayOut(WipeJob job) => $"{Outcome(job)} {WayOut(job)}".TrimEnd();
}
