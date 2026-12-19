using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using ThixShred.Core.Models;

namespace ThixShred.Core.Infrastructure.Disks;

/// <summary>
/// The health of a disk under Windows. Two questions need no rights: the health log of an NVMe disk and the failure prediction of the storage stack, which carries the attribute table of a SATA disk.
/// SATA disks behind a USB dock, SAS disks and the limits of the maker are only told to a program with administrator rights: the helper process asks them directly, with commands that only read.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsHealth
{
    public static HealthReport Read(string id, bool mayAskDirectly)
    {
        // reading and writing is what Windows wants for a pass-through command; nothing here writes
        using var direct = mayAskDirectly
            ? WindowsNative.CreateFileW(id, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, IntPtr.Zero, WindowsNative.OpenExisting, 0, IntPtr.Zero)
            : null;
        using var handle = WindowsNative.OpenForQuery(id);
        return handle.IsInvalid ? new HealthReport() : SmartReader.Read(new Port(handle, direct is { IsInvalid: false } ? direct : null), direct is { IsInvalid: false });
    }

    private sealed class Port(SafeFileHandle handle, SafeFileHandle? direct) : ISmartPort
    {
        private const int Sector = 512;
        private const int TimeoutSeconds = 10;

        public byte[]? ReadNvmeLog()
        {
            // STORAGE_PROPERTY_QUERY { StorageDeviceProtocolSpecificProperty = 50, PropertyStandardQuery = 0 } + STORAGE_PROTOCOL_SPECIFIC_DATA
            // { ProtocolTypeNvme = 3, NVMeDataTypeLogPage = 2, log 2 (health), 0, offset 40, length 512 }
            const int header = 8;
            const int specific = 40;
            var query = new byte[header + specific + Sector];
            BitConverter.TryWriteBytes(query.AsSpan(0), 50);
            BitConverter.TryWriteBytes(query.AsSpan(header), 3);
            BitConverter.TryWriteBytes(query.AsSpan(header + 4), 2);
            BitConverter.TryWriteBytes(query.AsSpan(header + 8), 2);
            BitConverter.TryWriteBytes(query.AsSpan(header + 16), specific);
            BitConverter.TryWriteBytes(query.AsSpan(header + 20), Sector);
            return WindowsNative.Query(handle, WindowsNative.IoctlStorageQueryProperty, query.Length, query) is { Length: header + specific + Sector } answer ? answer[(header + specific)..] : null;
        }

        public (bool PredictsFailure, byte[] Table)? ReadPrediction() =>
            WindowsNative.Query(handle, WindowsNative.IoctlStoragePredictFailure, 4 + Sector) is { Length: 4 + Sector } answer ? (BitConverter.ToUInt32(answer, 0) != 0, answer[4..]) : null;

        public byte[]? ReadAta(byte feature)
        {
            if (direct is null)
            {
                return null;
            }

            // ATA_PASS_THROUGH_EX (64 bit): Length, AtaFlags (DRDY, DATA_IN), …, DataTransferLength at 8, TimeOutValue at 12, DataBufferOffset at 24, the registers at 40
            const int head = 48;
            var buffer = new byte[head + Sector];
            BitConverter.TryWriteBytes(buffer.AsSpan(0), (ushort)head);
            BitConverter.TryWriteBytes(buffer.AsSpan(2), (ushort)(0x01 | 0x02));
            BitConverter.TryWriteBytes(buffer.AsSpan(8), Sector);
            BitConverter.TryWriteBytes(buffer.AsSpan(12), TimeoutSeconds);
            BitConverter.TryWriteBytes(buffer.AsSpan(24), (long)head);
            byte[] registers = [feature, 1, 0, 0x4F, 0xC2, 0xA0, 0xB0, 0];
            registers.CopyTo(buffer, 40);
            return WindowsNative.DeviceIoControl(direct, WindowsNative.IoctlAtaPassThrough, buffer, buffer.Length, buffer, buffer.Length, out var returned, IntPtr.Zero)
                   && returned == buffer.Length && (buffer[46] & 0x01) == 0 // the error bit of the status register
                ? buffer[head..]
                : null;
        }

        public byte[]? ReadScsi(byte[] command, int length)
        {
            if (direct is null)
            {
                return null;
            }

            // SCSI_PASS_THROUGH (64 bit): Length, ScsiStatus, …, CdbLength at 6, SenseInfoLength at 7, DataIn at 8, DataTransferLength at 12, TimeOutValue at 16, DataBufferOffset at 24,
            // SenseInfoOffset at 32, the command at 36
            const int head = 56;
            const int sense = 32;
            var buffer = new byte[head + sense + length];
            BitConverter.TryWriteBytes(buffer.AsSpan(0), (ushort)head);
            buffer[6] = (byte)command.Length;
            buffer[7] = sense;
            buffer[8] = 1; // SCSI_IOCTL_DATA_IN
            BitConverter.TryWriteBytes(buffer.AsSpan(12), length);
            BitConverter.TryWriteBytes(buffer.AsSpan(16), TimeoutSeconds);
            BitConverter.TryWriteBytes(buffer.AsSpan(24), (long)(head + sense));
            BitConverter.TryWriteBytes(buffer.AsSpan(32), head);
            command.CopyTo(buffer, 36);
            if (!WindowsNative.DeviceIoControl(direct, WindowsNative.IoctlScsiPassThrough, buffer, buffer.Length, buffer, buffer.Length, out _, IntPtr.Zero) || buffer[2] != 0)
            {
                return null;
            }

            var received = Math.Min(length, BitConverter.ToInt32(buffer, 12));
            return received > 0 ? buffer[(head + sense)..(head + sense + received)] : null;
        }
    }
}
