using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using ThixShred.Core.Models;

namespace ThixShred.Core.Infrastructure;

/// <summary>What the computer tells about itself – maker, model, serial number, processor –, for the certificate. Windows: the SMBIOS table of the firmware; macOS: system_profiler. No rights needed.</summary>
internal static class HostReader
{
    private const uint Rsmb = 0x52534D42; // "RSMB"

    private static readonly Lazy<IReadOnlyList<HostFact>> Known = new(Read);

    /// <summary>What makers write when they wrote nothing.</summary>
    private static readonly string[] Nothing =
    [
        "to be filled by o.e.m.", "default string", "not specified", "not applicable", "none", "n/a", "unknown", "system manufacturer", "system product name", "system version", "system serial number",
        "chassis manufacture", "chassis version", "chassis serial number", "asset-1234567890", "no asset tag", "empty", "invalid", "o.e.m.", "x.x",
    ];

    internal static IReadOnlyList<HostFact>? ForTests { get; set; }

    /// <summary>Read once; a computer does not change while it runs.</summary>
    public static IReadOnlyList<HostFact> Get() => ForTests ?? Known.Value;

    private static IReadOnlyList<HostFact> Read()
    {
        var facts = new List<HostFact> { new(HostPart.OperatingSystem, RuntimeInformation.OSDescription.Trim()) };
        try
        {
            if (OperatingSystem.IsWindows())
            {
                facts.AddRange(Parse(Table()));
                Add(facts, HostPart.ProcessorFamily, Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"));
            }
            else if (OperatingSystem.IsMacOS())
            {
                facts.AddRange(ParseProfiler(ProcessRunner.Run("/usr/sbin/system_profiler", ["SPHardwareDataType", "-json"], TimeSpan.FromSeconds(20)).Output));
            }
            else if (OperatingSystem.IsLinux())
            {
                facts.AddRange(ReadFirmware());
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or EntryPointNotFoundException)
        {
            Log.Info($"The computer does not tell what it is: {exception.Message}");
        }

        return facts;
    }

    /// <summary>The structures of SMBIOS: a type, the length of the fixed part, then the texts, each ended by zero and all of them by one more. Nothing is trusted.</summary>
    internal static IReadOnlyList<HostFact> Parse(ReadOnlySpan<byte> table)
    {
        var facts = new List<HostFact>();
        var known = new HashSet<byte>();
        for (var at = 0; at + 4 <= table.Length;)
        {
            var (type, length) = (table[at], table[at + 1]);
            if (length < 4 || at + length > table.Length || type == 127)
            {
                break;
            }

            var part = table.Slice(at, length);
            var texts = new List<string>();
            var next = at + length;
            while (next < table.Length && table[next] != 0)
            {
                var end = table[next..].IndexOf((byte)0);
                if (end < 0)
                {
                    return facts;
                }

                texts.Add(Encoding.Latin1.GetString(table.Slice(next, end)));
                next += end + 1;
            }

            at = next + (texts.Count == 0 ? 2 : 1);
            if (type <= 4 && known.Add(type)) // the first of each: a computer may have several processors
            {
                Take(facts, type, part, texts);
            }
        }

        return facts;
    }

    private static void Take(List<HostFact> facts, byte type, ReadOnlySpan<byte> part, List<string> texts)
    {
        switch (type)
        {
            case 0:
                AddText(HostPart.BiosVendor, part, 4);
                AddText(HostPart.BiosVersion, part, 5);
                AddText(HostPart.BiosDate, part, 8);
                break;
            case 1:
                AddText(HostPart.SystemManufacturer, part, 4);
                AddText(HostPart.SystemProduct, part, 5);
                AddText(HostPart.SystemVersion, part, 6);
                AddText(HostPart.SystemSerial, part, 7);
                if (part.Length >= 24 && part[8..24].IndexOfAnyExcept((byte)0) >= 0 && part[8..24].IndexOfAnyExcept((byte)0xFF) >= 0)
                {
                    facts.Add(new HostFact(HostPart.SystemUuid, new Guid(part[8..24]).ToString("D").ToUpperInvariant()));
                }

                break;
            case 2:
                AddText(HostPart.BoardManufacturer, part, 4);
                AddText(HostPart.BoardProduct, part, 5);
                AddText(HostPart.BoardVersion, part, 6);
                AddText(HostPart.BoardSerial, part, 7);
                AddText(HostPart.BoardAssetTag, part, 8);
                break;
            case 3:
                AddText(HostPart.ChassisManufacturer, part, 4);
                if (part.Length > 5 && (part[5] & 0x7F) is > 2 and var kind)
                {
                    facts.Add(new HostFact(HostPart.ChassisType, kind.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }

                AddText(HostPart.ChassisVersion, part, 6);
                AddText(HostPart.ChassisSerial, part, 7);
                AddText(HostPart.ChassisAssetTag, part, 8);
                break;
            case 4:
                AddText(HostPart.ProcessorManufacturer, part, 7);
                AddText(HostPart.ProcessorName, part, 16);
                if (part.Length >= 24 && BinaryPrimitives.ReadUInt16LittleEndian(part[22..]) is > 0 and var speed)
                {
                    facts.Add(new HostFact(HostPart.ProcessorSpeed, speed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }

                break;
        }

        void AddText(HostPart name, ReadOnlySpan<byte> structure, int place)
        {
            if (place < structure.Length && structure[place] is > 0 and var number && number <= texts.Count)
            {
                Add(facts, name, texts[number - 1]);
            }
        }
    }

    internal static IReadOnlyList<HostFact> ParseProfiler(string json)
    {
        var facts = new List<HostFact>();
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("SPHardwareDataType", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            return facts;
        }

        var mac = list[0];
        string? Text(string name) => mac.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        Add(facts, HostPart.SystemManufacturer, "Apple Inc.");
        Add(facts, HostPart.SystemProduct, Text("machine_name"));
        Add(facts, HostPart.SystemVersion, Text("machine_model"));
        Add(facts, HostPart.SystemSerial, Text("serial_number"));
        Add(facts, HostPart.SystemUuid, Text("platform_UUID"));
        Add(facts, HostPart.BiosVersion, Text("boot_rom_version"));
        Add(facts, HostPart.ProcessorName, Text("chip_type") ?? Text("cpu_type"));
        return facts;
    }

    private static void Add(List<HostFact> facts, HostPart part, string? value)
    {
        value = value?.Trim() ?? "";
        if (value.Length > 0 && !Nothing.Contains(value, StringComparer.OrdinalIgnoreCase) && value.Any(letter => letter is not ('0' or ' ' or '-' or '.')))
        {
            facts.Add(new HostFact(part, value));
        }
    }

    /// <summary>What the kernel shows of the SMBIOS table; the serial numbers it keeps from a program without rights.</summary>
    private static List<HostFact> ReadFirmware()
    {
        var facts = new List<HostFact>();
        foreach (var (part, name) in new[]
                 {
                     (HostPart.BiosVendor, "bios_vendor"), (HostPart.BiosVersion, "bios_version"), (HostPart.BiosDate, "bios_date"), (HostPart.SystemManufacturer, "sys_vendor"), (HostPart.SystemProduct, "product_name"),
                     (HostPart.SystemVersion, "product_version"), (HostPart.SystemSerial, "product_serial"), (HostPart.SystemUuid, "product_uuid"), (HostPart.BoardManufacturer, "board_vendor"), (HostPart.BoardProduct, "board_name"),
                     (HostPart.BoardVersion, "board_version"), (HostPart.BoardSerial, "board_serial"), (HostPart.ChassisManufacturer, "chassis_vendor"), (HostPart.ChassisType, "chassis_type"),
                 })
        {
            try
            {
                Add(facts, part, File.ReadAllText("/sys/class/dmi/id/" + name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // not on this computer, or not for everybody
            }
        }

        Add(facts, HostPart.ProcessorName, File.ReadLines("/proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[^1]);
        return facts;
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Table()
    {
        var size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size is < 8 or > 1 << 20)
        {
            return [];
        }

        var buffer = new byte[size];
        var read = GetSystemFirmwareTable(Rsmb, 0, buffer, size);

        // RawSMBIOSData: four bytes of versions, the length, then the table
        return read == size ? buffer[8..(int)Math.Min(size, 8 + BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4)))] : [];
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);
}
