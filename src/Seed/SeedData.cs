// Name and address pools for the synthetic demo data. Every value is invented: addresses are fictional,
// e-mail uses the reserved example.test domain and phone numbers use the 555-01xx fictional range.
using System;

namespace PropertyInsurance.Seed
{
    public sealed class Place
    {
        public string City;
        public string State;
        public int PostalBase;
        public Place(string city, string state, int postalBase) { City = city; State = state; PostalBase = postalBase; }
    }

    public static class SeedData
    {
        public static readonly string[] FirstNames = new string[]
        {
            "Alma", "Boris", "Carmen", "Dmitri", "Elena", "Felix", "Greta", "Hugo", "Iris", "Jonas",
            "Kira", "Leon", "Mira", "Nolan", "Opal", "Pavel", "Quinn", "Rosa", "Silas", "Talia",
            "Ulrich", "Vera", "Wes", "Xena", "Yusuf", "Zora", "Arlo", "Bianca", "Cyrus", "Delia"
        };

        public static readonly string[] LastNames = new string[]
        {
            "Ashford", "Bellamy", "Calloway", "Dunmore", "Eastwick", "Fairbanks", "Garrity", "Hollis", "Ingram", "Jessop",
            "Kingsley", "Lockhart", "Marlowe", "Nettleton", "Oakes", "Pemberton", "Quillfeather", "Radcliffe", "Stanhope", "Thornbury",
            "Underhill", "Vandermeer", "Whitlock", "Yarrow", "Zeller", "Abernathy", "Brightwater", "Cobbett", "Draycott", "Elmsworth",
            "Fenwick", "Galloway", "Hargreave", "Ironside", "Jarrow", "Kestrel", "Linwood", "Moorcroft", "Northcott", "Ormerod"
        };

        // Louisiana ("LA") is deliberately absent: the seeded moratorium covers it, so one customer there demonstrates a blocked quote.
        public static readonly Place[] Places = new Place[]
        {
            new Place("Riverton", "OH", 44100), new Place("Lakemont", "MI", 48200), new Place("Pinecrest", "GA", 30300),
            new Place("Harlow Falls", "NY", 12200), new Place("Copperfield", "AZ", 85000), new Place("Stonebridge", "PA", 15200),
            new Place("Mapleton", "WI", 53100), new Place("Eastvale", "NC", 27500), new Place("Brookhaven", "TX", 75000),
            new Place("Cedar Glen", "CO", 80100), new Place("Fairmont Bay", "WA", 98000), new Place("Oakridge", "IL", 60100)
        };

        public static readonly string[] StreetNames = new string[]
        {
            "Maple Ave", "Cedar Ln", "Birch Ct", "Willow Way", "Elm St", "Orchard Rd", "Sunset Blvd", "Harbor Dr",
            "Meadow Pl", "Ridge Rd", "Chestnut St", "Juniper Ln", "Aspen Ct", "Laurel Ave", "Hawthorn Way"
        };

        public static readonly string[] Construction = new string[] { "Frame", "Frame", "Masonry", "Masonry", "Superior" };
        public static readonly string[] Roof = new string[] { "Asphalt", "Asphalt", "Asphalt", "Metal", "Tile", "Slate" };
        public static readonly string[] FloodZones = new string[] { "X", "X", "X", "X", "X", "B", "A", "AE", "V" };
        public static readonly string[] Products = new string[] { "HO3", "HO3", "HO3", "HO6", "DP3" };
        public static readonly decimal[] Deductibles = new decimal[] { 500m, 1000m, 1000m, 2500m, 5000m };
        public static readonly int[] InstallmentChoices = new int[] { 1, 1, 2, 4, 12 };
        public static readonly string[] PayMethods = new string[] { "Check", "ACH", "ACH", "Card", "Cash" };

        public static readonly string[] LossTypes = new string[] { "Water", "Water", "Wind", "Hail", "Fire", "Theft", "Liability", "Other" };

        public static string LossDescription(string lossType, Random rnd)
        {
            switch (lossType)
            {
                case "Water": return "Burst supply line under the kitchen sink damaged flooring and cabinets (synthetic, " + rnd.Next(100, 999) + ").";
                case "Wind": return "High winds removed shingles and damaged a fence section (synthetic, " + rnd.Next(100, 999) + ").";
                case "Hail": return "Hail stones dented gutters and cracked roof tiles (synthetic, " + rnd.Next(100, 999) + ").";
                case "Fire": return "Small kitchen fire; smoke damage to adjoining rooms (synthetic, " + rnd.Next(100, 999) + ").";
                case "Theft": return "Reported forced entry through a rear door; electronics missing (synthetic, " + rnd.Next(100, 999) + ").";
                case "Liability": return "Visitor slipped on an icy step and reported an injury (synthetic, " + rnd.Next(100, 999) + ").";
                default: return "Fallen tree limb damaged an outbuilding (synthetic, " + rnd.Next(100, 999) + ").";
            }
        }

        public static readonly string[] Parties = new string[]
        {
            "Harbor Mutual (synthetic)", "Northgate Casualty (synthetic)", "Lantern Surety (synthetic)", "Fieldstone Indemnity (synthetic)"
        };

        public static string[] LookupCategories = new string[] { "LossType", "Product", "PayMethod", "Construction" };
    }
}
