using System;

namespace PersistentCity.Core
{
    public enum DoorEntryPhase
    {
        None,
        Approaching,
        Opening,
        Fading,
        Exiting,
        SteppingOut,
        Done,
    }

    public readonly struct DoorOpenPose
    {
        public DoorOpenPose(double armPitchDegrees, double armInwardDegrees, double forearmBendDegrees, double spineLeanDegrees)
        {
            ArmPitchDegrees = armPitchDegrees;
            ArmInwardDegrees = armInwardDegrees;
            ForearmBendDegrees = forearmBendDegrees;
            SpineLeanDegrees = spineLeanDegrees;
        }

        public double ArmPitchDegrees { get; }
        public double ArmInwardDegrees { get; }
        public double ForearmBendDegrees { get; }
        public double SpineLeanDegrees { get; }
        public bool Active => ArmPitchDegrees != 0 || ArmInwardDegrees != 0 || ForearmBendDegrees != 0 || SpineLeanDegrees != 0;
    }

    public struct DoorEntryState
    {
        private bool opened;
        private float fadeStartAlpha;
        public DoorEntryPhase Phase { get; private set; }
        public Position Door { get; private set; }
        public Position Approach { get; private set; }
        public Position ExitTarget { get; private set; }
        public double ElapsedSeconds { get; private set; }
        public bool Active => Phase != DoorEntryPhase.None && Phase != DoorEntryPhase.Done;
        public bool NeedsPose => Phase == DoorEntryPhase.Opening || Phase == DoorEntryPhase.Exiting || Phase == DoorEntryPhase.Fading && opened;

        public bool Begin(Position door, Position approach, Position currentPosition, bool hasPath, bool canFade = true, float startAlpha = 1f)
        {
            Door = door;
            Approach = approach;
            ElapsedSeconds = 0;
            opened = false;
            fadeStartAlpha = ClampAlpha(startAlpha);
            double approachDistance = currentPosition.IsFinite && approach.IsFinite ? Position.Distance(currentPosition, approach) : double.PositiveInfinity;
            if (hasPath && approachDistance > DoorEntry.ReachMetres)
            {
                Phase = DoorEntryPhase.Approaching;
                return false;
            }
            if (WithinDoorReach(currentPosition))
            {
                Phase = DoorEntryPhase.Opening;
                opened = true;
                return true;
            }
            Phase = canFade && fadeStartAlpha > 0f ? DoorEntryPhase.Fading : DoorEntryPhase.Done;
            return false;
        }

        public bool BeginFadeOnly(Position door, Position approach, bool canFade, float startAlpha = 1f)
        {
            Door = door;
            Approach = approach;
            ElapsedSeconds = 0;
            opened = false;
            fadeStartAlpha = ClampAlpha(startAlpha);
            Phase = canFade && fadeStartAlpha > 0f ? DoorEntryPhase.Fading : DoorEntryPhase.Done;
            return Active;
        }

        public void BeginExit(Position door, Position approach, Position exitTarget)
        {
            Door = door;
            Approach = approach;
            ExitTarget = exitTarget;
            ElapsedSeconds = 0;
            opened = true;
            fadeStartAlpha = 1f;
            Phase = DoorEntryPhase.Exiting;
        }

        public void BeginStepOut(Position door, Position approach, Position exitTarget)
        {
            Door = door;
            Approach = approach;
            ExitTarget = exitTarget;
            ElapsedSeconds = 0;
            opened = false;
            fadeStartAlpha = 1f;
            Phase = DoorEntryPhase.SteppingOut;
        }

        public void Reset()
        {
            Phase = DoorEntryPhase.None;
            Door = default;
            Approach = default;
            ExitTarget = default;
            ElapsedSeconds = 0;
            opened = false;
            fadeStartAlpha = 1f;
        }

        public bool Advance(Position currentPosition, double deltaSeconds, bool hasPath, bool canFade, out bool enteredOpening, out float fadeAlpha, float currentAlpha = 1f)
        {
            enteredOpening = false;
            fadeAlpha = 1f;
            if (!Active) return false;
            double dt = Position.Finite(deltaSeconds) && deltaSeconds > 0 ? deltaSeconds : 0;
            if (Phase == DoorEntryPhase.Approaching)
            {
                ElapsedSeconds += dt;
                double distance = currentPosition.IsFinite && Approach.IsFinite ? Position.Distance(currentPosition, Approach) : double.PositiveInfinity;
                bool reached = distance <= DoorEntry.ReachMetres;
                if (reached || !hasPath || ElapsedSeconds >= DoorEntry.ApproachTimeoutSeconds)
                {
                    ElapsedSeconds = 0;
                    if (WithinDoorReach(currentPosition))
                    {
                        Phase = DoorEntryPhase.Opening;
                        opened = true;
                        enteredOpening = true;
                        return true;
                    }
                    fadeStartAlpha = ClampAlpha(currentAlpha);
                    if (canFade && fadeStartAlpha > 0f)
                    {
                        Phase = DoorEntryPhase.Fading;
                        fadeAlpha = fadeStartAlpha;
                        return true;
                    }
                    Phase = DoorEntryPhase.Done;
                    fadeAlpha = 0f;
                    return false;
                }
                return true;
            }
            if (Phase == DoorEntryPhase.Opening)
            {
                ElapsedSeconds += dt;
                if (ElapsedSeconds >= DoorEntry.OpenSeconds)
                {
                    fadeStartAlpha = ClampAlpha(currentAlpha);
                    if (canFade && fadeStartAlpha > 0f)
                    {
                        Phase = DoorEntryPhase.Fading;
                        ElapsedSeconds = 0;
                        fadeAlpha = fadeStartAlpha;
                        return true;
                    }
                    Phase = DoorEntryPhase.Done;
                    fadeAlpha = 0f;
                    return false;
                }
                return true;
            }
            if (Phase == DoorEntryPhase.Fading)
            {
                ElapsedSeconds += dt;
                fadeAlpha = fadeStartAlpha * DoorEntry.FadeAlpha(ElapsedSeconds);
                if (fadeAlpha <= 0f)
                {
                    Phase = DoorEntryPhase.Done;
                    fadeAlpha = 0f;
                    return false;
                }
                return true;
            }
            if (Phase == DoorEntryPhase.Exiting)
            {
                ElapsedSeconds += dt;
                if (ElapsedSeconds >= DoorEntry.OpenSeconds)
                {
                    ElapsedSeconds = 0;
                    if (currentPosition.IsFinite && ExitTarget.IsFinite && Position.Distance(currentPosition, ExitTarget) > DoorEntry.ReachMetres)
                    {
                        Phase = DoorEntryPhase.SteppingOut;
                        enteredOpening = true;
                        return true;
                    }
                    Phase = DoorEntryPhase.Done;
                    return false;
                }
                return true;
            }
            if (Phase == DoorEntryPhase.SteppingOut)
            {
                ElapsedSeconds += dt;
                bool reached = currentPosition.IsFinite && ExitTarget.IsFinite && Position.Distance(currentPosition, ExitTarget) <= DoorEntry.ReachMetres;
                if (reached || !hasPath || ElapsedSeconds >= DoorEntry.ApproachTimeoutSeconds)
                {
                    Phase = DoorEntryPhase.Done;
                    return false;
                }
                return true;
            }
            return false;
        }

