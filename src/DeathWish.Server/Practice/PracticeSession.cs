using System.Text;
using DeathWish.Protocol;

namespace DeathWish.Server;

/// <summary>A practice participant consumes world output synchronously, on the world thread, without retaining an output queue.</summary>
internal sealed class PracticeSession(PracticeBrain brain, PracticeMatch match) : IWorldSession
{
    private long _playerId;
    private long _lastSnapshotMs;

    public Guid SessionId { get; } = Guid.NewGuid();
    public bool IsDisconnected { get; private set; }
    internal MovementMailbox Movement { private get; set; } = null!;

    public bool Send(byte[] frame)
    {
        switch ((MessageType)frame[2])
        {
            case MessageType.JoinAck:
                JoinAck ack = PacketCodec.DecodeJoinAck(frame[PacketCodec.HEADER_SIZE..]);
                _playerId = ack.PlayerId;
                match.Register(_playerId);
                Console.WriteLine($"[Practice] room={ack.RoomId} bot={_playerId} style={brain.Name}");
                break;
            case MessageType.RaycastResult:
                string result = Encoding.UTF8.GetString(frame, PacketCodec.HEADER_SIZE, frame.Length - PacketCodec.HEADER_SIZE);
                brain.OnRayResult(result, _lastSnapshotMs);
                match.RecordShot(result);
                break;
        }
        return true;
    }

    public bool SendSnapshot(byte[] frame)
    {
        GaitWorldSnapshot snapshot = match.ReadSnapshot(frame);
        _lastSnapshotMs = snapshot.ServerTimeMicroseconds / TimeSpan.MicrosecondsPerMillisecond;
        if (brain.Think(snapshot, _playerId, _lastSnapshotMs) is PracticeInput input)
        {
            Movement.TrySetInput(input.Movement, input.Aim);
            if (input.Ray is CameraRay ray)
            {
                Movement.EnqueueAction(ray);
            }
            else if (input.Jump)
            {
                Movement.EnqueueAction(null);
            }
        }
        return true;
    }

    public void CloseInactiveConnection() => IsDisconnected = true;
}
