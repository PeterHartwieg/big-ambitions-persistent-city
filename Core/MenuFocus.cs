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

        internal readonly struct ShopMenuSummary
        {
            public readonly bool IsGrocery;
            public readonly bool ServesMeals;
            public readonly int Dishes;
            public readonly int Bar;
            public readonly int American;
            public readonly int Italian;
            public readonly int Kebab;
            public readonly int Salad;
            public readonly int Bakery;
            public readonly double BreadthCount;
            public readonly double CoffeeFocus;

            public ShopMenuSummary(IReadOnlyList<FoodDecisionOffer> menu, MealKind meal, string? businessType)
            {
                IsGrocery = FoodChoicePolicy.IsGrocery(businessType);
                int dishes = 0, bar = 0, american = 0, italian = 0, kebab = 0, salad = 0, bakery = 0;
                bool servesMeals = false;
                double coffeeOwn = 0, coffeeAll = 0;
                for (int i = 0; i < menu.Count; i++)
                {
                    string product = menu[i].ProductId;
                    var cuisine = Of(product);
                    bool coffeeItem = CoffeeRuns.Sells(product);
                    if (cuisine != Cuisine.Bakery && coffeeItem) bar++;
                    if (cuisine != Cuisine.None)
                    {
                        dishes++;
                        switch (cuisine)
                        {
                            case Cuisine.American: american++; break;
                            case Cuisine.Italian: italian++; break;
                            case Cuisine.Kebab: kebab++; break;
                            case Cuisine.Salad: salad++; break;
                            case Cuisine.Bakery: bakery++; break;
                        }
                    }
                    if (!servesMeals && FoodChoicePolicy.Filling(product, meal) == 1) servesMeals = true;
                    double coffeeSize = coffeeItem ? 1 : FoodChoicePolicy.Filling(product, MealKind.Lunch);
                    coffeeAll += coffeeSize;
                    if (coffeeItem) coffeeOwn += coffeeSize;
                }
                Dishes = dishes; Bar = bar;
                American = american; Italian = italian; Kebab = kebab; Salad = salad; Bakery = bakery;
                ServesMeals = servesMeals;
                double breadthCount = 0;
                if (!IsGrocery)
                {
                    if (servesMeals)
                        for (int i = 0; i < menu.Count; i++) breadthCount += FoodChoicePolicy.Filling(menu[i].ProductId, meal);
                    else breadthCount = menu.Count;
                }
                BreadthCount = breadthCount;
                double share = coffeeAll > 0 ? coffeeOwn / coffeeAll : 0;
                CoffeeFocus = CoffeeRuns.OtherMenuShare + (1 - CoffeeRuns.OtherMenuShare) * share * share;
            }

            public int Count(Cuisine cuisine) => cuisine switch
            {
                Cuisine.American => American,
                Cuisine.Italian => Italian,
                Cuisine.Kebab => Kebab,
                Cuisine.Salad => Salad,
                Cuisine.Bakery => Bakery,
                _ => 0,
            };

            public double Devotion(Cuisine favourite, string product, int taste)
            {
                if (favourite == Cuisine.None || taste < ResidentTraits.Neutral || Of(product) != favourite || IsGrocery) return 0;
                return Math.Max(0, (Count(favourite) / (double)Dishes - Unfocused) / (1 - Unfocused));
            }

            public double Trust(string product, int qualityBand)
            {
                var cuisine = Of(product);
                if (cuisine == Cuisine.None || IsGrocery) return 1;
                int dishes = Dishes, own = Count(cuisine);
                if (Bar >= CoffeeBar) { dishes += CoffeeBar; if (cuisine == Cuisine.Bakery) own += CoffeeBar; }
                return Math.Pow(own / (double)dishes, MixedKitchen * (.5 + .25 * qualityBand));
            }

            public double Breadth(Cuisine favourite)
                => IsGrocery ? 1 : Math.Pow(TypicalMenu / Math.Max(TypicalMenu, BreadthCount), favourite == Cuisine.None ? CasualDamping : MenuDamping);
        }
    }
}
