using System;
using System.Collections.Generic;
using System.Globalization;

namespace PersistentCity.Core
{
    public sealed class FoundingCitizens
    {
        public const int Count = 400;
        public const string Source = "own";
        private const int Personas = 8;

        private static readonly string[] Women = ("Ada Alma Amara Amelia Anika Anna Aria Ava Beatrice Bianca Camila Carmen Cecilia Celeste Chloe Clara Daphne Delia Diana "
            + "Edith Elena Eliza Emma Esther Eva Farah Fiona Flora Freya Gemma Gloria Grace Greta Hannah Hazel Helen Imani Ingrid "
            + "Irene Iris Isabel Ivy Jade Jasmine Joan Josephine Julia June Keiko Lara Laura Leila Lena Lillian Lucia Lydia Maya Mabel "
            + "Margot Maria Marisol Mei Mina Miriam Nadia Naomi Nina Nora Olive Paloma Pearl Petra Phoebe Priya Rosa Ruth Sadie Selma "
            + "Sofia Sylvia Talia Tamara Uma Vera Violet Yara Yasmin Zara").Split(' ');
        private static readonly string[] Men = ("Aaron Abel Adrian Ahmed Albert Alec Amir Andre Anton Arthur Asher Benito Bruno Caleb Calvin Cedric Clement Conrad Cyrus "
            + "Damon Daniel Darius David Desmond Diego Dominic Edgar Edwin Elias Emil Enzo Ethan Felix Finn Francis Frank Gabriel "
            + "George Gideon Gilbert Hassan Harvey Hector Henry Hiro Hugo Ian Idris Isaac Ivan Jamal Jasper Joel Jonah Jorge Julian "
            + "Karim Kenji Kofi Laurence Leon Leroy Louis Lucas Malcolm Marcus Mateo Milo Nathan Nikolai Noah Oscar Otis Owen Pablo "
            + "Percy Quentin Rafael Ravi Reuben Roland Roman Rufus Samuel Silas Simon Stefan Tariq Theodore Tobias Victor Walter "
            + "Wesley Xavier Yusuf Zachary").Split(' ');
        private static readonly string[] Families = ("Abbott Acosta Adler Alvarez Archer Ashby Baker Barnes Barros Becker Bennett Bishop Blake Bloom Boyd Brandt Briggs Burke "
            + "Cabrera Calloway Carver Castillo Chan Chen Chowdhury Clarke Cole Cooper Costa Crane Cruz Dalton Danso Daly Delgado "
            + "Desai Diaz Dixon Doyle Drake Duarte Dunn Eaton Ellis Engel Espinoza Farrell Fields Finch Fischer Fleming Flores Foster "
            + "Fowler Frost Fuentes Gallo Garner Gibbs Glover Gomez Grant Greene Griffin Gupta Hale Hansen Harper Hart Hayes Herrera "
            + "Hoffman Holt Horvath Huang Hughes Hunt Ibrahim Ingram Jacobs James Jensen Joshi Kane Kaplan Keller Khan Kim Kowalski "
            + "Lambert Larsen Lawson Lee Levine Lin Lopez Lowe Maddox Malik Marino Marsh Mason Medina Mendez Mercer Meyer Miles Molina "
            + "Monroe Morales Moreau Moss Murray Nakamura Nash Navarro Neal Nguyen Novak Oduya Okafor Olsen Ortega Osborne Owens "
            + "Palmer Park Patel Pearce Perez Petrov Pierce Porter Pratt Quinn Ramos Reed Reyes Rhodes Rivera Romano Rossi Rowe Russo "
            + "Salazar Santos Schmidt Shah Sharp Silva Singh Sloan Soto Stein Stone Suzuki Tanaka Tate Thorne Torres Tran Underwood "
            + "Vance Vargas Vega Volkov Walsh Ward Watts Weber Weiss West Whitman Wilder Wong Wood Yamada York Young Zimmer").Split(' ');

        private FoundingCitizens(int seed, IReadOnlyList<CitizenIdentity> identities) { Seed = seed; Identities = identities; }

        public int Seed { get; }
        public string PopulationKey => Source + ":v1:" + Seed.ToString(CultureInfo.InvariantCulture);
        public IReadOnlyList<CitizenIdentity> Identities { get; }

        public static FoundingCitizens For(string city)
        {
            if (string.IsNullOrEmpty(city)) throw new ArgumentException("A city needs a name to draw its people from.", nameof(city));
            int seed = (int)(StableRandom.Hash(city, ":founding-citizens:v1", 0) & 0x7fffffff);
            var people = new List<CitizenIdentity>(Count);
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < Count; i++)
            {
                string id = "p" + i.ToString(CultureInfo.InvariantCulture);
                var persona = (Persona)(i % Personas);
                bool female = Draw(id, ":sex", seed, 2) == 0;
                var given = female ? Women : Men;
                string name;
                int attempt = 0;
                do name = given[Draw(id, ":given:" + attempt.ToString(CultureInfo.InvariantCulture), seed, given.Length)] + " "
                    + Families[Draw(id, ":family:" + attempt.ToString(CultureInfo.InvariantCulture), seed, Families.Length)];
                while (!names.Add(name) && ++attempt < 1000);
                people.Add(new CitizenIdentity { Id = id, Name = name, Age = Age(persona, id, seed), Female = female, Persona = persona,
                    AppearanceSeed = 1 + Draw(id, ":look", seed, 999999) });
            }
            return new FoundingCitizens(seed, people.AsReadOnly());
        }

        private static int Age(Persona persona, string id, int seed)
        {
            var (youngest, oldest) = persona switch
            {
                Persona.Student => (18, 25), Persona.Parent => (27, 50), Persona.Retiree => (65, 82), _ => (20, 64),
            };
            return youngest + Draw(id, ":age", seed, oldest - youngest + 1);
        }

        private static int Draw(string id, string purpose, int seed, int count) => (int)(StableRandom.Hash(id, purpose, seed) % (uint)count);
    }
}
