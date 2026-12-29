using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum Cuisine { None, American, Italian, Kebab, Salad, Bakery }

    public static class MenuFocus
    {
        private const double FanPull=4, FanPriceRoom=.3, Unfocused=.25, TypicalMenu=4, MenuDamping=.5, CasualDamping=.35, MixedKitchen=.4, ExtraKitchenTime=.15;
        private const int CoffeeBar=2;
        private static readonly Dictionary<string,Cuisine> Cuisines=new Dictionary<string,Cuisine>(StringComparer.Ordinal)
        {
            [FoodProducts.Burger]=Cuisine.American,[FoodProducts.HotDog]=Cuisine.American,["foodtrucks:itemname_choppedcheese"]=Cuisine.American,
            ["ba:itemname_pizza"]=Cuisine.Italian,["ba:itemname_kabob"]=Cuisine.Kebab,["ba:itemname_salad"]=Cuisine.Salad,
            [FoodProducts.Croissant]=Cuisine.Bakery
        };
        public static Cuisine Of(string product) => Cuisines.TryGetValue(product,out var cuisine) ? cuisine : Cuisine.None;
        public static Cuisine Favourite(int seed,string consumer)
        {
            uint roll=StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed),"pc:food-cuisine:v1|"),consumer))%100;
            return roll<20 ? Cuisine.American : roll<35 ? Cuisine.Italian : roll<45 ? Cuisine.Kebab : roll<55 ? Cuisine.Salad : roll<70 ? Cuisine.Bakery : Cuisine.None;
        }
        public static double Devotion(Cuisine favourite,string product,int taste,IReadOnlyList<FoodDecisionOffer> menu,string? businessType)
        {
            if(favourite==Cuisine.None || taste<ResidentTraits.Neutral || Of(product)!=favourite || FoodChoicePolicy.IsGrocery(businessType)) return 0;
            int dishes=0,own=0;
            for(int i=0;i<menu.Count;i++)
            {
                var cuisine=Of(menu[i].ProductId);
                if(cuisine!=Cuisine.None) dishes++;
                if(cuisine==favourite) own++;
            }
            return Math.Max(0,(own/(double)dishes-Unfocused)/(1-Unfocused));
        }
        public static double Trust(string product,IReadOnlyList<FoodDecisionOffer> menu,int qualityBand,string? businessType)
        {
            var cuisine=Of(product);
            if(cuisine==Cuisine.None || FoodChoicePolicy.IsGrocery(businessType)) return 1;
            int dishes=0,own=0,bar=0;
            for(int i=0;i<menu.Count;i++)
            {
                var other=Of(menu[i].ProductId);
                if(other!=Cuisine.Bakery && CoffeeRuns.Sells(menu[i].ProductId)) bar++;
                if(other!=Cuisine.None) dishes++;
                if(other==cuisine) own++;
            }
            if(bar>=CoffeeBar) {dishes+=CoffeeBar;if(cuisine==Cuisine.Bakery) own+=CoffeeBar;}
            return Math.Pow(own/(double)dishes,MixedKitchen*(.5+.25*qualityBand));
        }
        public static double Pace(IEnumerable<string> menu,string? businessType)
        {
            if(FoodChoicePolicy.IsGrocery(businessType)) return 1;
            int kitchens=0,seen=0;
            foreach(string product in menu)
            {
                int bit=1<<(int)Of(product);
                if(bit==1 || (seen&bit)!=0) continue;
                seen|=bit;kitchens++;
            }
            return 1/(1+ExtraKitchenTime*Math.Max(0,kitchens-1));
        }
        public static double Pull(double devotion) => 1+FanPull*devotion;
        public static double PriceRoom(double devotion) => 1+FanPriceRoom*devotion;
        public static double Breadth(Cuisine favourite,IReadOnlyList<FoodDecisionOffer> menu,MealKind meal,bool servesMeals,string? businessType)
        {
            if(FoodChoicePolicy.IsGrocery(businessType)) return 1;
            double dishes=0;
            for(int i=0;i<menu.Count;i++) dishes+=servesMeals ? FoodChoicePolicy.Filling(menu[i].ProductId,meal) : 1;
            return Math.Pow(TypicalMenu/Math.Max(TypicalMenu,dishes),favourite==Cuisine.None ? CasualDamping : MenuDamping);
        }
    }
}
