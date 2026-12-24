using System;
using System.Globalization;

namespace PersistentCity.Core
{
    public enum WeatherSample { Unknown, Dry, Rain }
    public interface IWeatherSource { WeatherSample ReadWeather(); }

    public sealed class FrameWeatherSource : IWeatherSource
    {
        private readonly Func<long> frame;
        private readonly Func<bool?> rain;
        private long lastFrame;
        private bool captured;
        private WeatherSample sample;
        public FrameWeatherSource(Func<long> frame, Func<bool?> rain) { this.frame=frame;this.rain=rain; }
        public WeatherSample ReadWeather()
        {
            long current=frame();
            if(captured && current==lastFrame) return sample;
            sample=WeatherSample.Unknown;lastFrame=current;captured=true;
            try { var value=rain(); if(value.HasValue) sample=value.Value ? WeatherSample.Rain : WeatherSample.Dry; }
            catch(Exception) { }
            return sample;
        }
    }

    public sealed class WeatherSettings
    {
        public bool Enabled { get; set; }=true;
        private bool invalidEnabled;
        public void SetEnabled(bool? value) { Enabled=value ?? true;invalidEnabled=!value.HasValue; }
        public double RainOptionalOutingMultiplier { get; set; }=.7;
        public double RainOutdoorShare { get; set; }=.1;
        public double RainTravelWeightMultiplier { get; set; }=1.3;
        public int QueueRainLeadMinutes { get; set; }=5;
        public void Clamp(Action<string>? log=null)
        {
            if(invalidEnabled) { log?.Invoke("WeatherEnabled defaulted to true");invalidEnabled=false; }
            double C(double v,double min,double max,double fallback,string name)
            {
                double result=double.IsNaN(v) ? fallback : Math.Max(min,Math.Min(max,v));
                if(result!=v) log?.Invoke(name+" clamped to "+result.ToString(CultureInfo.InvariantCulture));
                return result;
            }
            RainOptionalOutingMultiplier=C(RainOptionalOutingMultiplier,0,1,.7,"WeatherRainOptionalOutingMultiplier");
            RainOutdoorShare=C(RainOutdoorShare,0,1,.1,"WeatherRainOutdoorShare");
            RainTravelWeightMultiplier=C(RainTravelWeightMultiplier,1,2,1.3,"WeatherRainTravelWeightMultiplier");
            if(QueueRainLeadMinutes==int.MinValue) { log?.Invoke("WeatherQueueRainLeadMinutes defaulted to 5");QueueRainLeadMinutes=5; }
            QueueRainLeadMinutes=(int)C(QueueRainLeadMinutes,DwellPlanner.MinimumQueueLeadMinutes,Math.Min(10,DwellPlanner.MaximumQueueLeadMinutes),5,"WeatherQueueRainLeadMinutes");
        }
    }

