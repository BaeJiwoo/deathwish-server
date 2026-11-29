using System.Numerics;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using DeathWish.Server;

internal static class MovementInputTests
{
    private const float TOLERANCE = .00001f;

    public static void Run()
    {
        foreach (float yaw in new[] { 44.9914f, 45, 134.9869f, 135, 225, 315, -45, float.MaxValue })
        {
            CheckInput(1, 1, yaw);
        }
        for (int step = 0; step <= 36000; step++)
        {
            float yaw = step / 100f;
            foreach (float strafe in new[] { -1f, 0, 1 })
            {
                foreach (float forward in new[] { -1f, 0, 1 })
                {
                    CheckInput(strafe, forward, yaw);
                }
            }
        }
        MoveInput forwardAtRight = MovementInput.FromLocalAxes(10, 0, 1, 90);
        Require(Math.Abs(forwardAtRight.X - 1) < TOLERANCE && Math.Abs(forwardAtRight.Z) < TOLERANCE,
            "Yaw maps forward into world X");
        MoveInput strafeAtRight = MovementInput.FromLocalAxes(10, 1, 0, 90);
        Require(Math.Abs(strafeAtRight.X) < TOLERANCE && Math.Abs(strafeAtRight.Z + 1) < TOLERANCE,
            "Yaw maps strafe into negative Z");
        MoveInput analog = MovementInput.FromLocalAxes(0, .3f, .4f, 34);
        Require(Math.Abs(Math.Sqrt(analog.X * analog.X + analog.Z * analog.Z) - .5) < TOLERANCE,
            "Analog magnitude preserved");
        Reject(() => MovementInput.FromLocalAxes(0, 2, 0, 0));
        Reject(() => MovementInput.FromLocalAxes(0, float.NaN, 0, 0));
        Reject(() => MovementInput.FromLocalAxes(0, 0, 1, float.PositiveInfinity));
        Reject(() => new MoveInput(0, 1.0000001f, 0).Validate());
        Console.WriteLine("PASS client rotated input: reproduced boundary angles, full yaw sweep, analog/stop, finite bounds and strict server validation");
        VerifyDashMailbox();
        VerifyConnectionTimeout();
    }

    private static void VerifyConnectionTimeout()
    {
        var clock = new ManualTimeProvider();
        var mailbox = new MovementMailbox(clock);
        clock.Advance(TimeSpan.FromSeconds(MovementMailbox.CONNECTION_TIMEOUT_SECONDS - 1));
        Require(!mailbox.HasConnectionTimedOut(), "A new connection has a grace period");
        Require(mailbox.TrySetInput(new MoveInput(1, 0, 0)), "Idle input refreshes connection activity");
        clock.Advance(TimeSpan.FromSeconds(MovementMailbox.CONNECTION_TIMEOUT_SECONDS - 1));
        Require(!mailbox.HasConnectionTimedOut(), "Recent idle input keeps connection alive");
        Require(!mailbox.TrySetInput(new MoveInput(1, 0, 0)), "Duplicate input is rejected");
        clock.Advance(TimeSpan.FromSeconds(1));
        Require(mailbox.HasConnectionTimedOut(), "Stale input does not keep a connection alive");
        Console.WriteLine("PASS connection timeout grace, accepted idle input and stale sequence");
    }

    private static void VerifyDashMailbox()
    {
        var clock = new ManualTimeProvider();
        var mailbox = new MovementMailbox(clock);
        var aim = new AimAngles(9000, 0);
        Require(mailbox.TrySetInput(new MoveInput(uint.MaxValue, 1, 0, MovementButtons.Dash), aim),
            "Dash press accepted");
        Require(mailbox.TrySetInput(new MoveInput(0, 0, 1, MovementButtons.Sprint), aim),
            "Later movement can arrive before the world tick");
        Require(!mailbox.TrySetInput(new MoveInput(uint.MaxValue, -1, 0, MovementButtons.Dash)),
            "Stale dash rejected after sequence wrap");
        Vector3 direction = mailbox.GetDirection(out AimAngles? sampledAim, out MovementButtons held, out Vector3? dash);
        Require(direction == Vector3.UnitZ && held == MovementButtons.Sprint && sampledAim.Equals(aim) && dash == Vector3.UnitX,
            "The tick takes the latest held input and the original dash press direction");
        mailbox.GetDirection(out _, out held, out dash);
        Require(dash is null && held == MovementButtons.Sprint, "A single dash press is consumed only once");

        mailbox.TrySetInput(new MoveInput(1, 0, 1, MovementButtons.Dash), aim);
        clock.Advance(TimeSpan.FromMilliseconds(MovementMailbox.INPUT_TIMEOUT_MS));
        Require(mailbox.TrySetInput(new MoveInput(2, 0, 1, MovementButtons.Crouch), aim),
            "Fresh crouch input accepted after expiry");
        mailbox.GetDirection(out _, out held, out dash);
        Require(held == MovementButtons.Crouch && dash is null,
            "A fresh crouch input cannot revive an expired dash press");
        clock.Advance(TimeSpan.FromMilliseconds(MovementMailbox.INPUT_TIMEOUT_MS));
        direction = mailbox.GetDirection(out sampledAim, out held, out dash);
        Require(direction == Vector3.Zero && held == MovementButtons.None && dash is null && sampledAim.Equals(aim),
            "Expiry releases movement buttons while retaining the last camera aim");

        mailbox.TrySetInput(new MoveInput(3, 1, 0, MovementButtons.Dash | MovementButtons.Crouch));
        mailbox.TrySetInput(new MoveInput(4, 0, 1));
        direction = mailbox.GetDirection(out _, out held, out dash);
        Require(direction == Vector3.UnitZ && held == MovementButtons.None && dash is null,
            "Releasing crouch before the tick cannot turn a crouched dash request into a standing dash");

        mailbox.TrySetInput(new MoveInput(5, 1, 0, MovementButtons.Dash | MovementButtons.Sprint));
        mailbox.DiscardDeadInput();
        direction = mailbox.GetDirection(out _, out held, out dash);
        Require(direction == Vector3.Zero && held == MovementButtons.None && dash is null,
            "Death discards both pending dash and held sprint");
        Console.WriteLine("PASS sequenced dash direction, one-shot consumption, expiry and death cleanup");
    }

    private static void CheckInput(float strafe, float forward, float yaw)
    {
        MoveInput input = MovementInput.FromLocalAxes(uint.MaxValue, strafe, forward, yaw);
        byte[] frame = PacketCodec.EncodeMoveInput(input);
        MoveInput decoded = PacketCodec.DecodeMoveInput(frame[PacketCodec.HEADER_SIZE..]);
        Require(decoded.Sequence == uint.MaxValue && decoded.X == input.X && decoded.Z == input.Z,
            "Client input survives wire round trip");
        double expectedLength = Math.Min(1, Math.Sqrt(strafe * strafe + forward * forward));
        double actualLength = Math.Sqrt((double)input.X * input.X + (double)input.Z * input.Z);
        Require(Math.Abs(actualLength - expectedLength) < TOLERANCE, "Rotation preserves normalized magnitude");
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException)
        {
            return;
        }
        throw new Exception("Invalid movement accepted");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
