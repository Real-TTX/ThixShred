using System.Text.Json;
using System.Text.Json.Serialization;
using ThixShred.Core.Models;

namespace ThixShred.Core.Wiping;

internal enum WiperCommand
{
    Start = 0,
    Pause = 1,
    Resume = 2,
    Cancel = 3,

    /// <summary>The SMART values of a disk (<see cref="WiperRequest.DiskId"/>), asked with rights.</summary>
    Health = 4,

    /// <summary>Takes the write protection of Windows away from the disk in <see cref="WiperRequest.Order"/>.</summary>
    Release = 5,
}

/// <summary>What the app asks of the helper process; <see cref="Order"/> only with <see cref="WiperCommand.Start"/> and <see cref="WiperCommand.Release"/>.</summary>
internal sealed record WiperRequest(WiperCommand Command, Guid JobId, WipeOrder? Order = null, string DiskId = "");

/// <summary>The SMART values of a disk; <see cref="JobId"/> is the number of the question.</summary>
internal sealed record WiperHealth(Guid JobId, string DiskId, HealthReport Health);

/// <summary>The write protection is gone (<see cref="WipeProblem.None"/>), or why not; <see cref="JobId"/> is the number of the question.</summary>
internal sealed record WiperRelease(Guid JobId, WipeProblem Problem, string Detail);

/// <summary>What the helper process tells: how all running jobs stand, that one is over, the health of a disk, or that one was released.</summary>
internal sealed record WiperMessage(IReadOnlyList<WipeStatus>? Running = null, WipeEnd? End = null, WiperHealth? Health = null, WiperRelease? Release = null);

/// <summary>The messages on the pipe between the app and the helper process: the length (four bytes, little endian), then JSON. A broken message ends the connection.</summary>
internal static class WiperProtocol
{
    private const int MaximumMessage = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static void Send<T>(Stream pipe, T message)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        var frame = new byte[sizeof(int) + data.Length];
        BitConverter.TryWriteBytes(frame, data.Length);
        data.CopyTo(frame, sizeof(int));
        pipe.Write(frame);
        pipe.Flush();
    }

    /// <summary>The next message; an <see cref="IOException"/> when the other side is gone, an <see cref="InvalidDataException"/> for nonsense.</summary>
    public static T Receive<T>(Stream pipe)
    {
        var head = new byte[sizeof(int)];
        pipe.ReadExactly(head);
        var length = BitConverter.ToInt32(head);
        if (length is <= 0 or > MaximumMessage)
        {
            throw new InvalidDataException("A broken message.");
        }

        var data = new byte[length];
        pipe.ReadExactly(data);
        try
        {
            return JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("An empty message.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("A broken message.", exception);
        }
    }
}
