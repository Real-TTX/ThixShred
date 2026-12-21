namespace ThixShred.Core.Wiping;

/// <summary>The app's end of the pipe to the helper process. The events come on a thread of their own, one after the other.</summary>
internal sealed class WiperClient : IDisposable
{
    private readonly Stream _pipe;
    private readonly object _sending = new();
    private int _isLost;

    public WiperClient(Stream pipe) => _pipe = pipe;

    public event Action<WiperMessage>? Received;

    /// <summary>The helper process is gone, and every job with it.</summary>
    public event Action<WiperClient>? Lost;

    public bool IsLost => Volatile.Read(ref _isLost) == 1;

    /// <summary>Begins to listen (the events are connected).</summary>
    public void Listen() => new Thread(() =>
    {
        try
        {
            while (true)
            {
                Received?.Invoke(WiperProtocol.Receive<WiperMessage>(_pipe));
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            End();
        }
    }) { IsBackground = true, Name = "ThixShred wiper pipe" }.Start();

    public void Start(WipeOrder order) => Send(new WiperRequest(WiperCommand.Start, order.JobId, order));

    public void Send(WiperCommand command, Guid jobId) => Send(new WiperRequest(command, jobId));

    /// <summary>Asks for the SMART values of a disk; the answer is a <see cref="WiperHealth"/> with this number.</summary>
    public void AskHealth(Guid question, string diskId) => Send(new WiperRequest(WiperCommand.Health, question, DiskId: diskId));

    /// <summary>Asks for the write protection of Windows to be taken away; the answer is a <see cref="WiperRelease"/> with this number.</summary>
    public void Release(Guid question, WipeOrder disk) => Send(new WiperRequest(WiperCommand.Release, question, disk));

    public void Dispose()
    {
        _pipe.Dispose();
        End();
    }

    private void Send(WiperRequest request)
    {
        try
        {
            lock (_sending)
            {
                WiperProtocol.Send(_pipe, request);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            End();
        }
    }

    private void End()
    {
        if (Interlocked.Exchange(ref _isLost, 1) == 0)
        {
            Lost?.Invoke(this);
        }
    }
}
