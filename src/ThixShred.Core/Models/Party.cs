using System.Text.Json.Serialization;

namespace ThixShred.Core.Models;

/// <summary>Somebody a certificate names: who erases, or whose disks they are.</summary>
public sealed record Party(string Name = "", string Address = "", string Contact = "", string Phone = "")
{
    public static readonly Party Nobody = new();

    [JsonIgnore]
    public bool IsEmpty => Name.Length == 0 && Address.Length == 0 && Contact.Length == 0 && Phone.Length == 0;

    public Party Trimmed() => new(Name.Trim(), Address.Trim(), Contact.Trim(), Phone.Trim());
}

/// <summary>What a computer tells about itself. The numbers are stored.</summary>
public enum HostPart
{
    OperatingSystem = 0,
    SystemManufacturer = 1,
    SystemProduct = 2,
    SystemVersion = 3,
    SystemSerial = 4,
    SystemUuid = 5,
    BiosVendor = 6,
    BiosVersion = 7,
    BiosDate = 8,
    BoardManufacturer = 9,
    BoardProduct = 10,
    BoardVersion = 11,
    BoardSerial = 12,
    BoardAssetTag = 13,
    ChassisManufacturer = 14,

    /// <summary>The number SMBIOS has for it.</summary>
    ChassisType = 15,
    ChassisVersion = 16,
    ChassisSerial = 17,
    ChassisAssetTag = 18,
    ProcessorManufacturer = 19,
    ProcessorName = 20,
    ProcessorFamily = 21,

    /// <summary>In megahertz.</summary>
    ProcessorSpeed = 22,
}

public sealed record HostFact(HostPart Part, string Value);
