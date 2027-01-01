# Persistent City

An independent Big Ambitions mod that keeps a persistent city of residents, journeys and traffic, and connects them to the player's food businesses. It runs on its own; with Real Life Overhaul (RLO) installed it uses RLO's people and works together with it. Working name; not released. There will be one release, after the remaining work in the [roadmap](docs/roadmap.md).

## What it does

- Builds a population from the city's homes. Each resident has a stable ID, a home, a daily routine and saved journeys that continue while the player is elsewhere.
- Walks and drives residents on the game's navigation mesh and roads. Nearby residents get native bodies and cars; distant ones travel in the background on finite road sections.
- Runs food demand for the player's eligible food businesses. It takes them over at a native accounting boundary, and sales go through native checkout. Unsupported businesses stay native-owned.
- Overrules RLO where the two overlap (owned shops, crowds, traffic). See the [RLO contract](docs/rlo-contract.md).
- Shows a resident inspector and a business feedback panel (**Ctrl+F8**).

## RLO

RLO is optional. Without it a new city starts with 400 people of Persistent City's own (`Core/FoundingCitizens.cs`). A saved city always keeps its people, whether RLO is added, removed or changed later.

Persistent City reads RLO through RLO's `CityApi` contract 1 when the loaded release has it, on any release. Without it, a reflection fallback accepts only the reviewed releases 0.40.4, 0.41.1 and 0.45.0. Anything else counts as no usable RLO, and the city runs without its data. Details: [RLO contract](docs/rlo-contract.md).

## Build and test

Requires the .NET 10 SDK and Python 3.

```sh
python tools/build.py --game-managed "/path/to/Big Ambitions_Data/Managed"
python tools/test-focused.py
python tools/docs-links/check.py
```

The full suite is `dotnet test tests/PersistentCity.Tests.csproj`. The build references game assemblies in place; none enters the package. Output is `build/PersistentCity/`, including `Dependencies/0Harmony.dll`. Install it in `ModsLocal/PersistentCity`; RLO is optional. Use disposable test cities only; it is not cleared for ordinary saves.

Own state is saved as direct JSON in `persistentcity:state_v1` at schema 1 (`Persistence/SaveCodec.cs`). Unreadable data and any other schema are refused without being overwritten.

## Balance testing without the game

`tools/balance-harness` runs the mod's own population and food code from the console, with the settings in `config/persistent-city.json`. It compares many setting variants over several seeds and ranks them against targets.

```sh
cd tools/balance-harness
dotnet run -c Release -- run --city examples/synthetic-city.json --plan examples/price-plan.json --out /tmp/results.json
```

- **Plan file:** `Variants` lists settings to try by name. `Grid` tries every combination. Both accept config settings, plus `OwnPricePercent`, `RivalPricePercent`, `OwnCapacityPercent` and `NonFoodPricePercent`. `dotnet run -- settings` lists the settings that have an effect. Any other setting, and any value the mod would clamp, is refused.
- **Score:** the weighted distance outside each target band, relative to the band's edge. 0 meets every target and the lowest score is first.
- **Real city:** set `"Save"` to an exported city state instead of `"Synthetic"`. Owned shops, opening hours, prices and travel detours are read from it. `"RivalCapture"` points to a saved `RivalMenuDiagnostics` reading. `inspect --city city.json --out full.json` writes everything out for editing and names what was assumed.
- **Shops from another save:** with `"ReplaceShops": true` the listed shops stand in the saved city instead of its own, and listed shops and rivals set the opening hours of their places. `NormalPricesCents` adds default prices for products the harness does not know, so that the price limit applies to them.
- **Shops, leisure and visitors:** `examples/all-types-city.json` with `examples/all-types-plan.json` runs supermarkets, clothing, cinemas and the other customer types, with commuters and tourists per area. It uses `ShoppingRulesEnabled`, `SpendingRulesEnabled` and `VisitorAreasEnabled`, which are all on by default. `"Goods"` lists shops one by one. Offices are not simulated here; in the game their clients mind the fee.
- **Holidays:** `"Holidays": { "9": "blackfriday" }` in a plan makes day 9 of the city a holiday; the others are `valentines` and `independence`. Without it a run has none.
- **Trust check:** `compare --city city.json --later later-save.json` replays the days between two saves of one city and reports the difference in items sold and revenue per shop.

- **New city:** `"Fresh": true` next to `"Save"` takes only the buildings, stations and names from the save and starts a new city on day 1, as the game does. Food rivals come from the save's fast food and coffee shops.

### Which decisions pay

`explore` opens the same shop at every address, then tries the other choices at a few of them, and reports profit per day for the game's Hard, Normal and Easy presets. Hard is the reference.

```sh
dotnet run -c Release -- explore --city examples/fresh-city.json --plan examples/explore-plan.json --out /tmp/explore.json
```

- **Plan:** `Choices` lists price, registers, service, cleanliness, interior, ads, opening hours and hours at the register yourself. For shops without food, `Items` replaces the main goods, `Departments` adds other shop types to the same shop, `FreeExtras` lists goods given away and `Helpers` is the number of staff who walk around and help customers. The first is the sensible one. `"Careless": true` marks a mistake that should cost money. `ShopsPerType` sets how many of your shops of one type compete in the same run; raise it to see how much profit more shops leave each one. Rivals respond only after some days, so give `WarmupDays` about 14 to see that. `Addresses` is `vacant` (what a player can rent on day 1) or `all`. `ShopTypes`, `Districts`, `MinimumSquareMetres`, `MaximumSquareMetres` and `AddressLimit` narrow it down.
- **Local files:** `Save` is an exported city state and `Buildings` is `ba_buildings.json` from big-copilot. Neither belongs in this repository.
- **Warnings:** cheap, quiet addresses that win; busy, dear ones that lose; the poorest quarter still making a profit on Hard; rent that does not follow customers; choices that always win; mistakes that still pay.
- **Costs:** rent, goods prices and the limit on registers use the same rules as the mod. Deposit, wages, tax, ads and the first loan follow the game. The price of fitting out a shop is an estimate, and every further register adds 70% of it. Staff training, interior costs, deliveries, theft and time spent by the player are not counted.

Not simulated: traffic jams, rain, street-life stops, offices and food vehicles. A shop can set `ServicePercent`, `CleanlinessPercent`, `InteriorPercent` and `MarketingPercent` (the game's own scores, 0 to 100). `run` gives sales and wallets, not profit. Seed 0 is the saved city as it is; other seeds redraw tastes and choices.

## Status

Not released. Implemented work and its proof state, including what is verified by rig, are in the [roadmap](docs/roadmap.md). Pending in-game checks are in the [rig checklist](docs/rig-checklist.md).

## Links

- [AGENTS.md](AGENTS.md): rules for implementers and reviewers.
- [Decisions in force](docs/decisions/2026-11-10-city-direction.md) and the [price weight](docs/decisions/2026-11-08-price-weight.md) decision.
- Contracts: [RLO](docs/rlo-contract.md), [food product metadata API](docs/food-product-metadata-api.md). Reader corpus: [tests/ReaderCorpus](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/88b3a60c8107cef42b436fb50e94560f5e0dbf0e/tests/ReaderCorpus/README.md).
- Older records are in the tag [`docs-history-2026-11-10`](https://github.com/PeterHartwieg/big-ambitions-persistent-city/tree/docs-history-2026-11-10).
