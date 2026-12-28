namespace Hcr2Server.Game;

// the game only offers cups that are in rotation, the rest shows up once you're legendary
public sealed record Cup(string Id, float UnlockRank, bool InRotation, string[] Levels);

public static class Cups
{
    // 1st to 4th place, 0.18 = 180 points
    private static readonly float[] CupPoints = [0.18f, 0.09f, 0f, -0.045f];
    private static readonly float[] BossPoints = [0.25f, 0f];

    public static Cup? Find(string id) => All.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static IEnumerable<Cup> UnlockedAt(float rank) => All.Where(c => c.InRotation && c.UnlockRank <= rank + 0.001f);

    public static float[] SeasonPoints(bool boss) => boss ? BossPoints : CupPoints;

    // below rank 10 the game gives extra points so new players climb faster
    public static float[] RankPoints(float rank, bool boss)
    {
        if (boss) return BossPoints;
        if (rank >= 10f) return CupPoints;
        var boost = 0.05f * (10f - rank);
        return [CupPoints[0] + boost, CupPoints[1] + boost / 2, boost / 4, 0f];
    }

    // taken from wc_league.json, gamedata.json and the level files
    public static readonly Cup[] All =
    [
        new("hill_climb_cup", 0f, true, ["rookie_cup_01_01", "rookie_cup_02_01"]),
        new("big_air_cup", 1f, true, ["big_air_cup_01_01", "big_air_cup_02_01", "big_air_cup_03_01"]),
        new("dark_roads", 2.5f, true, ["dark_roads_cup_01_02", "dark_roads_cup_02_02", "dark_roads_cup_03_04"]),
        new("downhill_trials_cup", 3f, true, ["downhill_trials_cup_01", "downhill_trials_cup_02", "downhill_trials_cup_03"]),
        new("rookie_forest_cup", 4f, true, ["rookie_forest_01", "rookie_forest_02", "rookie_forest_03"]),
        new("xmas_cup", 5f, true, ["xmas_cup_1", "xmas_cup_2", "xmas_cup_3"]),
        new("desert_cup", 7f, true, ["route66_cup_slow_01_001", "route66_cup_slow_02", "route66_cup_slow_03_001"]),
        new("challenger_cup", 8f, true, ["rookie_cup_03_01", "rookie_cup_04_01", "rookie_cup_05_02"]),
        new("beach_cup_1", 9f, true, ["beach_cup_1_01", "beach_cup_1_02", "beach_cup_1_03"]),
        new("countryside_cup", 11f, true, ["countryside_cup_01_03", "countryside_cup_02_03", "countryside_cup_03_03"]),
        new("factory_cup", 12.5f, true, ["workshop_factory_cup_03", "workshop_factory_cup_01", "workshop_factory_cup_02"]),
        new("sunday_champ", 15f, true, ["countryside01_10", "countryside02_8", "countryside03_9", "mountain01_2"]),
        new("marshland_cup", 16.5f, true, ["marshland_cup_01", "marshland_cup_02", "marshland_cup_03"]),
        new("spring_city", 18f, true, ["city_highway01_3", "city_highway02_1", "city_highway03_1", "city_highway04_1"]),
        new("winter_cup_easy", 19f, true, ["winter_cup_easy_1", "winter_cup_easy_2", "winter_cup_easy_3"]),
        new("dirty_rally", 21f, true, ["forest01_10", "forest02_5", "countryside04_9", "countryside05_10"]),
        new("underwater_cup_1", 22f, true, ["underwater_cup_1", "underwater_cup_2", "underwater_cup_3"]),
        new("workshop_cup", 22.5f, true, ["workshop_cup_01", "workshop_cup_02", "workshop_cup_03"]),
        new("long_mine_cup", 24f, true, ["long_mine_01"]),
        new("green_cup", 25f, true, ["forest03_3", "forest04_3", "forest05_3"]),
        new("interstate_cup", 26f, true, ["route66_cup_fast_01_001", "route66_cup_fast_02", "route66_cup_fast_03"]),
        new("mountain_cup", 27.5f, true, ["mountain_cup_01", "mountain_cup_02", "mountain_cup_03"]),
        new("desert_caves_cup", 28.5f, true, ["desert_caves_01", "desert_caves_02", "desert_caves_03"]),
        new("capital_cup", 29f, true, ["city_capital_01", "city_capital_02", "city_capital_03"]),
        new("uphill_cup", 31f, true, ["uphill01_1", "uphill02_1"]),
        new("easy_mine_cup", 32f, true, ["easy_mine_01", "easy_mine_02", "easy_mine_03"]),
        new("beach_cup_2", 34f, true, ["beach_cup_2_01", "beach_cup_2_02", "beach_cup_2_03"]),
        new("bog_cup", 35f, true, ["bog_cup_01", "bog_cup_02", "bog_cup_03"]),
        new("boards_easy_cup", 36f, true, ["boards_easy_01", "boards_easy_02", "boards_easy_03"]),
        new("epic_hills", 38f, true, ["mountain04_1", "mountain05_2", "mountain06_1"]),
        new("formula_city", 39f, true, ["formula_city_01", "formula_city_02", "formula_city_03"]),
        new("dark_forest_02", 40.5f, true, ["dark_forest_cup_01", "dark_forest_cup_02", "dark_forest_cup_03"]),
        new("long_winter_cup", 41f, true, ["long_winter_01"]),
        new("stormrider_cup", 42f, true, ["stormriders_cup_01", "stormriders_cup_02", "stormriders_cup_03"]),
        new("underwater_long_cup", 44f, true, ["underwater_long_cup_1"]),
        new("mine_cup_2", 46f, true, ["mine_01_2", "mine_02_2", "mine_03_2"]),
        new("tunnels_cup_2", 47f, true, ["tunnels_cup_01_2", "tunnels_cup_02_2", "tunnels_cup_03_2"]),
        new("glacier_cup", 48f, true, ["glacier_cup_2_01", "glacier_cup_2_02"]),
        new("city_long_cup", 48.5f, true, ["city_long_cup"]),
        new("long_glacier_cup", 49.5f, true, ["long_glacier_01"]),
        new("downhill_cup_2", 50f, false, ["downhill_cup_2_01", "downhill_cup_2_02", "downhill_cup_2_03"]),
        new("downhill_cup", 50f, false, ["downhill_cup_01", "downhill_cup_02", "downhill_cup_03"]),
        new("boggy_road", 50f, false, ["backwater_road_01", "backwater_road_02", "backwater_road_03"]),
        new("allicator_cup", 50f, false, ["backwaterbog_alligator_cup_03", "backwaterbog_alligator_cup_01", "backwaterbog_alligator_cup_04"]),
        new("rocky_cup", 50f, false, ["Rocky_Road_01", "Rocky_Road_02", "Rocky_Road_03"]),
        new("city_water_cup", 50f, false, ["City_Water_02", "City_Water_01", "City_Water_03"]),
        new("mountain_bridges", 50f, false, ["mountain_bridges_01_1", "mountain_bridges_02_1", "mountain_bridges_03_1"]),
        new("desert_to_city", 50f, false, ["desert_to_city_1", "desert_to_city_2", "desert_to_city_3"]),
        new("hallo_cup_1", 50f, false, ["hallo_cup_01", "hallo_cup_02", "hallo_cup_03"]),
        new("hallo_cup_2", 50f, false, ["hallo_cup_2_01", "hallo_cup_2_02", "hallo_cup_2_03"]),
        new("forest_cup_logs", 50f, false, ["forest_cup_logs_1_01", "forest_cup_logs_1_02", "forest_cup_logs_1_03"]),
        new("beach_cup_3", 50f, false, ["beach_cup_3_01", "beach_cup_3_02", "beach_cup_3_03"]),
        new("long_desert_cup", 50f, false, ["long_desert_01"]),
        new("formula_city_2", 50f, false, ["formula_city_2_01", "formula_city_2_02", "formula_city_2_03"]),
        new("long_beach", 50f, false, ["long_beach"]),
        new("kraken_cup", 50f, false, ["underwater_kraken_cup_1", "underwater_kraken_cup_2", "underwater_kraken_cup_3"]),
        new("amusement_park_cup", 50f, false, ["amusementpark_cup_01", "amusementpark_cup_02", "amusementpark_cup_03"]),
        new("amusement_park_cup_2", 50f, false, ["amusementpark_cup_11", "amusementpark_cup_12", "amusementpark_cup_13"]),
        new("dark_forest_01", 50f, false, ["gloomvale_cup_01", "gloomvale_cup_02", "gloomvale_cup_03", "gloomvale_cup_04"]),
    ];
}
