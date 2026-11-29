using System.Collections.Generic;
using DeathWish.Protocol;
using UnityEngine;

namespace DeathWish.Client
{
    public sealed partial class SyncTestClient
    {
        private const double MAX_BARRIER_INPUT_AGE_SECONDS = 0.25;
        private (short YawCentidegrees, double PressedAtSeconds)? _pendingBarrier;
        private readonly Dictionary<(long Owner, long Expires), BarrierLifetime> _barrierLifetimes =
            new Dictionary<(long, long), BarrierLifetime>();
        private readonly List<(long Owner, long Expires)> _finishedBarriers = new List<(long, long)>();
        private readonly List<BarrierState> _visibleBarriers = new List<BarrierState>();
        private IReadOnlyList<BarrierState> _receivedBarriers;
        private BarrierWorldView _barrierView;

        private sealed class BarrierLifetime
        {
            public readonly BarrierState State;
            public bool IsListed;
            public bool IsVisible;

            public BarrierLifetime(BarrierState state)
            {
                State = state;
            }
        }

        private void CaptureBarrierInput()
        {
            if (Time.frameCount == _captureFrame || !Input.GetKeyDown(KeyCode.Q))
            {
                return;
            }

            // The player may turn again while a movement or shot write is still in flight.
            float yawDegrees = Mathf.DeltaAngle(0f, _yawDegrees);
            _pendingBarrier = ((short)Mathf.RoundToInt(yawDegrees * CENTIDEGREES_PER_DEGREE), Time.unscaledTimeAsDouble);
            _nextInputSeconds = 0f;
        }

        private bool TryTakeBarrierInput(out short yawCentidegrees)
        {
            var pending = _pendingBarrier;
            _pendingBarrier = null;
            yawCentidegrees = pending.GetValueOrDefault().YawCentidegrees;
            return pending.HasValue && LocalHealth > 0 && _hasFocus && Cursor.lockState == CursorLockMode.Locked &&
                Time.unscaledTimeAsDouble - pending.Value.PressedAtSeconds <= MAX_BARRIER_INPUT_AGE_SECONDS;
        }

        private void ApplyBarrierRoster(IReadOnlyList<BarrierState> barriers)
        {
            if (barriers == null || ReferenceEquals(_receivedBarriers, barriers))
            {
                return;
            }
            _receivedBarriers = barriers;
            foreach (BarrierLifetime lifetime in _barrierLifetimes.Values)
            {
                lifetime.IsListed = false;
            }
            for (int index = 0; index < barriers.Count; index++)
            {
                BarrierState state = barriers[index];
                var key = (state.OwnerId, state.ExpiresAtMicroseconds);
                if (!_barrierLifetimes.TryGetValue(key, out BarrierLifetime lifetime))
                {
                    lifetime = new BarrierLifetime(state);
                    _barrierLifetimes.Add(key, lifetime);
                }
                lifetime.IsListed = true;
            }
        }

        private void RenderBarriers(long renderMicroseconds)
        {
            bool hasVisibilityChange = false;
            _visibleBarriers.Clear();
            _finishedBarriers.Clear();
            foreach (var entry in _barrierLifetimes)
            {
                BarrierLifetime lifetime = entry.Value;
                BarrierState state = lifetime.State;
                // The server can remove a field before expiry when its owner leaves the world.
                bool ownerDeparted = !lifetime.IsListed && !_positions.ContainsKey(state.OwnerId);
                if (ownerDeparted || renderMicroseconds >= state.ExpiresAtMicroseconds)
                {
                    hasVisibilityChange |= lifetime.IsVisible;
                    _finishedBarriers.Add(entry.Key);
                    continue;
                }

                long startMicroseconds = state.ExpiresAtMicroseconds - BarrierState.LIFETIME_MICROSECONDS;
                bool isVisible = renderMicroseconds >= startMicroseconds;
                hasVisibilityChange |= lifetime.IsVisible != isVisible;
                lifetime.IsVisible = isVisible;
                if (isVisible)
                {
                    _visibleBarriers.Add(state);
                }
            }
            foreach (var key in _finishedBarriers)
            {
                _barrierLifetimes.Remove(key);
            }
            if (!hasVisibilityChange)
            {
                return;
            }
            if (_barrierView == null)
            {
                _barrierView = new BarrierWorldView(transform);
            }
            _barrierView.Apply(_visibleBarriers);
        }

        private void ClearBarriers()
        {
            _receivedBarriers = null;
            _barrierLifetimes.Clear();
            _visibleBarriers.Clear();
            _finishedBarriers.Clear();
            _barrierView?.Clear();
        }
    }
}
