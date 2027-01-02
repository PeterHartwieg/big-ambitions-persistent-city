using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BAModAPI;
using BigAmbitions.DayNightCycle;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal sealed partial class PhysicalPopulation
    {
        private bool CarCommand(PhysicalVehicleBody body, out Binding binding, out PhysicalJourneySample own, out double cap)
        {
            own = default; cap = 0;
            if (!bindings.TryGetValue(body.CitizenId, out binding!) || !ReferenceEquals(binding.Car, body) || binding.Journey == null) return false;
            own = WalkerFollow.Sample(binding.Journey, binding.BodyMinutes);
            if (own.Mode != TravelMode.Car || !own.ServiceId.StartsWith("native:road:v1:", StringComparison.Ordinal)) return false;
            cap = CarFollow.Cap(binding.Journey, binding.BodyMinutes, LogicalCarMinutes(binding.Citizen, binding.Journey));
            return true;
        }
        private double LogicalCarMinutes(CitizenState citizen, Route route)
        {
            if (citizen.Phase != CitizenPhase.Travelling || !ReferenceEquals(citizen.Journey, route)) return route.Minutes;
            return simulation.TryGetTrafficPermission(citizen.Identity.Id, out var permission) && permission.LinkId.HasValue && !permission.IsCompleted
                ? permission.MaximumNominalMinutes : simulation.SampleJourney(citizen).ElapsedMinutes;
        }
        private static readonly Position HoldDirection = new Position(1, 0, 0);
        private PhysicalTrafficCommandLimit CommandLimit(PhysicalVehicleBody body)
        {
            if (!CarCommand(body, out var binding, out var own, out double cap) || own.Stationary)
                return new PhysicalTrafficCommandLimit(own.Stationary ? HoldDirection : own.Direction, 0, true);
            if (NativeTravelPace.Paused || !float.IsNaN(binding.FadeOutSince) || binding.CornerHandoff.MustHold(own, cap))
                return new PhysicalTrafficCommandLimit(own.Direction, 0, true);
            var leg = own;
            if (binding.ReachedCarLeg != own.LegIndex && body.TryPeekReached(own.To, out _))
            {
                var next = WalkerFollow.Sample(binding.Journey!, own.ElapsedMinutes + own.RemainingLegMinutes);
                if (next.Mode != TravelMode.Car || next.Stationary || next.LegIndex == own.LegIndex)
                    return new PhysicalTrafficCommandLimit(own.Direction, 0, true);
                leg = next;
            }
            return new PhysicalTrafficCommandLimit(leg.Direction, PhysicalTrafficMotion.MaximumAdvance(leg, body.Position, cap), false);
        }
        private bool NativeTargetPermission(PhysicalVehicleBody body, int nativeTarget)
        {
            if (!CarCommand(body, out _, out var own, out double cap)) return false;
            return EndsWithTarget(own.ServiceId, nativeTarget) && PhysicalTrafficCornerPermission.CanReachEndpoint(own, cap);
        }
        internal static bool EndsWithTarget(string serviceId, int target)
        {
            if (serviceId == null) return false;
            int at = serviceId.Length;
            long value = target;
            bool negative = value < 0;
            if (negative) value = -value;
            do
            {
                if (--at < 0 || serviceId[at] != (char)('0' + value % 10)) return false;
                value /= 10;
            } while (value > 0);
            if (negative && (--at < 0 || serviceId[at] != '-')) return false;
            return --at >= 0 && serviceId[at] == ':';
        }

        private void PrepareCrowdWalkers(List<Binding> snapshot)
        {
            crowdWalkers.Clear();
            crowdWalkerIndex.Clear();
            for (int i = 0; i < snapshot.Count; i++)
            {
                var b = snapshot[i];
                if (b.Person == null || !b.Person.Valid) continue;
                Position dir = default;
                bool moving = false;
                if (b.Journey != null && b.Queue == null && b.VendorOpening == 0 && b.Optional == null && float.IsNaN(b.FadeOutSince))
                {
                    var sample = WalkerFollow.Sample(b.Journey, b.BodyMinutes);
                    dir = sample.Direction;
                    moving = !sample.Stationary && !sample.AtEnd && !b.Person.HeldAtCrossing && !b.CrowdYield.Active && b.BoundPace > 0;
                }
                crowdWalkerIndex[b.Citizen.Identity.Id] = crowdWalkers.Count;
                crowdWalkers.Add(new CrowdWalker(b.Citizen.Identity.Id, b.Person.Position, dir, moving, b.CrowdYield.Active));
            }
        }

        private void UpdateCrowdWalker(string id, Position position, Position direction, bool moving, bool yielding)
        {
            if (!crowdWalkerIndex.TryGetValue(id, out int index)) return;
            crowdWalkers[index] = new CrowdWalker(id, position, direction, moving, yielding);
        }

        private void RemoveCrowdWalker(string id)
        {
            if (!crowdWalkerIndex.TryGetValue(id, out int index)) return;
            crowdWalkers[index] = new CrowdWalker("", new Position(double.NaN, double.NaN, double.NaN), default, false, false);
        }

        private bool Observe(Binding binding)
        {
            binding.BoundPace = 0;
            if (binding.Person != null && !binding.Person.Valid || binding.Car != null && !binding.Car.Valid) return false;
            if (binding.DoorEntry.Active) return ObserveDoorEntry(binding);
            if (binding.VendorOpening > 0) return ObserveVendorQueue(binding);
            if (binding.Optional != null) return ObserveOptional(binding);
            if (binding.Person != null && binding.Journey != null) return ObserveWalker(binding);
            if (binding.Car != null) return binding.Journey != null && ObserveCar(binding);
            if (TryJoinOptional(binding)) return ObserveOptional(binding);
            if (binding.AwaitingArrival) return ObserveArrival(binding);
            if (binding.Queue.HasValue) return ObserveQueue(binding);
            if (!Outdoor(binding.Citizen) || binding.Citizen.Phase == CitizenPhase.Travelling) return false;
            binding.Person!.Stop(true); return true;
        }

        private float CurrentFadeAlpha(Binding binding)
            => float.IsNaN(binding.FadeInSince) ? 1f : BodyFade.In(Math.Max(0, followClock - followDelta - binding.FadeInSince));

        private bool BeginDoorEntry(Binding binding, Position door, Position approach, bool skipApproach = false, bool fadeOnly = false)
        {
            var person = binding.Person;
            if (person == null || !person.Valid || !person.OnScreen) return false;
            bool wasCounted = binding.DoorEntry.Phase != DoorEntryPhase.None;
            float startAlpha = CurrentFadeAlpha(binding);
            bool immediateOpen;
            if (fadeOnly)
            {
                binding.DoorEntry.BeginFadeOnly(door, approach, person.CanFade, startAlpha);
                immediateOpen = false;
            }
            else
            {
                bool needsWalk = !skipApproach && Position.Distance(person.Position, approach) > DoorEntry.ReachMetres;
                bool hasPath = needsWalk && person.SetPathTarget(approach, NativeTravelPace.WalkingMetresPerSecond, DoorEntry.PathEndpointMetres);
                immediateOpen = binding.DoorEntry.Begin(door, approach, person.Position, hasPath, person.CanFade, startAlpha);
            }
            if (!binding.DoorEntry.Active)
            {
                if (wasCounted && Bound(binding)) doorEntryBindings--;
                binding.DoorEntry.Reset();
                return false;
            }
            if (!wasCounted && Bound(binding)) doorEntryBindings++;
            if (immediateOpen)
            {
                if (person.Agent.hasPath) person.Agent.ResetPath();
                person.Pace(0);
                person.FaceToward(door, followDelta);
                person.BeginDoorOpen();
                person.SetDoorPose(binding.DoorEntry.CurrentPose());
            }
            else if (binding.DoorEntry.Phase == DoorEntryPhase.Fading)
            {
                if (person.Agent.hasPath) person.Agent.ResetPath();
                person.Pace(0);
            }
            else person.Tick();
            return true;
        }

        private bool BeginDoorExit(Binding binding, Position door, Position approach, Position exitTarget)
        {
            var person = binding.Person;
            if (person == null || !person.Valid) return false;
            if (!person.OnScreen)
                return Position.Distance(person.Position, exitTarget) <= DoorEntry.ReachMetres || person.Warp(exitTarget);
            if (!door.IsFinite || Position.Distance(person.Position, door) > DoorEntry.OpenMaxMetres)
                return Position.Distance(person.Position, exitTarget) <= DoorEntry.ReachMetres;
            bool wasCounted = binding.DoorEntry.Phase != DoorEntryPhase.None;
            binding.DoorEntry.BeginExit(door, approach, exitTarget);
            if (!wasCounted && Bound(binding)) doorEntryBindings++;
            if (person.Agent.hasPath) person.Agent.ResetPath();
            person.Pace(0);
            person.Face(DoorEntry.ExitFacing(door, approach));
            person.BeginDoorOpen();
            person.SetDoorPose(binding.DoorEntry.CurrentPose());
            return true;
        }

        private void ClearDoorEntry(Binding binding)
        {
            if (binding.DoorEntry.Phase != DoorEntryPhase.None)
            {
                if (Bound(binding)) doorEntryBindings--;
                binding.DoorEntry.Reset();
            }
            binding.Person?.EndDoorOpen();
        }

        private bool FollowFromDoor(Binding binding, Route next, Position door, Position approach)
        {
            var body = binding.Person;
            if (body == null || !body.Valid || next.Legs.Count == 0) return false;
            Position origin = next.Legs[0].From;
            if (Position.Distance(body.Position, origin) <= DoorEntry.ReachMetres)
            {
                Follow(binding, next, 0);
                return ObserveWalker(binding);
            }
            if (!body.OnScreen)
            {
                if (!body.Warp(origin)) return false;
                Follow(binding, next, 0);
                return ObserveWalker(binding);
            }
            if (!body.SetPathTarget(origin, NativeTravelPace.WalkingMetresPerSecond, DoorEntry.PathEndpointMetres)) return false;
            bool wasCounted = binding.DoorEntry.Phase != DoorEntryPhase.None;
            Follow(binding, next, 0);
            binding.DoorEntry.BeginStepOut(door, approach, origin);
            if (!wasCounted && Bound(binding)) doorEntryBindings++;
            body.Tick();
            return true;
        }

        private bool ObserveDoorEntry(Binding binding)
        {
            var body = binding.Person;
            var citizen = binding.Citizen;
            if (body == null || !body.Valid) { ClearDoorEntry(binding); return false; }
            if (binding.DoorEntry.Phase == DoorEntryPhase.Exiting || binding.DoorEntry.Phase == DoorEntryPhase.SteppingOut)
            {
                if (binding.Journey == null && citizen.Phase == CitizenPhase.Travelling && citizen.Journey != null)
                {
                    var next = citizen.Journey;
                    bool fromDoor = next.Legs.Count > 0
                        && (Position.Distance(next.Legs[0].From, binding.DoorEntry.Door) <= 3
                            || Position.Distance(next.Legs[0].From, binding.DoorEntry.Approach) <= 3);
                    if (!fromDoor) { ClearDoorEntry(binding); return false; }
                    Follow(binding, next, 0);
                }
                bool sameJourney = binding.Journey == null
                    || citizen.Phase == CitizenPhase.Travelling && ReferenceEquals(citizen.Journey, binding.Journey);
                if (!sameJourney)
                {
                    ClearDoorEntry(binding);
                    return Observe(binding);
                }
                if (!body.OnScreen)
                {
                    Position exitTarget = binding.DoorEntry.ExitTarget;
                    ClearDoorEntry(binding);
                    if (Position.Distance(body.Position, exitTarget) > DoorEntry.ReachMetres && !body.Warp(exitTarget)) return false;
                    return Observe(binding);
                }
                if (!binding.DoorEntry.Advance(body.Position, followDelta, body.HasPath, body.CanFade, out bool enteredStepOut, out _))
                {
                    Position exitTarget = binding.DoorEntry.ExitTarget;
                    ClearDoorEntry(binding);
                    if (Position.Distance(body.Position, exitTarget) > DoorEntry.ReachMetres) return false;
                    return Observe(binding);
                }
                if (enteredStepOut)
                {
                    body.EndDoorOpen();
                    if (!body.SetPathTarget(binding.DoorEntry.ExitTarget, NativeTravelPace.WalkingMetresPerSecond, DoorEntry.PathEndpointMetres))
                    {
                        ClearDoorEntry(binding);
                        return false;
                    }
                    body.Tick();
                    return true;
                }
                if (binding.DoorEntry.Phase == DoorEntryPhase.SteppingOut)
                {
                    body.Tick();
                    return true;
                }
                body.Pace(0);
                body.FaceToward(DoorEntry.ExitFacing(binding.DoorEntry.Door, binding.DoorEntry.Approach), followDelta);
                body.SetDoorPose(binding.DoorEntry.CurrentPose());
                return true;
            }
            if (citizen.Phase == CitizenPhase.Travelling && citizen.Journey != null)
            {
                Position door = binding.DoorEntry.Door;
                Position approach = binding.DoorEntry.Approach;
                bool fromDoor = citizen.Journey.Legs.Count > 0
                    && (Position.Distance(citizen.Journey.Legs[0].From, door) <= 3
                        || Position.Distance(citizen.Journey.Legs[0].From, approach) <= 3);
                ClearDoorEntry(binding);
                body.SetFade(1);
                return fromDoor && FollowFromDoor(binding, citizen.Journey, door, approach);
            }
            if (!body.OnScreen) { ClearDoorEntry(binding); return false; }
            bool active = binding.DoorEntry.Advance(body.Position, followDelta, body.HasPath, body.CanFade, out bool enteredOpening, out float fadeAlpha, CurrentFadeAlpha(binding));
            if (enteredOpening)
            {
                if (body.Agent.hasPath) body.Agent.ResetPath();
                body.Pace(0);
                body.FaceToward(binding.DoorEntry.Door, followDelta);
                body.BeginDoorOpen();
            }
            if (!active)
            {
                if (binding.DoorEntry.Phase == DoorEntryPhase.Done && body.CanFade) body.SetFade(0);
                ClearDoorEntry(binding);
                return false;
            }
            if (binding.DoorEntry.Phase == DoorEntryPhase.Approaching) { body.Tick(); return true; }
            if (body.Agent.hasPath) body.Agent.ResetPath();
            body.Pace(0);
            body.FaceToward(binding.DoorEntry.Door, followDelta);
            body.SetDoorPose(binding.DoorEntry.CurrentPose());
            if (binding.DoorEntry.Phase == DoorEntryPhase.Fading) body.SetFade(fadeAlpha);
            return true;
        }

        internal void ApplyDoorPoses()
        {
            if (doorEntryBindings <= 0) return;
            foreach (var binding in bindings.Values)
                if (binding.DoorEntry.NeedsPose && binding.Person != null) binding.Person.ApplyDoorPose();
        }

        private double Commanded(Binding binding) => binding.BoundPace > 0
            ? WalkerFollow.CommandSpeed(binding.BoundPace, WalkerFollow.RouteMetres(binding.Journey!, binding.BodyMinutes, binding.BoundMinutes), Time.deltaTime) : 0;
        private void TraceWalker(Binding binding, Position position, in PlayerPose player)
        {
            var body = binding.Person; var route = binding.Journey;
            if (body == null || route == null || binding.DoorEntry.Active || binding.Queue.HasValue || binding.VendorOpening > 0 || binding.Optional != null || !float.IsNaN(binding.FadeOutSince)) return;
            var own = WalkerFollow.Sample(route, binding.BodyMinutes);
            double lag = WalkerFollow.RouteMetres(route, binding.BodyMinutes, binding.BoundMinutes);
            touching ??= Touching;
            Trace.Observe(binding.Citizen.Identity.Id, new WalkerStep(position, followDelta > 0, Commanded(binding),
                own.Stationary || own.AtEnd, body.HeldAtCrossing, body.HasPath, Position.Distance(position, player.Position), lag, binding.CrowdYield.Active), traceSeconds, Time.unscaledTime, touching);
        }
        private bool Touching(string id, Position at)
        {
            foreach (var other in bindings.Values)
                if (other.Person != null && other.Citizen.Identity.Id != id && Position.Distance(other.Person.Position, at) <= WalkerTrace.TouchMetres) return true;
            return false;
        }

        private bool ObserveWalker(Binding binding)
        {
            var body = binding.Person!; var citizen = binding.Citizen; var route = binding.Journey!;
            bool following = citizen.Phase == CitizenPhase.Travelling && ReferenceEquals(citizen.Journey, route);
            if (!following && !binding.Tail)
            {
                if ((citizen.Phase != CitizenPhase.AtPlace && citizen.Phase != CitizenPhase.WaitingForOpening)
                    || !TryBodyPlace(citizen.PlaceId, out var place)
                    || Position.Distance(place.Position, route.Legs[route.Legs.Count - 1].To) > 3) return false;
                binding.Tail = true; binding.TailSince = followClock; binding.HurrySince = float.NaN; binding.Fading = false;
            }
            PhysicalJourneySample logical = following ? simulation.SampleJourney(citizen) : WalkerFollow.Sample(route, route.Minutes);
            if (!float.IsNaN(binding.FadeOutSince)) return FadeOut(binding, logical.Position);
            double plannedGoalMinutes = following ? WalkerFollow.WalkOn(route, logical, trailingMinutes) : route.Minutes;
            double goalMinutes = plannedGoalMinutes;
            if (goalMinutes > binding.BodyMinutes)
                binding.BodyMinutes = WalkerFollow.Advance(route, binding.BodyMinutes, goalMinutes, body.Position);
            bool wasClearing = binding.ClearingRoad;
            bool clearing = following && !body.HeldAtCrossing && body.OnCrosswalk
                && (wasClearing || WalkerFollow.RouteMetres(route, binding.BodyMinutes, goalMinutes) < WalkerFollow.CushionMetres);
            binding.ClearingRoad = clearing;
            if (clearing || wasClearing)
            {
                double walkLimit = WalkerFollow.WalkOn(route, WalkerFollow.Sample(route, binding.BodyMinutes), route.Minutes);
                if (walkLimit > binding.BodyMinutes)
                    binding.BodyMinutes = WalkerFollow.Advance(route, binding.BodyMinutes, walkLimit, body.Position);
                if (clearing) goalMinutes = WalkerFollow.ClearRoad(route, binding.BodyMinutes, goalMinutes);
            }
            var goal = WalkerFollow.Sample(route, goalMinutes);
            double lag = WalkerFollow.RouteMetres(route, binding.BodyMinutes, logical.ElapsedMinutes);
            var own = WalkerFollow.Sample(route, binding.BodyMinutes);
            if (binding.LagFrame != Time.frameCount)
            {
                binding.LagFrame = Time.frameCount; Telemetry.RecordLag(lag);
                if (following && !clearing && binding.BodyMinutes <= goal.ElapsedMinutes)
                    Telemetry.RecordAhead(WalkerFollow.AheadMetres(own, goal, body.Position));
            }
            if (binding.Tail) return ObserveArrivalTail(binding, own, lag);
            if (own.Mode != TravelMode.Walk) { binding.Handoff = true; Telemetry.Handoffs++; return false; }
            if (!WalkerFollow.NeedsCorrection(lag, logical.Mode)) { binding.HurrySince = float.NaN; binding.Fading = false; }
            else if (!CorrectWalker(binding, logical, own, lag)) return false;
            else if (!float.IsNaN(binding.FadeOutSince)) return FadeOut(binding, logical.Position);
            else if (float.IsNaN(binding.HurrySince))
            {
                own = WalkerFollow.Sample(route, binding.BodyMinutes);
                lag = 0;
            }
            PhysicalJourneySample? fallback = clearing && goalMinutes > plannedGoalMinutes
                && WalkerFollow.RouteMetres(route, binding.BodyMinutes, plannedGoalMinutes) > WalkerFollow.StopMetres
                ? WalkerFollow.Sample(route, plannedGoalMinutes) : (PhysicalJourneySample?)null;
            return WalkLeg(binding, own, WalkerFollow.RouteMetres(route, binding.BodyMinutes, goal.ElapsedMinutes), goal, fallback);
        }

        private bool CorrectWalker(Binding binding, PhysicalJourneySample logical, PhysicalJourneySample own, double lag)
        {
            var body = binding.Person!; string id = binding.Citizen.Identity.Id;
            Position before = body.Position;
            if (!body.OnScreen)
            {
                if (logical.Mode == TravelMode.Walk && body.Warp(logical.Position))
                {
                    Telemetry.Record(Time.frameCount, id, WalkerCorrectionKind.Move, before, body.Position, false);
                    Trace.Jump(id, before, body.Position, "moved off screen");
                    binding.BodyMinutes = logical.ElapsedMinutes; binding.TargetLeg = -1;
                    binding.CrowdYield.Reset();
                    UpdateCrowdWalker(id, body.Position, default, false, false);
                    binding.HurrySince = float.NaN; binding.Fading = false; binding.ClearingRoad = false;
                    return true;
                }
                binding.Handoff = logical.Mode != TravelMode.Walk;
                if (binding.Handoff && lag <= WalkerFollow.CorrectionMetres) { Telemetry.Handoffs++; return false; }
                Telemetry.Record(Time.frameCount, id, WalkerCorrectionKind.LagRelease, before, logical.Position, false);
                return false;
            }
            if (float.IsNaN(binding.HurrySince)) binding.HurrySince = followClock;
            float hurried = followClock - binding.HurrySince;
            if (!binding.Fading && hurried >= WalkerFollow.HurrySeconds) { binding.Fading = true; binding.FadeLeg = own.LegIndex; }
            if (!binding.Fading) return true;
            if ((own.LegIndex != binding.FadeLeg || own.Stationary || Position.Distance(before, own.To) <= 0.3) && body.CanFade && !body.OnCrosswalk)
                BeginFade(binding, true);
            return true;
        }

        private void BeginFade(Binding binding, bool onScreen)
        {
            binding.FadeOutSince = followClock; binding.FadeOnScreen = onScreen; binding.FadeFrom = binding.Person!.Position;
            binding.Person.Pace(0);
        }

        private bool FadeOut(Binding binding, Position after)
        {
            var body = binding.Person!;
            body.Pace(0);
            float alpha = 1 - (followClock - binding.FadeOutSince) / (float)WalkerFollow.FadeOutSeconds;
            if (alpha > 0) { body.SetFade(alpha); return true; }
            body.SetFade(0);
            Telemetry.Record(Time.frameCount, binding.Citizen.Identity.Id, WalkerCorrectionKind.Fade, binding.FadeFrom, after, binding.FadeOnScreen);
            Trace.Jump(binding.Citizen.Identity.Id, binding.FadeFrom, after, "faded out");
            fadedUntilHidden[binding.Citizen.Identity.Id] = (binding.Citizen, binding.Journey, binding.Tail ? binding.Citizen.PlaceId : null);
            return false;
        }

        private void HoldWalker(Binding binding, Position direction, bool resetYield = false)
        {
            if (resetYield) binding.CrowdYield.Reset();
            else binding.CrowdYield.Active = false;
            UpdateCrowdWalker(binding.Citizen.Identity.Id, binding.Person!.Position, direction, false, false);
            binding.Person.Pace(0);
        }

        private bool WalkLeg(Binding binding, PhysicalJourneySample own, double lag, PhysicalJourneySample logical, PhysicalJourneySample? fallback = null)
        {
            var body = binding.Person!;
            double remaining = WalkerFollow.RemainingWalkMetres(binding.Journey!, binding.BodyMinutes);
            body.AllowStartJog = WalkerFollow.AllowsJogStart(remaining);
            double pace = float.IsNaN(binding.HurrySince) ? WalkerFollow.PaceFactor(lag, remaining, body.Jogging)
                : lag > WalkerFollow.StopMetres ? WalkerFollow.ApproachPaceCeiling(remaining, body.Jogging) : 0;
            if (own.Stationary || own.AtEnd) { HoldWalker(binding, own.Direction, resetYield: true); return true; }
            if (WalkerFollow.ShouldHoldPastIntermediateCorner(binding.Journey!, own, body.Position))
            {
                HoldWalker(binding, own.Direction);
                return true;
            }
            var poseSample = WalkerFollow.PoseOnLeg(own, logical) ? logical : fallback.HasValue && WalkerFollow.PoseOnLeg(own, fallback.Value) ? fallback.Value : logical;
            bool retarget = WalkerFollow.NeedsPath(own, poseSample, lag, binding.TargetLeg, binding.TargetIsPose, binding.TargetPoint,
                body.HasPath, out bool atPose);
            if (atPose && WalkerFollow.IsBehindOnLeg(own.From, own.To, body.Position, poseSample.Position))
            {
                HoldWalker(binding, own.Direction);
                return true;
            }
            if (atPose && !retarget && lag > WalkerFollow.StopMetres
                && WalkerFollow.IsBehindOnLeg(own.From, own.To, body.Position, binding.AimedPoint))
                retarget = true;
            if (retarget)
            {
                bool previous = binding.TargetLeg == own.LegIndex
                    && !WalkerFollow.IsBehindOnLeg(own.From, own.To, body.Position, binding.AimedPoint);
                if (ActiveTime < binding.NextTargetAttempt) { if (!previous) { HoldWalker(binding, own.Direction); return true; } }
                else
                {
                    bool aimed = false, poseAim = atPose;
                    var cause = binding.TargetLeg < 0 ? WalkerPathCause.NewJourney : binding.TargetLeg != own.LegIndex ? WalkerPathCause.NextCorner
                        : atPose ? WalkerPathCause.MovedTarget : WalkerPathCause.LostPath;
                    Position goal = atPose ? poseSample.Position : own.To, aimedPoint = goal;
                    if (!atPose) { Telemetry.PathRequests++; aimed = body.SetTarget(goal, NativeTravelPace.WalkingMetresPerSecond); }
                    if (!aimed && WalkerFollow.PoseOnLeg(own, poseSample) && lag > WalkerFollow.StopMetres
                        && Position.Distance(poseSample.Position, own.To) > 1e-6
                        && !WalkerFollow.IsBehindOnLeg(own.From, own.To, body.Position, poseSample.Position))
                    {
                        poseAim = true; goal = poseSample.Position; aimedPoint = goal;
                        if (body.TryProjectPose(goal, out var projected)
                            && WalkerFollow.NotAheadOnLeg(poseSample.From, poseSample.To, goal, projected)
                            && !WalkerFollow.IsBehindOnLeg(own.From, own.To, body.Position, projected))
                        {
                            Telemetry.PathRequests++;
                            aimed = body.SetTarget(projected, NativeTravelPace.WalkingMetresPerSecond);
                            if (aimed) aimedPoint = projected;
                        }
                        if (!aimed) { Telemetry.PathRequests++; aimed = body.SetTarget(goal, NativeTravelPace.WalkingMetresPerSecond); }
                    }
                    Trace.Path(binding.Citizen.Identity.Id, body.Position, cause, aimed, Time.unscaledTime);
                    if (aimed) { binding.TargetLeg = own.LegIndex; binding.TargetIsPose = poseAim; binding.TargetPoint = goal; binding.AimedPoint = aimedPoint; binding.NextTargetAttempt = 0; }
                    else
                    {
                        binding.NextTargetAttempt = ActiveTime + 1; blockedSamples++;
                        if (!previous) { HoldWalker(binding, own.Direction); body.Stop(true); return true; }
                    }
                }
            }
            if (pace > 0 && !body.HeldAtCrossing)
            {
                bool yielding = WalkerCrowdYield.Evaluate(ref binding.CrowdYield, binding.Citizen.Identity.Id,
                    body.Position, own.Direction, body.Velocity, crowdWalkers, followClock);
                UpdateCrowdWalker(binding.Citizen.Identity.Id, body.Position, own.Direction, !yielding, yielding);
                if (yielding) { body.Pace(0); return true; }
            }
            else
            {
                binding.CrowdYield.Active = false;
                UpdateCrowdWalker(binding.Citizen.Identity.Id, body.Position, own.Direction, false, false);
            }
            body.Pace(WalkerFollow.CommandSpeed(NativeTravelPace.WalkingMetresPerSecond * pace, lag, Time.deltaTime));
            binding.BoundPace = NativeTravelPace.WalkingMetresPerSecond * pace; binding.BoundMinutes = logical.ElapsedMinutes;
            return true;
        }

        private void BoundWalkers()
        {
            if (!active || disposed) return;
            if (NativeTravelPace.Paused)
            {
                foreach (var binding in bindings.Values) binding.Person?.Tick();
                return;
            }
            float seconds = Time.deltaTime;
            foreach (var binding in bindings.Values)
            {
                var body = binding.Person; var route = binding.Journey;
                if (body == null || route == null || !(binding.BoundPace > 0) || !body.Valid) continue;
                double progress = WalkerFollow.Advance(route, binding.BodyMinutes, binding.BoundMinutes, body.Position);
                body.Pace(WalkerFollow.CommandSpeed(binding.BoundPace, WalkerFollow.RouteMetres(route, progress, binding.BoundMinutes), seconds));
            }
        }

        private bool ObserveArrivalTail(Binding binding, PhysicalJourneySample own, double lag)
        {
            var body = binding.Person!; var citizen = binding.Citizen; var route = binding.Journey!;
            Position door = route.Legs[route.Legs.Count - 1].To;
            var next = citizen.Phase == CitizenPhase.Travelling && citizen.Journey != null && !ReferenceEquals(citizen.Journey, route)
                ? citizen.Journey : null;
            bool fromDoor = next != null && next.Legs.Count > 0 && Position.Distance(next.Legs[0].From, door) <= 3;
            bool atDoor = own.AtEnd || own.Mode != TravelMode.Walk;
            if (atDoor)
            {
                if (fromDoor) { Follow(binding, next!, 0); return true; }
                if (next != null) return false;
                binding.Tail = false; binding.Journey = null;
                binding.AwaitingArrival = true; binding.AwaitMinute = simulation.View.Minute; binding.AwaitJourney = route;
                return ObserveArrival(binding);
            }
            bool expired = followClock - binding.TailSince >= WalkerFollow.ArrivalTailSeconds;
            if ((expired || next != null && !fromDoor) && !body.OnScreen)
            {
                Telemetry.Record(Time.frameCount, citizen.Identity.Id, WalkerCorrectionKind.LagRelease, body.Position, door, false);
                return false;
            }
            if (expired && body.CanFade)
            {
                if (!binding.Fading) { binding.Fading = true; binding.FadeLeg = own.LegIndex; }
                bool corner = own.LegIndex != binding.FadeLeg
                    || own.LegIndex < route.Legs.Count - 1 && (own.Stationary || Position.Distance(body.Position, own.To) <= 0.3);
                if (corner && !body.OnCrosswalk) { BeginFade(binding, true); return FadeOut(binding, door); }
            }
            return WalkLeg(binding, own, Math.Max(lag, WalkerFollow.CushionMetres), WalkerFollow.Sample(route, route.Minutes));
        }

        internal const int CarSyncFrames = 4;
        private bool ObserveCar(Binding binding)
        {
            var body = binding.Car!; var citizen = binding.Citizen; var route = binding.Journey!;
            bool following = citizen.Phase == CitizenPhase.Travelling && ReferenceEquals(citizen.Journey, route);
            var logical = following ? simulation.SampleJourney(citizen) : WalkerFollow.Sample(route, route.Minutes);
            if (!float.IsNaN(binding.FadeOutSince)) return FadeOutCar(binding, logical.Position);
            if (!following && !body.OnScreen)
            {
                Telemetry.Record(Time.frameCount, citizen.Identity.Id, WalkerCorrectionKind.LagRelease, body.Position, logical.Position, false, car: true);
                return false;
            }
            if (following && !body.OnScreen && (long)Time.frameCount - binding.CarSyncFrame < CarSyncFrames
                && Time.frameCount >= binding.CarSyncFrame) return true;
            binding.CarSyncFrame = Time.frameCount;
            var permission = default(TrafficVehicleSnapshot);
            bool admitted = following && simulation.TryGetTrafficPermission(citizen.Identity.Id, out permission)
                && permission.LinkId.HasValue && !permission.IsCompleted;
            double logicalMinutes = admitted ? permission.MaximumNominalMinutes : logical.ElapsedMinutes;
            var own = WalkerFollow.Sample(route, binding.BodyMinutes);
            if (own.Mode == TravelMode.Car && !own.Stationary && binding.ReachedCarLeg != own.LegIndex
                && body.TryPeekReached(own.To, out var marker) && body.ConsumeReached(own.To))
            { binding.ReachedCarLeg = own.LegIndex; binding.ReachedCarMarker = marker; }
            binding.BodyMinutes = CarFollow.Advance(route, binding.BodyMinutes, CarFollow.Cap(route, binding.BodyMinutes, logicalMinutes),
                body.Position, binding.ReachedCarLeg);
            var after = WalkerFollow.Sample(route, binding.BodyMinutes);
            if (after.LegIndex == own.LegIndex + 1 && binding.ReachedCarLeg == own.LegIndex)
                binding.CornerHandoff.Begin(own, after, binding.ReachedCarMarker);
            double lag = WalkerFollow.RouteMetres(route, binding.BodyMinutes, logical.ElapsedMinutes);
            if (binding.LagFrame != Time.frameCount)
            {
                binding.LagFrame = Time.frameCount; Telemetry.RecordCarLag(lag);
                if (lag > CarFollow.CatchUpMetres) Telemetry.CarCatchUpFrames++;
            }
            if (after.AtEnd || !CarFollow.IsRoad(after))
            { binding.Handoff = true; Telemetry.Handoffs++; Telemetry.CarHandoffs++; return false; }
            ObservePhase(binding, following, admitted, permission, lag);
            if (!CarFollow.NeedsCorrection(lag, following && CarFollow.SameCarRun(route, binding.BodyMinutes, logical.ElapsedMinutes)))
            { binding.HurrySince = float.NaN; binding.Fading = false; return true; }
            return CorrectCar(binding, logical, after, lag);
        }

        private bool CorrectCar(Binding binding, PhysicalJourneySample logical, PhysicalJourneySample own, double lag)
        {
            var body = binding.Car!; var citizen = binding.Citizen; string id = citizen.Identity.Id;
            if (!body.OnScreen)
            {
                binding.Handoff = true;
                if (logical.Mode != TravelMode.Car && lag <= CarFollow.CorrectionMetres)
                {
                    Telemetry.Handoffs++; Telemetry.CarHandoffs++;
                    if (lag > CarFollow.CatchUpMetres) fadedUntilHidden[id] = (citizen, binding.Journey, null);
                    return false;
                }
                Telemetry.Record(Time.frameCount, id, WalkerCorrectionKind.LagRelease, body.Position, logical.Position, false, car: true);
                fadedUntilHidden[id] = (citizen, binding.Journey, null);
                return false;
            }
            if (float.IsNaN(binding.HurrySince)) binding.HurrySince = followClock;
            if (!binding.Fading && followClock - binding.HurrySince >= CarFollow.HurrySeconds) { binding.Fading = true; binding.FadeLeg = own.LegIndex; }
            if (binding.Fading && body.CanFade
                && (own.LegIndex != binding.FadeLeg || Position.Distance(body.Position, own.To) <= CarFollow.CornerMetres))
            { binding.FadeOutSince = followClock; binding.FadeOnScreen = true; binding.FadeFrom = body.Position; }
            return true;
        }

        private bool FadeOutCar(Binding binding, Position after)
        {
            var body = binding.Car!;
            float alpha = 1 - (followClock - binding.FadeOutSince) / (float)CarFollow.FadeOutSeconds;
            if (alpha > 0) { body.SetFade(alpha); return true; }
            body.SetFade(0);
            Telemetry.Record(Time.frameCount, binding.Citizen.Identity.Id, WalkerCorrectionKind.Fade, binding.FadeFrom, after, binding.FadeOnScreen, car: true);
            var citizen = binding.Citizen;
            bool arrived = !(citizen.Phase == CitizenPhase.Travelling && ReferenceEquals(citizen.Journey, binding.Journey))
                && (citizen.Phase == CitizenPhase.AtPlace || citizen.Phase == CitizenPhase.WaitingForOpening);
            fadedUntilHidden[citizen.Identity.Id] = (citizen, binding.Journey, arrived ? citizen.PlaceId : null);
            return false;
        }

        private void ObservePhase(Binding binding, bool following, bool admitted, TrafficVehicleSnapshot permission, double lag)
        {
            var body = binding.Car!;
            bool stopped = body.Speed < CarFollow.StoppedMetresPerSecond;
            bool? red = stopped ? vehicles.NativeRed(body) : null;
            bool held = admitted && !permission.SignalGreen && !permission.CanCrossBoundary
                && permission.NominalMinutes >= permission.LinkEndNominalMinutes - 1e-9;
            bool green = red == true && following
                && simulation.TryGetTrafficSignalGreen(binding.Citizen, binding.BodyMinutes, out bool atBody) && atBody;
            var kind = CarFollow.Classify(stopped, red, lag, held, green);
            Telemetry.RecordPhase(kind, binding.Phase, followDelta);
            binding.Phase = kind;
        }

        private const float PickHalfWidthPixels = 8f;
        public void PickWalker(Camera camera, float mouseX, float mouseY, ref ResidentPickAccumulator best)
        {
            if (!active || disposed || camera == null) return;
            foreach (var binding in bindings.Values)
            {
                var body = binding.Person;
                if (body == null || binding.Car != null || !body.Valid || body.IdentityId != binding.Citizen.Identity.Id
                    || binding.Citizen.IsVisitor || ambient.IsReserved(body.IdentityId)
                    || !Project(camera, body, out float footX, out float footY, out float headX, out float headY, out float depth)) continue;
                if (ResidentPickAccumulator.Hit(mouseX, mouseY, footX, footY, headX, headY, PickHalfWidthPixels, out float score))
                    best.Consider(body.IdentityId, body.Generation, score, depth);
            }
        }
        public bool TryWalkerRect(Camera camera, string identityId, long generation, out Rect rect)
        {
            rect = default;
            if (!active || disposed || camera == null || identityId == null || !bindings.TryGetValue(identityId, out var binding)) return false;
            var body = binding.Person;
            if (body == null || binding.Car != null || body.Generation != generation || !body.Valid || ambient.IsReserved(identityId)
                || !Project(camera, body, out float footX, out float footY, out float headX, out float headY, out _)) return false;
            float height = footY - headY, half = Math.Max(PickHalfWidthPixels, height * 0.3f);
            float centre = (footX + headX) * 0.5f;
            rect = new Rect(centre - half, headY - height * 0.1f, half * 2, height * 1.2f);
            return true;
        }
        private static bool Project(Camera camera, PhysicalPedestrianBody body, out float footX, out float footY, out float headX, out float headY, out float depth)
        {
            footX = footY = headX = headY = depth = 0;
            var transform = body.Character.transform;
            Vector3 feet = transform.position;
            var capsule = body.Capsule;
            float height = capsule != null ? Math.Max(1.2f, capsule.height * transform.lossyScale.y) : 1.8f;
            Vector3 foot = camera.WorldToScreenPoint(feet), head = camera.WorldToScreenPoint(feet + Vector3.up * height);
            if (foot.z <= 0 || head.z <= 0) return false;
            footX = foot.x; footY = Screen.height - foot.y; headX = head.x; headY = Screen.height - head.y; depth = foot.z;
            return true;
        }

        private void ObservePlayerContact(Binding binding, in PlayerPose player)
        {
            var citizen = binding.Citizen; var route = binding.Journey;
            if (citizen.IsVisitor) return;
            if (route == null || binding.Tail || binding.DoorEntry.Active || !float.IsNaN(binding.FadeOutSince) || citizen.Phase != CitizenPhase.Travelling
                || !ReferenceEquals(citizen.Journey, route)) return;
            bool car = binding.Car != null;
            Position at = binding.Person?.Position ?? binding.Car!.Position;
            if (!PlayerContact.InReach(at, player, car) && !contact.Tracking(citizen.Identity.Id)) return;
            double minute = simulation.View.Minute;
            var own = WalkerFollow.Sample(route, Math.Min(route.Minutes, binding.BodyMinutes));
            double report = contact.Observe(citizen.Identity.Id, route, car, minute - citizen.DepartureMinute, binding.BodyMinutes,
                at, own.From, own.To, player, minute, Time.frameCount, car || Commanded(binding) > 0
                    && WalkerFollow.RouteMetres(route, binding.BodyMinutes, binding.BoundMinutes) >= WalkerFollow.CushionMetres);
            if (report > 0)
                contact.Settle(citizen.Identity.Id, simulation.HoldForPlayer(citizen.Identity.Id, report, car ? PlayerHoldCause.PlayerVehicle : PlayerHoldCause.PlayerFoot), simulation.State);
        }
    }
}
