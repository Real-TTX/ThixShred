using ThixShred.Core.Models;

namespace ThixShred;

/// <summary>The names of the SMART values and how their numbers read, German and English. A number nobody knows keeps its number: makers invent their own.</summary>
internal static class SmartTexts
{
    private static readonly Dictionary<int, (string De, string En)> Names = new()
    {
        [1] = ("Lesefehler (roh)", "Raw read error rate"), [2] = ("Durchsatz", "Throughput performance"), [3] = ("Anlaufzeit", "Spin-up time"), [4] = ("Starts und Stopps", "Start/stop count"),
        [5] = ("Ersetzte Sektoren", "Reallocated sectors"), [7] = ("Suchfehler (roh)", "Seek error rate"), [8] = ("Suchzeit", "Seek time performance"), [9] = ("Betriebsstunden", "Power-on hours"),
        [10] = ("Wiederholte Anläufe", "Spin retry count"), [11] = ("Wiederholte Kalibrierungen", "Calibration retries"), [12] = ("Einschaltvorgänge", "Power cycles"),
        [170] = ("Reserveblöcke", "Reserved blocks"), [171] = ("Fehler beim Beschreiben", "Program failures"), [172] = ("Fehler beim Löschen von Blöcken", "Erase failures"), [173] = ("Löschzyklen im Schnitt", "Average erase cycles"),
        [174] = ("Stromausfälle im Betrieb", "Unexpected power losses"), [175] = ("Schutz bei Stromausfall", "Power loss protection"), [177] = ("Abnutzung der Zellen", "Wear leveling"),
        [179] = ("Benutzte Reserveblöcke", "Used reserved blocks"), [180] = ("Freie Reserveblöcke", "Unused reserved blocks"), [181] = ("Fehler beim Beschreiben (gesamt)", "Program failures (total)"),
        [182] = ("Fehler beim Löschen (gesamt)", "Erase failures (total)"), [183] = ("Defekte Blöcke im Betrieb", "Runtime bad blocks"), [184] = ("Fehler auf dem Weg durch die Platte", "End-to-end errors"),
        [187] = ("Gemeldete Lesefehler", "Reported uncorrectable errors"), [188] = ("Zeitüberschreitungen", "Command timeouts"), [189] = ("Zu hohe Kopfflughöhe", "High fly writes"), [190] = ("Temperatur der Luft", "Airflow temperature"),
        [191] = ("Erschütterungen", "Shock sensor"), [192] = ("Notparken der Köpfe", "Power-off retracts"), [193] = ("Parkvorgänge der Köpfe", "Load cycles"), [194] = ("Temperatur", "Temperature"),
        [195] = ("Korrigierte Fehler (roh)", "ECC recovered"), [196] = ("Ersetzungsvorgänge", "Reallocation events"), [197] = ("Unlesbare Sektoren, die warten", "Pending sectors"),
        [198] = ("Nicht korrigierbare Sektoren", "Offline uncorrectable sectors"), [199] = ("Übertragungsfehler am Kabel", "Interface CRC errors"), [200] = ("Schreibfehler", "Write errors"),
        [220] = ("Verschobene Scheiben", "Disk shift"), [222] = ("Stunden mit geladenen Köpfen", "Loaded hours"), [223] = ("Wiederholtes Laden der Köpfe", "Load retries"), [225] = ("Parkvorgänge der Köpfe", "Load cycles"),
        [226] = ("Ladezeit der Köpfe", "Load-in time"), [231] = ("Verbleibende Lebensdauer", "Life left"), [232] = ("Verfügbare Reserve", "Available reserve"), [233] = ("Abnutzung des Speichers", "Media wearout"),
        [240] = ("Flugstunden der Köpfe", "Head flying hours"), [241] = ("Geschriebene Daten (Einheiten)", "Data written (units)"), [242] = ("Gelesene Daten (Einheiten)", "Data read (units)"),
        [249] = ("Auf den Speicher geschrieben", "Written to the memory"), [250] = ("Wiederholte Leseversuche", "Read retries"), [254] = ("Stürze", "Free falls"),

        [SmartId.NvmeWarning] = ("Warnungen der SSD", "Critical warnings"), [SmartId.NvmeTemperature] = ("Temperatur", "Temperature"), [SmartId.NvmeSpare] = ("Verfügbare Reserve", "Available spare"),
        [SmartId.NvmeSpareLimit] = ("Grenze der Reserve", "Spare threshold"), [SmartId.NvmeUsed] = ("Verbrauchte Lebensdauer", "Life used"), [SmartId.NvmeRead] = ("Gelesene Daten", "Data read"),
        [SmartId.NvmeWritten] = ("Geschriebene Daten", "Data written"), [SmartId.NvmeReadCommands] = ("Lesebefehle", "Read commands"), [SmartId.NvmeWriteCommands] = ("Schreibbefehle", "Write commands"),
        [SmartId.NvmeBusyMinutes] = ("Zeit unter Last", "Busy time"), [SmartId.NvmePowerCycles] = ("Einschaltvorgänge", "Power cycles"), [SmartId.NvmePowerOnHours] = ("Betriebsstunden", "Power-on hours"),
        [SmartId.NvmeUnsafeShutdowns] = ("Stromausfälle im Betrieb", "Unsafe shutdowns"), [SmartId.NvmeMediaErrors] = ("Nicht korrigierbare Fehler", "Uncorrectable errors"),
        [SmartId.NvmeErrorEntries] = ("Einträge im Fehlerprotokoll", "Error log entries"),

        [SmartId.ScsiTemperature] = ("Temperatur", "Temperature"), [SmartId.ScsiTemperatureLimit] = ("Höchste erlaubte Temperatur", "Highest allowed temperature"), [SmartId.ScsiPowerOnHours] = ("Betriebsstunden", "Power-on hours"),
        [SmartId.ScsiGrownDefects] = ("Ersetzte Sektoren", "Grown defects"), [SmartId.ScsiReadCorrected] = ("Korrigierte Lesefehler", "Corrected read errors"),
        [SmartId.ScsiReadUncorrected] = ("Nicht korrigierte Lesefehler", "Uncorrected read errors"), [SmartId.ScsiWriteCorrected] = ("Korrigierte Schreibfehler", "Corrected write errors"),
        [SmartId.ScsiWriteUncorrected] = ("Nicht korrigierte Schreibfehler", "Uncorrected write errors"), [SmartId.ScsiVerifyUncorrected] = ("Nicht korrigierte Prüffehler", "Uncorrected verify errors"),
        [SmartId.ScsiStartStops] = ("Starts und Stopps", "Start/stop count"), [SmartId.ScsiRead] = ("Gelesene Daten", "Data read"), [SmartId.ScsiWritten] = ("Geschriebene Daten", "Data written"),
    };

