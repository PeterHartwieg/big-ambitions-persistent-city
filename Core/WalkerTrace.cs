using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersistentCity.Core
{
    public enum WalkerStopCause { ClockHeld, CaughtUp, Waiting, RedLight, NoPath, Player, OtherPerson, Unknown }

    public enum WalkerPathCause { NewJourney, NextCorner, LostPath, MovedTarget }

    public readonly struct WalkerStep
    {
        public WalkerStep(Position position, bool minuteMoved, double commandedSpeed, bool waiting, bool redLight, bool hasPath, double playerMetres, double lagMetres, bool yielding = false)
        {
            Position = position; MinuteMoved = minuteMoved; CommandedSpeed = commandedSpeed; Waiting = waiting; RedLight = redLight;
            HasPath = hasPath; PlayerMetres = playerMetres; LagMetres = lagMetres; Yielding = yielding;
        }
        public Position Position { get; }
        public bool MinuteMoved { get; }
        public double CommandedSpeed { get; }
        public bool Waiting { get; }
        public bool RedLight { get; }
        public bool HasPath { get; }
        public double PlayerMetres { get; }
        public double LagMetres { get; }
        public bool Yielding { get; }
    }

    public sealed class WalkerTrace
    {
        public const double NearMetres = 40, StoppedMetresPerSecond = 0.3, SummarySeconds = 60, TouchMetres = 1, ShortStopSeconds = 0.5, LongHoldSeconds = 0.1;
        public const int DetailLimit = 4000;
        private static readonly int Causes = Enum.GetValues(typeof(WalkerStopCause)).Length;
        private static readonly int PathCauses = Enum.GetValues(typeof(WalkerPathCause)).Length;

        private sealed class Track
        {
            public WalkerStep Last;
            public long Frame;
            public bool Stopped, Walked;
            public WalkerStopCause Cause;
            public double StoppedAt, PathAt = double.NegativeInfinity, HeldLag;
            public bool Held;
        }
        private readonly Dictionary<string, Track> tracks = new Dictionary<string, Track>(StringComparer.Ordinal);
        private readonly List<string> gone = new List<string>();
        private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        private readonly long[] stops = new long[Causes], shortStops = new long[Causes], paths = new long[PathCauses];
        private double windowStarted = double.NaN;
        private long frame = -1, walkerFrames, stoppedFrames, failedPaths, jumps, stopsAfterOwnPath, stopsAfterOtherPath, detail, joint;
        private int stopping, walkingNow, largestStop, largestOf;
        private double lastPathAt = double.NegativeInfinity;
        private string lastPathPerson = "";
        private double holdStarted = double.NaN, heldSeconds, longestHold;
        private int holds;

        public bool Detailed { get; private set; }
        public void Detail(bool on) { Detailed = on; detail = 0; }
        public Action<string>? Write { get; set; }

        public void Begin(long currentFrame, double now)
        {
            CloseFrame();
            frame = currentFrame; stopping = 0; walkingNow = 0;
            if (double.IsNaN(windowStarted)) windowStarted = now;
            if (now - windowStarted < SummarySeconds) return;
            if (seen.Count > 0) Write?.Invoke(Summary(now - windowStarted));
            Reset(now);
        }

        private void CloseFrame()
        {
            if (stopping > largestStop) { largestStop = stopping; largestOf = walkingNow; }
            if (stopping > 2 && stopping * 2 >= walkingNow) joint++;
        }

        private void Reset(double now)
        {
            windowStarted = now; Array.Clear(stops, 0, stops.Length); Array.Clear(shortStops, 0, shortStops.Length); Array.Clear(paths, 0, paths.Length);
            walkerFrames = stoppedFrames = failedPaths = jumps = stopsAfterOwnPath = stopsAfterOtherPath = joint = 0;
            holds = 0; heldSeconds = longestHold = 0;
            largestStop = largestOf = 0; seen.Clear();
            foreach (var pair in tracks) if (pair.Value.Frame < frame - 1) gone.Add(pair.Key);
            foreach (string id in gone) tracks.Remove(id);
            gone.Clear();
        }

        public void Clock(bool moved, double now)
        {
            if (!moved) { if (double.IsNaN(holdStarted)) { holdStarted = now; holds++; } return; }
            if (double.IsNaN(holdStarted)) return;
            double lasted = now - holdStarted; holdStarted = double.NaN;
            heldSeconds += lasted; longestHold = Math.Max(longestHold, lasted);
            if (Detailed && lasted >= LongHoldSeconds) Line("clock", "-", default, "held=" + Number(lasted));
        }

        public void Observe(string id, WalkerStep step, double scaledSeconds, double now, Func<string, Position, bool>? touching = null)
        {
            seen.Add(id);
            if (!tracks.TryGetValue(id, out var track) || track.Frame != frame - 1)
            {
                double pathAt = track?.PathAt ?? double.NegativeInfinity;
                tracks[id] = new Track { Last = step, Frame = frame, PathAt = pathAt };
                return;
            }
            double speed = scaledSeconds > 0 ? Position.Distance(step.Position, track.Last.Position) / scaledSeconds : double.NaN;
            var before = track.Last;
            track.Last = step; track.Frame = frame;
            if (!step.MinuteMoved && !track.Held) track.HeldLag = step.LagMetres;
            track.Held = !step.MinuteMoved;
            if (double.IsNaN(speed)) return;
            walkerFrames++;
            bool stopped = speed < StoppedMetresPerSecond;
            if (!track.Stopped && track.Walked) walkingNow++;
            if (stopped) stoppedFrames++;
            if (stopped && !track.Stopped && track.Walked)
            {
                track.Cause = Cause(id, before, touching);
                track.StoppedAt = now; stopping++; stops[(int)track.Cause]++;
                if (track.Cause != WalkerStopCause.Waiting)
                {
                    if (now - track.PathAt <= ShortStopSeconds) stopsAfterOwnPath++;
                    else if (now - lastPathAt <= ShortStopSeconds && lastPathPerson != id) stopsAfterOtherPath++;
                }
                if (Detailed)
                    Line("stop", id, step.Position, "cause=" + track.Cause + " behind=" + Number(before.LagMetres) + " commanded=" + Number(before.CommandedSpeed) + (track.Held && !double.IsNaN(holdStarted) ? " clock_held=" + Number(now - holdStarted) + " behind_then=" + Number(track.HeldLag) : "") + " player=" + Number(before.PlayerMetres)
                        + " after_new_path=" + (now - track.PathAt <= ShortStopSeconds ? "own" : now - lastPathAt <= ShortStopSeconds ? "other:" + lastPathPerson : "none"));
            }
            else if (!stopped && track.Stopped && track.Walked)
            {
                double lasted = now - track.StoppedAt;
                if (lasted < ShortStopSeconds) shortStops[(int)track.Cause]++;
                if (Detailed) Line("go", id, step.Position, "cause=" + track.Cause + " stood=" + Number(lasted));
            }
            track.Stopped = stopped;
            track.Walked |= !stopped;
        }

        private static WalkerStopCause Cause(string id, WalkerStep before, Func<string, Position, bool>? touching)
        {
            if (before.Waiting) return WalkerStopCause.Waiting;
            if (before.RedLight) return WalkerStopCause.RedLight;
            if (before.Yielding) return WalkerStopCause.OtherPerson;
            if (!(before.CommandedSpeed > StoppedMetresPerSecond)) return before.MinuteMoved ? WalkerStopCause.CaughtUp : WalkerStopCause.ClockHeld;
            if (!before.HasPath) return WalkerStopCause.NoPath;
            if (before.PlayerMetres <= TouchMetres) return WalkerStopCause.Player;
            return touching?.Invoke(id, before.Position) == true ? WalkerStopCause.OtherPerson : WalkerStopCause.Unknown;
        }

        public void Path(string id, Position at, WalkerPathCause cause, bool found, double now)
        {
            paths[(int)cause]++;
            if (!found) failedPaths++;
            if (!tracks.TryGetValue(id, out var track)) tracks[id] = track = new Track { Frame = -2 };
            track.PathAt = now; lastPathAt = now; lastPathPerson = id;
            if (Detailed) Line("path", id, at, "cause=" + cause + " found=" + (found ? "yes" : "no"));
        }

        public void Jump(string id, Position from, Position to, string kind)
        {
            jumps++;
            if (Detailed) Line("jump", id, from, "kind=" + kind + " metres=" + Number(Position.Distance(from, to)));
        }

        public string Summary(double seconds)
        {
            var text = new StringBuilder("[Persistent City] walkers near the player, last ").Append(Number(seconds)).Append(" s: people=")
                .Append(seen.Count).Append(" standing=").Append(walkerFrames == 0 ? "0" : Number(100.0 * stoppedFrames / walkerFrames)).Append("% stops=").Append(Sum(stops))
                .Append(" under_half_a_second=").Append(Sum(shortStops)).Append(" causes=[");
            Counts(text, stops, i => ((WalkerStopCause)i).ToString());
            text.Append("] new_paths=").Append(Sum(paths)).Append(" [");
            Counts(text, paths, i => ((WalkerPathCause)i).ToString());
            return text.Append("] paths_not_found=").Append(failedPaths).Append(" stops_after_own_new_path=").Append(stopsAfterOwnPath)
                .Append(" stops_after_someone_elses=").Append(stopsAfterOtherPath).Append(" moments_when_half_stopped_together=").Append(joint)
                .Append(" most_at_once=").Append(largestStop).Append('/').Append(largestOf).Append(" jumps=").Append(jumps)
                .Append(" clock_holds=").Append(holds).Append(" held_seconds=").Append(Number(heldSeconds)).Append(" longest_hold=").Append(Number(longestHold)).ToString();
        }

        public string Report(double now) => Summary(double.IsNaN(windowStarted) ? 0 : now - windowStarted);

        private static void Counts(StringBuilder text, long[] values, Func<int, string> name)
        {
            bool first = true;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == 0) continue;
                if (!first) text.Append(' ');
                text.Append(name(i)).Append('=').Append(values[i]); first = false;
            }
        }
        private static long Sum(long[] values) { long sum = 0; foreach (long value in values) sum += value; return sum; }
        private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        private void Line(string kind, string id, Position at, string rest)
        {
            if (!Detailed) return;
            if (++detail > DetailLimit) { Detailed = false; Write?.Invoke("[Persistent City] walker trace stopped after " + DetailLimit + " lines."); return; }
            Write?.Invoke("[Persistent City] walker " + kind + " frame=" + frame.ToString(CultureInfo.InvariantCulture) + " person=" + id
                + " at=" + Number(at.X) + "," + Number(at.Z) + " " + rest);
        }
    }
}
