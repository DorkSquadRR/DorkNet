# Reward boxes and Rec Royale's season (2023.03.21)

How the client uses them, read from its code and checked in the game.

## Reward boxes

After a game the client asks `api/avatar/v2/gifts/generate` for a box, and the
stores and the season answer with some. The item is the player's when
`gifts/consume` reports the box as opened.

- **Clothes are matched by their exact text.** The client looks
  `AvatarItemDesc` up in the list from `api/avatar/v4/items`. A plain item is
  `{guid},,,`. A coloured one is written as in `Data/color_variants.json`: some as
  `{item},{combination}` with one comma, others with three. Don't add commas; a
  code the client doesn't know leaves the box empty.
- **Some `GiftContext` values ask for food**: 12, 110000, 4004, 4014, 4105, 4205,
  4504 and 11006 (the `*_Consumable` ones).
- **A random box** (`StoreService.RandomBoxAsync`) holds clothes the player doesn't
  have yet, or food for a food context and for whoever has everything. The
  server doesn't limit how often a client may ask.

## Rec Royale: levels, ranks and acorns

`api/royale/v1/current` and each entry of `NewProgress` in
`api/royale/v2/matchcomplete`:

- The bar is `(TotalXP - CurrentLevelXPThreshold) / (NextLevelXPThreshold -
  CurrentLevelXPThreshold)`, so level 1 starts at 0. Two equal numbers mean "highest
  level".
- `RankIdx` picks one of **seven** badges, 0 to 6: Recruit, Camper, Tracker, Hunter,
  Survivalist, Ranger, Beekeeper. Any other number is an error in the client.
- `NewProgress` is played in order: one entry with a full bar for every level that
  was finished, then where the player is now. For each finished level the client lets
  `NextLevelAcornReward` acorns fly to the season. The server pays them (currency
  200).

DorkNet starts level *n* at `100 * (n - 1)^2` XP, gives a rank every five levels, and 6
to 10 acorns per level.

The game reports its own matches and the server can't check them. So a report is cut to
what a match can give (rank and eliminations up to 100, one hour), and only 20 an hour
count. Later ones are kept without XP and acorns.

## Rec Royale: the season

The page reads `api/storefronts/v1/season/200` and `api/storefronts/v4/balance/200`
(acorns). It shows five tiers at a time, each with a basic and an Elite item.

- The acorn bar has ten acorns, and the page's own help says "get 10 acorns to unlock
  new tiers". **As soon as the balance covers the next tier's price in currency 200, the
  client buys it by itself** with `api/storefronts/v2/buyTier`. A tier without such a
  price would be bought again and again.
- `buyTier` with currency 2 is the "Buy Tier" button. Only players with Elite see it.
- `EliteUpgrade` is what "Upgrade to Elite" buys through `buyElite`. When it is null the
  button does nothing.
- The client drops every box in `BalanceUpdates[0].Data` in front of the player.
- A tier's `Rewards` are `{RequiresEliteUpgrade, GiftDrop, SeasonXpBoost}`.
  `SeasonXpBoost` is a number. With `null` the client refuses the whole season.

DorkNet's season (`SeasonPassService`) has 20 tiers with the scout, ranger and
beekeeper outfits the help page shows, among others. It has no end. A tier costs 10
acorns or 1,000 tokens, and Elite 10,000 tokens. Items on the shelf "Rec Royale season
tiers" (`season:200`) in the admin panel replace the tiers, cheapest first; those have no
Elite items. A player who already has a tier's item gets a random one instead.