    /// <summary>The values that matter before and after erasing (the certificate compares them).</summary>
    public static readonly IReadOnlyList<int> Compared =
    [
        SmartId.PowerOnHours, SmartId.Reallocated, 196, SmartId.Pending, SmartId.Uncorrectable, 187, 199, SmartId.NvmePowerOnHours, SmartId.NvmeSpare, SmartId.NvmeUsed, SmartId.NvmeWritten, SmartId.NvmeMediaErrors,
        SmartId.ScsiPowerOnHours, SmartId.ScsiGrownDefects, SmartId.ScsiReadUncorrected, SmartId.ScsiWriteUncorrected, SmartId.ScsiVerifyUncorrected,
    ];

    public static string Name(int id) => Names.TryGetValue(id, out var name) ? T(name.De, name.En) : F("Wert {0} des Herstellers", "Maker's value {0}", id);

    /// <summary>The number as a person reads it: hours, degrees, bytes – or just the number.</summary>
    public static string Raw(SmartValue value) => value.Id switch
    {
        SmartId.Temperature or SmartId.AirflowTemperature => $"{value.Raw & 0xFF} °C",
        SmartId.NvmeTemperature or SmartId.ScsiTemperature or SmartId.ScsiTemperatureLimit => $"{value.Raw} °C",
        SmartId.PowerOnHours => Hours(value.Raw & 0xFFFFFF),
        SmartId.NvmePowerOnHours or SmartId.ScsiPowerOnHours => Hours(value.Raw),
        SmartId.NvmeBusyMinutes => Hours(value.Raw / 60),
        SmartId.NvmeRead or SmartId.NvmeWritten or SmartId.ScsiRead or SmartId.ScsiWritten => Texts.DiskSize(value.Raw),
        SmartId.NvmeSpare or SmartId.NvmeSpareLimit or SmartId.NvmeUsed => $"{value.Raw} %",
        SmartId.NvmeWarning => value.Raw == 0 ? T("keine", "none") : Warnings(value.Raw),
        SmartId.Reallocated or SmartId.Pending or SmartId.Uncorrectable => Ui.FormatCount(value.Raw & 0xFFFFFFFF),
        _ => Ui.FormatCount(value.Raw),
    };

    /// <summary>"21.400 Std."</summary>
    public static string Hours(long hours) => F("{0} Std.", "{0} h", Ui.FormatCount(hours));

    /// <summary>"2,4 Jahre", for the line under the hours.</summary>
    public static string Years(long hours) => hours < 24 * 60 ? T("fast neu", "nearly new") : hours < 24 * 365 ? F("{0} Monate am Stück", "{0} months in a row", (hours / 730).ToString(Culture))
        : F("{0} Jahre am Stück", "{0} years in a row", (hours / 8766.0).ToString("0.#", Culture));

    public static string Source(SmartSource source) => source switch
    {
        SmartSource.Ata => T("SMART-Tabelle der Platte", "SMART table of the disk"),
        SmartSource.Nvme => T("Protokoll der NVMe-SSD", "Log of the NVMe SSD"),
        SmartSource.Scsi => T("Protokollseiten der SAS-Platte", "Log pages of the SAS disk"),
        SmartSource.System => T("Urteil von macOS", "Verdict of macOS"),
        _ => "",
    };

    private static string Warnings(long bits)
    {
        (int Bit, string Text)[] meanings =
        [
            (0, T("Reserve verbraucht", "spare used up")), (1, T("Temperatur", "temperature")), (2, T("unzuverlässig", "unreliable")), (3, T("nur noch lesbar", "read-only")), (4, T("Pufferschutz ausgefallen", "cache protection failed")),
        ];
        var named = meanings.Where(meaning => (bits & (1L << meaning.Bit)) != 0).Select(meaning => meaning.Text).ToList();
        return named.Count > 0 ? string.Join(", ", named) : $"0x{bits:X2}";
    }
}
