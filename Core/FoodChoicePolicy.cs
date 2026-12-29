using System;
using System.Collections.Generic;
using System.Globalization;

namespace PersistentCity.Core
{
    public readonly struct EvaluatedFoodOffer
    {
        public EvaluatedFoodOffer(string business, string product, Money price, double travel, double queue,
            double usedTime, double window, int? quality, int? demand, MealKind kind, double memoryContribution = 0, double alternativeWeight = 1, int newTasteBand = -1, bool campaignActive = false,
            Money? ticket = null, FoodProductMetadata? metadata = null, Money? normal = null, double priceEffect = 1)
        { Normal=normal; PriceEffect=priceEffect; Metadata=metadata; Ticket=ticket ?? price; CampaignActive=campaignActive; NewTasteBand=newTasteBand; AlternativeWeight=alternativeWeight; MemoryContribution=memoryContribution; BusinessId=business; ProductId=product; Price=price; Travel=travel; Queue=queue; UsedTime=usedTime;
          Window=window; Quality=quality; Demand=demand; Kind=kind; }
        public FoodProductMetadata? Metadata { get; }
        public Money Ticket { get; }
        public Money? Normal { get; }
        public double PriceEffect { get; }
        public bool CampaignActive { get; }
        public double MemoryContribution { get; }
        public double AlternativeWeight { get; }
        public int NewTasteBand { get; }
        public string BusinessId { get; }
        public string ProductId { get; }
        public Money Price { get; }
        public double Travel { get; }
        public double Queue { get; }
        public double UsedTime { get; }
        public double Window { get; }
        public int? Quality { get; }
        public int? Demand { get; }
        public MealKind Kind { get; }
    }

    public readonly struct FoodDrawContext
    {
        public FoodDrawContext(int seed, string consumer, int day, MealKind kind, string context, int attempt)
        {
            uint Prefix(string domain)
            {
                uint h=StableRandom.Append(StableRandom.Begin(seed),domain);
                h=Field(h,consumer); h=Field(h,day.ToString(CultureInfo.InvariantCulture));
                h=Field(h,((int)kind).ToString(CultureInfo.InvariantCulture)); return Field(h,context);
            }
            ShortlistPrefix=Prefix("pc:food-shortlist:v1");
            ChoicePrefix=Field(Prefix("pc:food-choice:v1"),attempt.ToString(CultureInfo.InvariantCulture));
        }
        private uint ShortlistPrefix { get; }
        private uint ChoicePrefix { get; }
        public uint ShopHash(string business) => StableRandom.Finish(Field(ShortlistPrefix,business));
        public uint OfferHash(string business,string product) => StableRandom.Finish(Field(Field(ChoicePrefix,business),product));
        private static uint Field(uint h,string s)
            => StableRandom.Append(StableRandom.Append(StableRandom.AppendDecimal(StableRandom.Append(h,'|'),s.Length),':'),s);
        public static double Rank(uint hash,double weight) => -Math.Log((hash+1.0)/4294967298.0)/weight;
    }

    public readonly struct FoodPolicyResult
    {
        public FoodPolicyResult(int index, bool outside, MealReasonCode reason, MealFactor first=MealFactor.None, MealFactor second=MealFactor.None)
        { Index=index; Outside=outside; Reason=reason; Factor1=first; Factor2=second; }
        public int Index { get; }
        public bool Outside { get; }
        public MealReasonCode Reason { get; }
        public MealFactor Factor1 { get; }
        public MealFactor Factor2 { get; }
    }

