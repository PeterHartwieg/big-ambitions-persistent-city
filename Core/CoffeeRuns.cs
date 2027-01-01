using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class CoffeeRuns
    {
        public const double MakeOwnCoffee=.05, TravelCare=2;
        public const int ShortestWalkMinutes=25, WalkStepMinutes=10;
        internal const double OtherMenuShare=.15;
        private const double OtherMenu=OtherMenuShare;
        private static readonly HashSet<string> HotDrinks=new HashSet<string>(StringComparer.Ordinal) { "ba:itemname_cupofcoffee","ba:itemname_cupoftea" };
        private static readonly HashSet<string> Pastries=new HashSet<string>(StringComparer.Ordinal) { FoodProducts.Croissant,"ba:itemname_cupcake","ba:itemname_donut" };
        private const string IceCream="ba:itemname_icecream";

        public static bool Is(MealKind kind) => kind==MealKind.Coffee || kind==MealKind.Break;
        public static bool Sells(string product) => HotDrinks.Contains(product) || Pastries.Contains(product) || product==IceCream;
        public static bool GoWell(string main,string extra) => HotDrinks.Contains(main) && Pastries.Contains(extra) || Pastries.Contains(main) && HotDrinks.Contains(extra);

        private static double Draw(int seed,string domain,string person,int day)
            => StableRandom.Hash(person,domain,day,"",seed)/4294967296.0;
        private static double Percent(CitizenState person,MealKind kind)
            => !person.IsVisitor ? kind==MealKind.Coffee ? 18 : 11 : CitySpending.Tourist(person) ? kind==MealKind.Coffee ? 24 : 18 : kind==MealKind.Coffee ? 30 : 16;
        public static bool Wants(CitizenState person,int seed,int day,MealKind kind,double times=1)
        {
            double habit=2.0*StableRandom.Hash(person.Identity.Id,":coffee-habit",seed)/4294967296.0;
            return Draw(seed,kind==MealKind.Coffee ? ":coffee-morning:" : ":coffee-break:",person.Identity.Id,day)*100<times*habit*Percent(person,kind);
        }
        public static bool WantsSweet(int seed,string person,int day,MealKind kind)
            => Draw(seed,kind==MealKind.Coffee ? ":sweet-morning:" : ":sweet-break:",person,day)<(kind==MealKind.Coffee ? .05 : .35);
        public static double Fit(string product,bool sweet)
            => sweet ? Pastries.Contains(product) || product==IceCream ? 1 : HotDrinks.Contains(product) ? .1 : 0
                : HotDrinks.Contains(product) ? 1 : Pastries.Contains(product) ? .05 : 0;
        public static double Focus(IReadOnlyList<FoodDecisionOffer> menu)
        {
            double own=0,all=0;
            for(int i=0;i<menu.Count;i++)
            {
                double size=Sells(menu[i].ProductId) ? 1 : FoodChoicePolicy.Filling(menu[i].ProductId,MealKind.Lunch);
                all+=size;if(Sells(menu[i].ProductId)) own+=size;
            }
            double share=all>0 ? own/all : 0;
            return OtherMenu+(1-OtherMenu)*share*share;
        }
    }
}