    public static class WeatherPolicy
    {
        public static WeatherSample Sample(IWeatherSource? source)
        {
            try { var value=source?.ReadWeather() ?? WeatherSample.Unknown;return (uint)value<=2 ? value : WeatherSample.Unknown; }
            catch(Exception) { return WeatherSample.Unknown; }
        }
        internal static uint AdmissionDraw(string key,int seed) => StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed),key),":weather-admission"));
        internal static uint AdmissionDraw(uint keyState) => StableRandom.Finish(StableRandom.Append(keyState,":weather-admission"));
        public static bool Admit(uint draw,WeatherSample weather,double rainMultiplier)
            => weather!=WeatherSample.Rain || (draw+.5)/4294967296.0<rainMultiplier;
    }

    public enum WeatherCaptureKind { Outing, Queue, Shelter, Resume }

    public sealed class WeatherCommitment
    {
        public const int StayedIn=0, GoesOut=1, IndoorsOnly=2;
        public const int Pending=1, SeeksIndoors=2, HeadsHome=3, GoesOutAgain=2;
        public const double MaximumReactionMinutes=60;
        private const string KindCodes="OQSR";
        private WeatherCommitment(WeatherCaptureKind kind,double boundary,WeatherSample weather,int value)
        { Kind=kind;Boundary=boundary;Weather=weather;Value=value; }
        public WeatherCommitment(double boundary,WeatherSample weather,bool admitted)
            : this(WeatherCaptureKind.Outing,boundary,weather,admitted ? GoesOut : StayedIn) { }
        public WeatherCommitment(double boundary,WeatherSample weather,int queueLead)
            : this(WeatherCaptureKind.Queue,boundary,weather,queueLead) { }
        public static WeatherCommitment IndoorOuting(double boundary)
            => new WeatherCommitment(WeatherCaptureKind.Outing,boundary,WeatherSample.Rain,IndoorsOnly);
        public static WeatherCommitment Shelter(double boundary,int value=Pending)
            => new WeatherCommitment(WeatherCaptureKind.Shelter,boundary,WeatherSample.Rain,value);
        public static WeatherCommitment Resume(double boundary,int value=Pending)
            => new WeatherCommitment(WeatherCaptureKind.Resume,boundary,WeatherSample.Dry,value);
        public WeatherCaptureKind Kind { get; }
        public double Boundary { get; }
        public WeatherSample Weather { get; }
        public int Value { get; }
        public bool Queue => Kind==WeatherCaptureKind.Queue;
        public bool Reaction => Kind==WeatherCaptureKind.Shelter || Kind==WeatherCaptureKind.Resume;
        public bool Awaiting => Reaction && Value==Pending;
        public bool RainedOff => Kind==WeatherCaptureKind.Outing && Value==StayedIn;
        public WeatherCommitment At(double boundary) => new WeatherCommitment(Kind,boundary,Weather,Value);

        public string? Fault(double minute,double activityUntil)
        {
            if((uint)Weather>2) return "Unknown weather sample.";
            switch(Kind)
            {
                case WeatherCaptureKind.Queue:
                    if(Value<2 || Value>10) return "Invalid weather commitment value.";
                    return Boundary<=activityUntil ? null : "Invalid weather boundary.";
                case WeatherCaptureKind.Outing:
                    if(Value<StayedIn || Value>IndoorsOnly) return "Invalid weather commitment value.";
                    if(Weather!=WeatherSample.Rain && Value!=GoesOut) return "Nonneutral dry/unknown outing capture.";
                    break;
                case WeatherCaptureKind.Shelter:
                    if(Weather!=WeatherSample.Rain || Value<Pending || Value>HeadsHome) return "Invalid rain shelter capture.";
                    break;
                default:
                    if(Weather!=WeatherSample.Dry || Value<Pending || Value>GoesOutAgain) return "Invalid resumed outing capture.";
                    break;
            }
            return Boundary<=minute+(Awaiting ? MaximumReactionMinutes : 0) ? null : "Invalid weather boundary.";
        }

        public string ToWire() => "1"+KindCodes[(int)Kind]+(char)('0'+(int)Weather)+MemoryWire.Alphabet[Value]
            +Convert.ToBase64String(BitConverter.GetBytes(Boundary)).Substring(0,11);
        public static WeatherCommitment Parse(string wire)
        {
            int kind=wire.Length==15 ? KindCodes.IndexOf(wire[1]) : -1;
            if(kind<0 || wire[0]!='1' || wire[2]<'0' || wire[2]>'2') throw new FormatException("Invalid weather capture.");
            int value=MemoryWire.Alphabet.IndexOf(wire[3]);
            double at=BitConverter.ToDouble(Convert.FromBase64String(wire.Substring(4)+"="),0);
            if(!Position.Finite(at) || at<0 || at>1e9) throw new FormatException("Invalid weather boundary.");
            var capture=new WeatherCommitment((WeatherCaptureKind)kind,at,(WeatherSample)(wire[2]-'0'),value);
            string? fault=value<0 ? "Invalid weather commitment value." : capture.Fault(at,at);
            if(fault!=null) throw new FormatException(fault);
            if(capture.ToWire()!=wire) throw new FormatException("Noncanonical weather capture.");
            return capture;
        }
    }

    public sealed partial class CitySimulator
    {
        private IWeatherSource? weatherSource;
        private WeatherSettings weatherSettings=new WeatherSettings();
        public void AttachWeather(IWeatherSource source,WeatherSettings? settings=null)
        { weatherSource=source;weatherSettings=settings ?? new WeatherSettings();weatherSettings.Clamp(); }
        internal WeatherSample CaptureWeather(double at) => weatherSettings.Enabled && (int)(at/1440)>=State.WeatherStartsDay
            ? WeatherPolicy.Sample(weatherSource) : WeatherSample.Unknown;
        internal double RainTravelMultiplier(WeatherSample weather) => weather==WeatherSample.Rain ? weatherSettings.RainTravelWeightMultiplier : 1;
        private WeatherCommitment CaptureOuting(CitizenState person,double now,uint keyState,bool leisure)
        {
            var capture=person.W;
            if(capture==null || capture.Kind!=WeatherCaptureKind.Outing || capture.Boundary!=now)
            {
                var sample=CaptureWeather(now);
                bool admitted=sample!=WeatherSample.Rain || WeatherPolicy.Admit(WeatherPolicy.AdmissionDraw(keyState),sample,weatherSettings.RainOptionalOutingMultiplier);
                capture=admitted && leisure && sample==WeatherSample.Rain && outdoorPlaces.Count!=0 && !MindsNoRain(keyState)
                    ? WeatherCommitment.IndoorOuting(now) : new WeatherCommitment(now,sample,admitted);
                CommitCapture(person,capture);
            }
            return capture;
        }
        private void CommitCapture(CitizenState person,WeatherCommitment capture)
        {
            citizenEvents[person.Identity.Id].Citizen.W=capture;
            person.W=capture;
        }
        internal WeatherCommitment CaptureQueueWeather(CitizenState person,double now)
        {
            var capture=person.W;
            if(capture==null || !capture.Queue || capture.Boundary!=person.NextEventMinute)
            {
                var sample=WeatherPolicy.Sample(weatherSource);
                int lead=weatherSettings.Enabled && (int)(now/1440)>=State.WeatherStartsDay ? weatherSettings.QueueRainLeadMinutes : (int)DwellPlanner.RainQueueLeadMinutes;
                person.W=capture=new WeatherCommitment(person.NextEventMinute,sample,lead);
            }
            return capture;
        }
        public Dwell? QueueAtOpening(CitizenState person,Place place,double now,Dwell? committed=null)
        {
            if(person.Phase!=CitizenPhase.WaitingForOpening || person.PlaceId!=place.Id || person.DestinationId!=place.Id
                || (person.DestinationActivity!=Activity.Shop && person.DestinationActivity!=Activity.Leisure)
                || now>=person.NextEventMinute) return null;
            var capture=person.W;
            if(capture==null || !capture.Queue || capture.Boundary!=person.NextEventMinute) return null;
            return DwellPlanner.QueueAtOpening(person,place,State.Seed,now,capture.Weather==WeatherSample.Rain,committed,capture.Value);
        }
    }
}
