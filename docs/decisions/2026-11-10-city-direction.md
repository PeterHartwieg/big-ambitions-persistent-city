# Decisions in force

This is the one register of owner decisions that still bind Persistent City. Each entry carries its date. Binding agent rules are in [AGENTS.md](../../AGENTS.md); the food price weight is in [its own record](2026-11-08-price-weight.md); optional stops are in [stationary citizens](../stationary-citizens.md); the RLO contract is in [rlo-contract](../rlo-contract.md). The source records were removed on 13 November 2026 and are readable at [a3a6c8d](https://github.com/PeterHartwieg/big-ambitions-persistent-city/tree/a3a6c8db8686f4382ac3cf941010e0b614e48805/docs/decisions). Deleting a record does not revive an approach it rejected.

No entry here is locked. During development anyone may propose a better option, and existing code can be changed or deleted by anyone for a good reason (Peter, 29 December 2026).

## City direction

Peter answered these on 10 November 2026 after the [9 November review](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/a3a6c8db8686f4382ac3cf941010e0b614e48805/docs/reviews/2026-11-09-city-review.md). They replace "food-first products" and "later: households" from 30 October to 2 November.

1. **Everyone on the street is a named person** who can be inspected and lives and works somewhere. The population grows by housing renters in homes the player cannot rent.
2. **Through-traffic cars are the one exception.** They cross the city with no driver identity, wallet or destination.
3. **Daily life in the first release:** work follows the workplace's hours, evenings and weekends differ, days off differ between people, and people who share a home sometimes go out together. Households share outings and nothing else; domestic simulation stays out.
4. **Residents buy at every kind of player business**, with no per-store individualization and a neutral fallback for modded stores.
5. **Non-food buying has two causes:** recurring needs and impulse buys.
6. **Wallets stay individual.** On a shared outing each person pays for themselves.
7. **City work goes first.**
8. **The hands-on session stays last**, before the single release. Feature work does not pause for it.
9. **Visitors are the first balance lever:** more visitors, or visitor groups that lean toward a shop type. A group changes who comes, never what a shop is paid.

The technical plan that followed (one purchase contract with a spending ceiling checked first, saved day plans, one checkout) was the coordinator's proposal, not an owner decision. It can change without Peter.

### Open: revenue scale

The game tunes rent, wages and prices to its own customer volume, and the resident volume may fall short. Decision 9 is the first answer. If visitors do not close the gap, the choices are lower player revenue, one visit counting as more than one customer, or higher spending per visit. Peter decides that with measured numbers.

## Scope and product, 30 October to 6 November 2026

- **Vision** (30 October): a living city that also drives the business, played as a deep optimization game.
- **Choice is probabilistic** and seeded per save, so a reload replays the same day. Distance raises the chance for nearby shops and never rules out distant ones.
- **Traits are shown in words.** City-wide statistics are sold as paid research through the marketing agencies.
- **Memory** follows the loyalty or curiosity trait and stays bounded, about four shops per person. Since 29 December 2026 a visit counts by the service people got: good service makes them think of the shop more, poor service less, most for people who care about quality.
- **Marketing** is awareness plus targeting; awareness makes a visit possible and traits decide.
- **Rivals** are real alternatives and read-only, with a modeled outflow. Nothing native is written to them.
- **One release, at the end** (30 October). The hands-on session comes last.
- **Research products** (6 November): neighbourhood snapshot (500 m) $500, customer profile (500 m) $2,000, city profile $6,000. Billed with that night's marketing bill; the report arrives the next morning only if the bill is paid; an unpaid bill declines the order with nothing charged. At most one pending order per owned food business and eight per city; the last 16 reports are kept.
- **Street Food vehicles** (6 November): at a vehicle Persistent City owns, crew-run openings get residents instead of Street Food's customers. Openings the player works personally, city events and catering stay with Street Food. Street Food reputation and health grades do not affect residents. Drinks count as food unless config marks them as drinks.
- **Movement** (6 November): blocking a person delays them by at most one game minute per journey. A visible person far behind hurries for up to ten seconds, then fades out at a safe corner or doorway. Nobody jumps on screen.

## Ownership and authority, October 2026

- On 24 October automatic ownership of eligible player food businesses replaced opt-in enrolment. Ownership transfers only at native accounting boundaries. Unsupported businesses stay native-owned. Rival finances are never written.
- None of this authorizes RLO source changes, deployment to an ordinary save, or publication.

## RLO overlap, 12 November 2026

Peter decided that Persistent City stays independent of RLO, stays compatible with RLO 1.0, and overrules RLO where the two overlap ([#239](https://github.com/PeterHartwieg/big-ambitions-persistent-city/pull/239)).

- RLO's Living population switch on or off, and RLO's customer-calculator replacements, no longer refuse the owned checkout.
- A Living population switch that reads Unknown at load refuses the checkout. Unknown during play defers new acquisitions.
- Foreign Harmony patches on the economy hooks still refuse.
- While Persistent City cars hold the ordinary car groups, RLO's accident switches are held off and the player's stored value is restored at release.
- This is runtime coordination. It authorizes no RLO source edit and no new RLO API. Details are in the [RLO contract](../rlo-contract.md).

## Money, 28 October 2026

- Resident payments match native price precision exactly. Native prices are never changed or rounded. Amounts use a fixed unit that holds every supported native price and every cent; the unit is defined in `Core/FoodMoney.cs`.
- Peter accepted a cap of about $343.6 million per amount; checked arithmetic fails loudly above it.
- The game's own float running totals drift by native accumulation. That drift is the game's and is reported apart from the exact order and resident sums.
- Accepted limit: a receipt confirmed late adds to its checkout day's history row, which other sales may have filled meanwhile. Overflow there needs about $343.6 million in one shop-day. It is not guarded, and it is not a fix task.

## Performance and RLO checks, 28 October 2026

- Performance work must keep outputs, save validation and save bytes unchanged.
- The food decision cache stays; checkout always reads live offers and prices.
- RLO checks stay synchronous and single-pass, with no sliced or delayed refusal.

## Food choice, 8 November 2026

- **Meals:** one main dish plus up to three affordable extras from the same shop in the same visit. Extras are mostly cheaper items; a second similarly priced dish is rare. Extras add no appetite, journey or service slot, and nothing is inferred from product names. The band edges are policy: an extra costs at most 75% of the main to count as cheaper, 75% to 125% is the rare band, and above 125% is never an extra. Smoothing that step would be a new owner decision. Rates are in `Core/FoodMealExtras.cs`.
- **Price anchor:** a fixed $12.50 typical-meal reference gives a monopoly a demand penalty for raising its whole menu. The earlier $5 anchor came from a detached fixture and had no grounding in native meal prices; it was rejected. Hard wallet affordability stays. On 29 December 2026 Peter asked that a price of five times normal earns under 1% of normal revenue: each resident has their own limit for each dish. The same day Peter set the direction: customers differ as in real life, copying the base game is not the goal, and even three times the normal price leaves barely any customers for most items.
  - Price counts against the item's own normal price. The $12.50 reference remains only for items without one.
  - People compare a shop's price level with the other shops they consider. Being dearer than those costs extra customers, being cheaper brings no extra bonus. Without another shop in reach there is no such comparison. Peter, 29 December 2026: "if theres no competition but people crave a specific food, then pricing should have less of an effect (up to a point)".
  - Raising a price costs customers even when it stays far below the normal price. Until 29 December 2026 a price below about 40% of normal gained nothing more, so shops with real Manhattan prices could charge 50% more and keep nearly all customers.
  - Each item has a price elasticity: highest for fast food and groceries, lowest for luxury, for high and low prices alike.
  - Richer residents mind price least and poorer ones most. Price sensitivity, taste and the day's mood also move the limit.
  - A craving makes price matter less, and more so when no competitor sells the item.
  - A visitor without a home meal can eat something they brought instead of buying, half as readily as a resident eats at home.
  - Numbers are in `Core/FoodChoicePolicy.cs`. The weight and the acceptance criterion are in the [price weight record](2026-11-08-price-weight.md).
- **Healthy eating, 29 December 2026:** Peter: "some are more conscious on their food".
  - Known items are marked healthy (salad, fruit, vegetables, fresh food) or unhealthy (fast food, sweets, soda, alcohol). Any other item is neutral.
  - The more health-conscious a person is, the more they prefer healthy items as a main dish and as extras. People who enjoy hearty food lean the other way.
  - With only fast food nearby, health-conscious people eat at home more often. It is a preference, not a ban: a craving can still win.
  - `FoodChoiceHealthWeight` sets the strength for main dishes; 0 turns that part off.
- **Light items, 29 December 2026:** drinks, snacks and fries rarely replace a meal at a shop that also sells real food. They still sell as extras.
  - Coffee, tea, fruit, donuts and cupcakes count as a full breakfast.
  - A shop that sells only light items is unaffected, so fruit stalls and coffee stands keep their customers.
  - When a dish is sold out, people pick another meal before a light item. Items from other mods count as meals.
- **Drinks and desserts by kind of shop, 29 December 2026:** Peter: "If people just want a soda, they would prefer supermarkets over restaurants."
  - For about one lunch or dinner in 25, a person wants only a drink or dessert. They prefer supermarkets, fruit and vegetable stores and liquor stores, and rarely go to a restaurant for it.
  - Drink and dessert prices matter less as an extra with a restaurant meal, and more at those stores.
- **Menus, 29 December 2026:** Peter: "we shouldnt have limits". Asked whether a pizza shop that also sells sushi should lose Italian food lovers, Peter agreed to the rules below.
  - The code accepts up to 64 products per shop, a bound for save size only. `FoodMenuMaximumOffersPerShop` sets how many are used; Peter approved raising it from 4 to 64.
  - About 70% of people have a favourite kind of food: burgers and hot dogs, pizza, kebab, salad or bakery. They prefer shops where most main dishes are of that kind and accept a somewhat higher price there. The more other dishes a shop sells, the weaker this gets.
  - Drinks, sides, desserts and dishes from other mods do not weaken a focused menu.
  - A longer menu attracts more people, but beyond about four dishes every further one adds less. People without a favourite value a long menu most.
  - A dish is trusted less where most other dishes are of another kind, most of all by people who care about quality. A shop with two or more of coffee, tea, cakes and ice cream counts as a coffee shop here, so its pizza is trusted less too.
  - Every further kind of food slows service by about 15% of the time per customer, so a busy shop with a broad menu needs more staff. Both strengths are judgement: chains that cut their menus [got better food ratings](https://www.restaurantbusinessonline.com/food/payoffs-menu-simplification), but no measured service times were found.
  - The aim is that both ways can work: a broader menu may earn more, selling everything should not beat one well-chosen kind of food.
  - Supermarkets, fruit and vegetable stores and liquor stores keep the full benefit of a wide range.
- **Tourist shopping, 29 December 2026:** how often tourists buy follows real visits per tourist and day, not a target share of customers. About 65% of the [12.3 million Broadway tickets in 2022-23](https://nyc.streetsblog.org/wp-content/uploads/sites/9/2024/07/Broadway-NY-Demographic-2022-2023.pdf) went to tourists, roughly 5% of tourists on a given day. Books and jewelry are estimates. Tourist shares stay high because the city has more tourists than residents.
- **Shopping rates, 29 December 2026:** Peter: "I am fine with poor locations/bad setup not making a profit." A well-run shop in a good location should be able to profit.
  - Groceries every 7 days and clothes every 70 days (both changed on 1 January 2027, see below) brought spending per resident near the [average US household](https://www.bls.gov/news.release/cesan.nr0.hTm). Produce baskets match what a [Northeast household](https://fred.stlouisfed.org/data/CXUFRUITVEGLB1102M) spends in all stores.
  - Since the city grew to 15,000 people, flowers for tourists follow an estimated real rate of one in 200 a day. Residents buy flowers about every 30 days.
  - Three in four people buy alcohol and produce at specialty shops, about every ten and six days. Cinema visits come every two weeks (Peter, 30 December 2026), far more often than in reality, because a well-run cinema should pay.
  - Produce for tourists and jewelry are estimates set above real rates, because the city has far more of these shops per person than Manhattan.
  - People buy jewelry from savings of up to a week of income, not from the day's money, so expensive pieces sell too.
- **What makes a shop good, 29 December 2026:** Peter wants every choice of the player to have real impact.
  - Service, cleanliness and interior form one rating, and the weakest of the three counts a little more. City customers bring the demands of the shop's neighbourhood.
  - Picky people refuse a shop rated below 50: about one in six at a rating of 45, three in four at 20. One person in ten never minds.
  - Untrained staff at food counters serve fewer customers per hour.
  - Advertising works by how much of the shop's surroundings it reaches. Each extra dollar adds less.
- **Cinemas and theaters, 29 December 2026:** Peter: "cinemas are supposed to be expensive but when run well, should turn quite a bit of profit." Licence fees and rent stay as in the game.
  - One visitor stands for a group of 1 to 4. Everyone in it buys their own ticket and snacks, pays for themselves and takes a seat.
  - Service, cleanliness, price and, for cinemas, the number of screens decide who wins the visitors. A well-run venue also makes people go more often and draws more tourists.
  - A visitor spends about $25, close to the [$24 at AMC](https://investor.amctheatres.com/sec-filings/all-sec-filings/content/0001411579-25-000060/amc-20250811xex99d1.htm). The [AMC Empire 25](https://timeout.com/newyork/news/this-nyc-movie-theater-is-officially-the-second-highest-grossing-cinema-in-all-of-north-america-120726) takes about $2,200 in tickets per screen and day, the upper end to aim for. People go far more often than in reality.
  - Peter, 30 December 2026: "cinema/theatre visits can be every 2 weeks." One person in ten goes to the theater, and those people go every two weeks. One tourist in fifty goes on a given day. With one in three people, as before, a single Midtown theater earned $38,000 a day.
- **Queues instead of building limits, 30 December 2026:** Peter: "if you cant service demand fast enough, people will not wait in queue and choose an alternative. Regulars are okay to wait a bit longer because they know its good, but especially random customers will not wait in queue. I want the different building sizes to be about space, not capacity."
  - The game's fixed number of customers per building size no longer counts for the player's businesses. Registers, staff, seats and shelves do, and the building decides how many of them fit.
  - Every shop has one line. How fast it moves follows from the staffed registers. Someone who does not know the shop waits about six minutes at a shop, a regular about 15, both by the person's own patience. For visits longer than 15 minutes people wait longer in proportion, up to three times, so a stranger waits about 16 minutes for a haircut. For meals the time also depends on the break. These minutes are judgement.
  - People who see a line that is too long pick another place. Someone who finds it only at the door of a restaurant leaves, remembers it and chooses again. At other shops, cinemas and theaters they go straight on to another place of the same type if one is in reach, open and fits before their next plan. Otherwise they try again the next day.
  - Cinemas and theaters sell seats, not places in a line.
  - Office clients come from the people who work in the area, one an hour for every hundred, which is an estimate. Marketing, satisfaction, local demand and the fee change it. Own offices of the same kind in one area share the clients. Extra desks serve clients but do not create any.
- **Other shops and leisure, 29 December 2026:** Peter: "make sure every aspect has real impact and a player needs to consider all the different things to be super successful." Well-run bookstores, florists, gyms and nightclubs must be able to profit in a good spot.
  - Nightclub visitors also come in groups of 1 to 4 who each pay the cover charge and buy drinks.
  - A shop with fewer products than people expect sends some of them away empty-handed.
  - Electronics are bought from up to five days of income. How often people buy books or visit gyms is an estimate, raised so these businesses can live.
- **Eating out, 29 December 2026:** residents should buy a meal about five times a week, as in the [US survey](https://ers.usda.gov/webdocs/publications/90228/eib-196_ch5.pdf): 4.2 times at the lowest incomes, 5.5 at the highest. New Yorkers eat out [slightly more](https://zagat.googleblog.com/2015/10/zagat-new-york-city-dining-scene.html) than average.
  - The pull of cooking at home falls with income, and rises after each meal bought that day. Commuters and tourists rarely bring food.
  - People first weigh eating out against eating at home, then pick a shop. More shops share the customers and add only a little to how often people eat out. When the places around them are expensive, people eat at home more often.
  - Customer service counts 2.5 times as much as before. In a made-up city, service of 20% costs a shop about a quarter of its revenue.
  - Competing restaurants, coffee shops and bakeries offer everything on their menu that counts as food, not only burgers, hot dogs and croissants. Other competitors still offer only those three.
- **Coffee trips, 29 December 2026:** people also go out just for a coffee: a morning cup, often on the way to work, and an afternoon break. These trips come on top of the three meals and never count as one.
  - Rate: about 18% of the people in town buy a coffee out on a given day, including coffee with a meal. In the US [66% of adults drink coffee on a given day and 28% of those had one prepared away from home](https://www.cspdailynews.com/foodservice/28-us-coffee-drinkers-choose-java-prepared-away-home), which is 18 to 19%. No reliable New York figure was found. Rates are not raised to make a shop pay.
  - Mornings lead, the afternoon is a smaller wave, as at [Starbucks and Dunkin'](https://www.placer.ai/anchor/articles/coffee-fix-starbucks-and-dunkin-in-2024). In the afternoon a third of the trips are for cake or ice cream.
  - People want coffee, tea, pastries or ice cream close by. A menu that is mostly something else attracts few of them. Nobody makes such a trip for a soda, so sodas stay with supermarkets.
- **Weekends, 29 December 2026:** Friday to Sunday should trade almost like the rest of the week. Weekly street counts by the Garment District Alliance for October and November 2026 put Friday at about 95% of the Monday to Thursday average, Saturday at 85% and Sunday at 72%. Times Square is about 4% busier at weekends than on an average day.
  - Commuters work four days a week, on days their workplace is open. Before, all of them came Monday to Thursday and none came from Friday to Sunday.
  - Where an office opens Monday to Friday only, half of the staff work on Friday and Monday is the next quietest day. Placer.ai office visits for 2025 put Friday at about 57% of the Monday to Thursday average.
  - There are 25% more tourists from Friday to Sunday, instead of 50%. This is an estimate that fits the Times Square count. Each day about half of the tourists go out by day and half in the evening, on weekdays as well.
  - The balance harness reports this as `MealsOutPerResidentWeek`.
- **Holidays, 31 December 2026:** Peter: three special days a year that bring tourists and shoppers, with offices closed and a different theme each. They are Valentine's Day, Independence Day and Black Friday. With 60 days a year they fall on day 8, day 31 and the Friday nearest day 55. Independence Day matches the fireworks of Real Life Overhaul.
  - Offices and schools close, and the player's offices get 2% of their usual clients. Shops and restaurants keep their staff. Office workers are paid for the day, and 40% of the commuters who are off come to town to shop.
  - Tourists rise to 150% on Valentine's Day, 200% on Independence Day and 190% on Black Friday. [NYCEDC](https://edc.nyc/press-release/nycedc-releases-new-data-economic-boom-holiday-season-across-new-york-city) counts 35% more visits in the ten largest shopping districts on Black Friday than on a typical weekend day, and 2.1 times on Fifth Avenue on December weekends. The other two are estimates.
  - Black Friday: electronics, clothing, jewelry, gifts and books, and people mind prices more. [Placer.ai](https://www.placer.ai/anchor/articles/what-black-friday-reveals-about-the-2026-holiday-shopper) puts electronics stores at 383% and department stores at 416% above a daily average.
  - Valentine's Day: flowers, jewelry, gifts, shows and dinners out, and people mind prices less. The theme follows the [NRF](https://nrf.com/media-center/press-releases/valentine-s-day-spending-expected-to-reach-new-records) spending survey. It is not a day off in real life.
  - Independence Day: groceries, drinks, hot dogs, burgers and ice cream. [Toast](https://pos.toasttab.com/blog/data/fourth-of-july-restaurant-insights) counts 75% more hot dogs.
  - Peter, the same day: a holiday "should also act like a sunday for other demands, like cinema/theatres etc." Everything outside the day's theme gets Sunday's number of tourist customers, and cinemas, theaters, gyms and nightclubs open for Sunday's hours as well as their own. The player's own venues keep the hours the player set. Shows stay part of the Valentine's Day theme.
  - On all three days people eat out and snack more often while shopping. A notice appears a week ahead, on the evening before and on the morning itself.
  - The balance harness takes `"Holidays": { "9": "blackfriday" }` in a plan. Without it a run has no holidays.
- **Rent, space and margins, 1 January 2027:** Peter on rent that follows an address's customers: "it feels way too simple in the base game." Hard is the reference and may punish mistakes, Normal is more forgiving.
  - **Rent** of a shop follows the residents, workers and tourists around it instead of the game's traffic number. The typical address costs $100 a day for 75 m², a quiet one about $40, the busiest about $200. Twice the floor costs about half as much again. The purchase price follows the rent. Running leases keep their rent. Cinemas, theaters, offices and homes keep the game's prices.
  - **Space:** Peter: larger shops should "mostly benefit from the space which allows more throughput by having more cashiers", and a small one "can maybe fit 2-3 cashiers in a very cramped space". Registers and shelves take floor from customers. What is left sets how many customers an hour the shop can hold. A shop with more registers than it has room for serves fewer people and is rated up to 30% lower. This limits what the building holds and does not bring back the game's fixed limits. Cinemas, theaters, gyms and nightclubs are not affected.
  - **Supermarkets:** Peter: "thin margins but high demand so logistics and stuff makes it challenging". Fresh and frozen food and ice cream cost more to buy, and people buy groceries every two days instead of every seven, in smaller baskets. This is more than the average US household spends.
  - **Electronics and clothing** were "overpowered even on base game". The goods cost more to buy, people buy less often, and a price above normal drives more of them away.
  - The amounts come from the balance harness, not from real prices.
- **Department stores, luxury shops and free extras, 1 January 2027:** Peter on what 1,000 m² is for: "luxury goods which then allow for a higher bonus on interior score" or "walmart style stores that have all kinds of products which attracts people from further away or when they need things from many different categories".
  - **Department store:** a shop that stocks at least three main products of another shop type (or all of them if it has fewer) also counts as that type. People buy everything they need there in one visit and one payment, and prefer it when they need several things. Only about three in ten people buy a given kind of goods in a department; the others want a specialist. This keeps small specialists alive.
  - Each department needs its own shelves. Customers an hour is the sum over the departments, limited by the registers.
  - **Luxury:** in shops with mostly dear goods, interior and free floor for each customer attract people, more so wealthy ones, and make a higher price more acceptable. A plain or cramped luxury shop loses customers.
  - **Free extras:** Peter: "like cheap gifts or coffee for free which makes regular customers more likely". Any stocked product with a price of $0 is given to every customer. Peter: "dont limit it to the items I listed" and "maybe the effect depends on the peoples preferences so players can experiment a bit". Each person likes different things; wealthy people expect more; healthy eaters prefer fruit; children get no alcohol or tobacco; free tobacco wins some people and puts more off. Each further extra adds less, and the shop pays for all of them.
- **Shop helpers, 1 January 2027:** Peter: "employees that run around the store and help customers. Effect: Higher up/crosselling, higher satisfaction and more likely to gain regular customers."
  - Customer service staff can be scheduled at a security guard locker. They walk around the shop like guards, and are hired, paid and trained like cashiers. Guards work as before; only guard skill protects against theft.
  - One well trained helper covers 250 m² for the hours they work. Helped customers find more of what they came for, sometimes buy one thing more, choose dearer products and return more often.
  - An unrelated product that costs much more than what a shop usually sells is rarely bought on impulse, so phones between the groceries sell only through an electronics department.
- **Rival companies respond, 1 January 2027:** Peter: "Yes, they should respond with a few days of delay."
  - Each day, each rival shop compares its own customers with those the player's shops of the same kind took nearby. When it loses more than half of them, it responds after 3 to 5 such days, and again in up to three steps while it keeps losing.
  - A rival lowers its prices (3% a step), improves its service (5 points a step) or does half of both. Each shop always chooses the same way. When its customers come back, it returns to normal one step at a time.
  - A game notification tells the player when a rival starts to respond and when it stops. Only residents see the changed prices and service; a player who walks into the rival's shop sees the game's own prices.
- **Clothing margins, 1 January 2027:** Peter: "clothing seems too unprofitable now". Goods for a clothing shop now cost about 60% of its sales on Hard instead of 75%.
- **Food trips, 29 December 2026:** Peter: "we dont actually need people "on shift" for the full working time, lets balance around meal time on arrival instead of a break dictating how far they can go".
  - A trip counts if the person arrives at the shop during that meal's time. The way back may run up to 150 minutes past it.
  - The usual break only limits the time spent at the shop: queue, service and eating.
  - Each person has their own limits for walking (40 to 100 game minutes, by travel willingness, which is 240 to 600 metres at the default clock) and for queueing (by queue patience).
  - Someone about to leave a place can eat on the way to the next one, without going back. Peter: "meals on the way make a lot of sense e.g. for coffee or dinner". A shop on the route counts as closer than a detour.
  - People leave up to an hour early to eat on the way to work, and skip shops that would make them more than 15 minutes late. Dinner or lunch out may take the place of an outing; before work or study it may not.
  - A visitor who has gone home before eating is outside the city and is not counted as skipping.
  - Time away from work is still unpaid.

## Save schema, 9 November 2026

Peter: "We should hold it at 1 until release. Nobody has a save since its not released."

- The save schema and every own-state version written into a save stay 1 until release. No per-feature schema constant, writer number, migration, build stamp or format fingerprint.
- The format changes in place. A deliberate change re-pins the golden hashes in the same change.
- Other schema numbers, malformed data and over-bound data are refused and kept, never overwritten.
- Accepted risk: a development save written at schema 1 by an older build may fail or misread after an in-place change. Rig and test cities are rebuilt. `tests/SchemaHeldAtOneTests.cs` enforces the number.
- Normal versioning starts with the released format.

## Delivery and docs, 6 to 13 November 2026

- Finished features ship switched on during development (29 December). Peter: "Why are we shipping features switched off?!"
- In-game checks are batched for the rig and do not gate merge (6 November). Evidence goes in the PR description.
- Tests run focused while working and in full once before merge (9 November). Peter removed the machine-wide dotnet lock on 10 November.
- Docs stay as lean as possible (10 November): slices write no docs unless the task names the file. The later bans on code comments and new Markdown files are enforced by `CommentBanTests` and `tools/md-ban.py`.

## GR-5 acceptance gates, 19 November 2026

Peter, 19 November 2026: "I don't want to be stuck in optimization that a player never feels." This adopts decisions 5 and 9 of the [test-plan review](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/88b3a60c8107cef42b436fb50e94560f5e0dbf0e/research/rig-test-plan-review-2026-11-19.md#8-decisions-for-peter), with the retained census judged the same way. The review's other decisions are still open.

Gates (set 18 November, unchanged):

- GC pause p95 about 36 ms, day and night.
- Gen0 about 5 per 600 s.
- Night Mono heap at most 1.47 GB at the GC sampler report, measured as in rigs 16l to 16r.
- Street mod-work p95 under 5 ms. Every mod-work frame of 30 ms or more is listed.
- Save main-thread pause under 40 ms at 1,000 residents (route A, background writer).
- Owned meshes match live meshes plus unmerged meshes.

Reported only, never a fail:

- Day mod allocation (the 119 MB target), since 18 November.
- Mod-versus-no-mod heap (former check D). It is a footprint figure: report the start and stop gap in % and MB, for heap size and for live after forced GC. Pick a budget only if a smaller footprint is wanted for its own sake.
- RSS allowance against a single no-mod read (former check E).
- Retained census growth after one 1->2->1 retime (former check F).

Leak rule (the memory gate). Memory fails only when it keeps growing across repeated cycles, not on one-time overhead.

- Run at least three 1->2->1 retimes in one fresh game process. Wait for each to complete. Take readings at matched points after each. Also judge repeated day/night cycles or a soak when those are run.
- Readings: retained census (`pc gc retained` total and per-type counts); managed heap (live after forced GC, and the live gap to the no-mod reference); process RSS; the mod's native counters (owned, live and unmerged meshes, live vertices, bake scratch).
- A reading that rises at every checkpoint fails, unless the rise is slowing so that three cycles cannot tell continuing growth from a plateau; that case is NOT ESTABLISHED (below). Growth that levels off passes, and the plateau size is reported.
- Growth inside one window or after one retime is reported. It fails only if it continues across the repeated cycles.
- If three cycles cannot tell (still rising but slowing), the verdict is NOT ESTABLISHED, not a fail and not a pass. Run more cycles and judge the longer series by the rules above.

Every measured check records its autosave suppression: the original autosave value, and the value verified off after each reload and before and after each window.

## F4 gate crowd, 26 November 2026

Peter, relayed at 08:02 Europe/Berlin on 26 November 2026: "Gate it at 256 walkers and 64 cars."

- The official F4f declared crowd is 256 walkers, 64 cars and a 120 m radius (`MaximumPedestrians`, `MaximumVehicles`, `PhysicalRadiusMetres`). Every primary gate window runs at it. 48/24 is retired as the gate crowd; measurements up to 6 November used it and stay as recorded.
- If 256/64 misses the budgets, the run comes back with numbers. The crowd is never dropped, and caps or budgets are never lowered to pass.
- The budgets do not change: mod-work p95 < 5 ms (M1), spikes >= 30 ms flagged (M2), presented p95 <= 16.7 ms (P1), PC extra cost p95 <= 1.5 ms (P4), and every other M, P, S, L and R value in `perf-gate/v1`.
- Contract [`perf-gate/v2`](../../tools/perf-gate/contract-v2.json) supersedes [`perf-gate/v1`](../../tools/perf-gate/contract-v1.json), which stays unchanged as the frozen historical record. v2 changes only the declared crowd and the density floor, restated for 256/64: 192 pedestrians (0.75 × 256) and 32 cars (0.5 × 64).
- Q6 is option A, [F4 Decision 1](../plans/f4-perf-gate.md#decision-1-one-declared-reference-machine-and-settings): a focused foreground window at 1920×1080 Low, the player at High priority and a PresentMon-class presentation trace. Peter approved RIG-PRESENT, RIG-FOREGROUND and RIG-PRIORITY at 07:40 the same day, for the gate run, not for sealing fixtures.
- The shipping default (96 pedestrians, 24 vehicles) and the product limits (1–256 pedestrians, 1–64 vehicles, 30–300 m) do not change.

## Lessons from failed approaches

- **Compact save format (F7d, 6 November):** fewer bytes did not show a shorter native pause, and the extra encoding, compression and identity work cost time. The format was dropped in P-A. [Record](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/a3a6c8db8686f4382ac3cf941010e0b614e48805/docs/decisions/2026-11-06-f7d-compact-format.md).
- **Interior view (Track F, October):** no safe renderer for life seen from inside or through shop windows was found.
- **Physical bodies at 6× speed:** the experiment drifted off roads. Native 6×, interiors and time-machine skips release bodies and the city continues in the background.

## Continuity rules

Carried from the October design page.

- A route is contiguous and ends at a known destination. Unreachable routes wait and retry; arrival is never fabricated.
- Player and camera position change representation only, never who exists or what they did.
- Travel completes before another activity starts. Late or closed arrivals may lose an activity; nobody teleports to recover a timetable.
- An attainable later opening uses a saved waiting state with the original destination and deadline.
- A simulation step has a bounded event budget and records how far it has caught up.
- The RLO source roster stays separate from active residents. Actual assignments and journeys are saved; incompatible snapshots are refused, never re-rolled.
- Housing uses only known rentable or buyable interior area. Gated private estates stay excluded. Decision 1's homes the player cannot rent need their own capacity rule.
- A road body needs the saved topology fingerprint and node sequence. No match means no body; the adapter never fabricates a road route or borrows a foreign vehicle.
