using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct CrowdWalker
    {
        public CrowdWalker(string id, Position position, Position direction, bool moving, bool yielding)
        {
            Id = id ?? ""; Position = position; Direction = direction; Moving = moving; Yielding = yielding;
        }
        public string Id { get; }
        public Position Position { get; }
        public Position Direction { get; }
        public bool Moving { get; }
        public bool Yielding { get; }
    }

    public struct WalkerYieldState
    {
        public bool Active;
        public double Since;
        public double CooldownUntil;
        public void Reset() { Active = false; Since = 0; CooldownUntil = 0; }
    }

    public static class WalkerCrowdYield
    {
        public const double AheadMetres = 1.4;
        public const double FollowAheadMetres = 0.85;
        public const double CorridorHalfWidthMetres = 0.65;
        public const double FollowHalfWidthMetres = 0.42;
        public const double HeightToleranceMetres = 1.5;
        public const double SameDirectionDot = 0.5;
        public const double MinimumYieldSeconds = 0.35;
        public const double MaximumYieldSeconds = 1.0;
        public const double CooldownSeconds = 2.0;
        public const double ReversalSpeedMetresPerSecond = 0.2;
        public const double ReversalDot = -0.25;
        public const double ReversalCrowdMetres = 2.0;
        public const int MinimumAvoidancePriority = 30;
        public const int MaximumAvoidancePriority = 69;

        public static int AvoidancePriority(string id)
        {
            if (string.IsNullOrEmpty(id)) return 50;
            uint hash = 2166136261u;
            for (int i = 0; i < id.Length; i++)
            {
                hash ^= id[i];
                hash *= 16777619u;
            }
            int span = MaximumAvoidancePriority - MinimumAvoidancePriority + 1;
            return MinimumAvoidancePriority + (int)(hash % (uint)span);
        }

        public static bool ShouldYieldTieBreak(string selfId, string otherId)
        {
            int selfPriority = AvoidancePriority(selfId);
            int otherPriority = AvoidancePriority(otherId);
            if (selfPriority != otherPriority) return selfPriority > otherPriority;
            return string.CompareOrdinal(selfId ?? "", otherId ?? "") > 0;
        }

        public static bool IsReversing(Position direction, Position velocity)
        {
            if (!direction.IsFinite || !velocity.IsFinite) return false;
            double dirLen = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
            double velLen = Math.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
            if (!Position.Finite(dirLen) || !Position.Finite(velLen) || dirLen <= 1e-6 || velLen < ReversalSpeedMetresPerSecond) return false;
            double dot = (direction.X * velocity.X + direction.Z * velocity.Z) / (dirLen * velLen);
            return Position.Finite(dot) && dot < ReversalDot;
        }

        public static bool HasBlocker(string selfId, Position position, Position direction, Position velocity, IReadOnlyList<CrowdWalker>? others)
        {
            if (others == null || others.Count == 0 || !position.IsFinite || !direction.IsFinite) return false;
            double dirLen = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
            if (!Position.Finite(dirLen) || dirLen <= 1e-6) return false;
            double dirX = direction.X / dirLen, dirZ = direction.Z / dirLen;
            bool reversing = IsReversing(direction, velocity);
            double reach = Math.Max(reversing ? ReversalCrowdMetres : 0, AheadMetres + CorridorHalfWidthMetres);
            double reversalSq = ReversalCrowdMetres * ReversalCrowdMetres;
            for (int i = 0; i < others.Count; i++)
            {
                var other = others[i];
                if (other.Id == selfId || !other.Position.IsFinite) continue;
                if (Math.Abs(other.Position.Y - position.Y) > HeightToleranceMetres) continue;
                double dx = other.Position.X - position.X, dz = other.Position.Z - position.Z;
                if (Math.Abs(dx) > reach || Math.Abs(dz) > reach) continue;
                if (reversing && dx * dx + dz * dz <= reversalSq) return true;
                if (!other.Moving || other.Yielding) continue;
                double along = dx * dirX + dz * dirZ;
                if (along <= 0 || along > AheadMetres) continue;
                double lateral = Math.Abs(dx * dirZ - dz * dirX);
                if (lateral > CorridorHalfWidthMetres) continue;
                double otherLen = other.Direction.IsFinite
                    ? Math.Sqrt(other.Direction.X * other.Direction.X + other.Direction.Z * other.Direction.Z) : 0;
                if (otherLen <= 1e-6)
                {
                    if (along <= FollowAheadMetres && lateral <= FollowHalfWidthMetres) return true;
                    continue;
                }
                double oDirX = other.Direction.X / otherLen, oDirZ = other.Direction.Z / otherLen;
                double dirDot = dirX * oDirX + dirZ * oDirZ;
                if (dirDot >= SameDirectionDot)
                {
                    if (along <= FollowAheadMetres && lateral <= FollowHalfWidthMetres) return true;
                    continue;
                }
                double otherAlong = (-dx) * oDirX + (-dz) * oDirZ;
                double otherLateral = Math.Abs((-dx) * oDirZ - (-dz) * oDirX);
                bool mutual = otherAlong > 0 && otherAlong <= AheadMetres && otherLateral <= CorridorHalfWidthMetres;
                if (!mutual || ShouldYieldTieBreak(selfId, other.Id)) return true;
            }
            return false;
        }

        public static bool Evaluate(ref WalkerYieldState state, string selfId, Position position, Position direction,
            Position velocity, IReadOnlyList<CrowdWalker>? others, double nowSeconds)
        {
            if (!Position.Finite(nowSeconds)) { state.Active = false; return false; }
            if (state.Active)
            {
                double elapsed = nowSeconds - state.Since;
                if (elapsed < 0) { state.Reset(); return false; }
                if (elapsed < MinimumYieldSeconds) return true;
                if (elapsed < MaximumYieldSeconds && HasBlocker(selfId, position, direction, velocity, others)) return true;
                state.Active = false;
                state.CooldownUntil = nowSeconds + CooldownSeconds;
                return false;
            }
            if (nowSeconds < state.CooldownUntil) return false;
            if (!HasBlocker(selfId, position, direction, velocity, others)) return false;
            state.Active = true;
            state.Since = nowSeconds;
            return true;
        }
    }
}