    public static partial class FoodChoicePolicy
    {
        private static readonly double[] TasteRatios={.5,.75,1,1.5,2};
        private const double MealReferenceCents=1250;
        private static readonly double[] SensitivityShift={.35,.15,0,-.15,-.3}, TasteShift={-.3,-.1,0,.1,.2};
        private const double TypicalLimit=1.8, IncomeShift=.4, TypicalIncomeCents=20000, MoodShift=.15, CravingShift=.3, NoCompetitionShift=.3;
        public const double CravingWeight=3, CommuterPackedMeal=.17, TouristPackedMeal=.05;
        private const double ChoiceGrowth=.25, HomePull=.12, PriceLevelEffect=.5, HomeIncomeSlope=.5, AlreadyAteOut=6, DiscountCap=16, DearerThanOthers=1.5;
        [ThreadStatic] private static double[]? weights;
        public static double HomeCooking(int? dailyIncomeCents,int boughtToday=0) => HomePull*Math.Pow(2,-HomeIncomeSlope*IncomeLevel(dailyIncomeCents))*Math.Pow(AlreadyAteOut,boughtToday);
        private static uint DayHash(int seed,string domain,string consumer,int day,string product)
        {
            uint h=StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed),domain),consumer);
            h=StableRandom.AppendDecimal(StableRandom.Append(h,'|'),day);
            return StableRandom.Finish(StableRandom.Append(StableRandom.Append(h,'|'),product));
        }
        public static bool Craves(int seed,string consumer,int day,string product,int taste)
            => taste>=ResidentTraits.Neutral && DayHash(seed,"pc:food-craving:v1|",consumer,day,product)%100<(taste-1)*5;
        public static double PriceLimit(int seed,string consumer,int day,ResidentTraits traits,int? dailyIncomeCents,int taste,bool craving,bool competition,double elasticity=1)
        {
            double limit=TypicalLimit+SensitivityShift[traits.Band(ResidentTrait.PriceSensitivity)]+TasteShift[taste];
            limit+=IncomeShift*IncomeLevel(dailyIncomeCents);
            limit+=MoodShift*(DayHash(seed,"pc:food-mood:v1|",consumer,day,"")%2001/1000.0-1);
            limit+=craving ? CravingShift+(competition ? 0 : NoCompetitionShift) : 0;
            return Math.Max(1,1+(limit-1)/elasticity);
        }
        private static double IncomeLevel(int? dailyIncomeCents)
            => dailyIncomeCents>0 ? Math.Max(-1,Math.Min(1,Math.Log(dailyIncomeCents.Value/TypicalIncomeCents)/Math.Log(2))) : 0;
        public static double PriceEffect(double elasticity,int? dailyIncomeCents,bool craving,bool competition)
            => .5*elasticity*Math.Pow(2,-.8*IncomeLevel(dailyIncomeCents))*(!craving ? 1 : competition ? .75 : .5);
        public static double Elasticity(string product) => Elasticities.TryGetValue(product,out double value) ? value : 1;
        private const double Everyday=1.3, Luxury=.5;
        private static readonly Dictionary<string,double> Elasticities=new Dictionary<string,double>(StringComparer.Ordinal)
        {
            [FoodProducts.Burger]=Everyday,[FoodProducts.HotDog]=Everyday,["ba:itemname_frenchfries"]=Everyday,["ba:itemname_pizza"]=Everyday,
            ["ba:itemname_kabob"]=Everyday,["ba:itemname_sodacan"]=Everyday,["ba:itemname_donut"]=Everyday,["ba:itemname_popcorn"]=Everyday,
            ["ba:itemname_cottoncandy"]=Everyday,["ba:itemname_slushi"]=Everyday,["ba:itemname_energydrink"]=Everyday,
            ["ba:itemname_carrot"]=Everyday,["ba:itemname_lettuce"]=Everyday,["ba:itemname_pear"]=Everyday,["ba:itemname_tomato"]=Everyday,
            ["ba:itemname_apple"]=Everyday,["ba:itemname_banana"]=Everyday,["ba:itemname_frozenfood"]=Everyday,["ba:itemname_freshfood"]=Everyday,
            ["ba:itemname_cheeseplatter"]=Luxury,["ba:itemname_bottleofwine"]=Luxury,["ba:itemname_whisky"]=Luxury,["ba:itemname_martini"]=Luxury
        };
        private static readonly double[] HealthLean={-.5,-.25,0,.75,1.5};
        public static double Healthiness(string product) => Healthy.TryGetValue(product,out double value) ? value : 0;
        private static readonly Dictionary<string,double> Healthy=new Dictionary<string,double>(StringComparer.Ordinal)
        {
            [FoodProducts.Burger]=-1,[FoodProducts.HotDog]=-1,[FoodProducts.Croissant]=-.5,["ba:itemname_frenchfries"]=-1,["ba:itemname_pizza"]=-.75,
            ["ba:itemname_kabob"]=-.5,["ba:itemname_donut"]=-1,["ba:itemname_cupcake"]=-1,["ba:itemname_popcorn"]=-.5,["ba:itemname_cottoncandy"]=-1,
            ["ba:itemname_slushi"]=-1,["ba:itemname_sodacan"]=-1,["ba:itemname_energydrink"]=-1,["ba:itemname_frozenfood"]=-.5,["ba:itemname_icecream"]=-1,
            ["ba:itemname_beer"]=-1,["ba:itemname_margarita"]=-1,["ba:itemname_martini"]=-1,["ba:itemname_whisky"]=-1,["ba:itemname_bottleofwine"]=-.5,
            ["ba:itemname_salad"]=1,["ba:itemname_freshfood"]=1,["ba:itemname_apple"]=1,["ba:itemname_banana"]=1,["ba:itemname_carrot"]=1,
            ["ba:itemname_lettuce"]=1,["ba:itemname_pear"]=1,["ba:itemname_tomato"]=1
        };
        public static double HealthFactor(string product,ResidentTraits traits,double weight)
            => Math.Pow(2,weight*HealthLean[traits.Band(ResidentTrait.HealthOrientation)]*Healthiness(product));
        public static int ExtraLiking(string product,ResidentTraits traits,int taste)
            => Math.Max(0,Math.Min(ResidentTraits.MaximumBand,taste
                +(int)Math.Round(Healthiness(product)*(traits.Band(ResidentTrait.HealthOrientation)-ResidentTraits.Neutral),MidpointRounding.AwayFromZero)));
        private const double Drink=.1, Snack=.25, Side=.5;
        private static readonly Dictionary<string,double> LightItems=new Dictionary<string,double>(StringComparer.Ordinal)
        {
            ["ba:itemname_sodacan"]=Drink,["ba:itemname_energydrink"]=Drink,["ba:itemname_slushi"]=Drink,["ba:itemname_beer"]=Drink,
            ["ba:itemname_margarita"]=Drink,["ba:itemname_martini"]=Drink,["ba:itemname_whisky"]=Drink,["ba:itemname_bottleofwine"]=Drink,
            ["ba:itemname_cupofcoffee"]=Drink,["ba:itemname_cupoftea"]=Drink,
            ["ba:itemname_apple"]=Snack,["ba:itemname_banana"]=Snack,["ba:itemname_pear"]=Snack,["ba:itemname_carrot"]=Snack,
            ["ba:itemname_lettuce"]=Snack,["ba:itemname_tomato"]=Snack,["ba:itemname_icecream"]=Snack,["ba:itemname_popcorn"]=Snack,
            ["ba:itemname_cottoncandy"]=Snack,["ba:itemname_donut"]=Snack,["ba:itemname_cupcake"]=Snack,
            ["ba:itemname_frenchfries"]=Side
        };
        private static readonly HashSet<string> BreakfastItems=new HashSet<string>(StringComparer.Ordinal)
        {
            "ba:itemname_cupofcoffee","ba:itemname_cupoftea","ba:itemname_apple","ba:itemname_banana","ba:itemname_pear","ba:itemname_donut","ba:itemname_cupcake"
        };
        private static readonly HashSet<string> Treats=new HashSet<string>(StringComparer.Ordinal)
        {
            "ba:itemname_sodacan","ba:itemname_energydrink","ba:itemname_slushi","ba:itemname_beer","ba:itemname_margarita","ba:itemname_martini",
            "ba:itemname_whisky","ba:itemname_bottleofwine","ba:itemname_cupofcoffee","ba:itemname_cupoftea","ba:itemname_icecream",
            "ba:itemname_popcorn","ba:itemname_cottoncandy","ba:itemname_donut","ba:itemname_cupcake"
        };
        private static readonly HashSet<string> Groceries=new HashSet<string>(StringComparer.Ordinal)
        { "ba:businesstype_supermarket","ba:businesstype_fruitandvegetablestore","ba:businesstype_liquorstore" };
        private const double TreatWithMeal=.6, TreatAtGrocery=1.2, GroceryPull=3, RestaurantPull=.1, MealInstead=.02;
        private const uint TreatPercent=4;
        public static bool IsTreat(string product) => Treats.Contains(product);
        public static bool IsGrocery(string? businessType) => businessType!=null && Groceries.Contains(businessType);
        public static bool WantsOnlyATreat(int seed,string consumer,int day,MealKind meal)
            => meal!=MealKind.Breakfast && DayHash(seed,"pc:food-treat:v1|",consumer,day,MealKey(meal))%100<TreatPercent;
        private static string MealKey(MealKind meal) => meal==MealKind.Lunch ? "lunch" : meal==MealKind.Dinner ? "dinner" : "meal";
        public static double TreatFit(string product,string? businessType,bool servesMeals)
            => !IsTreat(product) ? MealInstead : IsGrocery(businessType) ? GroceryPull : servesMeals ? RestaurantPull : 1;
        public static double ElasticityAt(string product,string? businessType,bool withMeal)
            => Elasticity(product)*(!IsTreat(product) ? 1 : IsGrocery(businessType) ? TreatAtGrocery : withMeal ? TreatWithMeal : 1);
        public static double Filling(string product,MealKind meal)
            => meal==MealKind.Breakfast && BreakfastItems.Contains(product) || !LightItems.TryGetValue(product,out double value) ? 1 : value;
        private static double PriceFactor(double cents,ResidentTraits traits,FoodChoiceSettings settings,double referenceCents=MealReferenceCents,double effect=1)
            => Math.Min(DiscountCap,Math.Pow(referenceCents/cents,
                effect*2*settings.FoodChoicePriceWeight*(.5+.25*traits.Band(ResidentTrait.PriceSensitivity))));
        private static double TicketFactor(double mainCents,double ticketCents,ResidentTraits traits,FoodChoiceSettings settings)
            => ticketCents<=mainCents ? 1 : Math.Pow(mainCents/ticketCents,
                2*settings.FoodChoicePriceWeight*(.5+.25*traits.Band(ResidentTrait.PriceSensitivity)));
        internal readonly struct DistancePreference
        {
            private readonly double weight,scale,divisor,floor,temperature;
            internal DistancePreference(ResidentTraits traits,FoodChoiceSettings settings,double weatherTravelMultiplier=1)
            {
                weight=settings.FoodChoiceDistanceWeight*weatherTravelMultiplier;scale=settings.FoodChoiceDistanceScaleMinutes;
                divisor=1+traits.Band(ResidentTrait.TravelWillingness)/2.0;
                floor=settings.FoodChoiceWeightFloor;temperature=settings.FoodShortlistTemperature;
            }
            internal double Weight(double minutes,bool shortlist,bool campaignActive=false)
            {
                if(campaignActive) minutes*=.5;
                double w=1/(1+weight*Math.Max(0,minutes)/scale*2/divisor);
                if(campaignActive) w*=1.25;
                return shortlist ? Positive(w,floor,temperature) : w;
            }
        }
        public static int Taste(ResidentTraits t,string product) => product==FoodProducts.Croissant ? t.Band(ResidentTrait.CroissantTaste)
            : product==FoodProducts.Burger ? t.Band(ResidentTrait.BurgerTaste) : product==FoodProducts.HotDog ? t.Band(ResidentTrait.HotDogTaste) : ResidentTraits.Neutral;
        private static int OfferTaste(EvaluatedFoodOffer offer,ResidentTraits traits) => offer.NewTasteBand<0 ? Taste(traits,offer.ProductId) : offer.NewTasteBand;

        public static double Weight(EvaluatedFoodOffer o, ResidentTraits t, Money allowance, FoodChoiceSettings s,double weatherTravelMultiplier=1)
            => WeightCore(o,t,s,OfferTaste(o,t),MealRhythm.ProductPenalty(o.Kind,o.ProductId),
                o.NewTasteBand<0 ? s.FoodChoiceTasteWeight : s.FoodMenuNewTasteWeight,weatherTravelMultiplier);

        public static double Weight(EvaluatedFoodOffer o, ResidentTraits t, Money allowance, FoodChoiceSettings s,
            FoodProductMetadata metadata, double weatherTravelMultiplier=1)
            => WeightCore(o,t,s,FoodProducts.KnownLegacy(o.ProductId) ? Taste(t,o.ProductId) : metadata.TasteBand,
                FoodProducts.KnownLegacy(o.ProductId) ? MealRhythm.ProductPenalty(o.Kind,o.ProductId) : metadata.Penalty(o.Kind),
                FoodProducts.KnownLegacy(o.ProductId) ? s.FoodChoiceTasteWeight : s.FoodMenuNewTasteWeight,weatherTravelMultiplier);

        private static double PriceLevel(EvaluatedFoodOffer o)
            => Math.Max(-2,Math.Min(1,Math.Log(o.Price.ApproximateCents()/(o.Normal is Money normal && normal>Money.Zero ? normal.ApproximateCents() : MealReferenceCents))));
        private static double WeightCore(EvaluatedFoodOffer o, ResidentTraits t, FoodChoiceSettings s,
            int band, int fitPenalty, double tasteWeight, double weatherTravelMultiplier)
        {
            double taste=TasteRatios[band];
            double w=tasteWeight==1 ? taste : Math.Pow(taste,tasteWeight);
            w*=o.Normal is Money normal && normal>Money.Zero ? PriceFactor(o.Price.ApproximateCents(),t,s,normal.ApproximateCents(),o.PriceEffect)
                : PriceFactor(o.Price.ApproximateCents(),t,s);
            w*=HealthFactor(o.ProductId,t,s.FoodChoiceHealthWeight);
            w*=TicketFactor(o.Price.ApproximateCents(),o.Ticket.ApproximateCents(),t,s);
            w*=DistanceWeight(o.Travel,t,s,false,weatherTravelMultiplier,o.CampaignActive);
            w/=1+s.FoodChoiceQueueWeight*o.Queue/(2+3*t.Band(ResidentTrait.QueuePatience));
            double quality=(o.Quality.HasValue ? (o.Quality.Value-50)/100.0 : 0)
                +(o.Demand.HasValue ? (o.Demand.Value-50)/100.0 : 0);
            w*=Math.Max(.25,1+s.FoodChoiceQualityWeight*t.Band(ResidentTrait.QualityOrientation)/4.0*quality);
            w/=1+s.FoodChoiceTimePressureWeight*(.5+.25*t.Band(ResidentTrait.TimePressure))*o.UsedTime/Math.Max(1,o.Window);
            w/=1+s.FoodChoiceTasteWeight*fitPenalty/200.0;
            return ApplyMemory(Positive(w,s.FoodChoiceWeightFloor,s.FoodChoiceTemperature), o.MemoryContribution, s.FoodChoiceWeightFloor);
        }
        public static double DistanceWeight(double minutes,ResidentTraits t,FoodChoiceSettings s,bool shortlist,double weatherTravelMultiplier=1,bool campaignActive=false)
            => new DistancePreference(t,s,weatherTravelMultiplier).Weight(minutes,shortlist,campaignActive);
        public static double DistanceWeight(double minutes,ResidentTraits t,FoodChoiceSettings s,bool shortlist,bool campaignActive)
            => DistanceWeight(minutes,t,s,shortlist,1,campaignActive);
        internal static double ApplyMemory(double weight, double contribution, double floor)
            => Math.Max(floor, Math.Min(64, weight * Math.Exp(contribution)));
        private static double Positive(double w,double floor,double temperature)
        {
            if(!Position.Finite(w)) w=floor;
            double bounded=Math.Max(floor,w);
            double result=temperature==1 ? bounded : Math.Pow(bounded,1/temperature);
            return Position.Finite(result) ? Math.Max(floor,Math.Min(64,result)) : floor;
        }

        public static FoodPolicyResult Select(IReadOnlyList<EvaluatedFoodOffer> offers,ResidentTraits traits,Money allowance,
            FoodDrawContext draw,FoodChoiceSettings settings,bool fundedHousehold,double weatherTravelMultiplier=1,double outsideWeight=1)
        {
            if (offers.Count>MaximumShortlist*MaximumOffersPerShop || !traits.IsValid) throw new ArgumentException("Invalid policy inputs.");
            int selected=-1;
            double best=double.PositiveInfinity,appeal=0,squares=0,priceLevel=0;
            var scratch=weights??=new double[MaximumShortlist*MaximumOffersPerShop];
            for(int i=0;i<offers.Count;i++)
            {
                var o=offers[i];scratch[i]=0;
                if(o.AlternativeWeight<=0 || o.Price<=Money.Zero || o.Price>allowance) continue;
                double weight=o.Metadata.HasValue ? Weight(o,traits,allowance,settings,o.Metadata.Value,weatherTravelMultiplier) : Weight(o,traits,allowance,settings,weatherTravelMultiplier);
                weight*=o.AlternativeWeight;appeal+=weight;squares+=weight*weight;priceLevel+=weight*PriceLevel(o);
                scratch[i]=weight;
            }
            double all=appeal,level=priceLevel,own=0,ownLevel=0;string? shop=null;appeal=squares=0;
            for(int i=0;i<offers.Count;i++)
            {
                if(scratch[i]<=0) continue;
                var o=offers[i];
                if(o.BusinessId!=shop)
                {
                    shop=o.BusinessId;own=ownLevel=0;
                    for(int j=0;j<offers.Count;j++) if(scratch[j]>0 && offers[j].BusinessId==shop) {own+=scratch[j];ownLevel+=scratch[j]*PriceLevel(offers[j]);}
                }
                double weight=scratch[i],others=all-own;
                if(others>all*1e-6) weight*=Math.Exp(-DearerThanOthers*Math.Max(0,PriceLevel(o)-(level-ownLevel)/others));
                appeal+=weight;squares+=weight*weight;
                double rank=FoodDrawContext.Rank(draw.OfferHash(o.BusinessId,o.ProductId),weight);
                int tie=selected<0 ? 1 : StringComparer.Ordinal.Compare(o.BusinessId,offers[selected].BusinessId);
                if(tie==0) tie=StringComparer.Ordinal.Compare(o.ProductId,offers[selected].ProductId);
                if(rank<best || rank==best && tie<0) {best=rank;selected=i;}
            }
            if(selected>=0 && fundedHousehold && FoodDrawContext.Rank(draw.OfferHash("",""),
                Positive(outsideWeight*settings.FoodChoiceHouseholdWeight*PriceFactor(MealReferenceCents,traits,settings),
                    settings.FoodChoiceWeightFloor,settings.FoodChoiceTemperature)*Math.Pow(appeal*appeal/squares,1-ChoiceGrowth)*Math.Exp(PriceLevelEffect*level/all))<=best) selected=-1;
            if(selected<0) return new FoodPolicyResult(-1,fundedHousehold,fundedHousehold ? MealReasonCode.PrefersAlternative : MealReasonCode.NoFeasibleOffer,
                fundedHousehold ? MealFactor.Household : MealFactor.None);
            var chosen=offers[selected];
            MealFactor first=OfferTaste(chosen,traits)>2 && (chosen.NewTasteBand<0 ? settings.FoodChoiceTasteWeight : settings.FoodMenuNewTasteWeight)>0 ? MealFactor.Taste : MealFactor.None;
            if(Healthiness(chosen.ProductId)>0 && traits.Band(ResidentTrait.HealthOrientation)>2 && settings.FoodChoiceHealthWeight>0)
                return new FoodPolicyResult(selected,false,MealReasonCode.Bought,MealFactor.Health,first);
            MealFactor second=chosen.Quality>50 && traits.Band(ResidentTrait.QualityOrientation)>2 && settings.FoodChoiceQualityWeight>0 ? MealFactor.Quality : MealFactor.None;
            if(first==MealFactor.None) {first=second;second=MealFactor.None;}
            return new FoodPolicyResult(selected,false,MealReasonCode.Bought,first,second);
        }
    }
}
