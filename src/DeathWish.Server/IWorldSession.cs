namespace DeathWish.Server;

/// <summary>A room participant's output. The world shares immutable frames and never waits on transport I/O.</summary>
internal interface IWorldSession
{
    Guid SessionId { get; }
    bool IsDisconnected { get; }
    bool Send(byte[] frame);
    bool SendSnapshot(byte[] frame);
    void CloseInactiveConnection();
}