        public DoorOpenPose CurrentPose()
        {
            if (Phase == DoorEntryPhase.Opening || Phase == DoorEntryPhase.Exiting) return DoorEntry.OpeningPose(ElapsedSeconds);
            if (Phase == DoorEntryPhase.Fading && opened) return DoorEntry.FadingPose(ElapsedSeconds);
            return default;
        }

        private bool WithinDoorReach(Position currentPosition)
            => currentPosition.IsFinite && Door.IsFinite && Position.Distance(currentPosition, Door) <= DoorEntry.OpenMaxMetres;

        private static float ClampAlpha(float alpha)
            => !Position.Finite(alpha) ? 1f : alpha < 0f ? 0f : alpha > 1f ? 1f : alpha;
    }

    public static class DoorEntry
    {
        public const double ReachMetres = 0.25;
        public const double PathEndpointMetres = 0.20;
        public const double OpenMaxMetres = 1.25;
        public const double ApproachTimeoutSeconds = 5.0;
        public const double OpenSeconds = 0.65;
        public const double FadeSeconds = 0.45;
        public const double DoorStandOffsetMetres = 0.35;
        public const double ExitSpawnRadiusMetres = 2.5;

        public static bool IsBuildingPlace(Place? place)
            => place != null
            && !string.IsNullOrEmpty(place.Id)
            && !VendorNames.IsVendorPlace(place.Id)
            && !place.Id.StartsWith(ActiveJourneyIndex.OutdoorScenePrefix, StringComparison.Ordinal);

        public static bool CanExitFromDoor(Place? origin, PhysicalJourneySample sample)
            => IsBuildingPlace(origin)
            && sample.Mode == TravelMode.Walk
            && sample.LegIndex == 0
            && origin!.Position.IsFinite
            && sample.Position.IsFinite
            && Position.Distance(sample.Position, origin.Position) <= ExitSpawnRadiusMetres;

        public static Position ExitFacing(Position door, Position approach)
        {
            if (!door.IsFinite || !approach.IsFinite) return approach;
            double dx = approach.X - door.X, dz = approach.Z - door.Z;
            if (dx * dx + dz * dz <= 0.0001) return door;
            return new Position(approach.X + dx, approach.Y, approach.Z + dz);
        }

        public static float FadeAlpha(double elapsedSeconds)
            => !Position.Finite(elapsedSeconds) ? 0f : (float)Math.Max(0, Math.Min(1, 1 - elapsedSeconds / FadeSeconds));

        public static DoorOpenPose OpeningPose(double elapsedSeconds)
        {
            if (!Position.Finite(elapsedSeconds) || elapsedSeconds <= 0) return default;
            double t = Math.Max(0, Math.Min(1, elapsedSeconds / OpenSeconds));
            double reach;
            if (t < 0.45) reach = SmoothStep(t / 0.45);
            else if (t < 0.78) reach = 1.0;
            else reach = 1.0 - 0.35 * SmoothStep((t - 0.78) / 0.22);
            double pull = 0;
            if (t > 0.4 && t < 0.85)
            {
                double u = (t - 0.4) / 0.45;
                pull = Math.Sin(u * Math.PI);
            }
            return new DoorOpenPose(56 * reach - 10 * pull, 14 * reach + 6 * pull, 24 * reach + 16 * pull, 8 * reach);
        }

        public static DoorOpenPose FadingPose(double elapsedSeconds)
        {
            if (!Position.Finite(elapsedSeconds) || elapsedSeconds >= FadeSeconds) return default;
            double t = Math.Max(0, Math.Min(1, elapsedSeconds / FadeSeconds));
            double keep = 1.0 - SmoothStep(t);
            var end = OpeningPose(OpenSeconds);
            return new DoorOpenPose(end.ArmPitchDegrees * keep, end.ArmInwardDegrees * keep, end.ForearmBendDegrees * keep, end.SpineLeanDegrees * keep);
        }

        private static double SmoothStep(double x)
        {
            double c = Math.Max(0, Math.Min(1, x));
            return c * c * (3 - 2 * c);
        }
    }
}
