using System;

namespace PersistentCity.Core
{
    public sealed class FoodChoiceSettings
    {
        public int FoodMenuMaximumOffersPerShop { get; set; }=FoodMenuPolicy.LiveMaximumOffers;
        public double FoodMenuNewTasteWeight { get; set; }=1;
        public double FoodMenuHealthWeight { get; set; }
        public double FoodChoiceTemperature { get; set; }=1;
        public double FoodChoiceWeightFloor { get; set; }=.02;
        public double FoodChoiceTasteWeight { get; set; }=1;
        public double FoodChoicePriceWeight { get; set; }=1.2;
        public double FoodChoiceDistanceWeight { get; set; }=1;
        public double FoodChoiceDistanceScaleMinutes { get; set; }=10;
        public double FoodChoiceQueueWeight { get; set; }=1;
        public double FoodChoiceQualityWeight { get; set; }=.5;
        public double FoodChoiceTimePressureWeight { get; set; }=1;
        public double FoodChoiceHealthWeight { get; set; }=1;
        public double FoodChoiceHouseholdWeight { get; set; }=1;
        public double FoodShortlistTemperature { get; set; }=1;

        internal FoodChoiceSettings Copy() => (FoodChoiceSettings)MemberwiseClone();
        private static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
        internal bool SameValues(FoodChoiceSettings other) => FoodMenuMaximumOffersPerShop == other.FoodMenuMaximumOffersPerShop
            && Same(FoodMenuNewTasteWeight, other.FoodMenuNewTasteWeight) && Same(FoodMenuHealthWeight, other.FoodMenuHealthWeight)
            && Same(FoodChoiceTemperature, other.FoodChoiceTemperature) && Same(FoodChoiceWeightFloor, other.FoodChoiceWeightFloor)
            && Same(FoodChoiceTasteWeight, other.FoodChoiceTasteWeight) && Same(FoodChoicePriceWeight, other.FoodChoicePriceWeight)
            && Same(FoodChoiceDistanceWeight, other.FoodChoiceDistanceWeight) && Same(FoodChoiceDistanceScaleMinutes, other.FoodChoiceDistanceScaleMinutes)
            && Same(FoodChoiceQueueWeight, other.FoodChoiceQueueWeight) && Same(FoodChoiceQualityWeight, other.FoodChoiceQualityWeight)
            && Same(FoodChoiceTimePressureWeight, other.FoodChoiceTimePressureWeight) && Same(FoodChoiceHealthWeight, other.FoodChoiceHealthWeight)
            && Same(FoodChoiceHouseholdWeight, other.FoodChoiceHouseholdWeight) && Same(FoodShortlistTemperature, other.FoodShortlistTemperature);

        public void Clamp(Action<string>? log=null)
        {
            int limit=FoodMenuMaximumOffersPerShop==int.MinValue ? FoodMenuPolicy.LiveMaximumOffers : Math.Max(1,Math.Min(FoodMenuPolicy.MaximumOffers,FoodMenuMaximumOffersPerShop));
            if(limit!=FoodMenuMaximumOffersPerShop) log?.Invoke("FoodMenuMaximumOffersPerShop clamped to "+limit);
            FoodMenuMaximumOffersPerShop=limit;
            double C(double v,double min,double max,double fallback,string key)
            {
                double c=double.IsNaN(v) ? fallback : Math.Max(min,Math.Min(max,v));
                if(c!=v) log?.Invoke(key+" clamped to "+c.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return c;
            }
            FoodChoiceTemperature=C(FoodChoiceTemperature,.25,4,1,nameof(FoodChoiceTemperature));
            FoodMenuNewTasteWeight=C(FoodMenuNewTasteWeight,0,2,1,nameof(FoodMenuNewTasteWeight));
            FoodMenuHealthWeight=C(FoodMenuHealthWeight,0,2,0,nameof(FoodMenuHealthWeight));
            FoodChoiceWeightFloor=C(FoodChoiceWeightFloor,.001,.25,.02,nameof(FoodChoiceWeightFloor));
            FoodChoiceTasteWeight=C(FoodChoiceTasteWeight,0,3,1,nameof(FoodChoiceTasteWeight));
            FoodChoicePriceWeight=C(FoodChoicePriceWeight,0,3,1.2,nameof(FoodChoicePriceWeight));
            FoodChoiceDistanceWeight=C(FoodChoiceDistanceWeight,0,3,1,nameof(FoodChoiceDistanceWeight));
            FoodChoiceDistanceScaleMinutes=C(FoodChoiceDistanceScaleMinutes,2,60,10,nameof(FoodChoiceDistanceScaleMinutes));
            FoodChoiceQueueWeight=C(FoodChoiceQueueWeight,0,3,1,nameof(FoodChoiceQueueWeight));
            FoodChoiceQualityWeight=C(FoodChoiceQualityWeight,0,3,.5,nameof(FoodChoiceQualityWeight));
            FoodChoiceTimePressureWeight=C(FoodChoiceTimePressureWeight,0,3,1,nameof(FoodChoiceTimePressureWeight));
            FoodChoiceHealthWeight=C(FoodChoiceHealthWeight,0,3,1,nameof(FoodChoiceHealthWeight));
            FoodChoiceHouseholdWeight=C(FoodChoiceHouseholdWeight,.1,5,1,nameof(FoodChoiceHouseholdWeight));
            FoodShortlistTemperature=C(FoodShortlistTemperature,.25,4,1,nameof(FoodShortlistTemperature));
        }
    }
}
